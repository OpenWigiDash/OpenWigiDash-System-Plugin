using OpenWigi.Sdk;
using OpenWigiDash.SystemPlugin.Media;
using OpenWigiDash.SystemPlugin.Rendering;
using OpenWigiDash.SystemPlugin.Widgets;

namespace SystemPlugin.Tests;

public class MediaRulesTests
{
    [Theory]
    [InlineData(47, 5, +1, 50)]
    [InlineData(47, 5, -1, 45)]
    [InlineData(50, 5, +1, 55)]
    [InlineData(50, 5, -1, 45)]
    [InlineData(98, 5, +1, 100)]
    [InlineData(100, 5, +1, 100)]
    [InlineData(3, 5, -1, 0)]
    [InlineData(0, 5, -1, 0)]
    [InlineData(33, 2, +1, 34)]
    [InlineData(33, 10, -1, 30)]
    public void VolumeStepsSnapToMultiples(int percent, int step, int direction, int expected) =>
        Assert.Equal(expected, MediaRules.NextPercent(percent, step, direction));

    [Theory]
    [InlineData("Spotify.exe", "Spotify")]
    [InlineData("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify")]
    [InlineData("308046B0AF4A39CB", "Firefox")]
    [InlineData("MSEdge", "Microsoft Edge")]
    [InlineData("foo.exe", "foo")]
    [InlineData("Contoso.Player_abc123!App", "Player")]
    [InlineData("Contoso.Player_abc123!Contoso.MusicApp", "MusicApp")]
    [InlineData("", "")]
    public void NamesAppFromAumid(string appId, string expected) => Assert.Equal(expected, MediaRules.NameFromAppId(appId));

    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(187, "3:07")]
    [InlineData(3765, "1:02:45")]
    public void FormatsTime(int seconds, string expected) => Assert.Equal(expected, MediaRules.FormatTime(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void PositionWalksWhilePlayingAndStopsAtTheEnd()
    {
        var at = new DateTimeOffset(2026, 12, 22, 20, 0, 0, TimeSpan.Zero);
        var state = Playing("a.exe", "Música") with { Position = TimeSpan.FromSeconds(10), Duration = TimeSpan.FromSeconds(100), PositionAt = at };

        Assert.Equal(TimeSpan.FromSeconds(15), state.PositionNow(at.AddSeconds(5)));
        Assert.Equal(TimeSpan.FromSeconds(100), state.PositionNow(at.AddSeconds(500)));
        Assert.Equal(0.15, state.ProgressAt(at.AddSeconds(5)), 3);
        Assert.Equal(TimeSpan.FromSeconds(10), (state with { IsPlaying = false }).PositionNow(at.AddSeconds(5)));
    }

    [Fact]
    public void VolumeGlyphFollowsLevel()
    {
        Assert.Equal(MediaGlyphs.Mute, MediaGlyphs.ForVolume(new VolumeState(true, 0.5f, true)));
        Assert.Equal(MediaGlyphs.VolumeZero, MediaGlyphs.ForVolume(new VolumeState(true, 0f, false)));
        Assert.Equal(MediaGlyphs.VolumeLow, MediaGlyphs.ForVolume(new VolumeState(true, 0.2f, false)));
        Assert.Equal(MediaGlyphs.VolumeHigh, MediaGlyphs.ForVolume(new VolumeState(true, 0.9f, false)));
    }

    internal static MediaState Playing(string appId, string title, bool playing = true) =>
        new(true, appId, MediaRules.NameFromAppId(appId), title, "Artista", "", playing,
            TimeSpan.Zero, TimeSpan.FromMinutes(3), DateTimeOffset.MinValue);
}

public class MultimediaTests
{
    [Fact]
    public async Task PlayPauseGoesToChosenAppAndIconFollowsState()
    {
        var media = new FakeMedia();
        media.States["Spotify.exe"] = MediaRulesTests.Playing("Spotify.exe", "Faixa 1");
        var instance = await Create(media, new FakeVolume(), new MultimediaConfig(AppId: "Spotify.exe", AppName: "Spotify"));

        var visual = instance.CurrentVisual();
        Assert.Equal(MediaGlyphs.Pause, visual.Glyph);
        Assert.True(visual.Running);
        Assert.Equal("Faixa 1", visual.Title);

        Assert.True(await instance.RunAsync());
        Assert.Equal(("Spotify.exe", MediaAction.PlayPause), Assert.Single(media.Sent));
        Assert.Equal(MediaGlyphs.Play, instance.CurrentVisual().Glyph);
    }

    [Fact]
    public async Task MiniShowsOnlyTheIcon()
    {
        var media = new FakeMedia();
        media.States[""] = MediaRulesTests.Playing("Spotify.exe", "Faixa 1");
        var instance = await Create(media, new FakeVolume(), new MultimediaConfig(), WidgetSize.Mini);

        Assert.Null(instance.CurrentVisual().Title);
    }

    [Fact]
    public async Task FixedAppClosedIsDimmedAndRefusalShowsFailure()
    {
        var media = new FakeMedia();
        var instance = await Create(media, new FakeVolume(), new MultimediaConfig(MediaAction.Next, AppId: "vlc.exe", AppName: "VLC"));

        Assert.True(instance.CurrentVisual().Dimmed);
        Assert.False(await instance.RunAsync());
        Assert.Equal(TileStatus.Failure, instance.Status);
    }

    [Fact]
    public async Task VolumeButtonsStepAndShowLevel()
    {
        var volume = new FakeVolume { State = new VolumeState(true, 0.47f, false) };
        var up = await Create(new FakeMedia(), volume, new MultimediaConfig(MediaAction.VolumeUp));
        Assert.Equal("47%", up.CurrentVisual().Title);

        Assert.True(await up.RunAsync());
        Assert.Equal(50, volume.State.Percent);

        var down = await Create(new FakeMedia(), volume, new MultimediaConfig(MediaAction.VolumeDown, Step: 10));
        Assert.True(await down.RunAsync());
        Assert.Equal(40, volume.State.Percent);
    }

    [Fact]
    public async Task MuteTogglesAndShowsMuted()
    {
        var volume = new FakeVolume { State = new VolumeState(true, 0.3f, false) };
        var instance = await Create(new FakeMedia(), volume, new MultimediaConfig(MediaAction.Mute));

        Assert.True(await instance.RunAsync());
        Assert.True(volume.State.Muted);
        Assert.Equal("Mudo", instance.CurrentVisual().Title);
        Assert.Equal(MediaGlyphs.Mute, instance.CurrentVisual().Glyph);

        Assert.True(await instance.RunAsync());
        Assert.False(volume.State.Muted);
    }

    [Fact]
    public async Task ConfigIsSavedWithActionByName()
    {
        var context = new FakeContext(WidgetSize.Small);
        var instance = new MultimediaInstance(context, new FakeMedia(), new FakeVolume());
        await instance.SetConfigAsync(new MultimediaConfig(MediaAction.VolumeDown, Step: 2));

        Assert.Contains("\"VolumeDown\"", await context.Settings.GetAsync(MultimediaInstance.ConfigKey));
        var reloaded = new MultimediaInstance(context, new FakeMedia(), new FakeVolume());
        await reloaded.LoadSettingsAsync(CancellationToken.None);
        Assert.Equal(MediaAction.VolumeDown, reloaded.Config.Action);
        Assert.Equal(2, reloaded.Config.Step);
    }

    private static async Task<MultimediaInstance> Create(FakeMedia media, FakeVolume volume, MultimediaConfig config,
        WidgetSize? size = null)
    {
        var instance = new MultimediaInstance(new FakeContext(size ?? WidgetSize.Small), media, volume);
        await instance.SetConfigAsync(config);
        return instance;
    }
}

public class NowPlayingTests
{
    [Fact]
    public void LayoutFollowsTileShape()
    {
        Assert.Equal(NowPlayingLayout.Small, NowPlayingRenderer.LayoutFor(new FakeContext(WidgetSize.Small).PixelSize));
        Assert.Equal(NowPlayingLayout.Wide, NowPlayingRenderer.LayoutFor(new FakeContext(WidgetSize.Wide).PixelSize));
        Assert.Equal(NowPlayingLayout.Large, NowPlayingRenderer.LayoutFor(new FakeContext(WidgetSize.Large).PixelSize));
    }

    [Fact]
    public void SwipesSkipTracks()
    {
        var instance = new NowPlayingInstance(new FakeContext(WidgetSize.Wide), new FakeMedia());

        Assert.Equal(MediaAction.Next, instance.ActionFor(new TouchEvent(TouchKind.SwipeLeft, 10, 10, TimeSpan.Zero)));
        Assert.Equal(MediaAction.Previous, instance.ActionFor(new TouchEvent(TouchKind.SwipeRight, 10, 10, TimeSpan.Zero)));
        Assert.Equal(MediaAction.PlayPause, instance.ActionFor(new TouchEvent(TouchKind.Tap, 10, 130, TimeSpan.Zero)));
        Assert.Null(instance.ActionFor(new TouchEvent(TouchKind.LongPress, 10, 10, TimeSpan.Zero)));
    }

    [Fact]
    public void LargeHasThreeButtonsAtTheBottom()
    {
        var context = new FakeContext(WidgetSize.Large);
        var instance = new NowPlayingInstance(context, new FakeMedia());
        var size = context.PixelSize;
        var y = size.Height - 5;

        Assert.Equal(MediaAction.Previous, instance.ActionFor(new TouchEvent(TouchKind.Tap, 5, y, TimeSpan.Zero)));
        Assert.Equal(MediaAction.PlayPause, instance.ActionFor(new TouchEvent(TouchKind.Tap, size.Width / 2, y, TimeSpan.Zero)));
        Assert.Equal(MediaAction.Next, instance.ActionFor(new TouchEvent(TouchKind.Tap, size.Width - 5, y, TimeSpan.Zero)));
        Assert.Equal(MediaAction.PlayPause, instance.ActionFor(new TouchEvent(TouchKind.Tap, 5, 5, TimeSpan.Zero)));
    }

    [Fact]
    public async Task FollowsChosenAppAndReportsRefusal()
    {
        var media = new FakeMedia();
        media.States["Spotify.exe"] = MediaRulesTests.Playing("Spotify.exe", "Faixa 1");
        media.States[""] = MediaRulesTests.Playing("MSEdge", "Vídeo");
        var instance = new NowPlayingInstance(new FakeContext(WidgetSize.Wide), media);
        await instance.SetConfigAsync(new NowPlayingConfig("Spotify.exe", "Spotify"));

        Assert.Equal("Faixa 1", instance.State.Title);
        Assert.True(await instance.RunAsync(MediaAction.Next));
        Assert.Equal(("Spotify.exe", MediaAction.Next), Assert.Single(media.Sent));

        media.Refuse = true;
        Assert.False(await instance.RunAsync(MediaAction.Next));
        Assert.Equal(TileStatus.Failure, instance.Status);
        await instance.DisposeAsync();
    }
}

internal sealed class FakeMedia : IMediaPlatform
{
    /// <summary>Por app; a chave "" é a sessão atual.</summary>
    public Dictionary<string, MediaState> States { get; } = [];

    public List<(string, MediaAction)> Sent { get; } = [];

    public bool Refuse { get; set; }

    public IReadOnlyList<MediaSource> Sources => States.Values.Select(s => new MediaSource(s.AppId, s.AppName)).ToList();

    public event Action? Changed;

    public void EnsureStarted()
    {
    }

    public MediaState Get(string? appId) =>
        States.TryGetValue(appId ?? "", out var state) ? state
        : appId is null ? MediaState.None
        : MediaState.None with { AppId = appId, AppName = MediaRules.NameFromAppId(appId) };

    public Task<bool> SendAsync(string? appId, MediaAction action)
    {
        if (Refuse || (appId is not null && !States.ContainsKey(appId)))
            return Task.FromResult(false);
        Sent.Add((appId ?? "", action));
        if (action == MediaAction.PlayPause && States.TryGetValue(appId ?? "", out var state))
            States[appId ?? ""] = state with { IsPlaying = !state.IsPlaying };
        Changed?.Invoke();
        return Task.FromResult(true);
    }
}

internal sealed class FakeVolume : IVolumePlatform
{
    public VolumeState State { get; set; } = new(true, 0.5f, false);

    public VolumeState Volume => State;

    public event Action? Changed;

    public bool SetLevel(float level)
    {
        State = State with { Level = level, Muted = State.Muted && level <= State.Level };
        Changed?.Invoke();
        return true;
    }

    public bool SetMuted(bool muted)
    {
        State = State with { Muted = muted };
        Changed?.Invoke();
        return true;
    }
}

/// <summary>Desenho: só roda no Windows (System.Drawing).</summary>
public class MediaRenderTests
{
    public static TheoryData<int, int> Sizes()
    {
        var data = new TheoryData<int, int>();
        foreach (var size in new[] { WidgetSize.Small, WidgetSize.Wide, WidgetSize.Large })
        {
            foreach (var inset in TileFrame.InsetOptions)
            {
                var cell = size.CellSpan;
                data.Add(cell.Width - 2 * inset, cell.Height - 2 * inset);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Sizes))]
    public void NowPlayingRendersEveryStateInEverySize(int width, int height)
    {
        var size = new PixelSize(width, height);
        using var art = new System.Drawing.Bitmap(320, 180); // miniatura 16:9 de vídeo
        var now = DateTimeOffset.UtcNow;
        var playing = MediaRulesTests.Playing("Spotify.exe", "Um título comprido que não cabe numa linha só do tile") with
        {
            Position = TimeSpan.FromSeconds(40),
            PositionAt = now,
        };
        MediaState[] states =
        [
            playing,
            playing with { Art = art },
            playing with { IsPlaying = false, Art = art },
            playing with { Duration = TimeSpan.Zero, IsPlaying = false },
            MediaState.None,
            MediaState.None with { AppId = "vlc.exe", AppName = "VLC" },
        ];
        foreach (var state in states)
        {
            var frame = NowPlayingRenderer.Render(size, new WidgetTheme(), new NowPlayingVisual(state, now) { Status = TileStatus.Failure });
            Assert.Equal(size, frame.Size);
        }
    }

    [Theory]
    [InlineData(MediaAction.PlayPause)]
    [InlineData(MediaAction.VolumeUp)]
    [InlineData(MediaAction.Mute)]
    public async Task MultimediaRendersInMiniAndSmall(MediaAction action)
    {
        foreach (var size in new[] { WidgetSize.Mini, WidgetSize.Small })
        {
            var context = new FakeContext(size);
            var instance = new MultimediaInstance(context, new FakeMedia(), new FakeVolume());
            await instance.SetConfigAsync(new MultimediaConfig(action));
            var frame = await instance.RenderAsync(RenderReason.Initial, CancellationToken.None);
            Assert.Equal(context.PixelSize, frame.Size);
        }
    }
}
