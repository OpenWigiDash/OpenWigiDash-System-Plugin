using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OpenWigiDash.SensorHost;

/// <summary>
/// Conta os quadros de cada processo pelos eventos de "present" do DirectX no ETW do Windows, como o PresentMon e a
/// Xbox Game Bar: nada é injetado no jogo, então não mexe com anti-cheat. Ler esses eventos pede admin; o helper roda
/// como SYSTEM.
/// <para>
/// Uma sessão de tempo real (<see cref="SessionName"/>) com três provedores: DXGI (Direct3D 10/11/12), D3D9 e o
/// DxgKrnl (driver de vídeo do kernel), que pega o que não passa pelo DXGI (Vulkan e OpenGL). Por processo, vale a
/// primeira fonte com eventos: DXGI, D3D9 e por fim o kernel; assim um quadro não conta duas vezes.
/// </para>
/// A sessão só existe enquanto alguém pede FPS: sai depois de <see cref="IdleStop"/> sem pedido e quando o helper sai.
/// Se o helper morrer, a sessão fica órfã no Windows; a próxima <see cref="Start"/> derruba e recria.
/// </summary>
internal sealed unsafe class FrameCounter : IDisposable
{
    public const string SessionName = "OpenWigiDash Sensor Host FPS";

    /// <summary>Janela da média: os quadros do último segundo.</summary>
    private static readonly long Window = Stopwatch.Frequency;

    /// <summary>Sem quadro novo nesse tempo, o processo não está desenhando (minimizado, menu parado, sem jogo).</summary>
    private static readonly long Stale = Stopwatch.Frequency * 2;

    /// <summary>Sem pedido de FPS nesse tempo, a sessão ETW fecha.</summary>
    public static readonly TimeSpan IdleStop = TimeSpan.FromSeconds(15);

    // Provedores e eventos que o PresentMon usa (GameTechDev/PresentMon, PresentData/ETW).
    private static readonly Guid DxgiProvider = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3d9Provider = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private static readonly Guid DxgKrnlProvider = new("802EC45A-1E99-4B83-9920-87C98277BA9D");
    private const ushort DxgiPresentStart = 42;
    private const ushort D3d9PresentStart = 1;
    private const ushort DxgKrnlPresentHistoryStart = 171;
    private const ushort DxgKrnlPresentHistoryDetailedStart = 215;
    /// <summary>DXGI e D3D9: palavra-chave Events e o canal Analytic.</summary>
    private const ulong RuntimeKeywords = 0x8000000000000002;
    /// <summary>DxgKrnl: só a palavra-chave Present.</summary>
    private const ulong DxgKrnlPresentKeyword = 0x8000000;

    private enum Source
    {
        Dxgi,
        D3d9,
        Kernel,
        KernelDetailed,
    }

    /// <summary>A sessão que está rodando, para o callback (estático, chamado pelo Windows) achar os contadores.</summary>
    private static FrameCounter? _active;

    private readonly object _gate = new();
    private readonly Dictionary<uint, Queue<long>[]> _frames = [];
    private ulong _session;
    private ulong _trace = InvalidTrace;
    private Thread? _thread;
    private DateTime _lastAsk;
    private Timer? _idle;
    private bool _failed;

    /// <summary>Quadros por segundo do processo, ou <c>null</c> se ele não desenhou nada há pouco.</summary>
    public double? Read(uint pid)
    {
        lock (_gate)
        {
            _lastAsk = DateTime.UtcNow;
            if (_thread is null && !_failed)
                Start();
            if (!_frames.TryGetValue(pid, out var sources))
                return null;
            var now = Stopwatch.GetTimestamp();
            foreach (var times in sources)
            {
                Trim(times, now);
                if (times.Count == 0)
                    continue;
                // A média vai do primeiro ao último quadro da janela; as rajadas de entrega do ETW (um buffer por
                // segundo) não entram na conta porque o tempo é o do evento, não o da chegada.
                var first = times.Peek();
                var last = times.Last();
                if (now - last > Stale)
                    continue;
                if (times.Count < 2 || last <= first)
                    return times.Count;
                return (times.Count - 1) * (double)Stopwatch.Frequency / (last - first);
            }
            return null;
        }
    }

    private static void Trim(Queue<long> times, long now)
    {
        while (times.Count > 0 && now - times.Peek() > Window + Stale)
            times.Dequeue();
        if (times.Count == 0)
            return;
        var newest = times.Last();
        while (times.Count > 0 && newest - times.Peek() > Window)
            times.Dequeue();
    }

    private void Start()
    {
        try
        {
            _session = StartSession();
            Enable(DxgiProvider, RuntimeKeywords);
            Enable(D3d9Provider, RuntimeKeywords);
            Enable(DxgKrnlProvider, DxgKrnlPresentKeyword);
            _trace = OpenSession();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            SensorHostLog.Write($"FPS: a sessão ETW não abriu ({ex.Message}).");
            StopSession();
            _failed = true;
            return;
        }
        _active = this;
        var trace = _trace;
        _thread = new Thread(() =>
        {
            var handles = stackalloc ulong[1];
            handles[0] = trace;
            var code = ProcessTrace(handles, 1, null, null);
            if (code != 0)
                SensorHostLog.Write($"FPS: ProcessTrace saiu com {code}.");
        })
        {
            IsBackground = true,
            Name = "FPS (ETW)",
        };
        _thread.Start();
        _idle = new Timer(_ => StopIfIdle(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        SensorHostLog.Write("FPS: lendo os eventos de present do DirectX.");
    }

    private void StopIfIdle()
    {
        lock (_gate)
        {
            if (_thread is null || DateTime.UtcNow - _lastAsk < IdleStop)
                return;
            Stop();
            SensorHostLog.Write("FPS: ninguém pediu; sessão ETW fechada.");
        }
    }

    /// <summary>
    /// Fecha a sessão; o ProcessTrace volta sozinho e a thread termina. Sem Join: chamado com <see cref="_gate"/> preso,
    /// e o callback pode estar esperando o mesmo lock.
    /// </summary>
    private void Stop()
    {
        if (_active == this)
            _active = null;
        _idle?.Dispose();
        _idle = null;
        StopSession();
        if (_trace != InvalidTrace)
        {
            CloseTrace(_trace);
            _trace = InvalidTrace;
        }
        _thread = null;
        _frames.Clear();
    }

    public void Dispose()
    {
        lock (_gate)
            Stop();
    }

    private void Record(uint pid, Source source, long timestamp)
    {
        lock (_gate)
        {
            if (!_frames.TryGetValue(pid, out var sources))
            {
                // Processos que pararam de desenhar saem de vez em quando, para o dicionário não crescer.
                if (_frames.Count > 64)
                    Prune();
                _frames[pid] = sources = [new(), new(), new(), new()];
            }
            var times = sources[(int)source];
            times.Enqueue(timestamp);
            if (times.Count > 4000) // 4000 quadros num segundo: algo está errado; não deixa crescer.
                times.Dequeue();
        }
    }

    private void Prune()
    {
        var now = Stopwatch.GetTimestamp();
        foreach (var (pid, sources) in _frames.ToArray())
        {
            foreach (var times in sources)
                Trim(times, now);
            if (sources.All(t => t.Count == 0))
                _frames.Remove(pid);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnEvent(EventRecord* record)
    {
        var counter = _active;
        if (counter is null)
            return;
        var header = &record->Header;
        var provider = header->ProviderId;
        var id = header->Id;
        Source source;
        if (provider == DxgiProvider && id == DxgiPresentStart)
            source = Source.Dxgi;
        else if (provider == D3d9Provider && id == D3d9PresentStart)
            source = Source.D3d9;
        else if (provider == DxgKrnlProvider && id == DxgKrnlPresentHistoryStart)
            source = Source.Kernel;
        else if (provider == DxgKrnlProvider && id == DxgKrnlPresentHistoryDetailedStart)
            source = Source.KernelDetailed;
        else
            return;
        counter.Record(header->ProcessId, source, header->TimeStamp);
    }

    // ---- ETW (advapi32) ----

    private const ulong InvalidTrace = ulong.MaxValue;
    private const int ErrorAlreadyExists = 183;
    private const uint WnodeFlagTracedGuid = 0x00020000;
    private const uint EventTraceRealTimeMode = 0x00000100;
    private const uint EventTraceControlStop = 1;
    private const uint EventControlCodeEnableProvider = 1;
    private const byte TraceLevelVerbose = 5;
    private const uint ProcessTraceModeRealTime = 0x00000100;
    private const uint ProcessTraceModeEventRecord = 0x10000000;

    /// <summary>EVENT_TRACE_PROPERTIES (120 bytes no x64) seguido do nome da sessão.</summary>
    private const int PropertiesSize = 120;
    private const int PropertiesBufferSize = PropertiesSize + 1024 * sizeof(char);

    private static ulong StartSession()
    {
        var properties = stackalloc byte[PropertiesBufferSize];
        FillProperties(properties);
        var code = StartTraceW(out var session, SessionName, properties);
        if (code == ErrorAlreadyExists)
        {
            // Sobra de um helper que morreu sem fechar a sessão.
            FillProperties(properties);
            ControlTraceW(0, SessionName, properties, EventTraceControlStop);
            FillProperties(properties);
            code = StartTraceW(out session, SessionName, properties);
        }
        if (code != 0)
            throw new System.ComponentModel.Win32Exception(code);
        return session;
    }

    private static void FillProperties(byte* properties)
    {
        new Span<byte>(properties, PropertiesBufferSize).Clear();
        *(uint*)(properties + 0) = PropertiesBufferSize;       // Wnode.BufferSize
        *(uint*)(properties + 40) = 1;                         // Wnode.ClientContext: QPC, o mesmo do Stopwatch
        *(uint*)(properties + 44) = WnodeFlagTracedGuid;       // Wnode.Flags
        *(uint*)(properties + 48) = 64;                        // BufferSize (KB)
        *(uint*)(properties + 52) = 4;                         // MinimumBuffers
        *(uint*)(properties + 56) = 32;                        // MaximumBuffers
        *(uint*)(properties + 64) = EventTraceRealTimeMode;    // LogFileMode
        *(uint*)(properties + 68) = 1;                         // FlushTimer (s)
        *(uint*)(properties + 116) = PropertiesSize;           // LoggerNameOffset
    }

    private void Enable(Guid provider, ulong keywords)
    {
        var code = EnableTraceEx2(_session, &provider, EventControlCodeEnableProvider, TraceLevelVerbose, keywords, 0, 0, null);
        if (code != 0)
            throw new System.ComponentModel.Win32Exception(code, $"EnableTraceEx2 {provider}");
    }

    private static ulong OpenSession()
    {
        // EVENT_TRACE_LOGFILEW tem 448 bytes no x64; só o nome, o modo e o callback importam.
        var logfile = stackalloc byte[448];
        new Span<byte>(logfile, 448).Clear();
        fixed (char* name = SessionName)
        {
            *(char**)(logfile + 8) = name;                                                  // LoggerName
            *(uint*)(logfile + 28) = ProcessTraceModeRealTime | ProcessTraceModeEventRecord; // ProcessTraceMode
            *(delegate* unmanaged<EventRecord*, void>*)(logfile + 424) = &OnEvent;          // EventRecordCallback
            var trace = OpenTraceW(logfile);
            if (trace == InvalidTrace)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "OpenTrace");
            return trace;
        }
    }

    private void StopSession()
    {
        if (_session == 0)
            return;
        var properties = stackalloc byte[PropertiesBufferSize];
        FillProperties(properties);
        ControlTraceW(_session, null, properties, EventTraceControlStop);
        _session = 0;
    }

    /// <summary>O começo de EVENT_RECORD: só o EVENT_HEADER (80 bytes) interessa.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 80)]
    private struct EventHeader
    {
        [FieldOffset(12)] public uint ProcessId;
        [FieldOffset(16)] public long TimeStamp;
        [FieldOffset(24)] public Guid ProviderId;
        [FieldOffset(40)] public ushort Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventRecord
    {
        public EventHeader Header;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StartTraceW(out ulong session, string name, byte* properties);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int ControlTraceW(ulong session, string? name, byte* properties, uint control);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern int EnableTraceEx2(ulong session, Guid* provider, uint control, byte level,
        ulong matchAnyKeyword, ulong matchAllKeyword, uint timeout, void* parameters);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern ulong OpenTraceW(byte* logfile);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern int ProcessTrace(ulong* handles, uint count, void* start, void* end);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern int CloseTrace(ulong trace);
}
