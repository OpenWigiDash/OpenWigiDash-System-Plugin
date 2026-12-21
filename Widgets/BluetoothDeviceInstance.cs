using Microsoft.Extensions.Logging;
using OpenWigi.Sdk;
using OpenWigiDash.SystemPlugin.Bluetooth;
using OpenWigiDash.SystemPlugin.Icons;
using OpenWigiDash.SystemPlugin.Rendering;
using OpenWigiDash.SystemPlugin.Settings;

namespace OpenWigiDash.SystemPlugin.Widgets;

/// <summary>Um botão Bluetooth Device na tela: o toque conecta ou desconecta o aparelho escolhido.</summary>
public sealed class BluetoothDeviceInstance : IWidgetInstance
{
    internal const string AddressKey = "address";
    internal const string NameKey = "name";
    internal const string ClassKey = "class";
    internal const string TitleKey = "title";
    internal const string GlyphKey = "glyph";
    internal const string BackgroundKey = "background";
    internal const string ServicesKey = "disabledServices";

    /// <summary>Quanto tempo o vermelho fica no tile quando não conecta.</summary>
    internal static TimeSpan FailureFeedback { get; set; } = TimeSpan.FromSeconds(4);

    private readonly IWidgetContext _context;
    private readonly IBluetoothPlatform _bluetooth;
    private int _busy;
    private CancellationTokenSource? _feedback;
    private List<Guid> _disabledServices = [];

    internal BluetoothDeviceInstance(IWidgetContext context, IBluetoothPlatform bluetooth)
    {
        _context = context;
        _bluetooth = bluetooth;
        _bluetooth.Changed += OnBluetoothChanged;
    }

    /// <summary>Endereço do aparelho escolhido, ou <c>null</c> se ainda não escolheu.</summary>
    public ulong? Address { get; private set; }

    /// <summary>Nome guardado ao escolher, para o tile e a tela mesmo quando o aparelho some.</summary>
    public string DeviceName { get; private set; } = "";
    public uint ClassOfDevice { get; private set; }
    public string Title { get; private set; } = "";

    /// <summary>Chave da <see cref="IconLibrary"/>, ou <c>null</c> para automático (pela classe do aparelho).</summary>
    public string? Glyph { get; private set; }
    public string? Background { get; private set; }
    public TileStatus Status { get; private set; }

    /// <summary>Conectando ou desconectando agora.</summary>
    public bool Busy => Volatile.Read(ref _busy) == 1;

    public IconOption Icon => IconLibrary.ByKey(Glyph) ?? AutomaticIcon;
    public IconOption AutomaticIcon => IconLibrary.ByKey(BluetoothDevice.GuessGlyph(ClassOfDevice, DeviceName))!;

    public RadioState RadioState => _bluetooth.RadioState;

    public IReadOnlyList<BluetoothDevice> PairedDevices => _bluetooth.GetPairedDevices();

    /// <summary>O aparelho como o Windows mostra agora, ou <c>null</c> (não escolhido ou não está mais pareado).</summary>
    public BluetoothDevice? Device => Address is { } address ? _bluetooth.GetDevice(address) : null;

    public event Action? Changed;

    public Type? SettingsComponent => typeof(BluetoothDeviceSettings);

    internal async ValueTask LoadSettingsAsync(CancellationToken cancellationToken)
    {
        var settings = _context.Settings;
        if (BluetoothDevice.TryParseAddress(await settings.GetAsync(AddressKey, cancellationToken).ConfigureAwait(false), out var address))
            Address = address;
        DeviceName = await settings.GetAsync(NameKey, cancellationToken).ConfigureAwait(false) ?? "";
        if (uint.TryParse(await settings.GetAsync(ClassKey, cancellationToken).ConfigureAwait(false), out var cod))
            ClassOfDevice = cod;
        Title = await settings.GetAsync(TitleKey, cancellationToken).ConfigureAwait(false) ?? "";
        Glyph = IconLibrary.ByKey(await settings.GetAsync(GlyphKey, cancellationToken).ConfigureAwait(false))?.Key;
        Background = TileColor.Normalize(await settings.GetAsync(BackgroundKey, cancellationToken).ConfigureAwait(false));
        _disabledServices = await settings.GetJsonAsync(ServicesKey, new List<Guid>(), cancellationToken).ConfigureAwait(false);
    }

    public async Task SetDeviceAsync(BluetoothDevice device)
    {
        if (Address is { } old && old != device.Address && _disabledServices.Count > 0)
        {
            // Trocou de aparelho com o anterior desconectado por serviços: devolve os serviços dele.
            try
            {
                await _bluetooth.ConnectAsync(old, _disabledServices, _context.Stopping).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _context.Logger.LogWarning(ex, "Falha ao religar os serviços do aparelho anterior.");
            }
            await SaveServicesAsync([]).ConfigureAwait(false);
        }
        Address = device.Address;
        DeviceName = device.Name;
        ClassOfDevice = device.ClassOfDevice;
        await _context.Settings.SetAsync(AddressKey, device.AddressText).ConfigureAwait(false);
        await _context.Settings.SetAsync(NameKey, DeviceName).ConfigureAwait(false);
        await _context.Settings.SetAsync(ClassKey, ClassOfDevice.ToString(System.Globalization.CultureInfo.InvariantCulture)).ConfigureAwait(false);
        Refresh();
    }

    public async Task SetTitleAsync(string? title)
    {
        Title = title ?? "";
        await _context.Settings.SetAsync(TitleKey, Title).ConfigureAwait(false);
        Refresh();
    }

    public async Task SetGlyphAsync(string? key)
    {
        Glyph = IconLibrary.ByKey(key)?.Key;
        if (Glyph is null)
            await _context.Settings.RemoveAsync(GlyphKey).ConfigureAwait(false);
        else
            await _context.Settings.SetAsync(GlyphKey, Glyph).ConfigureAwait(false);
        Refresh();
    }

    public async Task SetBackgroundAsync(string? hex)
    {
        Background = TileColor.Normalize(hex);
        if (Background is null)
            await _context.Settings.RemoveAsync(BackgroundKey).ConfigureAwait(false);
        else
            await _context.Settings.SetAsync(BackgroundKey, Background).ConfigureAwait(false);
        Refresh();
    }

    public ValueTask<WidgetFrame> RenderAsync(RenderReason reason, CancellationToken cancellationToken) =>
        ValueTask.FromResult(TileRenderer.Render(_context.PixelSize, _context.Theme, CurrentVisual()));

    internal TileVisual CurrentVisual()
    {
        var compact = _context.PixelSize.Height < 100;
        var title = string.IsNullOrWhiteSpace(Title) ? null : Title;
        string? detail = null;
        var connected = false;
        if (Address is null)
            detail = "Escolha o aparelho";
        else if (RadioState != RadioState.On)
            detail = RadioState == RadioState.Off ? "Bluetooth desligado" : "Sem Bluetooth";
        else
        {
            try
            {
                if (Device is { } device)
                    connected = device.Connected;
                else
                    detail = "Não pareado";
            }
            catch (Exception ex)
            {
                _context.Logger.LogDebug(ex, "Falha ao ler o aparelho Bluetooth.");
                detail = "Bluetooth indisponível";
            }
        }
        var name = string.IsNullOrWhiteSpace(DeviceName) ? null : DeviceName;
        return new TileVisual(null, title ?? (compact ? null : name), Running: connected,
            Dimmed: !connected, Detail: compact ? null : detail)
        {
            Glyph = Icon.Glyph,
            GlyphAccent = Icon.Accent,
            Background = TileColor.Parse(Background),
            Status = Status,
        };
    }

    public ValueTask OnTouchAsync(TouchEvent touch, CancellationToken cancellationToken)
    {
        if (touch.Kind == TouchKind.Tap)
            _ = ToggleAsync();
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Conecta se está desconectado e vice-versa. Com o Bluetooth desligado, liga antes de conectar. Um toque por vez:
    /// os toques durante a troca (que pode levar uns 20 s quando o fone demora a responder) são ignorados.
    /// </summary>
    public async Task<bool> ToggleAsync()
    {
        if (Address is not { } address || Interlocked.Exchange(ref _busy, 1) == 1)
            return false;
        var ok = false;
        try
        {
            ShowStatus(TileStatus.Running);
            var radio = _bluetooth.RadioState;
            if (radio == RadioState.Off)
            {
                if (!await _bluetooth.SetRadioAsync(true, _context.Stopping).ConfigureAwait(false))
                    return false;
                // O Windows reconecta sozinho alguns aparelhos ao ligar o rádio: dá um tempo antes de decidir.
                await Task.Delay(TimeSpan.FromSeconds(2), _context.Host.Time, _context.Stopping).ConfigureAwait(false);
            }
            else if (radio == RadioState.Unavailable)
                return false;

            if (_bluetooth.GetDevice(address) is not { } device)
                return false;
            if (device.Connected && radio == RadioState.On)
            {
                var result = await _bluetooth.DisconnectAsync(address, _context.Stopping).ConfigureAwait(false);
                if (result.Services.Count > 0)
                    await SaveServicesAsync(_disabledServices.Union(result.Services).ToList()).ConfigureAwait(false);
                ok = result.Disconnected;
            }
            else if (device.Connected)
            {
                ok = true;
            }
            else
            {
                ok = await _bluetooth.ConnectAsync(address, _disabledServices, _context.Stopping).ConfigureAwait(false);
                if (_disabledServices.Count > 0)
                    await SaveServicesAsync([]).ConfigureAwait(false);
            }
            return ok;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            _context.Logger.LogWarning(ex, "Falha ao conectar ou desconectar o aparelho Bluetooth.");
            return false;
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
            ShowStatus(ok ? TileStatus.None : TileStatus.Failure);
            if (!ok)
                ScheduleClear();
        }
    }

    private async Task SaveServicesAsync(List<Guid> services)
    {
        _disabledServices = services;
        if (services.Count == 0)
            await _context.Settings.RemoveAsync(ServicesKey).ConfigureAwait(false);
        else
            await _context.Settings.SetJsonAsync(ServicesKey, services).ConfigureAwait(false);
    }

    private void ShowStatus(TileStatus status)
    {
        Status = status;
        Refresh();
    }

    private void ScheduleClear()
    {
        var feedback = new CancellationTokenSource();
        Interlocked.Exchange(ref _feedback, feedback)?.Cancel();
        _ = Task.Delay(FailureFeedback, _context.Host.Time, feedback.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled)
                ShowStatus(TileStatus.None);
        }, TaskScheduler.Default);
    }

    private void OnBluetoothChanged() => Refresh();

    private void Refresh()
    {
        Changed?.Invoke();
        _context.RequestRender();
    }

    public ValueTask OnRemovedAsync(CancellationToken cancellationToken)
    {
        // Tile apagado com o aparelho desconectado por serviços: devolve os serviços para ele não ficar "quebrado".
        // Sem esperar: religar leva segundos por serviço e conectar até uns 20 s, e o Manager espera esta chamada
        // antes de tirar o tile da tela. O serviço de Bluetooth é um só para todos os tiles e continua vivo.
        if (Address is { } address && _disabledServices.Count > 0)
        {
            var services = _disabledServices.ToList();
            var logger = _context.Logger;
            _ = Task.Run(async () =>
            {
                try
                {
                    await _bluetooth.ConnectAsync(address, services, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Falha ao religar os serviços do aparelho.");
                }
            }, CancellationToken.None);
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _bluetooth.Changed -= OnBluetoothChanged;
        _feedback?.Cancel();
        return ValueTask.CompletedTask;
    }
}
