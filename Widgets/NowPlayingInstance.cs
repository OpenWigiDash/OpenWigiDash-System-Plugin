using Microsoft.Extensions.Logging;
using OpenWigi.Sdk;
using OpenWigiDash.SystemPlugin.Media;
using OpenWigiDash.SystemPlugin.Rendering;
using OpenWigiDash.SystemPlugin.Settings;

namespace OpenWigiDash.SystemPlugin.Widgets;

/// <summary>Como um Now Playing fica salvo.</summary>
/// <param name="AppId">App que o tile segue; <c>null</c> = o que o Windows estiver tocando.</param>
/// <param name="AppName">Nome do app escolhido, para mostrar mesmo com ele fechado.</param>
/// <param name="ShowApp">Mostra o nome do app (Wide e Large).</param>
public sealed record NowPlayingConfig(
    string? AppId = null,
    string? AppName = null,
    bool ShowApp = true,
    string? Background = null);

/// <summary>Um Now Playing na tela. Redesenha quando a mídia muda e, tocando, a cada segundo (barra de progresso).</summary>
public sealed class NowPlayingInstance : IWidgetInstance
{
    internal const string ConfigKey = "config";

    internal static TimeSpan FailureFeedback { get; set; } = TimeSpan.FromSeconds(2);

    private readonly IWidgetContext _context;
    private readonly IMediaPlatform _media;
    private readonly Lock _gate = new();
    private ITimer? _tick;
    private bool _awake = true;
    private CancellationTokenSource? _feedback;

    internal NowPlayingInstance(IWidgetContext context, IMediaPlatform media)
    {
        _context = context;
        _media = media;
        _media.Changed += OnMediaChanged;
    }

    public NowPlayingConfig Config { get; private set; } = new();

    public TileStatus Status { get; private set; }

    public event Action? Changed;

    public Type? SettingsComponent => typeof(NowPlayingSettings);

    internal IMediaPlatform Media => _media;

    public MediaState State => _media.Get(Config.AppId);

    internal bool HasButtons => NowPlayingRenderer.LayoutFor(_context.PixelSize) == NowPlayingLayout.Large;

    internal async ValueTask LoadSettingsAsync(CancellationToken cancellationToken)
    {
        Config = await _context.Settings.GetJsonAsync(ConfigKey, new NowPlayingConfig(), cancellationToken).ConfigureAwait(false)
            ?? new NowPlayingConfig();
        Config = Config with { Background = TileColor.Normalize(Config.Background) };
        _media.EnsureStarted();
        UpdateTick();
    }

    public async Task SetConfigAsync(NowPlayingConfig config)
    {
        Config = config with { Background = TileColor.Normalize(config.Background) };
        await _context.Settings.SetJsonAsync(ConfigKey, Config).ConfigureAwait(false);
        UpdateTick();
        Refresh();
    }

    public ValueTask<WidgetFrame> RenderAsync(RenderReason reason, CancellationToken cancellationToken) =>
        ValueTask.FromResult(NowPlayingRenderer.Render(_context.PixelSize, _context.Theme, CurrentVisual()));

    internal NowPlayingVisual CurrentVisual() => new(State, _context.Host.Time.GetUtcNow())
    {
        Background = TileColor.Parse(Config.Background),
        ShowApp = Config.ShowApp,
        Status = Status,
    };

    public ValueTask OnTouchAsync(TouchEvent touch, CancellationToken cancellationToken)
    {
        if (ActionFor(touch) is { } action)
            _ = RunAsync(action);
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Toque = tocar/pausar; no Large, a faixa de baixo tem três botões (anterior, tocar/pausar, próxima). Deslizar para
    /// a esquerda = próxima, para a direita = anterior, como passar a página.
    /// </summary>
    internal MediaAction? ActionFor(TouchEvent touch)
    {
        switch (touch.Kind)
        {
            case TouchKind.SwipeLeft:
                return MediaAction.Next;
            case TouchKind.SwipeRight:
                return MediaAction.Previous;
            case TouchKind.Tap:
                var size = _context.PixelSize;
                if (HasButtons && NowPlayingRenderer.ButtonRow(size) is var row && touch.Y >= row.Top)
                {
                    var third = size.Width / 3f;
                    return touch.X < third ? MediaAction.Previous : touch.X < 2 * third ? MediaAction.PlayPause : MediaAction.Next;
                }
                return MediaAction.PlayPause;
            default:
                return null;
        }
    }

    public async Task<bool> RunAsync(MediaAction action)
    {
        bool ok;
        try
        {
            ok = await _media.SendAsync(Config.AppId, action).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _context.Logger.LogWarning(ex, "Falha no Now Playing ({Action}).", action);
            ok = false;
        }
        if (!ok)
            ShowFailure();
        return ok;
    }

    public ValueTask OnSleepAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
            _awake = false;
        UpdateTick();
        return ValueTask.CompletedTask;
    }

    public ValueTask OnWakeAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
            _awake = true;
        UpdateTick();
        return ValueTask.CompletedTask;
    }

    /// <summary>Relógio de 1 s só enquanto toca algo com duração e a tela está acordada.</summary>
    private void UpdateTick()
    {
        var state = State;
        lock (_gate)
        {
            var needed = _awake && state.IsPlaying && state.HasTimeline;
            if (needed && _tick is null)
                _tick = _context.Host.Time.CreateTimer(_ => _context.RequestRender(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
            else if (!needed && _tick is not null)
            {
                _tick.Dispose();
                _tick = null;
            }
        }
    }

    private void ShowFailure()
    {
        Status = TileStatus.Failure;
        Refresh();
        var feedback = new CancellationTokenSource();
        Interlocked.Exchange(ref _feedback, feedback)?.Cancel();
        _ = Task.Delay(FailureFeedback, _context.Host.Time, feedback.Token).ContinueWith(t =>
        {
            if (t.IsCanceled)
                return;
            Status = TileStatus.None;
            Refresh();
        }, TaskScheduler.Default);
    }

    private void OnMediaChanged()
    {
        UpdateTick();
        Refresh();
    }

    private void Refresh()
    {
        Changed?.Invoke();
        _context.RequestRender();
    }

    public ValueTask DisposeAsync()
    {
        _media.Changed -= OnMediaChanged;
        _feedback?.Cancel();
        lock (_gate)
        {
            _tick?.Dispose();
            _tick = null;
        }
        return ValueTask.CompletedTask;
    }
}
