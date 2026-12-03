namespace OpenWigiDash.SensorHost;

/// <summary>Qual dos sensores de temperatura do LibreHardwareMonitor é "a temperatura do processador".</summary>
internal static class CpuSensorPicker
{
    /// <summary>
    /// Na ordem de preferência: o Tctl/Tdie dos Ryzen (o que o HWiNFO e o Ryzen Master mostram) e o pacote dos Intel.
    /// </summary>
    public static readonly string[] Preferred =
    [
        "Core (Tctl/Tdie)",
        "Core (Tdie)",
        "Core (Tctl)",
        "CPU Package",
        "Core Max",
        "Core Average",
        "CPU Cores",
    ];

    /// <summary>O nome do sensor a usar; <c>null</c> = nenhum. "Distance to TjMax" é quanto falta, não a temperatura.</summary>
    public static string? Pick(IEnumerable<string> names)
    {
        var temperatures = names.Where(n => !n.Contains("Distance", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var name in Preferred)
        {
            if (temperatures.FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } match)
                return match;
        }
        return temperatures.FirstOrDefault(n => n.StartsWith("Core", StringComparison.OrdinalIgnoreCase))
            ?? temperatures.FirstOrDefault();
    }
}
