using LibreHardwareMonitor.Hardware;

namespace OpenWigiDash.SensorHost;

/// <summary>
/// A temperatura do processador pelo LibreHardwareMonitorLib, só com a parte de CPU ligada (sem placa-mãe, GPU,
/// discos, etc.). Precisa de admin e do driver PawnIO.
/// </summary>
internal sealed class CpuThermometer : IDisposable
{
    private Computer? _computer;
    private IHardware? _cpu;
    private ISensor? _sensor;

    public string? SensorName => _sensor is null ? null : $"{_cpu?.Name} / {_sensor.Name}";

    /// <summary>Abre o LibreHardwareMonitor e escolhe o sensor. <c>false</c> = nenhum sensor de temperatura.</summary>
    public bool Open()
    {
        _computer = new Computer { IsCpuEnabled = true };
        _computer.Open();
        _cpu = _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
        if (_cpu is null)
            return false;
        // Alguns sensores só aparecem depois da primeira leitura.
        _cpu.Update();
        _sensor = CpuSensorPicker.Pick(_cpu.Sensors.Where(s => s.SensorType == SensorType.Temperature).Select(s => s.Name))
            is { } name ? _cpu.Sensors.First(s => s.SensorType == SensorType.Temperature && s.Name == name) : null;
        return _sensor is not null;
    }

    /// <summary>Graus Celsius agora; <c>null</c> se o sensor não respondeu.</summary>
    public double? Read()
    {
        if (_cpu is null || _sensor is null)
            return null;
        _cpu.Update();
        return _sensor.Value is { } value && float.IsFinite(value) && value > 0 && value < 150 ? value : null;
    }

    public void Dispose()
    {
        try
        {
            _computer?.Close();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
        }
        _computer = null;
    }
}
