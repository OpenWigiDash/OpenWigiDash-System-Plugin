using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace OpenWigiDash.SensorHost;

/// <summary>
/// O modo <c>serve</c>: um helper para o PC inteiro (roda como SYSTEM), que atende o Manager de qualquer conta do
/// Windows ao mesmo tempo, cada um numa instância do pipe. Uma conexão acaba quando o plugin fecha o pipe (widget fora
/// da tela, Manager fechado ou morto), pede <c>BYE</c> ou passa <see cref="SensorHostProtocol.IdleTimeout"/> sem pedido.
/// O helper sai sozinho quando fica <see cref="SensorHostProtocol.ConnectTimeout"/> sem nenhuma conexão. O plugin roda
/// sem admin e não consegue matar um processo elevado; por isso quem decide sair é o helper.
/// </summary>
internal static class SensorPipeServer
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly object Gate = new();
    private static int _clients;
    private static DateTime _emptySince = DateTime.UtcNow;
    private static SensorHostHealth? _health;

    public static async Task<int> RunAsync()
    {
        // Um helper só; a tarefa já ignora disparos repetidos, isto cobre quem rodar o exe à mão.
        using var single = new Mutex(true, @"Global\OpenWigiDash.SensorHost", out var first);
        if (!first)
            return 0;

        using var stop = new CancellationTokenSource();
        using var thermometer = new CpuThermometer();
        using var frames = new FrameCounter();
        var watchdog = WatchAsync(stop);
        var sessions = new List<Task>();
        var firstInstance = true;
        while (!stop.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                // FirstPipeInstance na primeira: se outro processo criou um pipe com este nome antes, o helper não sobe
                // (e o plugin também recusaria aquele, cujo dono não é o SYSTEM).
                pipe = NamedPipeServerStreamAcl.Create(SensorHostNames.PipeName, PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | (firstInstance ? PipeOptions.FirstPipeInstance : PipeOptions.None), 0, 0, Security());
                firstInstance = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SensorHostLog.Write($"Não deu para criar o pipe: {ex.Message}");
                break;
            }
            try
            {
                await pipe.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                break;
            }
            lock (Gate)
                _clients++;
            sessions.Add(Task.Run(() => SessionAsync(pipe, thermometer, frames)));
            sessions.RemoveAll(t => t.IsCompleted);
        }
        stop.Cancel();
        await Task.WhenAll(sessions).ConfigureAwait(false);
        await watchdog.ConfigureAwait(false);
        return 0;
    }

    /// <summary>Encerra o helper quando ninguém está conectado há <see cref="SensorHostProtocol.ConnectTimeout"/>.</summary>
    private static async Task WatchAsync(CancellationTokenSource stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            lock (Gate)
            {
                if (_clients == 0 && DateTime.UtcNow - _emptySince > SensorHostProtocol.ConnectTimeout)
                {
                    stop.Cancel();
                    return;
                }
            }
        }
    }

    private static async Task SessionAsync(NamedPipeServerStream pipe, CpuThermometer thermometer, FrameCounter frames)
    {
        try
        {
            await using (pipe.ConfigureAwait(false))
            {
                if (!IsTrustedClient(pipe, out var reason))
                {
                    SensorHostLog.Write($"Cliente recusado: {reason}");
                    return;
                }
                await ServeAsync(pipe, thermometer, frames).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            SensorHostLog.Write($"Conexão terminou com erro: {ex.Message}");
        }
        finally
        {
            lock (Gate)
            {
                if (--_clients == 0)
                    _emptySince = DateTime.UtcNow;
            }
        }
    }

    /// <summary>
    /// Qualquer conta que entrou no Windows abre o pipe (a temperatura do CPU não é segredo de ninguém); a rede nunca.
    /// Quem conversa de fato é conferido em <see cref="IsTrustedClient"/>.
    /// </summary>
    internal static PipeSecurity Security()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return security;
    }

    /// <summary>O outro lado tem que ser o OpenWigiDashManager.exe, de qualquer conta do PC.</summary>
    private static bool IsTrustedClient(NamedPipeServerStream pipe, out string reason)
    {
        if (ProcessIdentity.ClientProcessId(pipe) is not { } pid)
        {
            reason = "sem o id do processo cliente";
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

    private static async Task ServeAsync(NamedPipeServerStream pipe, CpuThermometer thermometer, FrameCounter frames)
    {
        using var reader = new StreamReader(pipe, Utf8, false, 256, leaveOpen: true);
        await using var writer = new StreamWriter(pipe, Utf8, 256, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };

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
                SensorHostLog.Write("Plugin ficou sem pedir leitura; fechando a conexão.");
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
                    reply = SensorHostProtocol.HelloReply(Health(thermometer));
                    break;
                case SensorHostProtocol.Read:
                    double? value = null;
                    if (Health(thermometer) == SensorHostHealth.Ready)
                    {
                        // Várias contas ao mesmo tempo: o LibreHardwareMonitor não é thread-safe.
                        lock (thermometer)
                            value = thermometer.Read();
                    }
                    reply = SensorHostProtocol.TemperatureReply(value);
                    break;
                case SensorHostProtocol.Fps:
                    // Só precisa do helper elevado (o ETW), não do PawnIO. O processo vem do plugin: é o que está em
                    // primeiro plano na sessão do Windows dele.
                    reply = SensorHostProtocol.FpsReply(
                        SensorHostProtocol.ParseFpsRequest(line) is { } pid && Program.IsElevated() ? frames.Read(pid) : null);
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

    private static SensorHostHealth Health(CpuThermometer thermometer)
    {
        lock (thermometer)
            return _health ??= Check(thermometer);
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
