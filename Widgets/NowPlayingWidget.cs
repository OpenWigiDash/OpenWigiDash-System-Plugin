using OpenWigi.Sdk;
using OpenWigiDash.SystemPlugin.Media;
using OpenWigiDash.SystemPlugin.Rendering;
using OpenWigiDash.SystemPlugin.Widgets;

[assembly: OpenWigiWidget(typeof(NowPlayingWidget))]

namespace OpenWigiDash.SystemPlugin.Widgets;

/// <summary>
/// O que está tocando no Windows: capa, título, artista, app e progresso. Toque pausa ou volta a tocar; deslizar troca de
/// faixa; no Large, botões de anterior, tocar/pausar e próxima.
/// </summary>
public sealed class NowPlayingWidget : IWidget
{
    /// <summary>Não mude: é por ele que os layouts salvos acham o widget.</summary>
    public static readonly Guid WidgetId = new("46ae6a49-a9da-4bae-bbe3-b4233bfda5eb");

    private IWidgetHost? _host;

    public WidgetManifest Manifest { get; } = new()
    {
        Id = WidgetId,
        Name = "Now Playing",
        Version = typeof(NowPlayingWidget).Assembly.GetName().Version ?? new Version(1, 0, 0),
        Author = "Victor Perez",
        Website = OpenApplicationWidget.Website,
        Description = "O que está tocando no Windows (qualquer player), com capa e progresso. Toque pausa; deslize troca de faixa.",
        SupportedSizes = [WidgetSize.Small, WidgetSize.Wide, WidgetSize.Large],
    };

    public ValueTask LoadAsync(IWidgetHost host, CancellationToken cancellationToken)
    {
        _host = host;
        MediaService.Shared.UseLogger(host.LoggerFactory);
        return ValueTask.CompletedTask;
    }

    /// <summary>Prévia com uma música de exemplo, sem capa.</summary>
    public ValueTask<WidgetFrame?> GetPreviewAsync(WidgetSize size, PixelSize pixelSize, CancellationToken cancellationToken)
    {
        var sample = new MediaState(true, "", "Player", "Nome da música", "Artista", "", true,
            TimeSpan.FromSeconds(83), TimeSpan.FromSeconds(214), DateTimeOffset.MinValue);
        return ValueTask.FromResult<WidgetFrame?>(NowPlayingRenderer.Render(pixelSize, _host?.Theme ?? new WidgetTheme(),
            new NowPlayingVisual(sample, DateTimeOffset.MinValue)));
    }

    public async ValueTask<IWidgetInstance> CreateInstanceAsync(IWidgetContext context, CancellationToken cancellationToken)
    {
        var instance = new NowPlayingInstance(context, MediaService.Shared);
        await instance.LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
        return instance;
    }
}
