using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using OpenWigi.Sdk;
using OpenWigiDash.SystemPlugin.Media;

namespace OpenWigiDash.SystemPlugin.Rendering;

/// <summary>O que o tile do Now Playing mostra.</summary>
/// <param name="Now">Hora do desenho, para a posição andar sozinha entre os avisos do player.</param>
public sealed record NowPlayingVisual(MediaState State, DateTimeOffset Now)
{
    public Color? Background { get; init; }
    public bool ShowApp { get; init; } = true;
    public TileStatus Status { get; init; }
}

/// <summary>Desenho conforme o formato do tile.</summary>
public enum NowPlayingLayout
{
    /// <summary>Small (2x2): capa ocupando o tile, título e artista por cima, barra fina embaixo.</summary>
    Small,
    /// <summary>Wide (4x2): capa à esquerda; app, título, artista e progresso com tempos à direita.</summary>
    Wide,
    /// <summary>Large (4x4): capa e textos em cima, progresso no meio, botões anterior/tocar/próxima embaixo.</summary>
    Large,
}

/// <summary>Desenha o Now Playing: fundo escuro, capa com cantos arredondados e texto branco, no estilo dos tiles do System.</summary>
public static class NowPlayingRenderer
{
    public static readonly Color DefaultBackground = Color.FromArgb(18, 18, 18);
    private static readonly Color Muted = Color.FromArgb(170, 170, 170);
    private static readonly Color Track = Color.FromArgb(70, 255, 255, 255);
    private static readonly Color Plate = Color.FromArgb(40, 40, 40);

    public static NowPlayingLayout LayoutFor(PixelSize size) =>
        size.Width >= size.Height * 1.8 ? NowPlayingLayout.Wide
        : size.Height >= 200 ? NowPlayingLayout.Large
        : NowPlayingLayout.Small;

    /// <summary>Faixa dos botões no Large (o toque usa a mesma conta).</summary>
    public static RectangleF ButtonRow(PixelSize size)
    {
        var height = size.Height * 0.26f;
        return new RectangleF(0, size.Height - height, size.Width, height);
    }

    public static WidgetFrame Render(PixelSize size, WidgetTheme theme, NowPlayingVisual visual)
    {
        using var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(visual.Background ?? DefaultBackground);

            switch (LayoutFor(size))
            {
                case NowPlayingLayout.Small:
                    DrawSmall(g, size, theme, visual);
                    break;
                case NowPlayingLayout.Wide:
                    DrawWide(g, size, theme, visual);
                    break;
                default:
                    DrawLarge(g, size, theme, visual);
                    break;
            }

            if (visual.Status == TileStatus.Failure)
            {
                using var border = new Pen(TileRenderer.FailureColor, Math.Max(3f, Math.Min(size.Width, size.Height) * 0.04f))
                {
                    Alignment = PenAlignment.Inset,
                };
                g.DrawRectangle(border, 0, 0, size.Width - 1, size.Height - 1);
            }
        }
        return TileRenderer.ToFrame(bitmap);
    }

    private static void DrawSmall(Graphics g, PixelSize size, WidgetTheme theme, NowPlayingVisual v)
    {
        var state = v.State;
        var full = new RectangleF(0, 0, size.Width, size.Height);
        if (!state.HasSession)
        {
            DrawEmpty(g, full, theme, state);
            return;
        }

        if (state.Art is { } art)
        {
            DrawCover(g, art, full, dim: !state.IsPlaying);
            // Escurece de baixo para cima para o texto ler sobre qualquer capa.
            var fade = new RectangleF(0, size.Height * 0.35f, size.Width, size.Height * 0.65f + 1);
            using var gradient = new LinearGradientBrush(fade, Color.FromArgb(0, 0, 0, 0), Color.FromArgb(220, 0, 0, 0), 90f);
            g.FillRectangle(gradient, fade);
        }
        else
            DrawPlaceholder(g, state, new RectangleF(0, 0, size.Width, size.Height * 0.62f), plate: false, dim: !state.IsPlaying);

        if (!state.IsPlaying)
            DrawPausedMark(g, new RectangleF(0, 0, size.Width, size.Height * 0.62f));

        var pad = Math.Max(5f, size.Height * 0.06f);
        var barHeight = Math.Max(3f, size.Height * 0.025f);
        var artistSize = Math.Max(10f, size.Height * 0.10f);
        var titleSize = Math.Max(11f, size.Height * 0.125f);
        var artistTop = size.Height - pad - barHeight - artistSize * 1.35f;
        var titleTop = artistTop - titleSize * 1.3f;
        var white = TileRenderer.ToColor(theme.PrimaryForeground);
        DrawText(g, state.Title.Length > 0 ? state.Title : state.AppName, theme.SecondaryFontFamily, titleSize, FontStyle.Bold, white,
            new RectangleF(pad, titleTop, size.Width - 2 * pad, titleSize * 1.4f));
        DrawText(g, state.Artist.Length > 0 ? state.Artist : state.AppName, theme.PrimaryFontFamily, artistSize, FontStyle.Regular, Muted,
            new RectangleF(pad, artistTop, size.Width - 2 * pad, artistSize * 1.4f));

        if (state.HasTimeline)
            DrawBar(g, new RectangleF(0, size.Height - barHeight, size.Width, barHeight), state.ProgressAt(v.Now), white, rounded: false);
    }

    private static void DrawWide(Graphics g, PixelSize size, WidgetTheme theme, NowPlayingVisual v)
    {
        var state = v.State;
        var pad = Math.Max(6f, size.Height * 0.07f);
        var artSide = size.Height - 2 * pad;
        var artRect = new RectangleF(pad, pad, artSide, artSide);
        if (!state.HasSession)
        {
            DrawEmpty(g, new RectangleF(0, 0, size.Width, size.Height), theme, state);
            return;
        }
        DrawArtBox(g, state, artRect);

        var x = artRect.Right + pad * 1.6f;
        var width = size.Width - x - pad * 1.4f;
        var text = new RectangleF(x, pad, width, artSide);
        DrawTextBlock(g, theme, v, text, titleLines: 1);
    }

    private static void DrawLarge(Graphics g, PixelSize size, WidgetTheme theme, NowPlayingVisual v)
    {
        var state = v.State;
        var buttons = ButtonRow(size);
        if (!state.HasSession)
        {
            DrawEmpty(g, new RectangleF(0, 0, size.Width, buttons.Top), theme, state);
            DrawButtons(g, theme, buttons, state, enabled: false);
            return;
        }
        var pad = Math.Max(8f, size.Width * 0.035f);
        var artSide = Math.Min(buttons.Top - 2 * pad, size.Width * 0.45f);
        var artRect = new RectangleF(pad, pad, artSide, artSide);
        DrawArtBox(g, state, artRect);

        var x = artRect.Right + pad * 1.4f;
        DrawTextBlock(g, theme, v, new RectangleF(x, pad, size.Width - x - pad, artSide), titleLines: 2);
        DrawButtons(g, theme, buttons, state, enabled: true);
    }

    /// <summary>App (pequeno, cinza), título, artista e, embaixo, a barra com tempo decorrido e total.</summary>
    private static void DrawTextBlock(Graphics g, WidgetTheme theme, NowPlayingVisual v, RectangleF box, int titleLines)
    {
        var state = v.State;
        var white = TileRenderer.ToColor(theme.PrimaryForeground);
        var unit = Math.Min(box.Height, 150f);
        var appSize = Math.Max(9f, unit * 0.105f);
        var titleSize = Math.Max(12f, unit * 0.16f);
        var artistSize = Math.Max(10f, unit * 0.125f);
        var timeSize = Math.Max(9f, unit * 0.10f);

        var y = box.Top;
        if (v.ShowApp && state.AppName.Length > 0)
        {
            DrawText(g, state.AppName.ToUpperInvariant(), theme.PrimaryFontFamily, appSize, FontStyle.Bold, Muted,
                new RectangleF(box.X, y, box.Width, appSize * 1.4f));
            y += appSize * 1.55f;
        }
        var title = state.Title.Length > 0 ? state.Title : state.AppName;
        var titleHeight = titleSize * 1.3f * titleLines;
        DrawText(g, title, theme.SecondaryFontFamily, titleSize, FontStyle.Bold, white,
            new RectangleF(box.X, y, box.Width, titleHeight + 2), wrap: titleLines > 1);
        y += titleLines > 1 ? MeasureLines(g, title, theme.SecondaryFontFamily, titleSize, box.Width, titleLines) * titleSize * 1.3f : titleHeight;
        y += titleSize * 0.15f;
        if (state.Artist.Length > 0)
            DrawText(g, state.Artist, theme.PrimaryFontFamily, artistSize, FontStyle.Regular, Muted,
                new RectangleF(box.X, y, box.Width, artistSize * 1.4f));

        // Barra e tempos presos ao pé do bloco.
        var barHeight = Math.Max(4f, unit * 0.035f);
        if (state.HasTimeline)
        {
            var timesTop = box.Bottom - timeSize * 1.3f;
            var barTop = timesTop - barHeight - timeSize * 0.45f;
            DrawBar(g, new RectangleF(box.X, barTop, box.Width, barHeight), state.ProgressAt(v.Now), white, rounded: true);
            var times = new RectangleF(box.X, timesTop, box.Width, timeSize * 1.4f);
            DrawText(g, MediaRules.FormatTime(state.PositionNow(v.Now)), theme.PrimaryFontFamily, timeSize, FontStyle.Regular, Muted, times);
            DrawText(g, MediaRules.FormatTime(state.Duration), theme.PrimaryFontFamily, timeSize, FontStyle.Regular, Muted, times,
                align: StringAlignment.Far);
        }
        else if (!state.IsPlaying)
            DrawText(g, "Pausado", theme.PrimaryFontFamily, timeSize, FontStyle.Regular, Muted,
                new RectangleF(box.X, box.Bottom - timeSize * 1.3f, box.Width, timeSize * 1.4f));
    }

    private static int MeasureLines(Graphics g, string text, string fontFamily, float size, float width, int max)
    {
        using var family = TileRenderer.ResolveFamily(fontFamily);
        using var font = new Font(family, size, FontStyle.Bold, GraphicsUnit.Pixel);
        var measured = g.MeasureString(text, font, (int)Math.Max(1, width));
        return Math.Clamp((int)Math.Round(measured.Height / (font.GetHeight(g))), 1, max);
    }

    /// <summary>Capa com cantos arredondados; sem capa, o ícone do app numa placa; pausado, a capa apagada com o "play".</summary>
    private static void DrawArtBox(Graphics g, MediaState state, RectangleF rect)
    {
        var radius = rect.Width * 0.08f;
        using var shape = TileRenderer.RoundedRect(rect, radius);
        var clip = g.Clip;
        g.SetClip(shape);
        if (state.Art is { } art)
            DrawCover(g, art, rect, dim: !state.IsPlaying);
        else
            DrawPlaceholder(g, state, rect, plate: true, dim: !state.IsPlaying);
        g.Clip = clip;
        if (!state.IsPlaying)
            DrawPausedMark(g, rect);
    }

    private static void DrawPlaceholder(Graphics g, MediaState state, RectangleF rect, bool plate, bool dim)
    {
        if (plate)
        {
            using var fill = new SolidBrush(Plate);
            g.FillRectangle(fill, rect);
        }
        var side = Math.Min(rect.Width, rect.Height) * 0.55f;
        var inner = new RectangleF(rect.X + (rect.Width - side) / 2, rect.Y + (rect.Height - side) / 2, side, side);
        if (state.AppIcon is { } icon)
        {
            lock (icon)
            {
                using var attributes = Dimmed(dim);
                g.DrawImage(icon, [new PointF(inner.Left, inner.Top), new PointF(inner.Right, inner.Top), new PointF(inner.Left, inner.Bottom)],
                    new RectangleF(0, 0, icon.Width, icon.Height), GraphicsUnit.Pixel, attributes);
            }
        }
        else
        {
            using var brush = new SolidBrush(Color.FromArgb(dim ? 110 : 200, 255, 255, 255));
            TileRenderer.FillGlyph(g, MediaGlyphs.Music, rect, side * 0.8f, brush);
        }
    }

    /// <summary>Corta a imagem para cobrir <paramref name="rect"/> sem distorcer (miniatura 16:9 de vídeo vira quadrada).</summary>
    private static void DrawCover(Graphics g, Bitmap art, RectangleF rect, bool dim)
    {
        lock (art)
        {
            var scale = Math.Max(rect.Width / art.Width, rect.Height / art.Height);
            var w = rect.Width / scale;
            var h = rect.Height / scale;
            var source = new RectangleF((art.Width - w) / 2, (art.Height - h) / 2, w, h);
            using var attributes = Dimmed(dim);
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(art, [new PointF(rect.Left, rect.Top), new PointF(rect.Right, rect.Top), new PointF(rect.Left, rect.Bottom)],
                source, GraphicsUnit.Pixel, attributes);
        }
    }

    private static ImageAttributes Dimmed(bool dim)
    {
        var attributes = new ImageAttributes();
        if (dim)
            attributes.SetColorMatrix(new ColorMatrix { Matrix00 = 0.45f, Matrix11 = 0.45f, Matrix22 = 0.45f });
        return attributes;
    }

    /// <summary>Círculo escuro com o "play" no meio: está pausado e o toque volta a tocar.</summary>
    private static void DrawPausedMark(Graphics g, RectangleF area)
    {
        var d = Math.Min(area.Width, area.Height) * 0.42f;
        var circle = new RectangleF(area.X + (area.Width - d) / 2, area.Y + (area.Height - d) / 2, d, d);
        using (var fill = new SolidBrush(Color.FromArgb(170, 0, 0, 0)))
            g.FillEllipse(fill, circle);
        // O triângulo do play parece deslocado no centro exato: empurra um pouco para a direita.
        var glyph = RectangleF.Inflate(circle, -d * 0.05f, -d * 0.05f);
        glyph.Offset(d * 0.04f, 0);
        TileRenderer.FillGlyph(g, MediaGlyphs.Play, glyph, d * 0.42f, Brushes.White);
    }

    private static void DrawEmpty(Graphics g, RectangleF area, WidgetTheme theme, MediaState state)
    {
        var side = Math.Min(area.Width, area.Height);
        var glyphBox = new RectangleF(area.X, area.Y + side * 0.08f, area.Width, area.Height * 0.62f);
        using (var brush = new SolidBrush(Color.FromArgb(110, 255, 255, 255)))
            TileRenderer.FillGlyph(g, MediaGlyphs.Music, glyphBox, side * 0.34f, brush);
        var text = state.AppName.Length > 0 ? $"{state.AppName} fechado" : "Nada tocando";
        var size = Math.Max(10f, side * 0.11f);
        DrawText(g, text, theme.SecondaryFontFamily, size, FontStyle.Bold, Muted,
            new RectangleF(area.X + 4, area.Bottom - side * 0.12f - size * 1.4f, area.Width - 8, size * 1.4f), align: StringAlignment.Center);
    }

    private static void DrawBar(Graphics g, RectangleF rect, double progress, Color color, bool rounded)
    {
        using var back = new SolidBrush(Track);
        using var fore = new SolidBrush(color);
        var done = new RectangleF(rect.X, rect.Y, (float)(rect.Width * progress), rect.Height);
        if (!rounded)
        {
            g.FillRectangle(back, rect);
            g.FillRectangle(fore, done);
            return;
        }
        var radius = rect.Height / 2f;
        using (var shape = TileRenderer.RoundedRect(rect, radius))
            g.FillPath(back, shape);
        if (done.Width >= rect.Height)
        {
            using var shape = TileRenderer.RoundedRect(done, radius);
            g.FillPath(fore, shape);
        }
    }

    private static void DrawButtons(Graphics g, WidgetTheme theme, RectangleF row, MediaState state, bool enabled)
    {
        using (var line = new Pen(Color.FromArgb(40, 255, 255, 255), 1f))
            g.DrawLine(line, row.Left + row.Width * 0.04f, row.Top, row.Right - row.Width * 0.04f, row.Top);
        var white = TileRenderer.ToColor(theme.PrimaryForeground);
        var third = row.Width / 3f;
        var glyph = row.Height * 0.42f;
        (string Glyph, bool On)[] buttons =
        [
            (MediaGlyphs.Previous, enabled && state.CanPrevious),
            (state.IsPlaying ? MediaGlyphs.Pause : MediaGlyphs.Play, enabled && state.CanPlayPause),
            (MediaGlyphs.Next, enabled && state.CanNext),
        ];
        for (var i = 0; i < buttons.Length; i++)
        {
            var cell = new RectangleF(row.X + i * third, row.Y, third, row.Height);
            using var brush = new SolidBrush(buttons[i].On ? white : Color.FromArgb(90, white));
            if (i == 1)
            {
                // Tocar/pausar em destaque: círculo claro com o glifo escuro, como nos players.
                var d = row.Height * 0.70f;
                var circle = new RectangleF(cell.X + (cell.Width - d) / 2, cell.Y + (cell.Height - d) / 2, d, d);
                g.FillEllipse(brush, circle);
                using var dark = new SolidBrush(Color.FromArgb(18, 18, 18));
                TileRenderer.FillGlyph(g, buttons[i].Glyph, circle, d * 0.40f, dark);
            }
            else
                TileRenderer.FillGlyph(g, buttons[i].Glyph, cell, glyph, brush);
        }
    }

    private static void DrawText(Graphics g, string text, string fontFamily, float size, FontStyle style, Color color, RectangleF rect,
        StringAlignment align = StringAlignment.Near, bool wrap = false)
    {
        if (string.IsNullOrEmpty(text))
            return;
        using var family = TileRenderer.ResolveFamily(fontFamily);
        using var font = new Font(family, size, style, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var format = new StringFormat
        {
            Alignment = align,
            LineAlignment = StringAlignment.Near,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = wrap ? 0 : StringFormatFlags.NoWrap,
        };
        g.DrawString(text, font, brush, rect, format);
    }
}
