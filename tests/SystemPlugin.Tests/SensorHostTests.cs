using OpenWigi.Sdk;
using OpenWigiDash.SensorHost;
using OpenWigiDash.SystemPlugin.Metrics;
using OpenWigiDash.SystemPlugin.Rendering;
using OpenWigiDash.SystemPlugin.Widgets;

namespace SystemPlugin.Tests;

/// <summary>O lado do plugin do OpenWigiDash Sensor Host. O helper em si (driver, UAC, tarefa) só no PC.</summary>
public class SensorHostTests
{
    [Fact]
    public void ProtocolRoundTrips()
    {
        Assert.Equal("HELLO 4", SensorHostProtocol.HelloRequest());
        foreach (var health in Enum.GetValues<SensorHostHealth>())
        {
            var hello = SensorHostProtocol.ParseHello(SensorHostProtocol.HelloReply(health));
            Assert.NotNull(hello);
            Assert.Equal(SensorHostNames.ProtocolVersion, hello.Value.Version);
            Assert.Equal(health, hello.Value.Health);
        }
        Assert.Null(SensorHostProtocol.ParseHello("OLA 1 ready"));
        Assert.Null(SensorHostProtocol.ParseHello(null));

        Assert.Equal("TEMP 63.5", SensorHostProtocol.TemperatureReply(63.46));
        Assert.Equal(63.5, SensorHostProtocol.ParseTemperature("TEMP 63.5"));
        Assert.Equal("NONE", SensorHostProtocol.TemperatureReply(null));
        Assert.Equal("NONE", SensorHostProtocol.TemperatureReply(double.NaN));
        Assert.Null(SensorHostProtocol.ParseTemperature("NONE"));
        Assert.Null(SensorHostProtocol.ParseTemperature("TEMP 63,5x"));

        Assert.Equal("FPS 4321", SensorHostProtocol.FpsRequest(4321));
        Assert.Equal(4321u, SensorHostProtocol.ParseFpsRequest("FPS 4321"));
        Assert.Null(SensorHostProtocol.ParseFpsRequest("FPS 0"));
        Assert.Null(SensorHostProtocol.ParseFpsRequest("FPS -1"));
        Assert.Null(SensorHostProtocol.ParseFpsRequest("FPS"));
        Assert.Equal("FPS 143.8", SensorHostProtocol.FpsReply(143.84));
        Assert.Equal(143.8, SensorHostProtocol.ParseFps("FPS 143.8"));
        Assert.Equal("NONE", SensorHostProtocol.FpsReply(null));
        Assert.Equal("NONE", SensorHostProtocol.FpsReply(double.PositiveInfinity));
        Assert.Null(SensorHostProtocol.ParseFps("NONE"));
        Assert.Null(SensorHostProtocol.ParseFps("TEMP 63.5"));
    }

    [Fact]
    public void FpsIsInTheGameGroup()
    {
        var info = MetricCatalog.Get(MetricKind.Fps);
        Assert.Equal(MetricGroup.Game, info.Group);
        Assert.Equal("FPS", MetricCatalog.DefaultTitle(MetricKind.Fps, NetworkUnit.MegabytesPerSecond, null));
        Assert.Null(info.DefaultMax);
        Assert.Equal("144", MetricCatalog.Format(MetricKind.Fps, 143.8));
    }

    [Fact]
    public void PicksTheProcessorTemperature()
    {
        // Ryzen (Amd17Cpu do LibreHardwareMonitor) e Intel (IntelCpu).
        string[] ryzen = ["Core (Tctl)", "Core (Tdie)", "Core (Tctl/Tdie)", "CCD1 (Tdie)"];
        string[] intel = ["CPU Core #1", "CPU Core #1 Distance to TjMax", "Core Max", "Core Average", "CPU Package"];
        Assert.Equal("Core (Tctl/Tdie)", CpuSensorPicker.Pick(ryzen));
        Assert.Equal("CPU Package", CpuSensorPicker.Pick(intel));
        Assert.Equal("CCD1 (Tdie)", CpuSensorPicker.Pick(["CCD1 (Tdie)"]));
        Assert.Null(CpuSensorPicker.Pick(["CPU Core #1 Distance to TjMax"]));
    }

    [Fact]
    public void NamesFollowTheBrand()
    {
        Assert.Equal("OpenWigiDash.SensorHost", SensorHostNames.PipeName);
        Assert.Equal(@"\OpenWigiDash\Sensor Host", SensorHostNames.TaskPath);
        Assert.StartsWith(SensorHostNames.LegacyTaskPrefix, "Sensor Host (victo)");
        Assert.EndsWith(Path.Combine("OpenWigiDash", "SensorHost", "OpenWigiDash.SensorHost.exe"), SensorHostNames.InstalledExe);
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Path.GetDirectoryName(Path.GetDirectoryName(SensorHostNames.InstallDirectory)));
    }

    [Fact]
    public void SetupExitCodesBecomeMessages()
    {
        Assert.True(SensorHostSetup.Describe("install", SensorSetupExit.Ok).Succeeded);
        var reboot = SensorHostSetup.Describe("install", SensorSetupExit.RebootRequired);
        Assert.True(reboot.Succeeded);
        Assert.True(reboot.RebootRequired);
        Assert.Contains("removido", SensorHostSetup.Describe("uninstall", SensorSetupExit.Ok).Message);
        Assert.False(SensorHostSetup.Describe("install", SensorSetupExit.PawnIoChecksumMismatch).Succeeded);
        Assert.Contains("42", SensorHostSetup.Describe("install", (SensorSetupExit)42).Message);
    }

    [Fact]
    public void CpuTemperatureIsInTheTemperatureGroup()
    {
        var info = MetricCatalog.Get(MetricKind.CpuTemperature);
        Assert.Equal(MetricGroup.Temperature, info.Group);
        Assert.Equal("CPU °C", MetricCatalog.DefaultTitle(MetricKind.CpuTemperature, NetworkUnit.MegabytesPerSecond, null));
        Assert.Equal("°", info.Unit);
    }

    [Fact]
    public void NoticeOnlyWithoutReading()
    {
        var config = new SystemInfoConfig { Metric = MetricKind.CpuTemperature };
        Assert.Equal("Toque para instalar", SystemInfoInstance.BuildVisual(config, [null], "Toque para instalar").Notice);
        var reading = SystemInfoInstance.BuildVisual(config, [62.7], "Toque para instalar");
        Assert.Null(reading.Notice);
        Assert.Equal("63", reading.Value);
    }

    [Fact]
    public void FpsCaptionOnlyWithReading()
    {
        var config = new SystemInfoConfig { Metric = MetricKind.Fps, ShowAppName = true };
        var playing = SystemInfoInstance.BuildVisual(config, [104.6], "Sem jogo na tela", "Call of Duty®");
        Assert.Equal("Call of Duty®", playing.Notice);
        Assert.Equal("105", playing.Value);
        Assert.Equal("Sem jogo na tela", SystemInfoInstance.BuildVisual(config, [null], "Sem jogo na tela", "Call of Duty®").Notice);
    }

    [Fact]
    public void AppNameIsOneLine()
    {
        Assert.Equal("Call of Duty® HQ", ForegroundApp.Clean("  Call of Duty®\r\n HQ \t"));
        Assert.Null(ForegroundApp.Clean(" \r\n "));
        Assert.Null(ForegroundApp.Clean(null));
    }

    [Theory]
    [MemberData(nameof(SystemInfoRenderTests.Sizes), MemberType = typeof(SystemInfoRenderTests))]
    public void DrawsNoticeInEverySize(int width, int height)
    {
        var visual = SystemInfoInstance.BuildVisual(new SystemInfoConfig { Metric = MetricKind.CpuTemperature }, [null],
            "Toque para instalar");
        using var bitmap = SparklineRenderer.Draw(new PixelSize(width, height), visual);
        Assert.Equal(width, bitmap.Width);
    }
}
