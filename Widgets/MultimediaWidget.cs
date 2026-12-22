using OpenWigi.Sdk;
using OpenWigiDash.SystemPlugin.Media;
using OpenWigiDash.SystemPlugin.Rendering;
using OpenWigiDash.SystemPlugin.Widgets;

[assembly: OpenWigiWidget(typeof(MultimediaWidget))]

namespace OpenWigiDash.SystemPlugin.Widgets;

/// <summary>
/// Botão de mídia do Windows, como o "Multimedia" do Stream Deck: tocar/pausar, próxima, anterior, parar, volume e mudo.
/// Vale para qualquer player que aparece no controle de mídia do Windows (Spotify, navegador, VLC...).
/// </summary>
public sealed class MultimediaWidget : IWidget
{
    /// <summary>Não mude: é por ele que os layouts salvos acham o widget.</summary>
    public static readonly Guid WidgetId = new("6c63404b-44b7-424a-8eea-ead4a0c88e98");

    private IWidgetHost? _host;

    public WidgetManifest Manifest { get; } = new()
    {
        Id = WidgetId,
        Name = "Multimedia",
        Version = typeof(MultimediaWidget).Assembly.GetName().Version ?? new Version(1, 0, 0),
        Author = "Victor Perez",
        Website = OpenApplicationWidget.Website,
        Description = "Tocar/pausar, próxima, anterior, parar, volume e mudo do Windows, para qualquer player.",
        SupportedSizes = [WidgetSize.Mini, WidgetSize.Small],
    };

    public ValueTask LoadAsync(IWidgetHost host, CancellationToken cancellationToken)
    {
        _host = host;
        MediaService.Shared.UseLogger(host.LoggerFactory);
        VolumeService.Shared.UseLogger(host.LoggerFactory);
        return ValueTask.CompletedTask;
    }

    public ValueTask<WidgetFrame?> GetPreviewAsync(WidgetSize size, PixelSize pixelSize, CancellationToken cancellationToken) =>
        ValueTask.FromResult<WidgetFrame?>(TileRenderer.Render(pixelSize, _host?.Theme ?? new WidgetTheme(),
            new TileVisual(null, null, false) { Glyph = MediaGlyphs.Play }));

    public async ValueTask<IWidgetInstance> CreateInstanceAsync(IWidgetContext context, CancellationToken cancellationToken)
    {
        var instance = new MultimediaInstance(context, MediaService.Shared, VolumeService.Shared);
        await instance.LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
        return instance;
    }
}
