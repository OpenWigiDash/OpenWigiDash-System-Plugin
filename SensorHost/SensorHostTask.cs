using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;

namespace OpenWigiDash.SensorHost;

/// <summary>
/// A tarefa <c>\OpenWigiDash\Sensor Host</c>, uma para o PC: roda o helper como <b>SYSTEM</b> e <b>sem gatilho</b>.
/// Não sobe no boot nem em horário nenhum; só quando o plugin pede (<c>schtasks /run</c>), e aí sem UAC, porque a
/// permissão foi dada uma vez, no registro. Roda como SYSTEM, e não como o usuário com "privilégios mais altos",
/// porque numa conta sem admin o "mais alto" é o token comum, e o PawnIO não abre. O usuário só pode disparar a
/// tarefa (ACL: qualquer conta que entrou no Windows lê e dispara; só admin muda), e o helper só atende o Manager.
/// </summary>
internal static class SensorHostTask
{
    private const string Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    private const int CreateOrUpdate = 6;
    private const int LogonServiceAccount = 5;
    private const string LocalSystem = "S-1-5-18";

    public const string Description =
        "Lê a temperatura do processador para o widget System Info do OpenWigiDash. Sem gatilho: só roda enquanto o " +
        "widget está na tela, chamada pelo plugin, e fecha sozinha.";

    /// <summary>Administradores e sistema com controle total; usuários autenticados leem e executam (o <c>schtasks /run</c> sem UAC).</summary>
    public const string Sddl = "D:(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;AU)";

    public static string Xml(string exe)
    {
        XNamespace ns = Ns;
        var task = new XElement(ns + "Task", new XAttribute("version", "1.4"),
            new XElement(ns + "RegistrationInfo",
                new XElement(ns + "Author", SensorHostNames.Product),
                new XElement(ns + "Description", Description),
                new XElement(ns + "URI", SensorHostNames.TaskPath),
                new XElement(ns + "SecurityDescriptor", Sddl)),
            new XElement(ns + "Triggers"),
            new XElement(ns + "Principals",
                new XElement(ns + "Principal", new XAttribute("id", "Author"),
                    new XElement(ns + "UserId", LocalSystem),
                    new XElement(ns + "RunLevel", "HighestAvailable"))),
            new XElement(ns + "Settings",
                new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
                new XElement(ns + "DisallowStartIfOnBatteries", "false"),
                new XElement(ns + "StopIfGoingOnBatteries", "false"),
                new XElement(ns + "AllowHardTerminate", "true"),
                new XElement(ns + "StartWhenAvailable", "false"),
                new XElement(ns + "RunOnlyIfNetworkAvailable", "false"),
                new XElement(ns + "IdleSettings",
                    new XElement(ns + "StopOnIdleEnd", "false"),
                    new XElement(ns + "RestartOnIdle", "false")),
                new XElement(ns + "AllowStartOnDemand", "true"),
                new XElement(ns + "Enabled", "true"),
                new XElement(ns + "Hidden", "false"),
                new XElement(ns + "RunOnlyIfIdle", "false"),
                // O helper sai sozinho; sem limite, o gráfico não para depois de 72 h (o padrão do Agendador).
                new XElement(ns + "ExecutionTimeLimit", "PT0S"),
                new XElement(ns + "Priority", "7")),
            new XElement(ns + "Actions", new XAttribute("Context", "Author"),
                new XElement(ns + "Exec",
                    new XElement(ns + "Command", exe),
                    new XElement(ns + "Arguments", "serve"),
                    new XElement(ns + "WorkingDirectory", Path.GetDirectoryName(exe)))));
        return new XDeclaration("1.0", "UTF-16", null) + Environment.NewLine + task;
    }

    /// <summary>Registra (ou atualiza) pelo COM do Agendador, que aceita a ACL; se falhar, pelo <c>schtasks /create</c>.</summary>
    public static void Register(string exe)
    {
        var xml = Xml(exe);
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!;
            dynamic service = Activator.CreateInstance(type)!;
            service.Connect();
            dynamic root = service.GetFolder(@"\");
            dynamic folder;
            try
            {
                folder = service.GetFolder(SensorHostNames.TaskFolder);
            }
            catch (Exception ex) when (ex is COMException or FileNotFoundException or DirectoryNotFoundException)
            {
                folder = root.CreateFolder(SensorHostNames.TaskFolder.TrimStart('\\'), Type.Missing);
            }
            folder.RegisterTask(SensorHostNames.TaskName, xml, CreateOrUpdate, LocalSystem, Type.Missing,
                LogonServiceAccount, Sddl);
            return;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException
                                       or UnauthorizedAccessException or ArgumentException)
        {
            SensorHostLog.Write($"COM do Agendador falhou ({ex.Message}); tentando schtasks.");
        }

        var file = Path.Combine(SensorHostNames.InstallDirectory, "SensorHostTask.xml");
        File.WriteAllText(file, xml, Encoding.Unicode);
        try
        {
            var code = Schtasks("/create", "/tn", SensorHostNames.TaskPath, "/xml", file, "/f");
            if (code != 0)
                throw new InvalidOperationException($"schtasks /create saiu com {code}.");
        }
        finally
        {
            File.Delete(file);
        }
    }

    public static void Delete(string taskPath)
    {
        Schtasks("/delete", "/tn", taskPath, "/f");
    }

    private static int Schtasks(params string[] args)
    {
        var info = new ProcessStartInfo("schtasks.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            SensorHostLog.Write($"schtasks {string.Join(' ', args)}: {output.Trim()}");
        return process.ExitCode;
    }
}
