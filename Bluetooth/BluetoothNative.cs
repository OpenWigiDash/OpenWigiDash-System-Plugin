using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OpenWigiDash.SystemPlugin.Bluetooth;

/// <summary>
/// API Win32 do Bluetooth clássico (bthprops.cpl) e o IOCTL de áudio do kernel streaming. Tudo funciona sem admin
/// (testado no Windows 11 em dez/2026).
/// </summary>
internal static class BluetoothNative
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct SystemTime
    {
        public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct DeviceInfo
    {
        public int Size;
        public ulong Address;
        public uint ClassOfDevice;
        public int Connected;
        public int Remembered;
        public int Authenticated;
        public SystemTime LastSeen;
        public SystemTime LastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
        public string Name;

        public static DeviceInfo For(ulong address) => new() { Size = Marshal.SizeOf<DeviceInfo>(), Address = address, Name = "" };
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DeviceSearchParams
    {
        public int Size;
        public int ReturnAuthenticated;
        public int ReturnRemembered;
        public int ReturnUnknown;
        public int ReturnConnected;
        public int IssueInquiry;
        public byte TimeoutMultiplier;
        public IntPtr Radio;
    }

    internal const uint ServiceDisable = 0;
    internal const uint ServiceEnable = 1;

    [DllImport("bthprops.cpl", SetLastError = true)]
    internal static extern IntPtr BluetoothFindFirstDevice(ref DeviceSearchParams search, ref DeviceInfo info);

    [DllImport("bthprops.cpl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool BluetoothFindNextDevice(IntPtr find, ref DeviceInfo info);

    [DllImport("bthprops.cpl")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool BluetoothFindDeviceClose(IntPtr find);

    [DllImport("bthprops.cpl")]
    internal static extern int BluetoothGetDeviceInfo(IntPtr radio, ref DeviceInfo info);

    [DllImport("bthprops.cpl")]
    internal static extern int BluetoothSetServiceState(IntPtr radio, ref DeviceInfo info, ref Guid service, uint flags);

    [DllImport("bthprops.cpl")]
    internal static extern int BluetoothEnumerateInstalledServices(IntPtr radio, ref DeviceInfo info, ref int count, [Out] Guid[]? services);

    /// <summary>KSCATEGORY_AUDIO: os filtros de áudio, inclusive os dos fones Bluetooth (A2DP e Hands-Free).</summary>
    internal static readonly Guid AudioCategory = new("6994AD04-93EF-11D0-A3CC-00A0C9223196");

    /// <summary>KSPROPSETID_BtAudio, o mesmo que o "Conectar" das Configurações usa para fones e caixas.</summary>
    internal static readonly Guid BtAudioPropertySet = new("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D");
    internal const uint OneShotReconnect = 0;
    internal const uint OneShotDisconnect = 1;

    private const uint IoctlKsProperty = 0x2F0003;
    private const uint KsPropertyTypeGet = 1;

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_List_SizeW(out int length, ref Guid category, string? deviceId, int flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_ListW(ref Guid category, string? deviceId, char[] buffer, int length, int flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, int inputLength, IntPtr output, int outputLength, out int returned, IntPtr overlapped);

    /// <summary>Caminhos das interfaces de uma categoria (presentes agora).</summary>
    internal static IReadOnlyList<string> InterfacePaths(Guid category)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (CM_Get_Device_Interface_List_SizeW(out var length, ref category, null, 0) != 0 || length <= 1)
                return [];
            var buffer = new char[length];
            // CR_BUFFER_SMALL (0x1A): apareceu uma interface entre as duas chamadas.
            var result = CM_Get_Device_Interface_ListW(ref category, null, buffer, length, 0);
            if (result == 0x1A)
                continue;
            if (result != 0)
                return [];
            return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }
        return [];
    }

    /// <summary>Manda o pedido de reconectar ou desconectar para um filtro de áudio Bluetooth.</summary>
    internal static void SendOneShot(string path, uint property)
    {
        using var handle = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle.IsInvalid)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        var request = new byte[24];
        BtAudioPropertySet.ToByteArray().CopyTo(request, 0);
        BitConverter.GetBytes(property).CopyTo(request, 16);
        BitConverter.GetBytes(KsPropertyTypeGet).CopyTo(request, 20);
        if (!DeviceIoControl(handle, IoctlKsProperty, request, request.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }
}
