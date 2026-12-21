using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;

namespace OpenWigiDash.SensorHost;

/// <summary>
/// O passo único com UAC (<c>install</c>) e a remoção (<c>uninstall</c>). Roda elevado, chamado pelo plugin com o
/// verbo "runas" a partir da cópia do helper que vem no pacote do plugin.
/// </summary>
internal static class SensorHostInstaller
{
    private static readonly TimeSpan PawnIoSetupTimeout = TimeSpan.FromMinutes(5);

    /// <param name="withDriver">Instalar o PawnIO se faltar. Só o FPS não precisa dele: o driver fica para quando a
    /// temperatura do CPU for escolhida (o tile pede para instalar de novo, e aí vem o PawnIO).</param>
    public static async Task<SensorSetupExit> InstallAsync(SecurityIdentifier user, bool withDriver = true)
    {
        if (!Program.IsElevated())
            return SensorSetupExit.NotElevated;
        SensorHostLog.Write($"Instalando para o PC, a pedido de {SensorHostNames.AccountName(user)} ({user.Value}).");

        StopRunningHosts();
        try
        {
            CopySelf();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SensorHostLog.Write($"Cópia para {SensorHostNames.InstallDirectory} falhou: {ex.Message}");
            return SensorSetupExit.CopyFailed;
        }

        var reboot = false;
        if (withDriver && !PawnIoDriver.IsReady())
        {
            var result = await InstallPawnIoAsync().ConfigureAwait(false);
            if (result is not (SensorSetupExit.Ok or SensorSetupExit.RebootRequired))
                return result;
            reboot = result == SensorSetupExit.RebootRequired;
        }

        try
        {
            SensorHostTask.Register(SensorHostNames.InstalledExe);
            DeleteLegacyTasks();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException
                                       or System.ComponentModel.Win32Exception)
        {
            SensorHostLog.Write($"Tarefa não registrada: {ex.Message}");
            return SensorSetupExit.TaskFailed;
        }

        SensorHostLog.Write($"Pronto: {SensorHostNames.TaskPath} → {SensorHostNames.InstalledExe}{(reboot ? " (PawnIO pede reiniciar)" : "")}.");
        return reboot ? SensorSetupExit.RebootRequired : SensorSetupExit.Ok;
    }

    public static SensorSetupExit Uninstall(SecurityIdentifier user)
    {
        if (!Program.IsElevated())
            return SensorSetupExit.NotElevated;
        StopRunningHosts();
        SensorHostTask.Delete(SensorHostNames.TaskPath);
        DeleteLegacyTasks();
        var running = Path.GetDirectoryName(Environment.ProcessPath);
        if (!ProcessIdentity.SamePath(running, SensorHostNames.InstallDirectory))
        {
            try
            {
                if (Directory.Exists(SensorHostNames.InstallDirectory))
                    Directory.Delete(SensorHostNames.InstallDirectory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SensorHostLog.Write($"Pasta não removida: {ex.Message}");
            }
        }
        SensorHostLog.Write($"Removido do PC a pedido de {SensorHostNames.AccountName(user)}. O PawnIO continua instalado.");
        return SensorSetupExit.Ok;
    }

    /// <summary>Copia o helper (a pasta dele no plugin) para Program Files, onde só administrador escreve.</summary>
    private static void CopySelf()
    {
        var source = AppContext.BaseDirectory;
        var target = SensorHostNames.InstallDirectory;
        if (ProcessIdentity.SamePath(source, target))
            return;
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
    }

    /// <summary>Fecha helpers que estejam rodando de Program Files, para trocar o exe.</summary>
    private static void StopRunningHosts()
    {
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(SensorHostNames.ExeName)))
        {
            using (process)
            {
                try
                {
                    if (process.Id == Environment.ProcessId)
                        continue;
                    if (ProcessIdentity.SamePath(ProcessIdentity.ImagePath(process.Id), SensorHostNames.InstalledExe))
                    {
                        process.Kill();
                        process.WaitForExit(5000);
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }
            }
        }
    }

    /// <summary>
    /// Baixa o instalador oficial do PawnIO para a pasta de Program Files (o usuário não consegue trocar o arquivo
    /// entre o download e a execução), confere o SHA256 fixado e roda em modo silencioso.
    /// </summary>
    private static async Task<SensorSetupExit> InstallPawnIoAsync()
    {
        var folder = Path.Combine(SensorHostNames.InstallDirectory, "Downloads");
        var setup = Path.Combine(folder, "PawnIO_setup.exe");
        byte[] bytes;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("OpenWigiDash-SensorHost/1.0");
            bytes = await http.GetByteArrayAsync(PawnIoDriver.SetupUrl).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            SensorHostLog.Write($"Download do PawnIO falhou: {ex.Message}");
            return SensorSetupExit.PawnIoDownloadFailed;
        }

        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        if (!hash.Equals(PawnIoDriver.SetupSha256, StringComparison.OrdinalIgnoreCase))
        {
            SensorHostLog.Write($"SHA256 do PawnIO não confere: {hash}.");
            return SensorSetupExit.PawnIoChecksumMismatch;
        }

        try
        {
            Directory.CreateDirectory(folder);
            await File.WriteAllBytesAsync(setup, bytes).ConfigureAwait(false);
            using var process = Process.Start(new ProcessStartInfo(setup, PawnIoDriver.SilentArguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = folder,
            })!;
            using var timeout = new CancellationTokenSource(PawnIoSetupTimeout);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            SensorHostLog.Write($"PawnIO {PawnIoDriver.SetupVersion}: instalador saiu com {process.ExitCode}.");
            return process.ExitCode switch
            {
                0 => SensorSetupExit.Ok,
                3010 => SensorSetupExit.RebootRequired,
                _ => SensorSetupExit.PawnIoInstallFailed,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException
                                       or System.ComponentModel.Win32Exception)
        {
            SensorHostLog.Write($"Instalador do PawnIO falhou: {ex.Message}");
            return SensorSetupExit.PawnIoInstallFailed;
        }
        finally
        {
            try
            {
                if (Directory.Exists(folder))
                    Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Apaga as tarefas por usuário da versão 2 ("Sensor Host (victo)"): a tarefa agora é uma para o PC.</summary>
    private static void DeleteLegacyTasks()
    {
        var legacy = new List<string>();
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!;
            dynamic service = Activator.CreateInstance(type)!;
            service.Connect();
            dynamic folder = service.GetFolder(SensorHostNames.TaskFolder);
            dynamic tasks = folder.GetTasks(1); // TASK_ENUM_HIDDEN
            foreach (dynamic task in tasks)
            {
                string name = task.Name;
                if (name.StartsWith(SensorHostNames.LegacyTaskPrefix, StringComparison.OrdinalIgnoreCase))
                    legacy.Add(SensorHostNames.TaskFolder + @"\" + name);
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or FileNotFoundException
                                       or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException)
        {
        }
        foreach (var path in legacy)
        {
            SensorHostTask.Delete(path);
            SensorHostLog.Write($"Tarefa antiga removida: {path}.");
        }
    }
}
