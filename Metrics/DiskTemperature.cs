using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace OpenWigiDash.SystemPlugin.Metrics;

/// <summary>Qual sensor do SSD mostrar. Não renomeie: fica salvo.</summary>
public enum DiskSensor
{
    /// <summary>A temperatura "composta" que o SSD informa como a oficial (o que o CrystalDiskInfo mostra).</summary>
    Composite,
    /// <summary>O sensor mais quente do SSD (alguns têm um sensor só para o controlador).</summary>
    Hottest,
}

/// <summary>Um disco que informa temperatura: número do <c>\\.\PhysicalDriveN</c> e o modelo.</summary>
internal sealed record DiskInfo(int Number, string Model);

/// <summary>
/// Temperatura do SSD pelo próprio Windows, sem admin e sem driver: <c>IOCTL_STORAGE_QUERY_PROPERTY</c> com
/// <c>StorageDeviceTemperatureProperty</c> (Windows 10+). O disco abre sem pedir leitura nem escrita, que é o que
/// deixa um usuário comum fazer a consulta. No NVMe o índice 0 é a temperatura composta e os seguintes são os
/// sensores do log SMART. Testado no PC do Victor (2026-12-03): ADATA SX8100NP e Fanxiang S500PRO, cerca de 5 ms
/// por leitura.
/// </summary>
internal static class DiskTemperature
{
    private const uint IoctlStorageQueryProperty = 0x002D1400;
    private const int StorageDeviceProperty = 0;
    private const int StorageDeviceTemperatureProperty = 52;
    private const int HeaderSize = 24; // STORAGE_TEMPERATURE_DATA_DESCRIPTOR até o primeiro STORAGE_TEMPERATURE_INFO
    private const int InfoSize = 16;

    /// <summary>Discos procurados: <c>PhysicalDrive0</c> até este número menos um.</summary>
    private const int MaxDisks = 32;

    /// <summary>Os sensores em °C, na ordem do índice; <c>null</c> = o disco não abre ou não informa temperatura.</summary>
    public static IReadOnlyList<int>? Read(int disk)
    {
        using var handle = Open(disk);
        if (handle.IsInvalid)
            return null;
        var buffer = new byte[HeaderSize + 16 * InfoSize];
        return Query(handle, StorageDeviceTemperatureProperty, buffer) is { } length
            ? Parse(buffer.AsSpan(0, length))
            : null;
    }

    /// <summary>Os discos que respondem com temperatura.</summary>
    public static IReadOnlyList<DiskInfo> List()
    {
        var disks = new List<DiskInfo>();
        for (var n = 0; n < MaxDisks; n++)
        {
            using var handle = Open(n);
            if (handle.IsInvalid)
                continue;
            var temperature = new byte[HeaderSize + 16 * InfoSize];
            if (Query(handle, StorageDeviceTemperatureProperty, temperature) is not { } length || Parse(temperature.AsSpan(0, length)) is null)
                continue;
            var device = new byte[1024];
            var model = Query(handle, StorageDeviceProperty, device) is { } size ? Model(device.AsSpan(0, size)) : null;
            disks.Add(new DiskInfo(n, string.IsNullOrWhiteSpace(model) ? "Disco " + n : model));
        }
        return disks;
    }

    /// <summary>Lê o <c>STORAGE_TEMPERATURE_DATA_DESCRIPTOR</c>. Sem sensor ou com valor absurdo = <c>null</c>.</summary>
    internal static IReadOnlyList<int>? Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize)
            return null;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
        var sensors = new List<int>(count);
        for (var i = 0; i < count; i++)
        {
            var at = HeaderSize + i * InfoSize;
            if (at + InfoSize > data.Length)
                break;
            int celsius = BinaryPrimitives.ReadInt16LittleEndian(data[(at + 2)..]);
            // Sensor que não existe volta 0 ou um valor fora da faixa (ex.: -273 de um Kelvin zerado).
            if (celsius is > -40 and < 200 && celsius != 0)
                sensors.Add(celsius);
        }
        return sensors.Count == 0 ? null : sensors;
    }

    /// <summary>O valor mostrado: o primeiro sensor (composta) ou o mais quente.</summary>
    internal static double? Pick(IReadOnlyList<int>? sensors, DiskSensor sensor) => sensors is { Count: > 0 }
        ? sensor == DiskSensor.Hottest ? sensors.Max() : sensors[0]
        : null;

    /// <summary>O modelo, do <c>STORAGE_DEVICE_DESCRIPTOR</c> (ProductIdOffset fica no byte 16).</summary>
    internal static string? Model(ReadOnlySpan<byte> descriptor)
    {
        if (descriptor.Length < 20)
            return null;
        var offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(descriptor[16..]);
        if (offset <= 0 || offset >= descriptor.Length)
            return null;
        var text = descriptor[offset..];
        var end = text.IndexOf((byte)0);
        return Encoding.ASCII.GetString(end < 0 ? text : text[..end]).Trim();
    }

    private static SafeFileHandle Open(int disk) =>
        CreateFile($@"\\.\PhysicalDrive{disk}", 0, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);

    /// <summary>Faz a consulta (<c>STORAGE_PROPERTY_QUERY</c> com <c>PropertyStandardQuery</c>). Devolve os bytes lidos.</summary>
    private static int? Query(SafeFileHandle handle, int property, byte[] output)
    {
        var query = new byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(query, property);
        return DeviceIoControl(handle, IoctlStorageQueryProperty, query, query.Length, output, output.Length, out var returned, IntPtr.Zero)
            ? returned
            : null;
    }

    private const uint FileShareRead = 1;
    private const uint FileShareWrite = 2;
    private const uint OpenExisting = 3;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, int inputSize, byte[] output, int outputSize,
        out int returned, IntPtr overlapped);
}
