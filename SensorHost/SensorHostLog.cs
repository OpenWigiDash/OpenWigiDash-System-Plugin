namespace OpenWigiDash.SensorHost;

/// <summary>
/// Log curto em <c>%LOCALAPPDATA%\OpenWigiDash\logs\sensor-host.log</c>, a pasta de logs do Manager. O helper roda
/// sem janela; é por aqui que se descobre por que ele não subiu.
/// </summary>
internal static class SensorHostLog
{
    private const long MaxBytes = 256 * 1024;
    private static readonly object Gate = new();

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenWigiDash", "logs", "sensor-host.log");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                var path = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
                    File.Move(path, path + ".old", overwrite: true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{Environment.ProcessId}] {message}{Environment.NewLine}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sem log não é motivo para parar.
        }
    }
}
