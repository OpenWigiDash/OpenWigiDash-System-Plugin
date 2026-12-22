using System.Drawing;
using System.Text.Json.Serialization;

namespace OpenWigiDash.SystemPlugin.Media;

/// <summary>O que o botão Multimedia faz, como as ações do "Multimedia" do Stream Deck.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MediaAction>))]
public enum MediaAction
{
    PlayPause,
    Next,
    Previous,
    Stop,
    VolumeUp,
    VolumeDown,
    Mute,
}

/// <summary>Glifos da Segoe Fluent Icons / Segoe MDL2 Assets para mídia e volume.</summary>
public static class MediaGlyphs
{
    public const string Play = "\uE768";
    public const string Pause = "\uE769";
    public const string Stop = "\uE71A";
    public const string Previous = "\uE892";
    public const string Next = "\uE893";
    public const string Volume = "\uE767";
    public const string VolumeLow = "\uE993";
    public const string VolumeMid = "\uE994";
    public const string VolumeHigh = "\uE995";
    public const string VolumeZero = "\uE992";
    public const string Mute = "\uE74F";
    public const string Music = "\uE8D6";

    /// <summary>Alto-falante com as ondas do nível atual, como o ícone de volume da barra de tarefas.</summary>
    public static string ForVolume(VolumeState volume) => volume switch
    {
        { Muted: true } => Mute,
        { Percent: 0 } => VolumeZero,
        { Percent: < 34 } => VolumeLow,
        { Percent: < 67 } => VolumeMid,
        _ => VolumeHigh,
    };
}

/// <summary>Um app que tem (ou teve) mídia no controle do Windows.</summary>
/// <param name="AppId">AUMID que o Windows dá à sessão (ex.: <c>Spotify.exe</c>, <c>MSEdge</c>, <c>Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic</c>).</param>
public sealed record MediaSource(string AppId, string Name);

/// <summary>O que um app está tocando, como os widgets desenham.</summary>
/// <param name="HasSession">Há uma sessão de mídia (do app escolhido, ou qualquer uma).</param>
/// <param name="AppId">App da sessão; vazio sem sessão.</param>
/// <param name="AppName">Nome do app para mostrar (ex.: "Spotify", "Microsoft Edge").</param>
/// <param name="PositionAt">Quando o app informou <paramref name="Position"/>; a posição anda sozinha a partir daí.</param>
public sealed record MediaState(
    bool HasSession,
    string AppId,
    string AppName,
    string Title,
    string Artist,
    string Album,
    bool IsPlaying,
    TimeSpan Position,
    TimeSpan Duration,
    DateTimeOffset PositionAt)
{
    public static MediaState None { get; } = new(false, "", "", "", "", "", false, TimeSpan.Zero, TimeSpan.Zero, DateTimeOffset.MinValue);

    /// <summary>Capa do álbum ou miniatura do vídeo, se o app manda.</summary>
    public Bitmap? Art { get; init; }

    /// <summary>Ícone do app, para quando não há capa.</summary>
    public Bitmap? AppIcon { get; init; }

    public bool CanPlayPause { get; init; } = true;
    public bool CanNext { get; init; } = true;
    public bool CanPrevious { get; init; } = true;

    /// <summary>Tem barra de progresso (vídeo ao vivo e alguns players não informam duração).</summary>
    public bool HasTimeline => Duration > TimeSpan.Zero;

    /// <summary>Posição agora, andando sozinha enquanto toca.</summary>
    public TimeSpan PositionNow(DateTimeOffset now)
    {
        var position = IsPlaying && PositionAt != DateTimeOffset.MinValue ? Position + (now - PositionAt) : Position;
        if (position < TimeSpan.Zero)
            position = TimeSpan.Zero;
        return HasTimeline && position > Duration ? Duration : position;
    }

    /// <summary>De 0 a 1, para a barra; 0 sem duração.</summary>
    public double ProgressAt(DateTimeOffset now) =>
        HasTimeline ? Math.Clamp(PositionNow(now).TotalSeconds / Duration.TotalSeconds, 0, 1) : 0;
}

/// <summary>Volume da saída padrão do Windows.</summary>
/// <param name="Level">De 0 a 1, como o controle de volume da barra de tarefas.</param>
public readonly record struct VolumeState(bool Available, float Level, bool Muted)
{
    public static VolumeState Unavailable { get; } = new(false, 0, false);

    public int Percent => (int)Math.Round(Level * 100);
}

/// <summary>Mídia do Windows (a mesma das teclas de mídia). Os testes trocam por um falso.</summary>
public interface IMediaPlatform
{
    /// <summary>Liga a escuta na primeira chamada. Pode chamar várias vezes.</summary>
    void EnsureStarted();

    /// <summary>O que <paramref name="appId"/> está tocando; <c>null</c> = a sessão que o Windows considera atual.</summary>
    MediaState Get(string? appId);

    /// <summary>Apps com sessão de mídia aberta agora.</summary>
    IReadOnlyList<MediaSource> Sources { get; }

    /// <summary>
    /// Tocar/pausar, próxima, anterior ou parar no app (ou na sessão atual). Sem sessão e sem app escolhido, manda a
    /// tecla de mídia, como um teclado multimídia. Ações de volume não passam por aqui.
    /// </summary>
    Task<bool> SendAsync(string? appId, MediaAction action);

    event Action? Changed;
}

/// <summary>Volume da saída padrão. Os testes trocam por um falso.</summary>
public interface IVolumePlatform
{
    VolumeState Volume { get; }

    bool SetLevel(float level);

    bool SetMuted(bool muted);

    /// <summary>Volume, mudo ou a saída padrão mudaram (inclusive por fora do widget).</summary>
    event Action? Changed;
}

/// <summary>Regras sem Windows, para os testes.</summary>
public static class MediaRules
{
    public static bool IsVolume(this MediaAction action) =>
        action is MediaAction.VolumeUp or MediaAction.VolumeDown or MediaAction.Mute;

    /// <summary>Nome da ação na tela de configurações.</summary>
    public static string Label(this MediaAction action) => action switch
    {
        MediaAction.PlayPause => "Tocar / pausar",
        MediaAction.Next => "Próxima faixa",
        MediaAction.Previous => "Faixa anterior",
        MediaAction.Stop => "Parar",
        MediaAction.VolumeUp => "Aumentar o volume",
        MediaAction.VolumeDown => "Diminuir o volume",
        MediaAction.Mute => "Mudo (liga e desliga)",
        _ => action.ToString(),
    };

    /// <summary>
    /// Próximo volume em múltiplos do passo: de 47% com passo 5, sobe para 50% e desce para 45%, como as teclas de
    /// volume fazem com o passo delas.
    /// </summary>
    public static int NextPercent(int percent, int step, int direction)
    {
        step = Math.Clamp(step, 1, 50);
        percent = Math.Clamp(percent, 0, 100);
        var next = direction > 0
            ? percent / step * step + step
            : (percent + step - 1) / step * step - step;
        return Math.Clamp(next, 0, 100);
    }

    /// <summary>"3:07" ou "1:02:45".</summary>
    public static string FormatTime(TimeSpan time)
    {
        if (time < TimeSpan.Zero)
            time = TimeSpan.Zero;
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{(int)time.TotalMinutes}:{time.Seconds:00}";
    }

    private static readonly Dictionary<string, string> KnownApps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["308046B0AF4A39CB"] = "Firefox",
        ["MSEdge"] = "Microsoft Edge",
        ["Chrome"] = "Google Chrome",
        ["Brave"] = "Brave",
        ["Opera"] = "Opera",
        ["Spotify.exe"] = "Spotify",
        ["SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"] = "Spotify",
        ["Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic"] = "Media Player",
        ["Microsoft.ZuneVideo_8wekyb3d8bbwe!Microsoft.ZuneVideo"] = "Filmes e TV",
        ["AppleInc.AppleMusicWin_nzyj5cx40ttqa!App"] = "Apple Music",
        ["vlc.exe"] = "VLC",
        ["foobar2000.exe"] = "foobar2000",
        ["AIMP.exe"] = "AIMP",
        ["MusicBee.exe"] = "MusicBee",
        ["Discord"] = "Discord",
        ["com.squirrel.Discord.Discord"] = "Discord",
    };

    /// <summary>
    /// Nome razoável só pelo AUMID, para quando nem o Iniciar nem o processo dizem um nome melhor.
    /// <c>Foo.exe</c> vira "Foo"; <c>Empresa.App_hash!Id</c> vira o Id (ou "App" do pacote).
    /// </summary>
    public static string NameFromAppId(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
            return "";
        if (KnownApps.TryGetValue(appId, out var known))
            return known;
        var id = appId.Trim();
        if (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return Path.GetFileNameWithoutExtension(id);
        var bang = id.IndexOf('!');
        if (bang >= 0)
        {
            var entry = id[(bang + 1)..];
            if (entry.Length > 0 && !entry.Equals("App", StringComparison.OrdinalIgnoreCase))
                return LastSegment(entry);
            var family = id[..bang];
            var underscore = family.IndexOf('_');
            return LastSegment(underscore > 0 ? family[..underscore] : family);
        }
        // Caminho de exe ou id do Iniciar com pasta conhecida.
        if (id.Contains('\\'))
            return Path.GetFileNameWithoutExtension(id);
        return id;
    }

    private static string LastSegment(string text)
    {
        var dot = text.LastIndexOf('.');
        return dot >= 0 && dot < text.Length - 1 ? text[(dot + 1)..] : text;
    }
}
