using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenWigiDash.SensorHost;

namespace OpenWigiDash.SystemPlugin.Metrics;

/// <summary>O app em primeiro plano nesta sessão do Windows: é dele o FPS que o System Info mostra.</summary>
internal static partial class ForegroundApp
{
    private const int MaxTitle = 256;

    /// <summary>O processo da janela em primeiro plano; <c>null</c> sem janela ou quando é o próprio Manager.</summary>
    public static uint? ProcessId() => Current()?.ProcessId;

    /// <summary>A janela em primeiro plano e o processo dela; <c>null</c> sem janela ou quando é o próprio Manager.</summary>
    public static (nint Window, uint ProcessId)? Current()
    {
        var window = GetForegroundWindow();
        if (window == 0)
            return null;
        _ = GetWindowThreadProcessId(window, out var pid);
        return pid == 0 || pid == (uint)Environment.ProcessId ? null : (window, pid);
    }

    /// <summary>
    /// Nome para mostrar no tile: o título da janela (nos jogos, quase sempre o nome do jogo), senão a descrição do
    /// exe ("Call of Duty®"), senão o nome do processo ("cod").
    /// </summary>
    public static string? Name(nint window, uint processId)
    {
        if (Clean(WindowTitle(window)) is { } title)
            return title;
        var image = ProcessIdentity.ImagePath((int)processId);
        if (image is not null)
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(image);
                if (Clean(info.FileDescription) is { } description)
                    return description;
                if (Clean(info.ProductName) is { } product)
                    return product;
            }
            catch (Exception ex) when (ex is FileNotFoundException or IOException or UnauthorizedAccessException)
            {
            }
            return Path.GetFileNameWithoutExtension(image);
        }
        return null;
    }

    /// <summary>Uma linha só, com um espaço entre as palavras; <c>null</c> se não sobrar nada.</summary>
    internal static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length == 0 ? null : line;
    }

    /// <summary>
    /// InternalGetWindowText lê o título guardado pelo Windows sem mandar mensagem à janela: um jogo travado não
    /// trava o plugin (o GetWindowText mandaria WM_GETTEXT e esperaria).
    /// </summary>
    private static unsafe string? WindowTitle(nint window)
    {
        var buffer = stackalloc char[MaxTitle];
        var length = InternalGetWindowText(window, buffer, MaxTitle);
        return length > 0 ? new string(buffer, 0, length) : null;
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    [LibraryImport("user32.dll")]
    private static unsafe partial int InternalGetWindowText(nint window, char* text, int maxCount);
}
