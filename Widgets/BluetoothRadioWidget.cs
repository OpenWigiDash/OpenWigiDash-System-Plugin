using OpenWigi.Sdk;
using OpenWigiDash.SystemPlugin.Bluetooth;
using OpenWigiDash.SystemPlugin.Icons;
using OpenWigiDash.SystemPlugin.Rendering;
using OpenWigiDash.SystemPlugin.Widgets;

[assembly: OpenWigiWidget(typeof(BluetoothRadioWidget))]

namespace OpenWigiDash.SystemPlugin.Widgets;

/// <summary>Liga e desliga o Bluetooth do PC, como a chave da Central de Ações.</summary>
public sealed class BluetoothRadioWidget : IWidget
{
    /// <summary>Não mude: é por ele que os layouts salvos acham o widget.</summary>
    public static readonly Guid WidgetId = new("eee3cf65-ad9f-4507-80f9-a737e725e3c9");

    private IWidgetHost? _host;

    public WidgetManifest Manifest { get; } = new()
    {
        Id = WidgetId,
        Name = "Bluetooth Radio",
        Version = typeof(BluetoothRadioWidget).Assembly.GetName().Version ?? new Version(1, 0, 0),
        Author = "Victor Perez",
        Website = OpenApplicationWidget.Website,
        Description = "Liga e desliga o Bluetooth do PC. O tile mostra se está ligado.",
        SupportedSizes = [WidgetSize.Mini, WidgetSize.Small],
    };

    public ValueTask LoadAsync(IWidgetHost host, CancellationToken cancellationToken)
    {
        _host = host;
        BluetoothService.Shared.UseLogger(host.LoggerFactory);
        return ValueTask.CompletedTask;
    }

    public ValueTask<WidgetFrame?> GetPreviewAsync(WidgetSize size, PixelSize pixelSize, CancellationToken cancellationToken) =>
        ValueTask.FromResult<WidgetFrame?>(TileRenderer.Render(pixelSize, _host?.Theme ?? new WidgetTheme(),
            new TileVisual(null, null, Running: true) { Glyph = IconLibrary.ByKey("bluetooth")!.Glyph }));

    public async ValueTask<IWidgetInstance> CreateInstanceAsync(IWidgetContext context, CancellationToken cancellationToken)
    {
        var instance = new BluetoothRadioInstance(context, BluetoothService.Shared);
        await instance.LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
        return instance;
    }
}
