using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using OpenWigiDash.SensorHost;

namespace OpenWigiDash.SystemPlugin.Metrics;

/// <summary>Onde está o sensor (temperatura do CPU e FPS), para o tile e a tela de opções.</summary>
public enum SensorHostState
{
    /// <summary>Ninguém pediu a temperatura ainda.</summary>
    Idle,
    /// <summary>Falta instalar (o exe em Program Files ou a tarefa deste usuário).</summary>
    NotInstalled,
    /// <summary>Tarefa disparada, esperando o helper abrir o pipe.</summary>
    Starting,
    Ready,
    /// <summary>O helper instalado fala outra versão do protocolo: reinstalar atualiza.</summary>
    NeedsUpdate,
    /// <summary>O driver PawnIO sumiu ou ainda pede reinício.</summary>
    NoDriver,
    /// <summary>A tarefa subiu sem admin: a conta do Windows não é administradora.</summary>
    NotElevated,
    /// <summary>O LibreHardwareMonitor não achou o sensor deste processador.</summary>
    NoSensor,
    Failed,
}

/// <summary>
/// A temperatura do CPU e o FPS do jogo vindos do OpenWigiDash Sensor Host. Enquanto o coletor pedir leituras
/// (<see cref="Read"/>, <see cref="ReadFps"/>), mantém uma conexão com o helper: dispara a tarefa, conecta no pipe e
/// pede uma leitura por segundo. Quando os pedidos param (widget fora da tela, tela em repouso), fecha o pipe e o
/// helper sai sozinho.
/// <para>
/// <see cref="State"/> é o da temperatura (o <c>HELLO</c>). O FPS só precisa do helper elevado: com o PawnIO faltando
/// (<see cref="SensorHostState.NoDriver"/>) ou sem sensor no CPU, a conexão continua para o FPS.
/// </para>
/// </summary>
internal sealed class SensorHostClient : IDisposable
{
    /// <summary>Sem <see cref="Read"/> nesse tempo, solta o helper. Maior que o intervalo máximo do gráfico (10 s).</summary>
    internal static readonly TimeSpan ReleaseAfter = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FreshFor = TimeSpan.FromSeconds(5);
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static SensorHostClient Shared { get; } = new();

    private readonly object _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private DateTime _wantedAt;
    private DateTime _fpsWantedAt;
    private Task? _loop;
    private double? _latest;
    private DateTime _latestAt;
    private double? _fps;
    private DateTime _fpsAt;
    private string? _fpsApp;
    private (nint Window, uint ProcessId, string? Name)? _appCache;
    private bool _connected;

    public SensorHostState State { get; private set; } = SensorHostState.Idle;

    /// <summary>O porquê do último <see cref="SensorHostState.Failed"/>.</summary>
    public string? Detail { get; private set; }

    public event Action? StateChanged;

    /// <summary>Precisa do UAC de instalação: um toque no tile resolve.</summary>
    public bool NeedsSetup => State is SensorHostState.NotInstalled or SensorHostState.NeedsUpdate or SensorHostState.NoDriver;

    /// <summary>Só o FPS precisa de instalar: o PawnIO faltando não atrapalha.</summary>
    public bool FpsNeedsSetup => State is SensorHostState.NotInstalled or SensorHostState.NeedsUpdate;

    /// <summary>A última temperatura, se for recente. Chamar é o que mantém o helper vivo.</summary>
    public double? Read()
    {
        lock (_gate)
        {
            _wantedAt = DateTime.UtcNow;
            EnsureLoop();
            return DateTime.UtcNow - _latestAt < FreshFor ? _latest : null;
        }
    }

    /// <summary>
    /// O FPS do app em primeiro plano, se for recente; <c>null</c> quando nada está desenhando (área de trabalho, jogo
    /// minimizado). Chamar é o que mantém o helper vivo.
    /// </summary>
    public double? ReadFps()
    {
        lock (_gate)
        {
            _fpsWantedAt = DateTime.UtcNow;
            EnsureLoop();
            return DateTime.UtcNow - _fpsAt < FreshFor ? _fps : null;
        }
    }

    /// <summary>O nome do jogo (ou app) do último FPS, se ele for recente; <c>null</c> sem FPS agora.</summary>
    public string? FpsApp
    {
        get
        {
            lock (_gate)
                return _fps is not null && DateTime.UtcNow - _fpsAt < FreshFor ? _fpsApp : null;
        }
    }

    private void EnsureLoop()
    {
        if ((_loop is null || _loop.IsCompleted) && !_stop.IsCancellationRequested)
            _loop = Task.Run(RunAsync);
    }

    /// <summary>Depois de instalar: tenta de novo já, sem esperar a pausa entre tentativas.</summary>
    public void Retry()
    {
        lock (_gate)
            _retry?.TrySetResult();
    }

    private TaskCompletionSource? _retry;

    private bool TemperatureWanted => DateTime.UtcNow - _wantedAt < ReleaseAfter;

    private bool FpsWanted => DateTime.UtcNow - _fpsWantedAt < ReleaseAfter;

    private bool Wanted => (TemperatureWanted || FpsWanted) && !_stop.IsCancellationRequested;

    private async Task RunAsync()
    {
        var pause = TimeSpan.FromSeconds(2);
        while (Wanted)
        {
            if (!SensorHostSetup.IsInstalled())
            {
                SetState(SensorHostState.NotInstalled);
                await PauseAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                continue;
            }
            try
            {
                if (await SessionAsync().ConfigureAwait(false))
                    pause = TimeSpan.FromSeconds(2);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException
                                           or UnauthorizedAccessException or InvalidOperationException)
            {
                SetState(SensorHostState.Failed, ex.Message);
            }
            if (!Wanted)
                break;
            await PauseAsync(pause).ConfigureAwait(false);
            pause = TimeSpan.FromTicks(Math.Min(pause.Ticks * 2, TimeSpan.FromSeconds(30).Ticks));
        }
        lock (_gate)
        {
            _latest = null;
            _fps = null;
        }
        if (State is SensorHostState.Ready or SensorHostState.Starting)
            SetState(SensorHostState.Idle);
    }

    /// <summary>Uma vida do helper. <c>true</c> = chegou a ler (a pausa entre tentativas volta ao mínimo).</summary>
    private async Task<bool> SessionAsync()
    {
        SetState(SensorHostState.Starting);
        if (!SensorHostSetup.StartTask())
            throw new InvalidOperationException($"A tarefa {SensorHostSetup.TaskPath} não rodou.");

        // Identification: o helper (SYSTEM) pode saber quem somos, mas não agir em nosso nome.
        await using var pipe = new NamedPipeClientStream(".", SensorHostNames.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        using (var connect = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
        {
            connect.CancelAfter(ConnectTimeout);
            await pipe.ConnectAsync(connect.Token).ConfigureAwait(false);
        }

        if (!IsTrustedServer(pipe, out var why))
            throw new InvalidOperationException($"O pipe do sensor não é do {SensorHostNames.Product} ({why}).");

        using var reader = new StreamReader(pipe, Utf8, false, 256, leaveOpen: true);
        await using var writer = new StreamWriter(pipe, Utf8, 256, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };

        await writer.WriteLineAsync(SensorHostProtocol.HelloRequest()).ConfigureAwait(false);
        var hello = SensorHostProtocol.ParseHello(await ReadLineAsync(reader).ConfigureAwait(false))
            ?? throw new InvalidOperationException("O sensor respondeu algo inesperado.");
        if (hello.Version != SensorHostNames.ProtocolVersion)
        {
            SetState(SensorHostState.NeedsUpdate);
            return false;
        }
        var temperature = hello.Health == SensorHostHealth.Ready;
        SetState(hello.Health switch
        {
            SensorHostHealth.Ready => SensorHostState.Ready,
            SensorHostHealth.NoDriver => SensorHostState.NoDriver,
            SensorHostHealth.NotElevated => SensorHostState.NotElevated,
            _ => SensorHostState.NoSensor,
        });
        // Sem admin, nem o FPS sai. Sem o PawnIO ou sem sensor, a conexão só vale se alguém quer o FPS.
        if (hello.Health == SensorHostHealth.NotElevated || (!temperature && !FpsWanted))
            return false;

        _connected = true;
        try
        {
            while (Wanted)
            {
                if (temperature && TemperatureWanted)
                {
                    await writer.WriteLineAsync(SensorHostProtocol.Read).ConfigureAwait(false);
                    var value = SensorHostProtocol.ParseTemperature(await ReadLineAsync(reader).ConfigureAwait(false));
                    lock (_gate)
                    {
                        _latest = value;
                        _latestAt = DateTime.UtcNow;
                    }
                }
                if (FpsWanted)
                {
                    double? fps = null;
                    string? app = null;
                    if (ForegroundApp.Current() is { } front)
                    {
                        await writer.WriteLineAsync(SensorHostProtocol.FpsRequest(front.ProcessId)).ConfigureAwait(false);
                        fps = SensorHostProtocol.ParseFps(await ReadLineAsync(reader).ConfigureAwait(false));
                        if (fps is not null)
                            app = AppName(front.Window, front.ProcessId);
                    }
                    lock (_gate)
                    {
                        _fps = fps;
                        _fpsApp = app;
                        _fpsAt = DateTime.UtcNow;
                    }
                }
                else if (!temperature)
                {
                    break; // Só o FPS segurava a conexão (sem PawnIO) e ele saiu da tela.
                }
                await Task.Delay(SensorHostProtocol.Heartbeat, _stop.Token).ConfigureAwait(false);
            }
        }
        finally
        {
            _connected = false;
        }
        try
        {
            await writer.WriteLineAsync(SensorHostProtocol.Bye).ConfigureAwait(false);
        }
        catch (IOException)
        {
        }
        return true;
    }

    /// <summary>O nome do app medido; só é buscado de novo quando a janela ou o processo em primeiro plano muda.</summary>
    private string? AppName(nint window, uint processId)
    {
        if (_appCache is { } cached && cached.Window == window && cached.ProcessId == processId)
            return cached.Name;
        var name = ForegroundApp.Name(window, processId);
        _appCache = (window, processId, name);
        return name;
    }

    /// <summary>
    /// O pipe tem que ser do helper que roda como SYSTEM: o dono do pipe é o SYSTEM ou os Administradores, coisa que um
    /// programa comum não consegue forjar. Se o Windows deixar ver o exe do outro lado, ele tem que ser o de Program Files.
    /// </summary>
    private static bool IsTrustedServer(NamedPipeClientStream pipe, out string why)
    {
        SecurityIdentifier? owner;
        try
        {
            owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or IOException)
        {
            why = "dono do pipe ilegível: " + ex.Message;
            return false;
        }
        if (owner is null || !(owner.IsWellKnown(WellKnownSidType.LocalSystemSid) || owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)))
        {
            why = "dono do pipe: " + (owner?.Value ?? "desconhecido");
            return false;
        }
        var image = ProcessIdentity.ServerProcessId(pipe) is { } pid ? ProcessIdentity.ImagePath(pid) : null;
        if (image is not null && !ProcessIdentity.SamePath(image, SensorHostNames.InstalledExe))
        {
            why = image;
            return false;
        }
        why = "";
        return true;
    }

    private async Task<string> ReadLineAsync(StreamReader reader)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(ReplyTimeout);
        return await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false)
            ?? throw new IOException("O sensor fechou a conexão.");
    }

    /// <summary>Espera entre tentativas; <see cref="Retry"/> ou o fim do pedido cortam a espera.</summary>
    private async Task PauseAsync(TimeSpan delay)
    {
        TaskCompletionSource retry;
        lock (_gate)
            _retry = retry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var end = DateTime.UtcNow + delay;
        while (Wanted && DateTime.UtcNow < end && !retry.Task.IsCompleted)
        {
            var step = TimeSpan.FromMilliseconds(Math.Min(500, Math.Max(1, (end - DateTime.UtcNow).TotalMilliseconds)));
            await Task.WhenAny(retry.Task, Task.Delay(step)).ConfigureAwait(false);
        }
    }

    private void SetState(SensorHostState state, string? detail = null)
    {
        if (State == state && Detail == detail)
            return;
        State = state;
        Detail = detail;
        StateChanged?.Invoke();
    }

    /// <summary>Texto curto para o tile quando não há número para mostrar; <c>null</c> = nada a dizer.</summary>
    public string? Notice => State switch
    {
        SensorHostState.NotInstalled or SensorHostState.NoDriver => "Toque para instalar",
        SensorHostState.NeedsUpdate => "Toque para atualizar",
        SensorHostState.Starting when _latest is null => "Ligando o sensor",
        SensorHostState.NotElevated => "Precisa de admin",
        SensorHostState.NoSensor => "Sem sensor",
        SensorHostState.Failed => "Sensor com erro",
        _ => null,
    };

    /// <summary>Texto curto para o tile do FPS quando não há número: o que falta, ou que nada está desenhando.</summary>
    public string? FpsNotice => State switch
    {
        SensorHostState.NotInstalled => "Toque para instalar",
        SensorHostState.NeedsUpdate => "Toque para atualizar",
        SensorHostState.NotElevated => "Precisa de admin",
        SensorHostState.Failed => "Sensor com erro",
        _ when _connected => "Sem jogo na tela",
        SensorHostState.Starting or SensorHostState.Idle => "Ligando o sensor",
        _ => null,
    };

    public void Dispose() => _stop.Cancel();
}
