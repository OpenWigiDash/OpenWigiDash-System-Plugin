using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace OpenWigiDash.SensorHost;

/// <summary>
/// O modo <c>serve</c>: um pipe, um cliente, e fim. Sai quando o plugin fecha o pipe (widget fora da tela, Manager
/// fechado ou morto), quando pede <c>BYE</c>, ou quando passa <see cref="SensorHostProtocol.IdleTimeout"/> sem pedido.
/// O plugin roda sem admin e não consegue matar um processo elevado; por isso quem decide sair é o helper.
/// </summary>
internal static class SensorPipeServer
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <param name="user">O usuário atendido: o pipe tem o SID dele no nome e só ele abre.</param>
    public static async Task<int> RunAsync(SecurityIdentifier user)
    {
        // Uma instância por usuário; a tarefa já ignora disparos repetidos, isto cobre quem rodar o exe à mão.
        using var single = new Mutex(true, @"Global\OpenWigiDash.SensorHost." + user.Value, out var first);
        if (!first)
            return 0;

        NamedPipeServerStream pipe;
        try
        {
            // FirstPipeInstance: se outro processo criou um pipe com este nome antes, o helper não sobe (e o plugin
            // também recusaria aquele, que não é o exe de Program Files).
            pipe = NamedPipeServerStreamAcl.Create(SensorHostNames.PipeName(user), PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, Security(user));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SensorHostLog.Write($"Não deu para criar o pipe: {ex.Message}");
            return 1;
        }

        await using (pipe.ConfigureAwait(false))
        {
            try
            {
                using var wait = new CancellationTokenSource(SensorHostProtocol.ConnectTimeout);
                await pipe.WaitForConnectionAsync(wait.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return 0; // Ninguém conectou: o plugin desistiu ou já saiu.
            }

            if (!IsTrustedClient(pipe, user, out var reason))
            {
                SensorHostLog.Write($"Cliente recusado: {reason}");
                return 0;
            }

            using var thermometer = new CpuThermometer();
            await ServeAsync(pipe, thermometer).ConfigureAwait(false);
        }
        return 0;
    }

    /// <summary>
    /// Só o próprio usuário abre o pipe, e nunca pela rede. O dono do objeto num processo elevado é o grupo
    /// Administradores, então o cliente não pode usar <c>PipeOptions.CurrentUserOnly</c>: ele confere o caminho do exe.
    /// </summary>
    internal static PipeSecurity Security(SecurityIdentifier user)
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return security;
    }

    /// <summary>
    /// O outro lado tem que ser o Manager rodando como o usuário da tarefa. O helper roda como SYSTEM na sessão 0, então
    /// a sessão não serve de prova: vale a conta do cliente, vista pelo Windows (identificação pelo pipe).
    /// </summary>
    private static bool IsTrustedClient(NamedPipeServerStream pipe, SecurityIdentifier user, out string reason)
    {
        if (ProcessIdentity.ClientProcessId(pipe) is not { } pid)
        {
            reason = "sem o id do processo cliente";
            return false;
        }
        SecurityIdentifier? client = null;
        try
        {
            pipe.RunAsClient(() =>
            {
                using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
                client = identity.User;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            reason = $"conta do processo {pid} ilegível ({ex.Message})";
            return false;
        }
        if (client != user)
        {
            reason = $"processo {pid} é de outra conta ({client?.Value ?? "desconhecida"})";
            return false;
        }
        var image = ProcessIdentity.ImagePath(pid);
        if (!string.Equals(Path.GetFileName(image), SensorHostNames.ManagerExeName, StringComparison.OrdinalIgnoreCase))
        {
            reason = $"processo {pid} não é o {SensorHostNames.ManagerExeName} ({image ?? "caminho desconhecido"})";
            return false;
        }
        reason = "";
        return true;
    }

    private static async Task ServeAsync(NamedPipeServerStream pipe, CpuThermometer thermometer)
    {
        using var reader = new StreamReader(pipe, Utf8, false, 256, leaveOpen: true);
        await using var writer = new StreamWriter(pipe, Utf8, 256, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
        var health = (SensorHostHealth?)null;

        while (pipe.IsConnected)
        {
            string? line;
            try
            {
                using var idle = new CancellationTokenSource(SensorHostProtocol.IdleTimeout);
                line = await reader.ReadLineAsync(idle.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                SensorHostLog.Write("Plugin ficou sem pedir leitura; saindo.");
                return;
            }
            catch (IOException)
            {
                return; // Pipe quebrado: o Manager fechou.
            }
            if (line is null)
                return; // Pipe fechado: widget saiu da tela.

            var command = line.Trim().Split(' ', 2)[0];
            string reply;
            switch (command)
            {
                case SensorHostProtocol.Hello:
                    health ??= Check(thermometer);
                    reply = SensorHostProtocol.HelloReply(health.Value);
                    break;
                case SensorHostProtocol.Read:
                    reply = SensorHostProtocol.TemperatureReply(health == SensorHostHealth.Ready ? thermometer.Read() : null);
                    break;
                case SensorHostProtocol.Bye:
                    return;
                default:
                    continue;
            }
            try
            {
                await writer.WriteLineAsync(reply).ConfigureAwait(false);
            }
            catch (IOException)
            {
                return;
            }
        }
    }

    private static SensorHostHealth Check(CpuThermometer thermometer)
    {
        if (!Program.IsElevated())
            return SensorHostHealth.NotElevated;
        if (!PawnIoDriver.IsReady())
            return SensorHostHealth.NoDriver;
        try
        {
            if (thermometer.Open())
            {
                SensorHostLog.Write($"Lendo {thermometer.SensorName}.");
                return SensorHostHealth.Ready;
            }
        }
        catch (Exception ex)
        {
            SensorHostLog.Write($"LibreHardwareMonitor falhou ao abrir: {ex}");
        }
        SensorHostLog.Write("Nenhum sensor de temperatura do processador (o PawnIO abriu?).");
        return SensorHostHealth.NoSensor;
    }
}
