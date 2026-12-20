using Microsoft.Extensions.Logging;
using OpenWigi.Sdk;
using OpenWigiDash.SystemPlugin.Bluetooth;
using OpenWigiDash.SystemPlugin.Icons;
using OpenWigiDash.SystemPlugin.Rendering;
using OpenWigiDash.SystemPlugin.Settings;

namespace OpenWigiDash.SystemPlugin.Widgets;

/// <summary>Um botão Bluetooth Radio na tela: o toque liga ou desliga o rádio.</summary>
public sealed class BluetoothRadioInstance : IWidgetInstance
{
    internal const string TitleKey = "title";
    internal const string BackgroundKey = "background";

    /// <summary>Quanto tempo o vermelho fica no tile quando o Windows recusa.</summary>
    internal static TimeSpan FailureFeedback { get; set; } = TimeSpan.FromSeconds(3);

    private readonly IWidgetContext _context;
    private readonly IBluetoothPlatform _bluetooth;
    private int _busy;
    private CancellationTokenSource? _feedback;

    internal BluetoothRadioInstance(IWidgetContext context, IBluetoothPlatform bluetooth)
    {
        _context = context;
        _bluetooth = bluetooth;
        _bluetooth.Changed += OnBluetoothChanged;
    }

    public string Title { get; private set; } = "";

    /// <summary>Cor de fundo ("#RRGGBB"), ou <c>null</c> para preto.</summary>
    public string? Background { get; private set; }

    public RadioState State => _bluetooth.RadioState;

    public TileStatus Status { get; private set; }

    public event Action? Changed;

    public Type? SettingsComponent => typeof(BluetoothRadioSettings);

    internal async ValueTask LoadSettingsAsync(CancellationToken cancellationToken)
    {
        Title = await _context.Settings.GetAsync(TitleKey, cancellationToken).ConfigureAwait(false) ?? "";
        Background = TileColor.Normalize(await _context.Settings.GetAsync(BackgroundKey, cancellationToken).ConfigureAwait(false));
    }

    public async Task SetTitleAsync(string? title)
    {
        Title = title ?? "";
        await _context.Settings.SetAsync(TitleKey, Title).ConfigureAwait(false);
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
        var state = State;
        var text = state switch { RadioState.On => "Ligado", RadioState.Off => "Desligado", _ => "Sem Bluetooth" };
        return new TileVisual(null, title ?? (compact ? null : text), Running: state == RadioState.On,
            Dimmed: state != RadioState.On, Detail: state == RadioState.Unavailable && !compact ? text : null)
        {
            Glyph = IconLibrary.ByKey("bluetooth")!.Glyph,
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

    /// <summary>Liga se está desligado e vice-versa. Um toque por vez: os toques durante a troca são ignorados.</summary>
    public async Task<bool> ToggleAsync()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1)
            return false;
        var ok = false;
        try
        {
            var state = State;
            if (state == RadioState.Unavailable)
                return false;
            ShowStatus(TileStatus.Running);
            ok = await _bluetooth.SetRadioAsync(state != RadioState.On, _context.Stopping).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _context.Logger.LogWarning(ex, "Falha ao trocar o Bluetooth.");
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
        ShowStatus(ok ? TileStatus.None : TileStatus.Failure);
        if (!ok)
            ScheduleClear();
        return ok;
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

    public ValueTask DisposeAsync()
    {
        _bluetooth.Changed -= OnBluetoothChanged;
        _feedback?.Cancel();
        return ValueTask.CompletedTask;
    }
}
