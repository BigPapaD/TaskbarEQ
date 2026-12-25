using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace TaskbarEQ;

/// <summary>Draws the current visualizer mode into the player.</summary>
internal sealed class VisualizerPainter(AppSettings settings) : IDisposable
{
    // Set by Draw.
    private SpectrumAnalyzer _spectrum = null!;
    private Palette _palette = ColorThemes.Classic;
    private Color Low => _palette.Low;
    private Color Mid => _palette.Mid;
    private Color High => _palette.High;

    private Bitmap? _picture; // the spectrogram, one pixel per frame and band
    private int[] _pixels = [];

    private Color Heat(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t < 0.55f ? ColorThemes.Mix(Low, Mid, t / 0.55f) : ColorThemes.Mix(Mid, High, (t - 0.55f) / 0.45f);
    }

    /// <summary>Red at the top, green at the bottom (in the classic colours).</summary>
    private LinearGradientBrush HeatBrush(RectangleF rect) => new(
        new RectangleF(rect.X, rect.Y - 1, rect.Width, rect.Height + 2), High, Low, LinearGradientMode.Vertical)
    {
        InterpolationColors = new ColorBlend { Colors = [High, Mid, Low], Positions = [0f, 0.45f, 1f] },
    };

    /// <summary>Green in the middle, red at the top and bottom.</summary>
    private LinearGradientBrush MirroredHeatBrush(RectangleF rect) => new(
        new RectangleF(rect.X, rect.Y - 1, rect.Width, rect.Height + 2), High, High, LinearGradientMode.Vertical)
    {
        InterpolationColors = new ColorBlend { Colors = [High, Mid, Low, Mid, High], Positions = [0f, 0.225f, 0.5f, 0.775f, 1f] },
    };

    private static Color Faint(bool light) => light ? Color.FromArgb(40, 0, 0, 0) : Color.FromArgb(46, 255, 255, 255);

    private static Color PeakColor(bool light) => light ? Color.FromArgb(230, 70, 70, 70) : Color.FromArgb(235, 210, 210, 210);

    public void Draw(Graphics g, RectangleF area, float scale, bool light, SpectrumAnalyzer spectrum, Palette palette)
    {
        if (area.Width <= 0 || area.Height <= 0) return;
        _spectrum = spectrum;
        _palette = palette;

        // Crisp and pixel-aligned, like the original; the curved modes switch smoothing back on.
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        switch (settings.VisualizerMode)
        {
            case VisualizerMode.Wave: DrawWave(g, area, scale, light, filled: false); break;
            case VisualizerMode.FilledWave: DrawWave(g, area, scale, light, filled: true); break;
            case VisualizerMode.MirroredBars: DrawMirroredBars(g, area, scale, light); break;
            case VisualizerMode.Curve: DrawCurve(g, area, scale, light); break;
            case VisualizerMode.StereoMeter: DrawMeter(g, area, scale, light); break;
            case VisualizerMode.Spectrogram: DrawSpectrogram(g, area, scale, light); break;
            default: DrawBars(g, area, scale, light); break;
        }
        g.Restore(state);
    }

    /// <summary>A faint line so the visualizer area is visible when nothing plays.</summary>
    private static void DrawRestLine(Graphics g, RectangleF area, float s, bool light, bool centered)
    {
        float thickness = Math.Max(1, (int)s);
        float y = centered ? MathF.Floor(area.Top + (area.Height - thickness) / 2) : area.Bottom - thickness;
        using var brush = new SolidBrush(Faint(light));
        g.FillRectangle(brush, area.Left, y, area.Width, thickness);
    }

    /// <summary>Bar width and gap; many bars in a narrow area stand side by side without gaps.</summary>
    private static (float Width, float Gap) BarSize(float width, int count, float s)
    {
        float gap = Math.Max(1f, MathF.Round(1 * s));
        float bar = (width - gap * (count - 1)) / count;
        return bar >= 1 ? (bar, gap) : (width / count, 0);
    }

    private void DrawBars(Graphics g, RectangleF area, float s, bool light)
    {
        var levels = _spectrum.Levels;
        var peaks = _spectrum.Peaks;
        int n = levels.Count;
        if (n == 0) return;
        DrawRestLine(g, area, s, light, centered: false);

        var (barW, gapX) = BarSize(area.Width, n, s);
        float bottom = area.Bottom;
        float height = area.Height;

        float segH = Math.Max(1f, MathF.Round(2 * s));
        float segGap = Math.Max(1f, MathF.Round(1 * s));
        int segments = Math.Max(1, (int)((height + segGap) / (segH + segGap)));

        var style = settings.VisualizerStyle;
        using var normalBrush = HeatBrush(area);
        using var solid = new SolidBrush(Low);
        using var peakBrush = new SolidBrush(PeakColor(light));

        for (int i = 0; i < n; i++)
        {
            float x = area.Left + i * (barW + gapX);
            float level = levels[i];
            float barH = MathF.Round(level * height);

            switch (style)
            {
                case VisualizerStyle.Segmented:
                {
                    int lit = (int)MathF.Round(level * segments);
                    for (int seg = 0; seg < lit; seg++)
                    {
                        float top = bottom - (seg + 1) * segH - seg * segGap;
                        solid.Color = Heat(seg / (float)Math.Max(1, segments - 1));
                        g.FillRectangle(solid, x, top, barW, segH);
                    }
                    break;
                }
                case VisualizerStyle.Normal:
                    // Colour depends on absolute height: tall bars reach the red.
                    if (barH > 0) g.FillRectangle(normalBrush, x, bottom - barH, barW, barH);
                    break;
                case VisualizerStyle.Fire:
                    // Gradient starts at each bar's own top: every bar has a red tip.
                    if (barH > 0)
                    {
                        var rect = new RectangleF(x, bottom - barH, barW, barH);
                        using var fire = HeatBrush(rect);
                        g.FillRectangle(fire, rect);
                    }
                    break;
                case VisualizerStyle.Line:
                    // Whole bar in one colour, picked by its height.
                    if (barH > 0)
                    {
                        solid.Color = Heat(level);
                        g.FillRectangle(solid, x, bottom - barH, barW, barH);
                    }
                    break;
            }

            if (settings.ShowPeaks && peaks[i] > 0.01f)
            {
                float capH = Math.Max(1f, MathF.Round(1.5f * s));
                float py;
                if (style == VisualizerStyle.Segmented)
                {
                    int seg = Math.Clamp((int)MathF.Round(peaks[i] * segments) - 1, 0, segments - 1);
                    py = bottom - (seg + 1) * segH - seg * segGap;
                    capH = segH;
                }
                else
                {
                    py = bottom - MathF.Round(peaks[i] * height) - capH;
                }
                g.FillRectangle(peakBrush, x, Math.Max(area.Top, py), barW, capH);
            }
        }
    }

    /// <summary>The bars grow up and down from a centre line.</summary>
    private void DrawMirroredBars(Graphics g, RectangleF area, float s, bool light)
    {
        var levels = _spectrum.Levels;
        var peaks = _spectrum.Peaks;
        int n = levels.Count;
        if (n == 0) return;
        DrawRestLine(g, area, s, light, centered: true);

        var (barW, gapX) = BarSize(area.Width, n, s);
        float center = MathF.Round(area.Top + area.Height / 2);
        float half = Math.Min(center - area.Top, area.Bottom - center);
        float capH = Math.Max(1f, MathF.Round(1 * s));
        using var brush = MirroredHeatBrush(new RectangleF(area.Left, center - half, area.Width, half * 2));
        using var peakBrush = new SolidBrush(PeakColor(light));
        for (int i = 0; i < n; i++)
        {
            float x = area.Left + i * (barW + gapX);
            float h = MathF.Round(levels[i] * half);
            if (h > 0) g.FillRectangle(brush, x, center - h, barW, h * 2);
            if (settings.ShowPeaks && peaks[i] > 0.01f)
            {
                float p = Math.Min(half, MathF.Round(peaks[i] * half) + capH);
                g.FillRectangle(peakBrush, x, center - p, barW, capH);
                g.FillRectangle(peakBrush, x, center + p - capH, barW, capH);
            }
        }
    }

    /// <summary>Winamp's oscilloscope: the shape of the sound itself, as a line or filled from the centre.</summary>
    private void DrawWave(Graphics g, RectangleF area, float s, bool light, bool filled)
    {
        var wave = _spectrum.Wave;
        DrawRestLine(g, area, s, light, centered: true);
        if (!wave.Any(v => Math.Abs(v) > 0.002f)) return;

        float line = Math.Max(1f, 1.4f * s);
        float center = area.Top + area.Height / 2;
        float half = (area.Height - line) / 2;
        if (filled)
        {
            // One column per pixel, coloured by its distance from the centre.
            using var brush = MirroredHeatBrush(area);
            float minimum = Math.Max(1f, MathF.Round(1 * s));
            int columns = (int)area.Width;
            for (int x = 0; x < columns; x++)
            {
                float at = x * (wave.Count - 1f) / Math.Max(1, columns - 1);
                int k = Math.Min((int)at, wave.Count - 2);
                float y = (wave[k] + (wave[k + 1] - wave[k]) * (at - k)) * half;
                float h = Math.Max(minimum, Math.Abs(y));
                g.FillRectangle(brush, area.Left + x, y >= 0 ? center - h : center, 1, h);
            }
            return;
        }

        g.SmoothingMode = SmoothingMode.AntiAlias;
        var points = new PointF[wave.Count];
        for (int i = 0; i < points.Length; i++)
        {
            points[i] = new PointF(area.Left + i * area.Width / (points.Length - 1), center - wave[i] * half);
        }
        // Winamp's wave is white; a color theme colours it by height like the filled one.
        using Brush ink = settings.UseColorTheme && _palette != ColorThemes.Classic
            ? MirroredHeatBrush(area)
            : new SolidBrush(light ? Color.FromArgb(230, 30, 30, 30) : Color.FromArgb(245, 255, 255, 255));
        using var pen = new Pen(ink, line) { LineJoin = LineJoin.Round };
        g.DrawLines(pen, points);
    }

    /// <summary>The spectrum as one smooth, filled line.</summary>
    private void DrawCurve(Graphics g, RectangleF area, float s, bool light)
    {
        var levels = _spectrum.Levels;
        int n = levels.Count;
        if (n == 0) return;
        DrawRestLine(g, area, s, light, centered: false);
        if (!levels.Any(v => v > 0.01f)) return;

        float line = Math.Max(1f, 1.4f * s);
        float height = area.Height - line;
        var points = new PointF[n];
        for (int i = 0; i < n; i++)
        {
            // A light blur over the neighbours takes the spikes out.
            float level = (levels[Math.Max(0, i - 1)] + 2 * levels[i] + levels[Math.Min(n - 1, i + 1)]) / 4;
            points[i] = new PointF(area.Left + i * area.Width / (n - 1), area.Bottom - line / 2 - level * height);
        }

        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.SetClip(area, CombineMode.Intersect);
        using var brush = HeatBrush(area);
        using var outline = new GraphicsPath();
        outline.AddCurve(points, 0.4f);
        using (var shape = (GraphicsPath)outline.Clone())
        {
            shape.AddLine(points[^1], new PointF(area.Right, area.Bottom));
            shape.AddLine(new PointF(area.Right, area.Bottom), new PointF(area.Left, area.Bottom));
            shape.CloseFigure();
            using var fill = HeatBrush(area);
            var blend = fill.InterpolationColors;
            blend.Colors = blend.Colors.Select(c => Color.FromArgb(light ? 130 : 110, c)).ToArray();
            fill.InterpolationColors = blend;
            g.FillPath(fill, shape);
        }
        using var pen = new Pen(brush, line) { LineJoin = LineJoin.Round };
        g.DrawPath(pen, outline);
    }

    /// <summary>Loudness of the left (top) and right (bottom) channel as two rows of LEDs.</summary>
    private void DrawMeter(Graphics g, RectangleF area, float s, bool light)
    {
        var levels = _spectrum.Meter;
        var peaks = _spectrum.MeterPeaks;
        float segW = Math.Max(2f, MathF.Round(3 * s));
        float gap = Math.Max(1f, MathF.Round(1 * s));
        int segments = Math.Max(1, (int)((area.Width + gap) / (segW + gap)));
        float rowGap = MathF.Round(4 * s);
        float rowH = MathF.Floor(Math.Min((area.Height - rowGap) / 2, 10 * s));
        float top = MathF.Round(area.Top + (area.Height - 2 * rowH - rowGap) / 2);
        using var solid = new SolidBrush(Low);
        for (int c = 0; c < 2; c++)
        {
            float y = top + c * (rowH + rowGap);
            int lit = (int)MathF.Round(levels[c] * segments);
            int peak = settings.ShowPeaks ? (int)MathF.Round(peaks[c] * segments) - 1 : -1;
            for (int seg = 0; seg < segments; seg++)
            {
                solid.Color = seg < lit ? Heat(seg / (float)Math.Max(1, segments - 1))
                    : seg == peak ? PeakColor(light)
                    : Faint(light);
                g.FillRectangle(solid, area.Left + seg * (segW + gap), y, segW, rowH);
            }
        }
    }

    /// <summary>The last seconds scrolling by from right to left: low notes at the bottom, louder is hotter.</summary>
    private void DrawSpectrogram(Graphics g, RectangleF area, float s, bool light)
    {
        DrawRestLine(g, area, s, light, centered: false);
        int rows = _spectrum.History(0).Count;
        int columns = Math.Clamp((int)(area.Width / s), 1, SpectrumAnalyzer.HistoryColumns);
        if (rows == 0) return;

        if (_picture is null || _picture.Width != columns || _picture.Height != rows)
        {
            _picture?.Dispose();
            _picture = new Bitmap(columns, rows, PixelFormat.Format32bppArgb);
            _pixels = new int[columns * rows];
        }
        for (int x = 0; x < columns; x++)
        {
            var column = _spectrum.History(columns - 1 - x);
            for (int y = 0; y < rows; y++)
            {
                float level = column[rows - 1 - y];
                // Quiet parts fade into the taskbar.
                _pixels[y * columns + x] = Color.FromArgb((int)(255 * Math.Clamp(level * 1.8f, 0f, 1f)), Heat(level * 1.1f)).ToArgb();
            }
        }
        var data = _picture.LockBits(new Rectangle(0, 0, columns, rows), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(_pixels, 0, data.Scan0, _pixels.Length); // rows of 32-bit pixels have no padding
        _picture.UnlockBits(data);

        using var attributes = new ImageAttributes();
        attributes.SetWrapMode(WrapMode.TileFlipXY); // no see-through edges
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.DrawImage(_picture, Rectangle.Round(area), 0, 0, columns, rows, GraphicsUnit.Pixel, attributes);
    }

    public void Dispose() => _picture?.Dispose();
}
