using OpenWigi.Sdk;
using OpenWigiDash.SystemPlugin.Audio;
using OpenWigiDash.SystemPlugin.Widgets;

namespace SystemPlugin.Tests;

public class DeviceMatcherTests
{
    private static readonly AudioDevice Speakers = new("{0.0.0}.{spk}", "AC10 (NVIDIA High Definition Audio)", "AC10", "NVIDIA High Definition Audio", true);
    private static readonly AudioDevice Headset = new("{0.0.0}.{jbl-new}", "Fones de ouvido (2- JBL Quantum 800)", "Fones de ouvido", "2- JBL Quantum 800", true);
    private static readonly AudioDevice Realtek = new("{0.0.0}.{rtk}", "Alto-falantes (Realtek(R) Audio)", "Alto-falantes", "Realtek(R) Audio", true);

    private static readonly AudioDeviceEntry SavedHeadset =
        new("{0.0.0}.{jbl-old}", "Fones de ouvido (JBL Quantum 800)", "Fones de ouvido", "JBL Quantum 800");

    [Theory]
    [InlineData("Microfone do Headset (2- JBL Quantum 800)", "microfone do headset (jbl quantum 800)")]
    [InlineData("2- Alto-falantes", "alto-falantes")]
    [InlineData("  AC10   (NVIDIA High Definition Audio) ", "ac10 (nvidia high definition audio)")]
    public void NormalizeDropsWindowsCounter(string name, string expected) =>
        Assert.Equal(expected, DeviceMatcher.Normalize(name));

    [Fact]
    public void FuzzyFindsHeadsetAfterDongleChangedPort()
    {
        Assert.Equal(Headset, DeviceMatcher.Find(SavedHeadset, [Speakers, Headset], DeviceMatching.Fuzzy));
        Assert.Null(DeviceMatcher.Find(SavedHeadset, [Speakers, Headset], DeviceMatching.Exact));
    }

    [Fact]
    public void InactiveDeviceIsNotFound()
    {
        var unplugged = Headset with { Id = SavedHeadset.Id, Active = false };
        Assert.Null(DeviceMatcher.Find(SavedHeadset, [Speakers, unplugged], DeviceMatching.Fuzzy));
    }

    [Fact]
    public void CarouselGoesThroughThreeAndWraps()
    {
        AudioDevice[] devices = [Speakers, Headset, Realtek];
        var entries = devices.Select(AudioDeviceEntry.From).ToList();

        Assert.Equal(1, DeviceMatcher.NextIndex(entries, Speakers.Id, devices, DeviceMatching.Fuzzy));
        Assert.Equal(2, DeviceMatcher.NextIndex(entries, Headset.Id, devices, DeviceMatching.Fuzzy));
        Assert.Equal(0, DeviceMatcher.NextIndex(entries, Realtek.Id, devices, DeviceMatching.Fuzzy));
    }

    [Fact]
    public void CarouselSkipsMissingAndStartsAtFirstWhenDefaultIsOutside()
    {
        var entries = new[] { Speakers, Headset, Realtek }.Select(AudioDeviceEntry.From).ToList();
        AudioDevice[] devices = [Speakers, Realtek, new("{other}", "HDMI", "HDMI", "Intel", true)];

        Assert.Equal(2, DeviceMatcher.NextIndex(entries, Speakers.Id, devices, DeviceMatching.Fuzzy));
        Assert.Equal(0, DeviceMatcher.NextIndex(entries, "{other}", devices, DeviceMatching.Fuzzy));
        Assert.Equal(-1, DeviceMatcher.CurrentIndex(entries, "{other}", devices, DeviceMatching.Fuzzy));
    }

    [Fact]
    public void NothingElseToSwitchTo()
    {
        var entries = new List<AudioDeviceEntry> { AudioDeviceEntry.From(Speakers) };
        Assert.Null(DeviceMatcher.NextIndex(entries, Speakers.Id, [Speakers], DeviceMatching.Fuzzy));
    }

    [Theory]
    [InlineData("Microfone do Headset (2- JBL Quantum 800)", AudioFlow.Input, "headset")]
    [InlineData("Microphone (HD Pro Webcam C920)", AudioFlow.Input, "webcam-mic")]
    [InlineData("AC10 (NVIDIA High Definition Audio)", AudioFlow.Output, "monitor")]
    [InlineData("Alto-falantes (Realtek(R) Audio)", AudioFlow.Output, "speaker")]
    [InlineData("Microfone (Realtek(R) Audio)", AudioFlow.Input, "microphone")]
    public void GlyphGuess(string name, AudioFlow flow, string expected) =>
        Assert.Equal(expected, AudioGlyphs.Guess(name, flow));
}

public class AudioDeviceInstanceTests
{
    private sealed class FakeAudio : IAudioPlatform
    {
        public List<AudioDevice> Output { get; } =
        [
            new("spk", "AC10 (NVIDIA High Definition Audio)", "AC10", "NVIDIA High Definition Audio", true),
            new("jbl", "Fones de ouvido (JBL Quantum 800)", "Fones de ouvido", "JBL Quantum 800", true),
        ];

        public Dictionary<AudioRoles, string> Defaults { get; } = new() { [AudioRoles.Default] = "spk", [AudioRoles.Communications] = "spk" };

        public IReadOnlyList<AudioDevice> GetDevices(AudioFlow flow) => flow == AudioFlow.Output ? Output : [];
        public string? GetDefaultId(AudioFlow flow, AudioRoles roles) => Defaults[roles == AudioRoles.Communications ? AudioRoles.Communications : AudioRoles.Default];

        public bool Refuse { get; set; }

        public void SetDefault(string deviceId, AudioRoles roles)
        {
            if (Refuse)
                throw new System.Runtime.InteropServices.COMException("recusado", unchecked((int)0x80004005));
            if (roles != AudioRoles.Communications)
                Defaults[AudioRoles.Default] = deviceId;
            if (roles != AudioRoles.Default)
                Defaults[AudioRoles.Communications] = deviceId;
            Changed?.Invoke();
        }

        public event Action? Changed;
    }

    private static TouchEvent Tap => new(TouchKind.Tap, 5, 5, TimeSpan.FromMilliseconds(60));
    private static TouchEvent Hold => new(TouchKind.LongPress, 5, 5, TimeSpan.FromMilliseconds(600), 1);

    [Fact]
    public async Task TapTogglesAndLongPressGoesBackToFirst()
    {
        var audio = new FakeAudio();
        var instance = new AudioDeviceInstance(new FakeContext(WidgetSize.Small), audio);
        foreach (var device in audio.Output)
            await instance.AddDeviceAsync(device);

        await instance.OnTouchAsync(Tap, default);
        Assert.Equal("jbl", audio.Defaults[AudioRoles.Default]);
        Assert.Equal("spk", audio.Defaults[AudioRoles.Communications]);

        await instance.OnTouchAsync(Hold, default);
        Assert.Equal("spk", audio.Defaults[AudioRoles.Default]);
    }

    [Fact]
    public async Task RefusedSwitchShowsOnTheTile()
    {
        var audio = new FakeAudio { Refuse = true };
        var instance = new AudioDeviceInstance(new FakeContext(WidgetSize.Small), audio);
        foreach (var device in audio.Output)
            await instance.AddDeviceAsync(device);

        await instance.OnTouchAsync(Tap, default);

        Assert.Equal("spk", audio.Defaults[AudioRoles.Default]);
        var visual = instance.CurrentVisual();
        Assert.True(visual.Dimmed);
        Assert.Equal("O Windows recusou", visual.Detail);
    }

    [Fact]
    public async Task BothRolesSwitchTogether()
    {
        var audio = new FakeAudio();
        var instance = new AudioDeviceInstance(new FakeContext(WidgetSize.Small), audio);
        foreach (var device in audio.Output)
            await instance.AddDeviceAsync(device);
        await instance.SetRolesAsync(AudioRoles.Both);

        await instance.OnTouchAsync(Tap, default);

        Assert.Equal("jbl", audio.Defaults[AudioRoles.Default]);
        Assert.Equal("jbl", audio.Defaults[AudioRoles.Communications]);
    }

    [Fact]
    public async Task VisualShowsPositionAndName()
    {
        var audio = new FakeAudio();
        var context = new FakeContext(WidgetSize.Small);
        var instance = new AudioDeviceInstance(context, audio);
        Assert.Equal("Escolha os dispositivos", instance.CurrentVisual().Detail);

        foreach (var device in audio.Output)
            await instance.AddDeviceAsync(device);
        var visual = instance.CurrentVisual();

        Assert.Equal(2, visual.DotCount);
        Assert.Equal(0, visual.DotIndex);
        Assert.Equal("AC10", visual.Title);
        Assert.Equal(AudioGlyphs.ByKey("monitor")!.Glyph, visual.Glyph);

        var frame = await instance.RenderAsync(RenderReason.Initial, default);
        Assert.Equal(context.PixelSize, frame.Size);
    }

    [Fact]
    public async Task SettingsSurviveReload()
    {
        var audio = new FakeAudio();
        var context = new FakeContext(WidgetSize.Small);
        var instance = new AudioDeviceInstance(context, audio);
        foreach (var device in audio.Output)
            await instance.AddDeviceAsync(device);
        await instance.SetGlyphAsync(1, "headset");
        await instance.MoveAsync(1, -1);
        await instance.SetMatchingAsync(DeviceMatching.Exact);
        await instance.SetTitleAsync("Som");

        var reloaded = new AudioDeviceInstance(context, audio);
        await reloaded.LoadSettingsAsync(default);

        Assert.Equal(new[] { "jbl", "spk" }, reloaded.Entries.Select(e => e.Id));
        Assert.Equal("headset", reloaded.Entries[0].Glyph);
        Assert.Equal(DeviceMatching.Exact, reloaded.Matching);
        Assert.Equal("Som", reloaded.Title);
    }

    [Fact]
    public async Task ManifestIsValidAndPreviewRenders()
    {
        var widget = new AudioDeviceWidget();
        Assert.Empty(widget.Manifest.Validate());
        foreach (var size in widget.Manifest.SupportedSizes)
        {
            var pixels = TileFrame.Default.ContentSize(size.CellSpan);
            Assert.Equal(pixels, (await widget.GetPreviewAsync(size, pixels, default))!.Size);
        }
    }
}

public class TileColorTests
{
    [Theory]
    [InlineData("#5865f2", "#5865F2")]
    [InlineData("23A55A", "#23A55A")]
    [InlineData(" #000000 ", "#000000")]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("#12345", null)]
    [InlineData("azul", null)]
    public void Normalize(string? input, string? expected) =>
        Assert.Equal(expected, OpenWigiDash.SystemPlugin.Rendering.TileColor.Normalize(input));

    [Fact]
    public async Task AudioBackgroundIsSavedAndDrawn()
    {
        var context = new FakeContext(WidgetSize.Small);
        var instance = new AudioDeviceInstance(context, new NoAudio());
        await instance.SetBackgroundAsync("#5865f2");

        var reloaded = new AudioDeviceInstance(context, new NoAudio());
        await reloaded.LoadSettingsAsync(default);
        Assert.Equal("#5865F2", reloaded.Background);
        Assert.Equal(System.Drawing.Color.FromArgb(0x58, 0x65, 0xF2), reloaded.CurrentVisual().Background);

        await reloaded.SetBackgroundAsync(null);
        Assert.Null(reloaded.CurrentVisual().Background);
    }

    private sealed class NoAudio : IAudioPlatform
    {
        public IReadOnlyList<AudioDevice> GetDevices(AudioFlow flow) => [];
        public string? GetDefaultId(AudioFlow flow, AudioRoles roles) => null;
        public void SetDefault(string deviceId, AudioRoles roles) { }
        public event Action? Changed { add { } remove { } }
    }
}

public class FlowBadgeTests
{
    [Fact]
    public async Task BadgeFollowsDirectionWhenEnabled()
    {
        var instance = new AudioDeviceInstance(new FakeContext(WidgetSize.Small), new SilentAudio());
        Assert.Null(instance.CurrentVisual().Badge);

        await instance.SetShowFlowBadgeAsync(true);
        Assert.Equal(AudioDeviceInstance.OutputBadgeColor, instance.CurrentVisual().Badge!.Color);

        await instance.SetFlowAsync(AudioFlow.Input);
        Assert.Equal(AudioDeviceInstance.InputBadgeColor, instance.CurrentVisual().Badge!.Color);
        Assert.Equal(AudioGlyphs.ByKey("microphone")!.Glyph, instance.CurrentVisual().Badge!.Glyph);
    }

    [Fact]
    public async Task RendersWithBadgeAndBackground()
    {
        var context = new FakeContext(WidgetSize.Mini);
        var instance = new AudioDeviceInstance(context, new SilentAudio());
        await instance.SetShowFlowBadgeAsync(true);
        await instance.SetBackgroundAsync("#5865F2");

        var frame = await instance.RenderAsync(RenderReason.Initial, default);

        Assert.Equal(context.PixelSize, frame.Size);
    }

    private sealed class SilentAudio : IAudioPlatform
    {
        public IReadOnlyList<AudioDevice> GetDevices(AudioFlow flow) => [];
        public string? GetDefaultId(AudioFlow flow, AudioRoles roles) => null;
        public void SetDefault(string deviceId, AudioRoles roles) { }
        public event Action? Changed { add { } remove { } }
    }
}

public class IconLibraryTests
{
    [Fact]
    public void KeysAreUniqueAndEveryIconHasACategory()
    {
        var all = OpenWigiDash.SystemPlugin.Icons.IconLibrary.All;
        Assert.Equal(all.Count, all.Select(i => i.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(all, i => Assert.False(string.IsNullOrWhiteSpace(i.Category)));
    }

    [Fact]
    public void SearchFiltersByCategoryAndText()
    {
        var audio = OpenWigiDash.SystemPlugin.Icons.IconLibrary.Search(OpenWigiDash.SystemPlugin.Icons.IconLibrary.Categories.Audio, null).ToList();
        Assert.Contains(audio, i => i.Key == "microphone");
        Assert.DoesNotContain(audio, i => i.Key == "camera");
        Assert.Contains(OpenWigiDash.SystemPlugin.Icons.IconLibrary.Search(null, "webcam"), i => i.Key == "webcam-mic");
    }
}

public class AudioBothFlowsTests
{
    private static readonly AudioDevice Monitor = new("spk", "AC10 (NVIDIA High Definition Audio)", "AC10", "NVIDIA High Definition Audio", true);
    private static readonly AudioDevice HeadsetOut = new("jbl-out", "Fones de ouvido (2- JBL Quantum 800)", "Fones de ouvido", "2- JBL Quantum 800", true);
    private static readonly AudioDevice HeadsetMic = new("jbl-mic", "Microfone do Headset (2- JBL Quantum 800)", "Microfone do Headset", "2- JBL Quantum 800", true);
    private static readonly AudioDevice Webcam = new("cam", "Microfone (HD Pro Webcam C920)", "Microfone", "HD Pro Webcam C920", true);

    private sealed class TwoSidedAudio : IAudioPlatform
    {
        public List<AudioDevice> Output { get; } = [Monitor, HeadsetOut];
        public List<AudioDevice> Input { get; } = [Webcam, HeadsetMic];
        public string OutputDefault { get; set; } = Monitor.Id;
        public string InputDefault { get; set; } = Webcam.Id;
        public string? Refuse { get; set; }

        public IReadOnlyList<AudioDevice> GetDevices(AudioFlow flow) => flow == AudioFlow.Input ? Input : Output;
        public string? GetDefaultId(AudioFlow flow, AudioRoles roles) => flow == AudioFlow.Input ? InputDefault : OutputDefault;

        public void SetDefault(string deviceId, AudioRoles roles)
        {
            if (deviceId == Refuse)
                throw new System.Runtime.InteropServices.COMException("recusado", unchecked((int)0x80004005));
            if (Input.Any(d => d.Id == deviceId))
                InputDefault = deviceId;
            else
                OutputDefault = deviceId;
        }

        public event Action? Changed { add { } remove { } }
    }

    private static TouchEvent Tap => new(TouchKind.Tap, 5, 5, TimeSpan.FromMilliseconds(60));
    private static TouchEvent Hold => new(TouchKind.LongPress, 5, 5, TimeSpan.FromMilliseconds(600), 1);

    [Fact]
    public void SuggestsTheMicrophoneOfTheSameAdapter()
    {
        Assert.Equal(HeadsetMic, DeviceMatcher.SuggestInput(HeadsetOut, [Webcam, HeadsetMic]));
        Assert.Null(DeviceMatcher.SuggestInput(Monitor, [Webcam, HeadsetMic]));

        var speakers = new AudioDevice("rtk", "Alto-falantes (Realtek(R) Audio)", "Alto-falantes", "Realtek(R) Audio", true);
        var mic = new AudioDevice("rtk-mic", "Microfone (Realtek(R) Audio)", "Microfone", "Realtek(R) Audio", true);
        var line = new AudioDevice("rtk-line", "Entrada de linha (Realtek(R) Audio)", "Entrada de linha", "Realtek(R) Audio", true);
        Assert.Equal(mic, DeviceMatcher.SuggestInput(speakers, [line, mic]));
    }

    [Fact]
    public async Task TapSwitchesOutputAndInputTogether()
    {
        var audio = new TwoSidedAudio();
        var instance = new AudioDeviceInstance(new FakeContext(WidgetSize.Small), audio);
        await instance.SetFlowAsync(AudioFlow.Both);
        await instance.AddDeviceAsync(Monitor);
        await instance.AddDeviceAsync(HeadsetOut);
        await instance.SetInputAsync(0, Webcam);

        Assert.Equal(HeadsetMic.Id, instance.Entries[1].Input!.Id);

        await instance.OnTouchAsync(Tap, default);
        Assert.Equal(HeadsetOut.Id, audio.OutputDefault);
        Assert.Equal(HeadsetMic.Id, audio.InputDefault);

        await instance.OnTouchAsync(Tap, default);
        Assert.Equal(Monitor.Id, audio.OutputDefault);
        Assert.Equal(Webcam.Id, audio.InputDefault);

        await instance.OnTouchAsync(Tap, default);
        await instance.OnTouchAsync(Hold, default);
        Assert.Equal(Monitor.Id, audio.OutputDefault);
        Assert.Equal(Webcam.Id, audio.InputDefault);
    }

    [Fact]
    public async Task StepWithoutInputKeepsTheMicrophone()
    {
        var audio = new TwoSidedAudio { InputDefault = HeadsetMic.Id };
        var instance = new AudioDeviceInstance(new FakeContext(WidgetSize.Small), audio);
        await instance.SetFlowAsync(AudioFlow.Both);
        await instance.AddDeviceAsync(Monitor);
        await instance.AddDeviceAsync(HeadsetOut);
        await instance.SetInputAsync(1, null);

        await instance.OnTouchAsync(Tap, default);

        Assert.Equal(HeadsetOut.Id, audio.OutputDefault);
        Assert.Equal(HeadsetMic.Id, audio.InputDefault);
    }

    [Fact]
    public async Task InputStillSwitchesWhenOutputIsRefused()
    {
        var audio = new TwoSidedAudio { Refuse = HeadsetOut.Id };
        var instance = new AudioDeviceInstance(new FakeContext(WidgetSize.Small), audio);
        await instance.SetFlowAsync(AudioFlow.Both);
        await instance.AddDeviceAsync(Monitor);
        await instance.AddDeviceAsync(HeadsetOut);

        await instance.OnTouchAsync(Tap, default);

        Assert.Equal(Monitor.Id, audio.OutputDefault);
        Assert.Equal(HeadsetMic.Id, audio.InputDefault);
        Assert.Equal("O Windows recusou", instance.CurrentVisual().Detail);
    }

    [Fact]
    public async Task OutputListIsKeptWhenSwitchingToBothAndBack()
    {
        var audio = new TwoSidedAudio();
        var context = new FakeContext(WidgetSize.Small);
        var instance = new AudioDeviceInstance(context, audio);
        await instance.AddDeviceAsync(Monitor);
        await instance.AddDeviceAsync(HeadsetOut);

        await instance.SetFlowAsync(AudioFlow.Both);
        Assert.Equal(2, instance.Entries.Count);
        Assert.Null(instance.Entries[0].Input);
        Assert.Equal(HeadsetMic.Id, instance.Entries[1].Input!.Id);

        var reloaded = new AudioDeviceInstance(context, audio);
        await reloaded.LoadSettingsAsync(default);
        Assert.Equal(AudioFlow.Both, reloaded.Flow);
        Assert.Equal(HeadsetMic.Id, reloaded.Entries[1].Input!.Id);
        Assert.Equal(HeadsetMic, reloaded.ResolveInput(reloaded.Entries[1]));

        await reloaded.SetFlowAsync(AudioFlow.Output);
        Assert.Equal(2, reloaded.Entries.Count);
        Assert.All(reloaded.Entries, e => Assert.Null(e.Input));

        await reloaded.SetFlowAsync(AudioFlow.Input);
        Assert.Empty(reloaded.Entries);
    }

    [Fact]
    public async Task BadgeShowsBoth()
    {
        var instance = new AudioDeviceInstance(new FakeContext(WidgetSize.Small), new TwoSidedAudio());
        await instance.SetShowFlowBadgeAsync(true);
        await instance.SetFlowAsync(AudioFlow.Both);

        Assert.Equal(AudioDeviceInstance.BothBadgeColor, instance.CurrentVisual().Badge!.Color);
        Assert.Equal(AudioGlyphs.ByKey("headset")!.Glyph, instance.CurrentVisual().Badge!.Glyph);
    }
}
