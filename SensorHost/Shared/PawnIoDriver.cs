using Microsoft.Win32;

namespace OpenWigiDash.SensorHost;

/// <summary>
/// O driver PawnIO (namazso), que o LibreHardwareMonitor usa para ler o sensor do processador. O WinRing0, o driver
/// antigo, é bloqueado pelo Defender. Não vem no pacote (a licença do instalador não permite redistribuir): o helper
/// baixa da release oficial e confere o SHA256 antes de rodar.
/// </summary>
internal static class PawnIoDriver
{
    /// <summary>Versão fixada; a mesma do manifesto do winget (<c>namazso.PawnIO</c>).</summary>
    public const string SetupVersion = "2.2.0";

    public const string SetupUrl = "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe";

    /// <summary>SHA256 do <c>PawnIO_setup.exe</c> 2.2.0, do manifesto do winget.</summary>
    public const string SetupSha256 = "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032";

    /// <summary>Modo silencioso do instalador, como no manifesto do winget.</summary>
    public const string SilentArguments = "-install -silent";

    /// <summary>O LibreHardwareMonitor pede a 2.0 ou mais nova.</summary>
    public static readonly Version Minimum = new(2, 0, 0, 0);

    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO";

    /// <summary>A versão instalada, pela entrada em "Aplicativos instalados" (o mesmo que o LibreHardwareMonitor olha).</summary>
    public static Version? InstalledVersion()
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var key = root.OpenSubKey(UninstallKey);
                if (Version.TryParse(key?.GetValue("DisplayVersion") as string, out var version))
                    return version;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
            }
        }
        return null;
    }

    public static bool IsReady() => InstalledVersion() is { } v && v >= Minimum;
}
