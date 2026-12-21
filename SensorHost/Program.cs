using System.Security.Principal;

namespace OpenWigiDash.SensorHost;

/// <summary>
/// <c>OpenWigiDash.SensorHost.exe serve</c>: o que a tarefa agendada roda (como SYSTEM). Abre o pipe, lê a temperatura
/// para o Manager de qualquer conta do PC enquanto houver conexão e sai sozinho.<br/>
/// <c>OpenWigiDash.SensorHost.exe install --user &lt;SID&gt;</c>: o passo único com UAC, para o PC inteiro. Copia o helper
/// para Program Files, instala o PawnIO se faltar (menos com <c>--no-driver</c>, quando só o FPS foi pedido) e registra a
/// tarefa.<br/>
/// <c>OpenWigiDash.SensorHost.exe uninstall --user &lt;SID&gt;</c>: tira a tarefa e a pasta, para todas as contas (o PawnIO
/// fica, ele é compartilhado com outros programas).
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
                "serve" => await SensorPipeServer.RunAsync().ConfigureAwait(false),
                "install" => User(args) is { } user
                    ? (int)await SensorHostInstaller.InstallAsync(user, !HasFlag(args, SensorHostNames.NoDriverFlag)).ConfigureAwait(false)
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
    /// Quem pediu a instalação, só para o log. Vem do plugin porque, numa conta padrão, o UAC pede a senha de outra
    /// conta, e o processo elevado roda como ela; sem o argumento, usa a conta atual.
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

    private static bool HasFlag(string[] args, string flag) => args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));

    public static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
