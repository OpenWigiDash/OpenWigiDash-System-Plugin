using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WinRadio = Windows.Devices.Radios.Radio;
using WinRadioAccess = Windows.Devices.Radios.RadioAccessStatus;
using WinRadioKind = Windows.Devices.Radios.RadioKind;
using WinRadioState = Windows.Devices.Radios.RadioState;

namespace OpenWigiDash.SystemPlugin.Bluetooth;

/// <summary>
/// Bluetooth do Windows, sem admin: o rádio pela API de rádios do WinRT (a chave da Central de Ações), os pareados e a
/// conexão pela API Win32 (bthprops), e o conectar/desconectar de fones pelo mesmo pedido que as Configurações fazem
/// ao driver de áudio. Uma instância para todos os tiles; o estado é lido de 2 em 2 s só enquanto há tile ouvindo.
/// </summary>
public sealed class BluetoothService : IBluetoothPlatform
{
    public static BluetoothService Shared { get; } = new();

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RadioRetry = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AttemptWindow = TimeSpan.FromSeconds(6);
    private const int ConnectAttempts = 4;

    private readonly object _gate = new();
    private ILogger _logger = NullLogger.Instance;
    private WinRadio? _radio;
    private DateTime _radioLookedUpAt = DateTime.MinValue;
    private Action? _changed;
    private Timer? _timer;
    private string _lastSnapshot = "";

    public void UseLogger(ILoggerFactory factory) => _logger = factory.CreateLogger("OpenWigiDash.SystemPlugin.Bluetooth");

    public event Action? Changed
    {
        add
        {
            lock (_gate)
            {
                _changed += value;
                _timer ??= new Timer(_ => Poll(), null, PollInterval, PollInterval);
            }
        }
        remove
        {
            lock (_gate)
            {
                _changed -= value;
                if (_changed is null)
                {
                    _timer?.Dispose();
                    _timer = null;
                }
            }
        }
    }

    // ---------- rádio ----------

    public RadioState RadioState
    {
        get
        {
            try
            {
                return Radio() is { } radio
                    ? radio.State == WinRadioState.On ? RadioState.On : radio.State == WinRadioState.Disabled ? RadioState.Unavailable : RadioState.Off
                    : RadioState.Unavailable;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Falha ao ler o rádio Bluetooth.");
                return RadioState.Unavailable;
            }
        }
    }

    // As chamadas do Windows abaixo bloqueiam (BluetoothSetServiceState leva segundos por serviço, a busca do rádio
    // espera o WinRT): sempre fora da thread de quem chamou, que pode ser a da tela do Manager.
    public Task<bool> SetRadioAsync(bool on, CancellationToken cancellationToken = default) =>
        Task.Run(() => SetRadioCoreAsync(on, cancellationToken), cancellationToken);

    private async Task<bool> SetRadioCoreAsync(bool on, CancellationToken cancellationToken)
    {
        if (Radio(force: true) is not { } radio)
            return false;
        var result = await radio.SetStateAsync(on ? WinRadioState.On : WinRadioState.Off).AsTask(cancellationToken).ConfigureAwait(false);
        if (result != WinRadioAccess.Allowed)
            _logger.LogWarning("O Windows recusou {Acao} o Bluetooth: {Resultado}.", on ? "ligar" : "desligar", result);
        Poll();
        return result == WinRadioAccess.Allowed;
    }

    private WinRadio? Radio(bool force = false)
    {
        lock (_gate)
        {
            if (_radio is not null || (!force && DateTime.UtcNow - _radioLookedUpAt < RadioRetry))
                return _radio;
            _radioLookedUpAt = DateTime.UtcNow;
        }
        // Sem adaptador (ou desativado no Gerenciador), não há rádio: tenta de novo daqui a pouco.
        WinRadio? found = null;
        try
        {
            if (WinRadio.RequestAccessAsync().AsTask().GetAwaiter().GetResult() == WinRadioAccess.Allowed)
                found = WinRadio.GetRadiosAsync().AsTask().GetAwaiter().GetResult().FirstOrDefault(r => r.Kind == WinRadioKind.Bluetooth);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Falha ao procurar o rádio Bluetooth.");
        }
        if (found is null)
            return null;
        lock (_gate)
        {
            if (_radio is null)
            {
                _radio = found;
                found.StateChanged += (_, _) => Poll();
            }
            return _radio;
        }
    }

    // ---------- aparelhos ----------

    public IReadOnlyList<BluetoothDevice> GetPairedDevices()
    {
        var devices = new List<BluetoothDevice>();
        var search = new BluetoothNative.DeviceSearchParams
        {
            Size = System.Runtime.InteropServices.Marshal.SizeOf<BluetoothNative.DeviceSearchParams>(),
            ReturnAuthenticated = 1,
            ReturnRemembered = 1,
            ReturnConnected = 1,
        };
        var info = BluetoothNative.DeviceInfo.For(0);
        var find = BluetoothNative.BluetoothFindFirstDevice(ref search, ref info);
        if (find == IntPtr.Zero)
            return devices;
        try
        {
            var audio = AudioAddresses();
            do
            {
                if (info.Remembered != 0 || info.Authenticated != 0)
                    devices.Add(ToDevice(info, audio));
                info = BluetoothNative.DeviceInfo.For(0);
            }
            while (BluetoothNative.BluetoothFindNextDevice(find, ref info));
        }
        finally
        {
            BluetoothNative.BluetoothFindDeviceClose(find);
        }
        return devices.DistinctBy(d => d.Address).OrderByDescending(d => d.Connected).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public BluetoothDevice? GetDevice(ulong address)
    {
        var info = BluetoothNative.DeviceInfo.For(address);
        if (BluetoothNative.BluetoothGetDeviceInfo(IntPtr.Zero, ref info) != 0 || (info.Remembered == 0 && info.Authenticated == 0))
            return null;
        return ToDevice(info, AudioAddresses());
    }

    private static BluetoothDevice ToDevice(BluetoothNative.DeviceInfo info, IReadOnlySet<string> audio) =>
        new(info.Address, string.IsNullOrWhiteSpace(info.Name) ? BluetoothDevice.FormatAddress(info.Address) : info.Name,
            info.ClassOfDevice, info.Connected != 0, audio.Contains(Hex(info.Address)));

    private static string Hex(ulong address) => address.ToString("X12");

    /// <summary>Filtros de áudio Bluetooth (A2DP) com o endereço no caminho, por endereço.</summary>
    private static Dictionary<string, List<string>> AudioFilters()
    {
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in BluetoothNative.InterfacePaths(BluetoothNative.AudioCategory))
        {
            if (!path.Contains("BTHENUM", StringComparison.OrdinalIgnoreCase))
                continue;
            // \\?\BTHENUM#{0000110b-...}_VID&..._PID&a013#8&38742c08&0&E492824861DF_C00000000#{6994ad04-...}\SRC
            var marker = path.IndexOf("_C00000000", StringComparison.OrdinalIgnoreCase);
            if (marker < 12)
                continue;
            var address = path.Substring(marker - 12, 12);
            if (!map.TryGetValue(address, out var list))
                map[address] = list = [];
            list.Add(path);
        }
        return map;
    }

    private static IReadOnlySet<string> AudioAddresses() => AudioFilters().Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

    private bool IsConnected(ulong address)
    {
        var info = BluetoothNative.DeviceInfo.For(address);
        return BluetoothNative.BluetoothGetDeviceInfo(IntPtr.Zero, ref info) == 0 && info.Connected != 0;
    }

    public Task<bool> ConnectAsync(ulong address, IReadOnlyList<Guid>? services, CancellationToken cancellationToken = default) =>
        Task.Run(() => ConnectCoreAsync(address, services, cancellationToken), cancellationToken);

    private async Task<bool> ConnectCoreAsync(ulong address, IReadOnlyList<Guid>? services, CancellationToken cancellationToken)
    {
        if (IsConnected(address))
            return true;
        var info = BluetoothNative.DeviceInfo.For(address);
        if (BluetoothNative.BluetoothGetDeviceInfo(IntPtr.Zero, ref info) != 0)
            return false;

        // Serviços que o desconectar desligou (teclado, controle, celular): religar já faz o Windows conectar.
        foreach (var service in services ?? [])
        {
            var id = service;
            var result = BluetoothNative.BluetoothSetServiceState(IntPtr.Zero, ref info, ref id, BluetoothNative.ServiceEnable);
            if (result != 0)
                _logger.LogDebug("BluetoothSetServiceState(liga {Servico}) = {Resultado}.", service, result);
        }

        AudioFilters().TryGetValue(Hex(address), out var filters);
        for (var attempt = 1; attempt <= ConnectAttempts; attempt++)
        {
            foreach (var path in filters ?? [])
            {
                try
                {
                    BluetoothNative.SendOneShot(path, BluetoothNative.OneShotReconnect);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Pedido de reconectar recusado em {Filtro}.", path);
                }
            }
            if (await WaitAsync(address, connected: true, cancellationToken).ConfigureAwait(false))
            {
                _logger.LogInformation("Bluetooth: {Endereco} conectou na tentativa {Tentativa}.", BluetoothDevice.FormatAddress(address), attempt);
                Poll();
                return true;
            }
            // Sem filtro de áudio não há o que repetir: os serviços já foram religados.
            if (filters is null)
                break;
        }
        _logger.LogWarning("Bluetooth: {Endereco} não conectou.", BluetoothDevice.FormatAddress(address));
        Poll();
        return false;
    }

    public Task<DisconnectResult> DisconnectAsync(ulong address, CancellationToken cancellationToken = default) =>
        Task.Run(() => DisconnectCoreAsync(address, cancellationToken), cancellationToken);

    private async Task<DisconnectResult> DisconnectCoreAsync(ulong address, CancellationToken cancellationToken)
    {
        if (!IsConnected(address))
            return new DisconnectResult(true, []);

        if (AudioFilters().TryGetValue(Hex(address), out var filters))
        {
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                foreach (var path in filters)
                {
                    try
                    {
                        BluetoothNative.SendOneShot(path, BluetoothNative.OneShotDisconnect);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Pedido de desconectar recusado em {Filtro}.", path);
                    }
                }
                if (await WaitAsync(address, connected: false, cancellationToken).ConfigureAwait(false))
                {
                    Poll();
                    return new DisconnectResult(true, []);
                }
            }
            // O áudio caiu mas outro perfil segurou a conexão: segue para os serviços.
        }

        var info = BluetoothNative.DeviceInfo.For(address);
        BluetoothNative.BluetoothGetDeviceInfo(IntPtr.Zero, ref info);
        var count = 0;
        BluetoothNative.BluetoothEnumerateInstalledServices(IntPtr.Zero, ref info, ref count, null);
        var installed = new Guid[Math.Max(count, 0)];
        if (count > 0 && BluetoothNative.BluetoothEnumerateInstalledServices(IntPtr.Zero, ref info, ref count, installed) != 0)
            installed = [];
        var disabled = new List<Guid>();
        foreach (var service in installed.Take(count))
        {
            var id = service;
            if (BluetoothNative.BluetoothSetServiceState(IntPtr.Zero, ref info, ref id, BluetoothNative.ServiceDisable) == 0)
                disabled.Add(service);
        }
        var down = await WaitAsync(address, connected: false, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Bluetooth: {Endereco} {Resultado} ({Servicos} serviços desligados).",
            BluetoothDevice.FormatAddress(address), down ? "desconectou" : "continuou conectado", disabled.Count);
        Poll();
        return new DisconnectResult(down, disabled);
    }

    private async Task<bool> WaitAsync(ulong address, bool connected, CancellationToken cancellationToken)
    {
        var until = DateTime.UtcNow + AttemptWindow;
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            if (IsConnected(address) == connected)
                return true;
        }
        return false;
    }

    // ---------- mudanças ----------

    private void Poll()
    {
        string snapshot;
        try
        {
            snapshot = RadioState + "|" + string.Join(",", GetPairedDevices().Where(d => d.Connected).Select(d => Hex(d.Address)).Order());
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Falha ao ler o Bluetooth.");
            return;
        }
        Action? changed;
        lock (_gate)
        {
            if (snapshot == _lastSnapshot)
                return;
            _lastSnapshot = snapshot;
            changed = _changed;
        }
        changed?.Invoke();
    }
}
