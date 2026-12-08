using System.Security.Principal;

namespace OpenWigiDash.SensorHost;

/// <summary>
/// <c>OpenWigiDash.SensorHost.exe serve --user &lt;SID&gt;</c>: o que a tarefa agendada roda (como SYSTEM), para esse usuário. Abre o pipe, lê a temperatura enquanto
/// o plugin pedir e sai sozinho.<br/>
/// <c>OpenWigiDash.SensorHost.exe install --user &lt;SID&gt;</c>: o passo único com UAC. Copia o helper para Program
/// Files, instala o PawnIO se faltar e registra a tarefa.<br/>
/// <c>OpenWigiDash.SensorHost.exe uninstall --user &lt;SID&gt;</c>: tira a tarefa e a pasta (o PawnIO fica, ele é
/// compartilhado com outros programas).
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var command = args.Length > 0 ? args[0].ToLowerInvariant() : "serve";
        try
        {
            return command switch
            {
                "serve" => User(args) is { } client
                    ? await SensorPipeServer.RunAsync(client).ConfigureAwait(false)
                    : (int)SensorSetupExit.BadArguments,
                "install" => User(args) is { } user
                    ? (int)await SensorHostInstaller.InstallAsync(user).ConfigureAwait(false)
                    : (int)SensorSetupExit.BadArguments,
                "uninstall" => User(args) is { } who
                    ? (int)SensorHostInstaller.Uninstall(who)
                    : (int)SensorSetupExit.BadArguments,
                _ => (int)SensorSetupExit.BadArguments,
            };
        }
        catch (Exception ex)
        {
            SensorHostLog.Write($"Erro inesperado em '{command}': {ex}");
            return (int)SensorSetupExit.Unexpected;
        }
    }

    /// <summary>
    /// O usuário dono da tarefa. Vem do plugin porque, numa conta padrão, o UAC pede a senha de outra conta, e o
    /// processo elevado roda como ela; sem o argumento, usa a conta atual.
    /// </summary>
    private static SecurityIdentifier? User(string[] args)
    {
        var index = Array.FindIndex(args, a => a.Equals("--user", StringComparison.OrdinalIgnoreCase));
        if (index < 0)
            return WindowsIdentity.GetCurrent().User;
        if (index + 1 >= args.Length)
            return null;
        try
        {
            var sid = new SecurityIdentifier(args[index + 1]);
            return sid.IsAccountSid() ? sid : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
