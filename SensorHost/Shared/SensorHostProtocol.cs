using System.Globalization;

namespace OpenWigiDash.SensorHost;

/// <summary>Como o helper está, respondido no <c>HELLO</c>.</summary>
internal enum SensorHostHealth
{
    /// <summary>Lendo a temperatura.</summary>
    Ready,
    /// <summary>O driver PawnIO não está instalado (ou é anterior à 2.0).</summary>
    NoDriver,
    /// <summary>O helper subiu sem admin (a conta não é administradora, por exemplo).</summary>
    NotElevated,
    /// <summary>O driver abriu, mas o LibreHardwareMonitor não achou o sensor deste processador.</summary>
    NoSensor,
}

/// <summary>
/// A conversa pelo pipe: uma linha de texto por mensagem, UTF-8, terminada em <c>\n</c>.
/// <code>
/// plugin → HELLO 1          helper → HELLO 1 ready
/// plugin → READ             helper → TEMP 63.5   (ou NONE, sem leitura agora)
/// plugin → FPS 1234         helper → FPS 143.8   (ou NONE: o processo não desenhou nada há pouco)
/// plugin → BYE              (o helper sai)
/// </code>
/// O estado do <c>HELLO</c> é o da temperatura. O FPS só precisa do helper elevado: responde mesmo sem o PawnIO.
/// O helper também sai sozinho quando o pipe fecha ou quando fica <see cref="IdleTimeout"/> sem pedido.
/// </summary>
internal static class SensorHostProtocol
{
    public const string Hello = "HELLO";
    public const string Read = "READ";
    public const string Bye = "BYE";
    public const string Temperature = "TEMP";
    public const string None = "NONE";
    public const string Fps = "FPS";

    /// <summary>O plugin pede uma leitura por segundo, mesmo com o gráfico mais lento: é o sinal de vida.</summary>
    public static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(1);

    /// <summary>Sem pedido nesse tempo, o helper entende que o plugin travou e sai.</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Depois de iniciado pela tarefa, quanto o helper espera o plugin conectar.</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(20);

    public static string HelloRequest() => $"{Hello} {SensorHostNames.ProtocolVersion}";

    public static string HelloReply(SensorHostHealth health) =>
        $"{Hello} {SensorHostNames.ProtocolVersion} {HealthToken(health)}";

    public static string TemperatureReply(double? celsius) =>
        celsius is { } c && double.IsFinite(c) ? $"{Temperature} {c.ToString("0.0", CultureInfo.InvariantCulture)}" : None;

    public static string FpsRequest(uint processId) => $"{Fps} {processId.ToString(CultureInfo.InvariantCulture)}";

    public static string FpsReply(double? fps) =>
        fps is { } f && double.IsFinite(f) && f >= 0 ? $"{Fps} {f.ToString("0.0", CultureInfo.InvariantCulture)}" : None;

    /// <summary>O processo de um pedido <c>FPS</c>; <c>null</c> se a linha não for um.</summary>
    public static uint? ParseFpsRequest(string? line)
    {
        var parts = Split(line);
        return parts.Length == 2 && parts[0] == Fps
            && uint.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) && pid != 0
            ? pid
            : null;
    }

    /// <summary>Os quadros por segundo de uma resposta <c>FPS</c>; <c>null</c> para <c>NONE</c> ou linha estranha.</summary>
    public static double? ParseFps(string? line)
    {
        var parts = Split(line);
        if (parts.Length == 2 && parts[0] == Fps
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value >= 0)
            return value;
        return null;
    }

    /// <summary>Versão e estado de um <c>HELLO</c>; <c>null</c> se a linha não for um.</summary>
    public static (int Version, SensorHostHealth? Health)? ParseHello(string? line)
    {
        var parts = Split(line);
        if (parts.Length < 2 || parts[0] != Hello || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var version))
            return null;
        return (version, parts.Length > 2 ? ParseHealth(parts[2]) : null);
    }

    /// <summary>A temperatura de um <c>TEMP</c>; <c>null</c> para <c>NONE</c> ou linha estranha.</summary>
    public static double? ParseTemperature(string? line)
    {
        var parts = Split(line);
        if (parts.Length == 2 && parts[0] == Temperature
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value))
            return value;
        return null;
    }

    public static string HealthToken(SensorHostHealth health) => health switch
    {
        SensorHostHealth.Ready => "ready",
        SensorHostHealth.NoDriver => "no-driver",
        SensorHostHealth.NotElevated => "not-elevated",
        _ => "no-sensor",
    };

    public static SensorHostHealth? ParseHealth(string token) => token switch
    {
        "ready" => SensorHostHealth.Ready,
        "no-driver" => SensorHostHealth.NoDriver,
        "not-elevated" => SensorHostHealth.NotElevated,
        "no-sensor" => SensorHostHealth.NoSensor,
        _ => null,
    };

    private static string[] Split(string? line) =>
        string.IsNullOrWhiteSpace(line) ? [] : line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>Código de saída de <c>install</c> e <c>uninstall</c>; o plugin traduz para a mensagem da tela.</summary>
internal enum SensorSetupExit
{
    Ok = 0,
    BadArguments = 2,
    NotElevated = 10,
    CopyFailed = 11,
    PawnIoDownloadFailed = 20,
    PawnIoChecksumMismatch = 21,
    PawnIoInstallFailed = 22,
    TaskFailed = 30,
    Unexpected = 99,
    /// <summary>Deu certo, mas o PawnIO pede reiniciar o Windows (o mesmo 3010 do instalador dele).</summary>
    RebootRequired = 3010,
}
