using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using TaskbarEQ.Fullscreen;

namespace TaskbarEQ;

/// <summary>
/// The player's looks: where the album art, title, visualizer and buttons go, and how they are drawn. Used by the
/// player in the taskbar and by the preview in the settings window, so the two always match.
/// </summary>
internal sealed class PlayerView(AppSettings settings) : IDisposable
{
    private readonly VisualizerPainter _visualizer = new(settings);
    private readonly TitleScroller _titleScroller = new();
    private readonly CoverGlow _coverGlow = new();
    private readonly AlbumColors _albumColors = new();

    // Set by the owner; call Arrange afterwards.
    public float Scale = 1f;
    public int Height;
    public bool ShowInfo;
    public float TextWidth;
    public float VizWidth;
    public float ButtonWidth = 34;
    public List<WidgetPart> Buttons = [];

    public WidgetPart Hover;
    public WidgetPart Pressed;
    public float? SeekFraction; // set while dragging on the timeline
    public string? Notice; // shown for a moment in place of the artist
    public HoldWarning? HoldWarning; // set while the warning of a long press covers the player

    private RectangleF _infoRect;
    private RectangleF _vizRect;
    private RectangleF _progressRect;
    private readonly Dictionary<WidgetPart, RectangleF> _buttonRects = new();

    /// <summary>Width of everything together.</summary>
    public float ContentWidth { get; private set; }

    // Reused between frames: the analyzer redraws ~30 times a second.
    private Bitmap? _scaledCover;
    private Image? _scaledCoverSource;
    private float _fontScale;
    private Font? _titleFont;
    private Font? _subFont;
    private Font? _glyphSmall;
    private Font? _glyphLarge;

    public float PreferredVizWidth => settings.VisualizerWidth switch
    {
        VisualizerWidth.Small => 64,
        VisualizerWidth.Large => 150,
        _ => 100,
    };

    public List<WidgetPart> WantedButtons
    {
        get
        {
            var parts = new List<WidgetPart>(3);
            if (settings.ShowPrevious) parts.Add(WidgetPart.Previous);
            if (settings.ShowPlayPause) parts.Add(WidgetPart.PlayPause);
            if (settings.ShowNext) parts.Add(WidgetPart.Next);
            return parts;
        }
    }

    /// <summary>True when a long title is moving or about to.</summary>
    public bool TitleScrolling(bool playing) =>
        settings.ScrollTitle && ShowInfo && TextWidth > 0 && _titleScroller.NeedsFrames(playing);

    public void AdvanceTitle(float dt, bool playing)
    {
        if (TitleScrolling(playing)) _titleScroller.Advance(dt, playing);
    }

    /// <summary>The three colours taken from this cover; null without a picture.</summary>
    public Palette? AlbumPalette(Image? cover) => _albumColors.Get(cover);

    private float CoverSize(int height) => Math.Min(height - 12 * Scale, 34 * Scale);

    // The glow needs some room beside the cover, or it would be cut off.
    private bool HasGlow => settings.ShowCover && settings.CoverGlow;
    private float CoverLeft => (HasGlow ? 8 : 4) * Scale;
    private float CoverGap => (HasGlow ? 10 : 8) * Scale;

    /// <summary>Everything left of the title.</summary>
    public float InfoFixedWidth(int height) => settings.ShowCover ? CoverLeft + CoverSize(height) + CoverGap : 4 * Scale;

    /// <summary>Works out where everything goes; call after changing the sizes.</summary>
    public void Arrange()
    {
        float s = Scale;
        float h = Height;
        float x = 0;
        _infoRect = RectangleF.Empty;
        _vizRect = RectangleF.Empty;
        if (ShowInfo)
        {
            float infoWidth = InfoFixedWidth(Height) + TextWidth;
            _infoRect = new RectangleF(0, 0, infoWidth, h);
            x = infoWidth + 6 * s;
        }
        if (VizWidth > 0)
        {
            float inset = Math.Max(8 * s, (h - 34 * s) / 2);
            _vizRect = new RectangleF(x, inset, VizWidth, h - 2 * inset);
            x += VizWidth + 6 * s;
        }

        _buttonRects.Clear();
        foreach (var part in Buttons)
        {
            _buttonRects[part] = new RectangleF(x, 0, ButtonWidth, h);
            x += ButtonWidth;
        }
        ContentWidth = x;
    }

    private void EnsureFonts()
    {
        if (_titleFont is not null && Math.Abs(_fontScale - Scale) < 0.001f) return;
        _titleFont?.Dispose();
        _subFont?.Dispose();
        _glyphSmall?.Dispose();
        _glyphLarge?.Dispose();
        float s = Scale;
        _fontScale = s;
        _titleFont = new Font("Segoe UI Semibold", 12.5f * s, GraphicsUnit.Pixel);
        _subFont = new Font("Segoe UI", 11.5f * s, GraphicsUnit.Pixel);
        _glyphSmall = new Font(Glyphs.FontFamilyName, 15 * s, GraphicsUnit.Pixel);
        _glyphLarge = new Font(Glyphs.FontFamilyName, 18 * s, GraphicsUnit.Pixel);
    }

    /// <summary>Draws the whole player with its top left corner at the origin.</summary>
    /// <param name="status">Shown instead of "Nothing playing", e.g. after a failure.</param>
    public void Draw(Graphics g, IPlayback media, SpectrumAnalyzer spectrum, bool light, string? status)
    {
        EnsureFonts();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;

        if (HoldWarning is not { Shown: >= 1 }) DrawPlayer(g, media, spectrum, light, status);
        if (HoldWarning is HoldWarning warning) HoldGesture.Draw(g, new RectangleF(0, 0, ContentWidth, Height), Scale, warning);
    }

    private void DrawPlayer(Graphics g, IPlayback media, SpectrumAnalyzer spectrum, bool light, string? status)
    {
        Color fg = light ? Color.FromArgb(235, 0, 0, 0) : Color.White;
        Color fgDim = Color.FromArgb(light ? 150 : 170, fg);
        Color fgFaint = Color.FromArgb(light ? 60 : 70, fg);
        DrawHover(g, light);
        if (ShowInfo) DrawInfo(g, media, settings.PulseActive ? spectrum.GlowLevel : 1, light, status, fg, fgDim, fgFaint);
        if (VizWidth > 0)
        {
            var palette = ColorThemes.Resolve(settings, _albumColors.Get(media.Cover), light);
            _visualizer.Draw(g, _vizRect, Scale, light, spectrum, palette);
        }

        bool hasSession = media.HasSession;
        DrawGlyph(g, WidgetPart.Previous, Glyphs.Previous, _glyphSmall!, !hasSession || media.CanPrevious, fg);
        DrawGlyph(g, WidgetPart.PlayPause, media.IsPlaying ? Glyphs.Pause : Glyphs.Play, _glyphLarge!, true, fg);
        bool forwardEnabled = !hasSession
            || (settings.ForwardAction == ForwardAction.NextTrack ? media.CanNext : media.CanSeek || media.CanNext);
        string forwardGlyph = settings.ForwardAction == ForwardAction.NextTrack ? Glyphs.Next : Glyphs.FastForward;
        DrawGlyph(g, WidgetPart.Next, forwardGlyph, _glyphSmall!, forwardEnabled, fg);
    }

    private void DrawHover(Graphics g, bool light)
    {
        if (Hover is WidgetPart.None or WidgetPart.Progress or WidgetPart.Visualizer) return;
        RectangleF rect = Hover == WidgetPart.Info ? _infoRect : _buttonRects.GetValueOrDefault(Hover);
        if (rect.IsEmpty) return;

        float s = Scale;
        float inset = Math.Max(4 * s, (rect.Height - 40 * s) / 2);
        rect = RectangleF.FromLTRB(rect.Left + 1 * s, rect.Top + inset, rect.Right - 1 * s, rect.Bottom - inset);
        int alpha = Pressed == Hover ? 14 : 24;
        using var brush = new SolidBrush(light ? Color.FromArgb(alpha, 0, 0, 0) : Color.FromArgb(alpha, 255, 255, 255));
        using var path = Glyphs.RoundedRect(rect, 4 * s);
        g.FillPath(brush, path);
    }

    private void DrawInfo(Graphics g, IPlayback media, float glow, bool light, string? status, Color fg, Color fgDim, Color fgFaint)
    {
        float s = Scale;
        float h = Height;
        float x = InfoFixedWidth(Height); // of the title

        if (settings.ShowCover)
        {
            float size = CoverSize(Height);
            var rect = new RectangleF(CoverLeft, (h - size) / 2, size, size);
            using var path = Glyphs.RoundedRect(rect, 4 * s);
            var cover = media.Cover;
            if (cover is not null)
            {
                var scaled = ScaledCover(cover, (int)Math.Ceiling(size));
                if (HasGlow) _coverGlow.Draw(g, cover, scaled, rect, (int)Math.Min(7 * s, (h - size) / 2), light, glow);
                var state = g.Save();
                g.SetClip(path);
                g.DrawImage(scaled, rect);
                g.Restore(state);
            }
            else
            {
                using var bg = new SolidBrush(fgFaint);
                g.FillPath(bg, path);
                using var noteFont = new Font(Glyphs.FontFamilyName, size * 0.5f, GraphicsUnit.Pixel);
                DrawCentered(g, Glyphs.MusicNote, noteFont, rect, fgDim);
            }
        }

        _progressRect = RectangleF.Empty;
        if (TextWidth <= 0) return;

        string title;
        string? subtitle;
        if (media.HasSession)
        {
            title = string.IsNullOrWhiteSpace(media.Title) ? media.SourceName ?? "Unknown" : media.Title!;
            subtitle = string.IsNullOrWhiteSpace(media.Artist) ? media.SourceName : media.Artist;
        }
        else
        {
            title = status ?? "Nothing playing";
            subtitle = null;
        }

        var titleFont = _titleFont!;
        var subFont = _subFont!;
        using var format = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };

        if (Notice is not null) subtitle = Notice;
        bool hasProgress = media.HasSession && media.Duration > TimeSpan.Zero;
        bool seeking = hasProgress && media.CanSeek && SeekFraction is not null;
        if (seeking)
        {
            subtitle = $"{FormatTime(media.Duration * SeekFraction!.Value)} / {FormatTime(media.Duration)}";
        }

        float titleH = titleFont.GetHeight(g);
        float subH = subtitle is null ? 0 : subFont.GetHeight(g);
        float progressH = hasProgress ? 6 * s : 0;
        float y = (h - titleH - subH - progressH) / 2;

        var titleRect = new RectangleF(x, y, TextWidth, titleH);
        if (!settings.ScrollTitle) _titleScroller.Clear();
        if (!settings.ScrollTitle || !_titleScroller.Draw(g, title, titleFont, fg, titleRect, s))
        {
            using var brush = new SolidBrush(fg);
            g.DrawString(title, titleFont, brush, titleRect, format);
        }
        y += titleH;
        if (subtitle is not null)
        {
            using var brush = new SolidBrush(fgDim);
            g.DrawString(subtitle, subFont, brush, new RectangleF(x, y, TextWidth, subH), format);
            y += subH;
        }

        if (hasProgress)
        {
            float barY = y + 3 * s;
            float barX = x + 1 * s;
            float barW = TextWidth - 4 * s;
            _progressRect = new RectangleF(barX, barY, barW, 2 * s);

            float fraction = SeekFraction ?? (float)(media.Position.TotalSeconds / media.Duration.TotalSeconds);
            fraction = Math.Clamp(fraction, 0f, 1f);
            bool hot = seeking || Hover == WidgetPart.Progress;
            float thickness = hot ? 4 * s : 2 * s;
            float top = barY + 1 * s - thickness / 2;
            using var track = new SolidBrush(fgFaint);
            using var fill = new SolidBrush(hot ? fg : fgDim);
            g.FillRectangle(track, barX, top, barW, thickness);
            g.FillRectangle(fill, barX, top, barW * fraction, thickness);
        }
    }

    /// <summary>The artwork cropped to a square and scaled down once, instead of from full size in every frame.</summary>
    private Bitmap ScaledCover(Image cover, int size)
    {
        if (_scaledCover is not null && ReferenceEquals(_scaledCoverSource, cover) && _scaledCover.Width == size) return _scaledCover;
        _scaledCover?.Dispose();
        _scaledCover = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        _scaledCoverSource = cover;
        using var g = Graphics.FromImage(_scaledCover);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var attributes = new ImageAttributes();
        attributes.SetWrapMode(WrapMode.TileFlipXY); // no see-through edges
        int side = Math.Min(cover.Width, cover.Height);
        g.DrawImage(cover, new Rectangle(0, 0, size, size), (cover.Width - side) / 2, (cover.Height - side) / 2, side, side,
            GraphicsUnit.Pixel, attributes);
        return _scaledCover;
    }

    private static string FormatTime(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    private void DrawGlyph(Graphics g, WidgetPart part, string glyph, Font font, bool enabled, Color fg)
    {
        if (!_buttonRects.TryGetValue(part, out var rect)) return;
        DrawCentered(g, glyph, font, rect, enabled ? fg : Color.FromArgb(80, fg));
    }

    private static void DrawCentered(Graphics g, string glyph, Font font, RectangleF rect, Color color)
    {
        using var brush = new SolidBrush(color);
        using var format = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
        };
        g.DrawString(glyph, font, brush, rect, format);
    }

    /// <summary>True on the title and artist, and the timeline below them.</summary>
    public bool IsTitle(Point p) => ShowInfo && TextWidth > 0 && _infoRect.Contains(p) && p.X >= InfoFixedWidth(Height);

    public WidgetPart HitTest(Point p, bool canSeek)
    {
        if (!_progressRect.IsEmpty && canSeek)
        {
            float s = Scale;
            var hit = RectangleF.FromLTRB(_progressRect.Left - 3 * s, _progressRect.Top - 6 * s,
                _progressRect.Right + 3 * s, Math.Max(_progressRect.Bottom + 8 * s, Height - 4 * s));
            if (hit.Contains(p)) return WidgetPart.Progress;
        }
        if (ShowInfo && _infoRect.Contains(p)) return WidgetPart.Info;
        if (VizWidth > 0 && RectangleF.FromLTRB(_vizRect.Left, 0, _vizRect.Right, Height).Contains(p))
        {
            return WidgetPart.Visualizer;
        }
        foreach (var (part, rect) in _buttonRects)
        {
            if (rect.Contains(p)) return part;
        }
        return WidgetPart.None;
    }

    public float FractionAt(float x) =>
        _progressRect.Width <= 0 ? 0f : Math.Clamp((x - _progressRect.Left) / _progressRect.Width, 0f, 1f);

    public void Dispose()
    {
        _visualizer.Dispose();
        _titleScroller.Dispose();
        _coverGlow.Dispose();
        _scaledCover?.Dispose();
        _titleFont?.Dispose();
        _subFont?.Dispose();
        _glyphSmall?.Dispose();
        _glyphLarge?.Dispose();
    }
}
