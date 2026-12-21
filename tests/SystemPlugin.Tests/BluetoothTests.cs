using OpenWigi.Sdk;
using OpenWigiDash.SystemPlugin.Bluetooth;
using OpenWigiDash.SystemPlugin.Rendering;
using OpenWigiDash.SystemPlugin.Widgets;

namespace SystemPlugin.Tests;

public class BluetoothModelTests
{
    [Theory]
    [InlineData("E4:92:82:48:61:DF")]
    [InlineData("E4-92-82-48-61-DF")]
    [InlineData("E492824861DF")]
    public void ParsesAddressInAnyCommonFormat(string text)
    {
        Assert.True(BluetoothDevice.TryParseAddress(text, out var address));
        Assert.Equal(0xE492824861DFUL, address);
        Assert.Equal("E4:92:82:48:61:DF", BluetoothDevice.FormatAddress(address));
    }

    [Theory]
    [InlineData("")]
    [InlineData("E4:92:82")]
    [InlineData("zz92824861DF")]
    public void RejectsInvalidAddress(string text) => Assert.False(BluetoothDevice.TryParseAddress(text, out _));

    [Theory]
    [InlineData(0x240404u, "headset")]    // áudio, minor 1 (headset)
    [InlineData(0x240418u, "headphones")] // áudio, minor 6 (fone de ouvido)
    [InlineData(0x240414u, "speaker")]    // áudio, minor 5 (alto-falante)
    [InlineData(0x5A020Cu, "phone")]      // celular
    [InlineData(0x002540u, "keyboard")]   // periférico, teclado
    [InlineData(0x002580u, "mouse")]      // periférico, mouse
    [InlineData(0x002508u, "game")]       // periférico, gamepad
    [InlineData(0x00010Cu, "laptop")]     // computador
    public void GuessesIconFromClassOfDevice(uint cod, string expected) =>
        Assert.Equal(expected, BluetoothDevice.GuessGlyph(cod, null));

    [Fact]
    public void FallsBackToNameWhenClassSaysNothing()
    {
        Assert.Equal("headphones", BluetoothDevice.GuessGlyph(0, "Buds3 de Victor"));
        Assert.Equal("bluetooth", BluetoothDevice.GuessGlyph(0, "Aparelho X"));
    }
}

public class BluetoothRadioTests
{
    [Fact]
    public async Task TapTurnsRadioOffAndOn()
    {
        var bluetooth = new FakeBluetooth();
        var instance = new BluetoothRadioInstance(new FakeContext(WidgetSize.Small), bluetooth);

        Assert.True(instance.CurrentVisual().Running);
        Assert.True(await instance.ToggleAsync());
        Assert.Equal(RadioState.Off, bluetooth.RadioState);
        Assert.True(instance.CurrentVisual().Dimmed);
        Assert.Equal("Desligado", instance.CurrentVisual().Title);

        Assert.True(await instance.ToggleAsync());
        Assert.Equal(RadioState.On, bluetooth.RadioState);
        Assert.Equal(TileStatus.None, instance.Status);
    }

    [Fact]
    public async Task RefusedShowsFailure()
    {
        var bluetooth = new FakeBluetooth { RefuseRadio = true };
        var instance = new BluetoothRadioInstance(new FakeContext(WidgetSize.Small), bluetooth);

        Assert.False(await instance.ToggleAsync());
        Assert.Equal(TileStatus.Failure, instance.Status);
    }

    [Fact]
    public async Task WithoutAdapterTapDoesNothing()
    {
        var bluetooth = new FakeBluetooth { Radio = RadioState.Unavailable };
        var instance = new BluetoothRadioInstance(new FakeContext(WidgetSize.Small), bluetooth);

        Assert.False(await instance.ToggleAsync());
        Assert.Equal("Sem Bluetooth", instance.CurrentVisual().Detail);
        Assert.Equal(0, bluetooth.RadioCalls);
    }
}

public class BluetoothDeviceTests
{
    private static readonly BluetoothDevice Buds = new(0xE492824861DF, "Buds3 de Victor", 0x240404, false, IsAudio: true);
    private static readonly BluetoothDevice Gamepad = new(0x112233445566, "Controle", 0x002508, true, IsAudio: false);

    [Fact]
    public async Task ChoosingDeviceIsSavedAndReloaded()
    {
        var context = new FakeContext(WidgetSize.Small);
        var bluetooth = new FakeBluetooth(Buds);
        var instance = new BluetoothDeviceInstance(context, bluetooth);
        Assert.Equal("Escolha o aparelho", instance.CurrentVisual().Detail);

        await instance.SetDeviceAsync(Buds);

        var reloaded = new BluetoothDeviceInstance(context, bluetooth);
        await reloaded.LoadSettingsAsync(default);
        Assert.Equal(Buds.Address, reloaded.Address);
        Assert.Equal("Buds3 de Victor", reloaded.CurrentVisual().Title);
        Assert.Equal("headset", reloaded.Icon.Key);
    }

    [Fact]
    public async Task TapConnectsThenDisconnects()
    {
        var bluetooth = new FakeBluetooth(Buds);
        var instance = new BluetoothDeviceInstance(new FakeContext(WidgetSize.Small), bluetooth);
        await instance.SetDeviceAsync(Buds);

        Assert.True(await instance.ToggleAsync());
        Assert.True(bluetooth.GetDevice(Buds.Address)!.Connected);
        Assert.True(instance.CurrentVisual().Running);

        Assert.True(await instance.ToggleAsync());
        Assert.False(bluetooth.GetDevice(Buds.Address)!.Connected);
        Assert.True(instance.CurrentVisual().Dimmed);
    }

    [Fact]
    public async Task RadioOffIsTurnedOnBeforeConnecting()
    {
        var bluetooth = new FakeBluetooth(Buds) { Radio = RadioState.Off };
        var instance = new BluetoothDeviceInstance(new FakeContext(WidgetSize.Small), bluetooth);
        await instance.SetDeviceAsync(Buds);
        Assert.Equal("Bluetooth desligado", instance.CurrentVisual().Detail);

        Assert.True(await instance.ToggleAsync());
        Assert.Equal(RadioState.On, bluetooth.RadioState);
        Assert.True(bluetooth.GetDevice(Buds.Address)!.Connected);
    }

    [Fact]
    public async Task ServicesTurnedOffToDisconnectComeBackOnConnect()
    {
        var context = new FakeContext(WidgetSize.Small);
        var bluetooth = new FakeBluetooth(Gamepad);
        var instance = new BluetoothDeviceInstance(context, bluetooth);
        await instance.SetDeviceAsync(Gamepad);

        Assert.True(await instance.ToggleAsync());
        Assert.False(bluetooth.GetDevice(Gamepad.Address)!.Connected);

        // Reabriu o Manager: os serviços desligados continuam guardados.
        var reloaded = new BluetoothDeviceInstance(context, bluetooth);
        await reloaded.LoadSettingsAsync(default);
        Assert.True(await reloaded.ToggleAsync());
        Assert.Equal([FakeBluetooth.HidService], bluetooth.LastConnectServices);
        Assert.True(bluetooth.GetDevice(Gamepad.Address)!.Connected);
    }

    [Fact]
    public async Task RemovingTileGivesServicesBackWithoutWaitingForConnection()
    {
        var bluetooth = new FakeBluetooth(Gamepad);
        var instance = new BluetoothDeviceInstance(new FakeContext(WidgetSize.Small), bluetooth);
        await instance.SetDeviceAsync(Gamepad);
        Assert.True(await instance.ToggleAsync());

        // O Windows demorando para religar os serviços e conectar não pode segurar o "Tirar" do Manager.
        var slow = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bluetooth.ConnectGate = slow.Task;
        var removed = instance.OnRemovedAsync(default).AsTask();
        Assert.True(removed.IsCompleted);

        slow.SetResult(true);
        Assert.Equal([FakeBluetooth.HidService], await bluetooth.ConnectCalled.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task FailedConnectShowsFailure()
    {
        var bluetooth = new FakeBluetooth(Buds) { RefuseConnect = true };
        var instance = new BluetoothDeviceInstance(new FakeContext(WidgetSize.Small), bluetooth);
        await instance.SetDeviceAsync(Buds);

        Assert.False(await instance.ToggleAsync());
        Assert.Equal(TileStatus.Failure, instance.Status);
    }

    [Fact]
    public async Task UnpairedDeviceSaysSo()
    {
        var bluetooth = new FakeBluetooth(Buds);
        var instance = new BluetoothDeviceInstance(new FakeContext(WidgetSize.Small), bluetooth);
        await instance.SetDeviceAsync(Buds);
        bluetooth.Devices.Clear();

        Assert.Equal("Não pareado", instance.CurrentVisual().Detail);
        Assert.False(await instance.ToggleAsync());
    }
}

internal sealed class FakeBluetooth(params BluetoothDevice[] devices) : IBluetoothPlatform
{
    public static readonly Guid HidService = new("00001124-0000-1000-8000-00805F9B34FB");

    public RadioState Radio { get; set; } = RadioState.On;
    public bool RefuseRadio { get; set; }
    public bool RefuseConnect { get; set; }
    public int RadioCalls { get; private set; }
    public IReadOnlyList<Guid>? LastConnectServices { get; private set; }
    public List<BluetoothDevice> Devices { get; } = [.. devices];

    public RadioState RadioState => Radio;

    public Task<bool> SetRadioAsync(bool on, CancellationToken cancellationToken = default)
    {
        RadioCalls++;
        if (RefuseRadio)
            return Task.FromResult(false);
        Radio = on ? RadioState.On : RadioState.Off;
        Changed?.Invoke();
        return Task.FromResult(true);
    }

    public IReadOnlyList<BluetoothDevice> GetPairedDevices() => Devices.ToList();

    public BluetoothDevice? GetDevice(ulong address) => Devices.FirstOrDefault(d => d.Address == address);

    /// <summary>Se posto, o conectar só termina quando ele terminar (Windows lento).</summary>
    public Task? ConnectGate { get; set; }
    public TaskCompletionSource<IReadOnlyList<Guid>?> ConnectCalled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<bool> ConnectAsync(ulong address, IReadOnlyList<Guid>? services, CancellationToken cancellationToken = default)
    {
        if (ConnectGate is { } gate)
            await gate;
        LastConnectServices = services?.ToList();
        var ok = !RefuseConnect && Radio == RadioState.On && Set(address, true);
        ConnectCalled.TrySetResult(LastConnectServices);
        return ok;
    }

    public Task<DisconnectResult> DisconnectAsync(ulong address, CancellationToken cancellationToken = default)
    {
        var device = GetDevice(address);
        var services = device is { IsAudio: false } ? new[] { HidService } : [];
        return Task.FromResult(new DisconnectResult(Set(address, false), services));
    }

    private bool Set(ulong address, bool connected)
    {
        var index = Devices.FindIndex(d => d.Address == address);
        if (index < 0)
            return false;
        Devices[index] = Devices[index] with { Connected = connected };
        Changed?.Invoke();
        return true;
    }

    public event Action? Changed;
}
