using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using OpenWigiDash.SystemPlugin.Apps;
using Windows.Media.Control;

namespace OpenWigiDash.SystemPlugin.Media;

/// <summary>
/// Uma conexão só com o controle de mídia do Windows (<c>GlobalSystemMediaTransportControlsSessionManager</c>, o
/// mesmo do painel de volume e das teclas de mídia), dividida por todos os widgets. Acompanha todas as sessões, para
/// que cada tile possa seguir a atual ou um app fixo.
/// </summary>
internal sealed partial class MediaService : IMediaPlatform
{
    public static MediaService Shared { get; } = new();

    /// <summary>Capa maior que isso é reduzida: o tile maior tem menos de 300 px de altura.</summary>
    private const int MaxArtSide = 512;

    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly Dictionary<string, GlobalSystemMediaTransportControlsSession> _byApp = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<GlobalSystemMediaTransportControlsSession> _watched = [];
    private readonly Dictionary<string, (string Key, Bitmap? Art)> _art = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Name, Bitmap? Icon)> _apps = new(StringComparer.OrdinalIgnoreCase);
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private Task? _starting;
    private int _refreshPending;
    private ILogger? _logger;
    private IReadOnlyDictionary<string, MediaState> _states = new Dictionary<string, MediaState>(StringComparer.OrdinalIgnoreCase);
    private string? _currentId;

    public event Action? Changed;

    public IReadOnlyList<MediaSource> Sources { get; private set; } = [];

    public void UseLogger(ILoggerFactory factory) => _logger ??= factory.CreateLogger("OpenWigiDash.System.Media");

    public void EnsureStarted()
    {
        lock (_lock)
            _starting ??= StartAsync();
    }

    public MediaState Get(string? appId)
    {
        EnsureStarted();
        var states = _states;
        var id = string.IsNullOrEmpty(appId) ? _currentId : appId;
        if (id is not null && states.TryGetValue(id, out var state))
            return state;
        if (string.IsNullOrEmpty(appId))
            return MediaState.None;
        // App escolhido sem sessão agora: o tile ainda mostra o nome dele.
        return MediaState.None with { AppId = appId, AppName = NameOf(appId) };
    }

    private async Task StartAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.SessionsChanged += (_, _) => QueueRefresh();
            _manager.CurrentSessionChanged += (_, _) => QueueRefresh();
            await RefreshAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Não deu para abrir o controle de mídia do Windows.");
            lock (_lock)
                _starting = null; // tenta de novo no próximo pedido
        }
    }

    private void OnSessionEvent(GlobalSystemMediaTransportControlsSession sender, object args) => QueueRefresh();

    /// <summary>Junta rajadas de avisos (troca de faixa manda três ou quatro seguidos) numa leitura só.</summary>
    private void QueueRefresh()
    {
        if (Interlocked.Exchange(ref _refreshPending, 1) == 1)
            return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(150).ConfigureAwait(false);
            Interlocked.Exchange(ref _refreshPending, 0);
            await RefreshAsync().ConfigureAwait(false);
        });
    }

    private async Task RefreshAsync()
    {
        if (_manager is not { } manager)
            return;
        await _refreshGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var sessions = manager.GetSessions().ToList();
            var current = manager.GetCurrentSession();
            Watch(sessions);

            var states = new Dictionary<string, MediaState>(StringComparer.OrdinalIgnoreCase);
            var chosen = new Dictionary<string, GlobalSystemMediaTransportControlsSession>(StringComparer.OrdinalIgnoreCase);
            foreach (var session in sessions)
            {
                var appId = session.SourceAppUserModelId ?? "";
                if (appId.Length == 0)
                    continue;
                MediaState state;
                try
                {
                    state = await ReadAsync(session, appId).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger?.LogDebug(ex, "Falha ao ler a mídia de {App}.", appId);
                    continue;
                }
                // Um app com várias sessões (abas do navegador): vale a que está tocando, ou a primeira.
                if (states.TryGetValue(appId, out var existing) && (existing.IsPlaying || !state.IsPlaying))
                    continue;
                states[appId] = state;
                chosen[appId] = session;
            }

            var currentId = current?.SourceAppUserModelId;
            if (string.IsNullOrEmpty(currentId) || !states.ContainsKey(currentId))
                currentId = states.Values.FirstOrDefault(s => s.IsPlaying)?.AppId ?? states.Keys.FirstOrDefault();

            lock (_lock)
            {
                _byApp.Clear();
                foreach (var (id, session) in chosen)
                    _byApp[id] = session;
                if (current?.SourceAppUserModelId is { Length: > 0 } cid && states.ContainsKey(cid))
                    _byApp[cid] = current; // a atual manda, mesmo que outra aba do mesmo app toque
            }
            _states = states;
            _currentId = currentId;
            Sources = states.Values.Select(s => new MediaSource(s.AppId, s.AppName)).OrderBy(s => s.Name).ToList();
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Falha ao ler as sessões de mídia.");
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private void Watch(List<GlobalSystemMediaTransportControlsSession> sessions)
    {
        lock (_lock)
        {
            foreach (var gone in _watched.Where(w => !sessions.Contains(w)).ToList())
            {
                gone.MediaPropertiesChanged -= OnSessionEvent;
                gone.PlaybackInfoChanged -= OnSessionEvent;
                gone.TimelinePropertiesChanged -= OnSessionEvent;
                _watched.Remove(gone);
            }
            foreach (var session in sessions.Where(s => _watched.Add(s)))
            {
                session.MediaPropertiesChanged += OnSessionEvent;
                session.PlaybackInfoChanged += OnSessionEvent;
                session.TimelinePropertiesChanged += OnSessionEvent;
            }
        }
    }

    private async Task<MediaState> ReadAsync(GlobalSystemMediaTransportControlsSession session, string appId)
    {
        var props = await session.TryGetMediaPropertiesAsync();
        var playback = session.GetPlaybackInfo();
        var timeline = session.GetTimelineProperties();
        var (name, icon) = await AppAsync(appId).ConfigureAwait(false);

        var title = props?.Title ?? "";
        var artist = props?.Artist ?? "";
        if (string.IsNullOrEmpty(artist))
            artist = props?.AlbumArtist ?? "";
        var album = props?.AlbumTitle ?? "";

        Bitmap? art;
        var key = $"{title}|{artist}|{album}";
        lock (_lock)
            art = _art.TryGetValue(appId, out var cached) && cached.Key == key ? cached.Art : null;
        if (art is null)
        {
            art = await ReadArtAsync(props).ConfigureAwait(false);
            // A capa às vezes chega depois do título: sem capa, tenta de novo no próximo aviso.
            if (art is not null)
            {
                lock (_lock)
                    _art[appId] = (key, art);
            }
        }

        var duration = timeline.EndTime - timeline.StartTime;
        var controls = playback.Controls;
        return new MediaState(
            HasSession: true,
            AppId: appId,
            AppName: name,
            Title: title,
            Artist: artist,
            Album: album,
            IsPlaying: playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
            Position: timeline.Position - timeline.StartTime,
            Duration: duration > TimeSpan.Zero ? duration : TimeSpan.Zero,
            PositionAt: timeline.LastUpdatedTime)
        {
            Art = art,
            AppIcon = icon,
            CanPlayPause = controls.IsPlayPauseToggleEnabled || controls.IsPlayEnabled || controls.IsPauseEnabled,
            CanNext = controls.IsNextEnabled,
            CanPrevious = controls.IsPreviousEnabled,
        };
    }

    private async Task<Bitmap?> ReadArtAsync(GlobalSystemMediaTransportControlsSessionMediaProperties? props)
    {
        if (props?.Thumbnail is not { } thumbnail)
            return null;
        try
        {
            using var winStream = await thumbnail.OpenReadAsync();
            using var stream = winStream.AsStreamForRead();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory).ConfigureAwait(false);
            memory.Position = 0;
            using var decoded = new Bitmap(memory);
            var scale = Math.Min(1f, (float)MaxArtSide / Math.Max(decoded.Width, decoded.Height));
            var width = Math.Max(1, (int)(decoded.Width * scale));
            var height = Math.Max(1, (int)(decoded.Height * scale));
            // Cópia própria em 32 bpp: o bitmap decodificado fica preso ao stream.
            var copy = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(copy);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(decoded, 0, 0, width, height);
            return copy;
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Capa ilegível.");
            return null;
        }
    }

    private string NameOf(string appId)
    {
        lock (_lock)
            return _apps.TryGetValue(appId, out var app) ? app.Name : MediaRules.NameFromAppId(appId);
    }

    /// <summary>
    /// Nome e ícone do app, lidos uma vez: pelo Iniciar quando o AUMID é de um app de lá (Store, Spotify, Discord),
    /// pelo exe do processo quando o Windows só dá o nome do exe (<c>vlc.exe</c>).
    /// </summary>
    private async Task<(string Name, Bitmap? Icon)> AppAsync(string appId)
    {
        lock (_lock)
        {
            if (_apps.TryGetValue(appId, out var cached))
                return cached;
        }
        var name = MediaRules.NameFromAppId(appId);
        Bitmap? icon = null;
        try
        {
            var apps = await AppCatalog.GetListAsync().ConfigureAwait(false);
            var choice = apps.FirstOrDefault(a => string.Equals(a.Id, appId, StringComparison.OrdinalIgnoreCase));
            if (choice is not null)
            {
                name = choice.Name;
                icon = await AppIcons.LoadAsync(choice.Id).ConfigureAwait(false);
            }
            else if (ExePath(appId) is { } exe)
            {
                var description = FileVersionInfo.GetVersionInfo(exe).FileDescription;
                if (!string.IsNullOrWhiteSpace(description) && !KnownName(appId))
                    name = description.Trim();
                icon = await AppIcons.LoadFileIconAsync(exe).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Sem nome ou ícone para {App}.", appId);
        }
        lock (_lock)
            _apps[appId] = (name, icon);
        return (name, icon);
    }

    private static bool KnownName(string appId) => MediaRules.NameFromAppId(appId) != Path.GetFileNameWithoutExtension(appId);

    /// <summary>Caminho do exe de um processo aberto, quando o AUMID é só o nome do exe.</summary>
    private static string? ExePath(string appId)
    {
        if (!appId.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return null;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(appId)))
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName is { } path)
                        return path;
                }
                catch (Exception)
                {
                    // Processo de outro usuário ou elevado: tenta o próximo.
                }
            }
        }
        return null;
    }

    public async Task<bool> SendAsync(string? appId, MediaAction action)
    {
        if (action.IsVolume())
            return false;
        EnsureStarted();
        Task? starting;
        lock (_lock)
            starting = _starting;
        if (starting is not null)
            await starting.ConfigureAwait(false);

        GlobalSystemMediaTransportControlsSession? session;
        lock (_lock)
        {
            var id = string.IsNullOrEmpty(appId) ? _currentId : appId;
            session = id is not null && _byApp.TryGetValue(id, out var found) ? found : null;
        }
        if (session is null)
        {
            // Sem sessão: a tecla de mídia ainda chega a players que não usam o controle do Windows.
            if (!string.IsNullOrEmpty(appId))
                return false;
            return SendMediaKey(action);
        }
        try
        {
            var ok = action switch
            {
                MediaAction.PlayPause => await session.TryTogglePlayPauseAsync(),
                MediaAction.Next => await session.TrySkipNextAsync(),
                MediaAction.Previous => await session.TrySkipPreviousAsync(),
                // Muitos players não têm "parar": aí pausa.
                MediaAction.Stop => await session.TryStopAsync() || await session.TryPauseAsync(),
                _ => false,
            };
            QueueRefresh();
            return ok;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "O player recusou {Action}.", action);
            return false;
        }
    }

    private const byte VK_MEDIA_NEXT_TRACK = 0xB0;
    private const byte VK_MEDIA_PREV_TRACK = 0xB1;
    private const byte VK_MEDIA_STOP = 0xB2;
    private const byte VK_MEDIA_PLAY_PAUSE = 0xB3;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x1;
    private const uint KEYEVENTF_KEYUP = 0x2;

    private static bool SendMediaKey(MediaAction action)
    {
        byte? key = action switch
        {
            MediaAction.PlayPause => VK_MEDIA_PLAY_PAUSE,
            MediaAction.Next => VK_MEDIA_NEXT_TRACK,
            MediaAction.Previous => VK_MEDIA_PREV_TRACK,
            MediaAction.Stop => VK_MEDIA_STOP,
            _ => null,
        };
        if (key is not { } vk)
            return false;
        keybd_event(vk, 0, KEYEVENTF_EXTENDEDKEY, UIntPtr.Zero);
        keybd_event(vk, 0, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP, UIntPtr.Zero);
        return true;
    }

    [LibraryImport("user32.dll")]
    private static partial void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
}
