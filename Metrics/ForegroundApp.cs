using System.Runtime.InteropServices;

namespace OpenWigiDash.SystemPlugin.Metrics;

/// <summary>O app em primeiro plano nesta sessão do Windows: é dele o FPS que o System Info mostra.</summary>
internal static partial class ForegroundApp
{
    /// <summary>O processo da janela em primeiro plano; <c>null</c> sem janela ou quando é o próprio Manager.</summary>
    public static uint? ProcessId()
    {
        var window = GetForegroundWindow();
        if (window == 0)
            return null;
        _ = GetWindowThreadProcessId(window, out var pid);
        return pid == 0 || pid == (uint)Environment.ProcessId ? null : pid;
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);
}
