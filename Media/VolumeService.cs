using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using OpenWigiDash.SystemPlugin.Audio;

namespace OpenWigiDash.SystemPlugin.Media;

/// <summary>
/// Volume e mudo da saída padrão do Windows (<c>IAudioEndpointVolume</c>), dividido por todos os tiles. O Windows avisa
/// quando o volume muda por fora (teclado, barra de tarefas); quando a saída padrão troca, o endpoint é aberto de novo.
/// </summary>
internal sealed class VolumeService : IVolumePlatform
{
    public static VolumeService Shared { get; } = new();

    private static readonly Guid IID_IAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private const uint CLSCTX_ALL = 0x17;

    private readonly Lock _lock = new();
    private IAudioEndpointVolume? _endpoint;
    private VolumeNotificationSink? _sink;
    private VolumeState _state = VolumeState.Unavailable;
    private bool _followingDefault;
    private ILogger? _logger;

    /// <summary>Contexto dos nossos próprios ajustes, para o aviso do Windows não repetir o que já sabemos.</summary>
    private Guid _context = Guid.NewGuid();

    public event Action? Changed;

    public void UseLogger(ILoggerFactory factory) => _logger ??= factory.CreateLogger("OpenWigiDash.System.Volume");

    public VolumeState Volume
    {
        get
        {
            lock (_lock)
            {
                Open();
                return _state;
            }
        }
    }

    public bool SetLevel(float level)
    {
        bool ok;
        lock (_lock)
        {
            if (Open() is not { } endpoint)
                return false;
            level = Math.Clamp(level, 0f, 1f);
            ok = endpoint.SetMasterVolumeLevelScalar(level, ref _context) == 0;
            // Subir o volume tira do mudo, como as teclas de volume.
            if (ok && _state.Muted && level > _state.Level)
                endpoint.SetMute(false, ref _context);
            ReadState(endpoint);
        }
        Changed?.Invoke();
        return ok;
    }

    public bool SetMuted(bool muted)
    {
        bool ok;
        lock (_lock)
        {
            if (Open() is not { } endpoint)
                return false;
            ok = endpoint.SetMute(muted, ref _context) == 0;
            ReadState(endpoint);
        }
        Changed?.Invoke();
        return ok;
    }

    /// <summary>Abre o endpoint da saída padrão, se ainda não está aberto. Chame com o lock.</summary>
    private IAudioEndpointVolume? Open()
    {
        if (!_followingDefault)
        {
            _followingDefault = true;
            AudioService.Shared.Changed += OnDevicesChanged;
            try
            {
                // Liga os avisos de dispositivo do Core Audio (o AudioService só escuta depois da primeira leitura).
                AudioService.Shared.GetDefaultId(AudioFlow.Output, AudioRoles.Default);
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Sem avisos de troca da saída padrão.");
            }
        }
        if (_endpoint is not null)
            return _endpoint;
        try
        {
            var enumerator = (CoreAudio.IMMDeviceEnumerator)new CoreAudio.MMDeviceEnumerator();
            if (enumerator.GetDefaultAudioEndpoint(CoreAudio.EDataFlow.Render, CoreAudio.ERole.Multimedia, out var device) != 0)
            {
                _state = VolumeState.Unavailable;
                return null;
            }
            if (device.Activate(IID_IAudioEndpointVolume, CLSCTX_ALL, IntPtr.Zero, out var obj) != 0)
            {
                _state = VolumeState.Unavailable;
                return null;
            }
            var endpoint = (IAudioEndpointVolume)obj;
            _sink = new VolumeNotificationSink(OnNotify);
            endpoint.RegisterControlChangeNotify(_sink);
            _endpoint = endpoint;
            ReadState(endpoint);
            return endpoint;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Não deu para abrir o volume da saída padrão.");
            _state = VolumeState.Unavailable;
            return null;
        }
    }

    private void ReadState(IAudioEndpointVolume endpoint)
    {
        endpoint.GetMasterVolumeLevelScalar(out var level);
        endpoint.GetMute(out var muted);
        _state = new VolumeState(true, level, muted);
    }

    private void OnNotify(float level, bool muted)
    {
        lock (_lock)
            _state = new VolumeState(true, level, muted);
        Changed?.Invoke();
    }

    /// <summary>A saída padrão pode ter mudado: solta o endpoint antigo e abre o novo na próxima leitura.</summary>
    private void OnDevicesChanged()
    {
        lock (_lock)
        {
            if (_endpoint is { } old)
            {
                try
                {
                    if (_sink is not null)
                        old.UnregisterControlChangeNotify(_sink);
                }
                catch (Exception)
                {
                    // Dispositivo já saiu.
                }
                _endpoint = null;
                _sink = null;
            }
        }
        Changed?.Invoke();
    }
}

/// <summary>Só os métodos até <see cref="GetMute"/> são usados; a ordem da vtable precisa estar completa até ali.</summary>
[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAudioEndpointVolume
{
    [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback notify);
    [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback notify);
    [PreserveSig] int GetChannelCount(out uint count);
    [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid eventContext);
    [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);
    [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
    [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
    [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid eventContext);
    [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid eventContext);
    [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
    [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
    [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
    [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
}

/// <summary>Aviso de volume do Core Audio. Público de propósito: o Windows chama um objeto .NET por esta interface.</summary>
[ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAudioEndpointVolumeCallback
{
    [PreserveSig] int OnNotify(IntPtr notifyData);
}

/// <summary>Lê o <c>AUDIO_VOLUME_NOTIFICATION_DATA</c> (Guid do contexto, BOOL mudo, float volume) e repassa.</summary>
[ComVisible(true)]
public sealed class VolumeNotificationSink : IAudioEndpointVolumeCallback
{
    private readonly Action<float, bool> _changed;

    internal VolumeNotificationSink(Action<float, bool> changed) => _changed = changed;

    public int OnNotify(IntPtr notifyData)
    {
        if (notifyData != IntPtr.Zero)
        {
            var muted = Marshal.ReadInt32(notifyData, 16) != 0;
            var level = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(notifyData, 20));
            _changed(level, muted);
        }
        return 0;
    }
}
