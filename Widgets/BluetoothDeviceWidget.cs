using OpenWigi.Sdk;
using OpenWigiDash.SystemPlugin.Bluetooth;
using OpenWigiDash.SystemPlugin.Icons;
using OpenWigiDash.SystemPlugin.Rendering;
using OpenWigiDash.SystemPlugin.Widgets;

[assembly: OpenWigiWidget(typeof(BluetoothDeviceWidget))]

namespace OpenWigiDash.SystemPlugin.Widgets;

/// <summary>Conecta e desconecta um aparelho Bluetooth pareado (fone, caixa, controle...). O tile mostra se está conectado.</summary>
public sealed class BluetoothDeviceWidget : IWidget
{
    /// <summary>Não mude: é por ele que os layouts salvos acham o widget.</summary>
    public static readonly Guid WidgetId = new("620454e8-5e60-46d8-8c78-500a8a51f7b6");

    private IWidgetHost? _host;

    public WidgetManifest Manifest { get; } = new()
    {
        Id = WidgetId,
        Name = "Bluetooth Device",
        Version = typeof(BluetoothDeviceWidget).Assembly.GetName().Version ?? new Version(1, 0, 0),
        Author = "Victor Perez",
        Website = OpenApplicationWidget.Website,
        Description = "Conecta e desconecta um aparelho Bluetooth pareado (fone, caixa, controle...). O tile mostra se está conectado.",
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
            new TileVisual(null, null, Running: true) { Glyph = IconLibrary.ByKey("headphones")!.Glyph }));

    public async ValueTask<IWidgetInstance> CreateInstanceAsync(IWidgetContext context, CancellationToken cancellationToken)
    {
        var instance = new BluetoothDeviceInstance(context, BluetoothService.Shared);
        await instance.LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
        return instance;
    }
}
