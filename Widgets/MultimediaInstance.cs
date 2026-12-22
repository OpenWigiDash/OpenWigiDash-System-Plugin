using Microsoft.Extensions.Logging;
using OpenWigi.Sdk;
using OpenWigiDash.SystemPlugin.Media;
using OpenWigiDash.SystemPlugin.Rendering;
using OpenWigiDash.SystemPlugin.Settings;

namespace OpenWigiDash.SystemPlugin.Widgets;

/// <summary>Como um botão Multimedia fica salvo.</summary>
/// <param name="AppId">App que o botão controla; <c>null</c> = o que o Windows estiver tocando.</param>
/// <param name="AppName">Nome do app escolhido, para mostrar mesmo com ele fechado.</param>
/// <param name="Step">Passo do volume, em pontos percentuais.</param>
public sealed record MultimediaConfig(
    MediaAction Action = MediaAction.PlayPause,
    string? Title = null,
    string? Background = null,
    string? AppId = null,
    string? AppName = null,
    int Step = 5);

/// <summary>Um botão Multimedia na tela. Toque faz a ação; segurar Volume + ou Volume − continua mudando o volume.</summary>
public sealed class MultimediaInstance : IWidgetInstance
{
    internal const string ConfigKey = "config";

    /// <summary>Quanto tempo o vermelho fica no tile quando o player recusa.</summary>
    internal static TimeSpan FailureFeedback { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Intervalo entre os passos de volume com o dedo parado no botão.</summary>
    internal static TimeSpan RepeatInterval { get; set; } = TimeSpan.FromMilliseconds(180);

    public static IReadOnlyList<int> Steps { get; } = [1, 2, 5, 10];

    private readonly IWidgetContext _context;
    private readonly IMediaPlatform _media;
    private readonly IVolumePlatform _volume;
    private CancellationTokenSource? _feedback;
    private CancellationTokenSource? _repeat;

    internal MultimediaInstance(IWidgetContext context, IMediaPlatform media, IVolumePlatform volume)
    {
        _context = context;
        _media = media;
        _volume = volume;
        _media.Changed += OnSourceChanged;
        _volume.Changed += OnSourceChanged;
    }

    public MultimediaConfig Config { get; private set; } = new();

    public TileStatus Status { get; private set; }

    public event Action? Changed;

    public Type? SettingsComponent => typeof(MultimediaSettings);

    internal IMediaPlatform Media => _media;

    public MediaState State => _media.Get(Config.AppId);

    public VolumeState Volume => Config.Action.IsVolume() ? _volume.Volume : VolumeState.Unavailable;

    internal async ValueTask LoadSettingsAsync(CancellationToken cancellationToken)
    {
        Config = await _context.Settings.GetJsonAsync(ConfigKey, new MultimediaConfig(), cancellationToken).ConfigureAwait(false)
            ?? new MultimediaConfig();
        Config = Config with { Background = TileColor.Normalize(Config.Background) };
        if (!Config.Action.IsVolume())
            _media.EnsureStarted();
    }

    public async Task SetConfigAsync(MultimediaConfig config)
    {
        Config = config with { Background = TileColor.Normalize(config.Background), Step = Math.Clamp(config.Step, 1, 50) };
        await _context.Settings.SetJsonAsync(ConfigKey, Config).ConfigureAwait(false);
        if (!Config.Action.IsVolume())
            _media.EnsureStarted();
        Refresh();
    }

    public ValueTask<WidgetFrame> RenderAsync(RenderReason reason, CancellationToken cancellationToken) =>
        ValueTask.FromResult(TileRenderer.Render(_context.PixelSize, _context.Theme, CurrentVisual()));

    internal TileVisual CurrentVisual()
    {
        var compact = _context.PixelSize.Height < 100;
        var custom = string.IsNullOrWhiteSpace(Config.Title) ? null : Config.Title;
        var background = TileColor.Parse(Config.Background);
        var action = Config.Action;

        if (action.IsVolume())
        {
            var volume = _volume.Volume;
            var level = volume.Available ? (volume.Muted && action == MediaAction.Mute ? "Mudo" : $"{volume.Percent}%") : null;
            return new TileVisual(null, custom ?? level, Running: false, Dimmed: !volume.Available,
                Detail: volume.Available ? null : "Sem saída de áudio")
            {
                Glyph = action == MediaAction.Mute ? MediaGlyphs.ForVolume(volume) : MediaGlyphs.Volume,
                GlyphAccent = action switch { MediaAction.VolumeUp => "\uE710", MediaAction.VolumeDown => "\uE738", _ => null },
                Background = background,
                Status = Status,
            };
        }

        var state = State;
        var glyph = action switch
        {
            MediaAction.PlayPause => state.IsPlaying ? MediaGlyphs.Pause : MediaGlyphs.Play,
            MediaAction.Next => MediaGlyphs.Next,
            MediaAction.Previous => MediaGlyphs.Previous,
            _ => MediaGlyphs.Stop,
        };
        // App fixo e fechado: apagado. Sem app fixo, sempre aceso (sem sessão, o toque manda a tecla de mídia).
        var missing = Config.AppId is not null && !state.HasSession;
        string? text = custom;
        if (text is null && !compact && action == MediaAction.PlayPause)
            text = state.HasSession && state.Title.Length > 0 ? state.Title : missing ? state.AppName : null;
        return new TileVisual(null, text, Running: action == MediaAction.PlayPause && state.IsPlaying, Dimmed: missing)
        {
            Glyph = glyph,
            Background = background,
            Status = Status,
        };
    }

    public ValueTask OnTouchAsync(TouchEvent touch, CancellationToken cancellationToken)
    {
        switch (touch.Kind)
        {
            case TouchKind.Tap:
                _ = RunAsync();
                break;
            case TouchKind.LongPress when Config.Action is MediaAction.VolumeUp or MediaAction.VolumeDown:
                StartRepeat();
                break;
            case TouchKind.PressEnded:
                StopRepeat();
                break;
        }
        return ValueTask.CompletedTask;
    }

    /// <summary>Faz a ação do botão. Devolve se o Windows (ou o player) aceitou.</summary>
    public async Task<bool> RunAsync()
    {
        bool ok;
        try
        {
            ok = Config.Action switch
            {
                MediaAction.VolumeUp => StepVolume(+1),
                MediaAction.VolumeDown => StepVolume(-1),
                MediaAction.Mute => ToggleMute(),
                _ => await _media.SendAsync(Config.AppId, Config.Action).ConfigureAwait(false),
            };
        }
        catch (Exception ex)
        {
            _context.Logger.LogWarning(ex, "Falha no botão de mídia ({Action}).", Config.Action);
            ok = false;
        }
        if (!ok)
            ShowFailure();
        return ok;
    }

    private bool StepVolume(int direction)
    {
        var volume = _volume.Volume;
        if (!volume.Available)
            return false;
        var next = MediaRules.NextPercent(volume.Percent, Config.Step, direction);
        return _volume.SetLevel(next / 100f);
    }

    private bool ToggleMute()
    {
        var volume = _volume.Volume;
        return volume.Available && _volume.SetMuted(!volume.Muted);
    }

    private void StartRepeat()
    {
        var repeat = new CancellationTokenSource();
        Interlocked.Exchange(ref _repeat, repeat)?.Cancel();
        var direction = Config.Action == MediaAction.VolumeUp ? +1 : -1;
        _ = Task.Run(async () =>
        {
            try
            {
                while (!repeat.Token.IsCancellationRequested)
                {
                    if (!StepVolume(direction))
                        break;
                    await Task.Delay(RepeatInterval, _context.Host.Time, repeat.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Dedo saiu.
            }
        });
    }

    private void StopRepeat() => Interlocked.Exchange(ref _repeat, null)?.Cancel();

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

    private void OnSourceChanged() => Refresh();

    private void Refresh()
    {
        Changed?.Invoke();
        _context.RequestRender();
    }

    public ValueTask DisposeAsync()
    {
        _media.Changed -= OnSourceChanged;
        _volume.Changed -= OnSourceChanged;
        _feedback?.Cancel();
        StopRepeat();
        return ValueTask.CompletedTask;
    }
}
