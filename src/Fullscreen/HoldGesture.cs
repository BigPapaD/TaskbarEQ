using System.Drawing.Drawing2D;

namespace TaskbarEQ.Fullscreen;

/// <summary>
/// Holding the mouse button down on the visualizer: nothing visible happens for three seconds, then the player turns into
/// a warning screen that asks to keep holding, and when its bar is full the fullscreen visualizer opens.
/// </summary>
internal sealed class HoldGesture : IDisposable
{
    private const int QuietMs = 3000;
    private const int BarMs = 2000;

    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
    private long _since;

    public HoldGesture() => _timer.Tick += (_, _) => OnTick();

    /// <summary>The bar has to be redrawn (or has just gone).</summary>
    public event Action? Changed;

    /// <summary>The bar has just appeared, so the visualizer will probably be needed in a moment.</summary>
    public event Action? BarShown;

    public event Action? Completed;

    /// <summary>How full the bar is, 0..1; null while there is none.</summary>
    public float? Progress { get; private set; }

    public void Begin()
    {
        _since = Environment.TickCount64;
        _timer.Start();
    }

    /// <summary>The button was released. Returns true if the bar was showing, so that this wasn't an ordinary click.</summary>
    public bool End()
    {
        _timer.Stop();
        bool shown = Progress is not null;
        Progress = null;
        if (shown) Changed?.Invoke();
        return shown;
    }

    private void OnTick()
    {
        long held = Environment.TickCount64 - _since;
        if (held < QuietMs) return;
        bool first = Progress is null;
        Progress = Math.Min(1f, (held - QuietMs) / (float)BarMs);
        if (first) BarShown?.Invoke();
        if (Progress < 1f)
        {
            Changed?.Invoke();
            return;
        }
        End();
        Completed?.Invoke();
    }

    /// <summary>
    /// Draws the warning screen over the whole player, in the style of the alert displays in Evangelion: red on black,
    /// with striped bands that say "warning" above and below the bar.
    /// </summary>
    public static void Draw(Graphics g, RectangleF area, float scale, float progress)
    {
        var state = g.Save();
        g.SetClip(area, CombineMode.Intersect);
        g.FillRectangle(Brushes.Black, area);

        float band = Math.Min(12 * scale, area.Height * 0.25f);
        float shift = progress * 60 * scale;
        DrawBand(g, new RectangleF(area.X, area.Y, area.Width, band), scale, shift);
        DrawBand(g, new RectangleF(area.X, area.Bottom - band, area.Width, band), scale, -shift);

        float left = area.X + 6 * scale, right = area.Right - 6 * scale;
        float top = area.Y + band + 1 * scale, bottom = area.Bottom - band - 2 * scale;
        float bar = Math.Max(3 * scale, (bottom - top) * 0.24f);
        float line = bottom - bar - top - 1 * scale;

        using var red = new SolidBrush(Red);
        string percent = $"{(int)(progress * 100):00}%";
        bool wide = area.Width > 130 * scale;
        float percentWidth = wide ? 34 * scale : 0;
        if (wide) DrawText(g, percent, "Arial", red, new RectangleF(right - percentWidth, top, percentWidth, line), 1f, StringAlignment.Far);
        DrawText(g, "KEEP HOLDING", "Times New Roman", red, new RectangleF(left, top, right - left - percentWidth, line), 0.8f,
            wide ? StringAlignment.Near : StringAlignment.Center);

        // A row of slanted blocks that light up one after the other.
        int blocks = Math.Max(8, (int)((right - left) / (7 * scale)));
        float step = (right - left) / blocks, lit = progress * blocks, slant = bar * 0.5f;
        using var off = new SolidBrush(Color.FromArgb(70, 12, 8));
        for (int i = 0; i < blocks; i++)
        {
            float x = left + i * step, w = step - 1.5f * scale;
            g.FillPolygon(i < lit ? red : off, new PointF[]
            {
                new(x + slant, bottom - bar), new(x + w + slant * 0.4f, bottom - bar), new(x + w - slant * 0.6f, bottom), new(x, bottom),
            });
        }
        g.Restore(state);
    }

    private static readonly Color Red = Color.FromArgb(255, 34, 16);

    /// <summary>Diagonal stripes sliding sideways, interrupted by the word.</summary>
    private static void DrawBand(Graphics g, RectangleF band, float scale, float shift)
    {
        using var red = new SolidBrush(Red);
        float h = band.Height, stripe = h * 0.5f;
        for (float x = band.X - h - 2 * stripe + Wrap(shift, 2 * stripe); x < band.Right; x += 2 * stripe)
        {
            g.FillPolygon(red, new PointF[] { new(x, band.Bottom), new(x + stripe, band.Bottom), new(x + stripe + h, band.Y), new(x + h, band.Y) });
        }

        const string word = "WARNING";
        float height = h * 0.86f, width = word.Length * height * 0.62f + 6 * scale, period = width + 24 * scale;
        // Starts with the word in view.
        for (float x = band.X + 6 * scale + Wrap(shift, period) - period; x < band.Right; x += period)
        {
            var plate = new RectangleF(x, band.Y, width, h);
            g.FillRectangle(Brushes.Black, plate);
            DrawText(g, word, "Arial", red, RectangleF.Inflate(plate, -2 * scale, 0), 1f, StringAlignment.Center);
        }
    }

    private static float Wrap(float value, float period) => value - MathF.Floor(value / period) * period;

    /// <summary>Bold capitals as large as the box allows, optionally condensed.</summary>
    private static void DrawText(Graphics g, string text, string family, Brush brush, RectangleF box, float condense, StringAlignment align)
    {
        using var path = new GraphicsPath();
        using var font = new Font(family, 10); // falls back to another font where this one is missing
        path.AddString(text, font.FontFamily, (int)FontStyle.Bold, 100, PointF.Empty, StringFormat.GenericTypographic);
        var size = path.GetBounds();
        if (size.Width <= 0 || size.Height <= 0) return;
        float y = box.Height * 0.82f / size.Height;
        float x = Math.Min(y * condense, box.Width / size.Width);
        y = Math.Min(y, x * 1.7f / condense); // in a narrow player: smaller rather than squashed
        float width = size.Width * x;
        float left = align switch
        {
            StringAlignment.Near => box.X,
            StringAlignment.Far => box.Right - width,
            _ => box.X + (box.Width - width) / 2,
        };
        using var place = new Matrix(x, 0, 0, y, left - size.X * x, box.Y + (box.Height - size.Height * y) / 2 - size.Y * y);
        path.Transform(place);
        g.FillPath(brush, path);
    }

    public void Dispose() => _timer.Dispose();
}
