using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using OpenWigiDash.SensorHost;

namespace OpenWigiDash.SystemPlugin.Metrics;

/// <summary>Como terminou a instalação ou a remoção do sensor, já com o texto para a tela.</summary>
internal sealed record SensorSetupResult(bool Succeeded, bool RebootRequired, string Message);

/// <summary>
/// O lado do plugin da instalação do OpenWigiDash Sensor Host: confere se está instalado, dispara a tarefa e chama o
/// helper elevado (um UAC) para instalar ou remover. Ver docs/SENSOR-HOST.md.
/// </summary>
internal static class SensorHostSetup
{
    private static readonly SemaphoreSlim Busy = new(1, 1);
    private static readonly TimeSpan InstalledCacheFor = TimeSpan.FromSeconds(10);
    private static (bool Value, DateTime At)? _installed;

    public static SecurityIdentifier User { get; } = WindowsIdentity.GetCurrent().User!;

    /// <summary>A cópia do helper que vem no pacote do plugin (em <c>SensorHost\</c>); é ela que roda elevada na instalação.</summary>
    public static string BundledExe =>
        Path.Combine(Path.GetDirectoryName(typeof(SensorHostSetup).Assembly.Location) ?? AppContext.BaseDirectory, "SensorHost",
            SensorHostNames.ExeName);

    public static string TaskPath => SensorHostNames.TaskPath;

    public static bool IsBusy => Busy.CurrentCount == 0;

    /// <summary>O exe está em Program Files e a tarefa do PC existe. Guarda a resposta por alguns segundos.</summary>
    public static bool IsInstalled()
    {
        if (_installed is { } cached && DateTime.UtcNow - cached.At < InstalledCacheFor)
            return cached.Value;
        var value = File.Exists(SensorHostNames.InstalledExe) && Schtasks("/query", "/tn", TaskPath) == 0;
        _installed = (value, DateTime.UtcNow);
        return value;
    }

    /// <summary>Dispara a tarefa: o helper sobe elevado sem UAC. <c>false</c> = a tarefa não rodou.</summary>
    public static bool StartTask() => Schtasks("/run", "/tn", TaskPath) == 0;

    /// <param name="withDriver"><c>false</c> = só o FPS foi pedido: instala o helper e a tarefa, sem o PawnIO.</param>
    public static Task<SensorSetupResult> InstallAsync(bool withDriver = true) =>
        RunElevatedAsync("install", withDriver ? "" : " " + SensorHostNames.NoDriverFlag);

    public static Task<SensorSetupResult> UninstallAsync() => RunElevatedAsync("uninstall");

    private static async Task<SensorSetupResult> RunElevatedAsync(string command, string extra = "")
    {
        if (!await Busy.WaitAsync(0).ConfigureAwait(false))
            return new(false, false, "Já tem uma instalação do sensor em andamento.");
        try
        {
            var exe = BundledExe;
            if (!File.Exists(exe))
                return new(false, false, $"O {SensorHostNames.Product} não veio junto com o plugin ({exe}).");
            Process? process;
            try
            {
                process = Process.Start(new ProcessStartInfo(exe)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    Arguments = $"{command} --user {User.Value}{extra}",
                    WorkingDirectory = Path.GetDirectoryName(exe)!,
                });
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return new(false, false, "Cancelado no aviso do Windows (UAC).");
            }
            if (process is null)
                return new(false, false, "O Windows não abriu o instalador do sensor.");
            using (process)
            {
                await process.WaitForExitAsync().ConfigureAwait(false);
                return Describe(command, (SensorSetupExit)process.ExitCode);
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return new(false, false, $"Não deu para rodar o instalador do sensor: {ex.Message}");
        }
        finally
        {
            _installed = null;
            Busy.Release();
        }
    }

    internal static SensorSetupResult Describe(string command, SensorSetupExit code) => code switch
    {
        SensorSetupExit.Ok when command == "uninstall" => new(true, false, "Sensor removido deste PC, para todas as contas. O driver PawnIO continua instalado."),
        SensorSetupExit.Ok => new(true, false, "Sensor instalado para todas as contas deste PC."),
        SensorSetupExit.RebootRequired => new(true, true, "Sensor instalado. O PawnIO pede para reiniciar o Windows antes da primeira leitura."),
        SensorSetupExit.NotElevated => new(false, false, "O instalador não recebeu permissão de administrador."),
        SensorSetupExit.CopyFailed => new(false, false, $"Não deu para copiar o sensor para {SensorHostNames.InstallDirectory}."),
        SensorSetupExit.PawnIoDownloadFailed => new(false, false, "Não deu para baixar o driver PawnIO (sem internet?)."),
        SensorSetupExit.PawnIoChecksumMismatch => new(false, false, "O instalador do PawnIO baixado não confere com o esperado; nada foi instalado."),
        SensorSetupExit.PawnIoInstallFailed => new(false, false, "O instalador do PawnIO falhou."),
        SensorSetupExit.TaskFailed => new(false, false, "Não deu para criar a tarefa no Agendador de Tarefas."),
        _ => new(false, false, $"O instalador do sensor saiu com o código {(int)code}. Detalhes em %ProgramData%\\OpenWigiDash\\logs\\sensor-host.log."),
    };

    private static int Schtasks(params string[] args)
    {
        try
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
            using var process = Process.Start(info);
            if (process is null)
                return -1;
            // Lê as saídas para o processo não travar com o buffer cheio; o código de saída é o que importa.
            _ = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            return process.WaitForExit(10_000) ? process.ExitCode : -1;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return -1;
        }
    }
}
