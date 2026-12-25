using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace TaskbarEQ;

/// <summary>
/// Slides a title that doesn't fit past, like a news ticker: it rests at the start, moves left until it comes
/// round again, and rests once more. The text is rendered once and then only shifted, so scrolling is smooth and cheap.
/// </summary>
internal sealed class TitleScroller : IDisposable
{
    private const int RestMs = 2500; // time to read the start
    private const float Speed = 32; // the rest is in pixels at 100% scaling
    private const float Gap = 44; // between the end of the title and its next start
    private const float Fade = 12;
    private const int MaxLength = 300;

    private (string Text, Font Font, int Width, float FracX, float FracY)? _key;
    private (string Text, Font Font, int Width, float FracX, float FracY)? _fits; // measured, and needs no scrolling
    private string? _text;
    private float _scale = 1;
    private float _offset;
    private long _restUntil;
    private byte[] _strip = []; // opacity of the whole title
    private int _stripWidth;
    private int _height;
    private float _period; // distance after which the title is back at its start
    private Bitmap? _view;
    private int[] _pixels = [];

    /// <summary>True when the title is moving or due to move. A round that has begun also finishes while paused.</summary>
    public bool NeedsFrames(bool playing) =>
        _key is not null && (_offset > 0 || (playing && Environment.TickCount64 >= _restUntil));

    public void Advance(float dt, bool playing)
    {
        if (!NeedsFrames(playing)) return;
        _offset += Speed * _scale * dt;
        if (_offset < _period) return;
        Rest();
    }

    /// <summary>The title fits, or isn't shown.</summary>
    public void Clear()
    {
        _key = null;
        _text = null;
        _offset = 0;
    }

    private void Rest()
    {
        _offset = 0;
        _restUntil = Environment.TickCount64 + RestMs;
    }

    /// <summary>Draws the title if it is too long for the area. Returns false if it fits (nothing is drawn then).</summary>
    public bool Draw(Graphics g, string text, Font font, Color color, RectangleF area, float scale)
    {
        if (text.Length > MaxLength) text = text[..MaxLength];
        text = text.ReplaceLineEndings(" ");
        int width = (int)area.Width;
        int left = (int)MathF.Floor(area.X);
        int top = (int)MathF.Floor(area.Y);
        var key = (text, font, width, area.X - left, area.Y - top);
        if (_fits == key) return false;
        if (_key != key && !Prepare(g, key, area, scale)) return false;

        // At both ends the letters fade out. At rest the first letter is fully visible.
        float fade = Fade * scale;
        float leftFade = Math.Clamp(Math.Min(_offset, _period - _offset) / fade, 0f, 1f);
        int rgb = color.ToArgb() & 0xFFFFFF;
        for (int x = 0; x < width; x++)
        {
            float opacity = Math.Min(1f, (width - x) / fade);
            opacity *= 1 - leftFade * (1 - Math.Min(1f, (x + 0.5f) / fade));
            opacity *= color.A / 255f;

            float source = x + _offset;
            int column = (int)source;
            float part = source - column;
            for (int y = 0; y < _height; y++)
            {
                float alpha = Alpha(column, y) * (1 - part) + Alpha(column + 1, y) * part;
                _pixels[y * width + x] = (int)(alpha * opacity + 0.5f) << 24 | rgb;
            }
        }
        var data = _view!.LockBits(new Rectangle(0, 0, width, _height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(_pixels, 0, data.Scan0, _pixels.Length);
        _view.UnlockBits(data);
        g.DrawImage(_view, new Rectangle(left, top, width, _height), 0, 0, width, _height, GraphicsUnit.Pixel);
        return true;
    }

    /// <summary>Opacity of the endlessly repeated title at this position.</summary>
    private float Alpha(int x, int y)
    {
        int period = (int)_period;
        if (x >= period) x -= period;
        return x < _stripWidth ? _strip[y * _stripWidth + x] : 0;
    }

    private bool Prepare(Graphics g, (string Text, Font Font, int Width, float FracX, float FracY) key, RectangleF area, float scale)
    {
        using var format = new StringFormat(StringFormatFlags.NoWrap);
        float textWidth = g.MeasureString(key.Text, key.Font, PointF.Empty, format).Width;
        if (textWidth <= area.Width || key.Width < 1)
        {
            Clear();
            _fits = key;
            return false;
        }

        _fits = null;
        _key = key;
        _scale = scale;
        _stripWidth = (int)MathF.Ceiling(textWidth) + 1;
        _height = (int)MathF.Ceiling(area.Height) + 1;
        // At least as long as the view, so that no more than two copies are ever in sight.
        _period = Math.Max(_stripWidth + (int)(Gap * scale), key.Width + 1);
        if (_text != key.Text || _offset >= _period)
        {
            _text = key.Text;
            Rest();
        }

        using var strip = new Bitmap(_stripWidth, _height, PixelFormat.Format32bppArgb);
        using (var sg = Graphics.FromImage(strip))
        {
            sg.TextRenderingHint = TextRenderingHint.AntiAlias;
            sg.DrawString(key.Text, key.Font, Brushes.White, key.FracX, key.FracY, format);
        }
        var pixels = new int[_stripWidth * _height];
        var data = strip.LockBits(new Rectangle(0, 0, _stripWidth, _height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
        strip.UnlockBits(data);
        _strip = Array.ConvertAll(pixels, p => (byte)(p >>> 24));

        _view?.Dispose();
        _view = new Bitmap(key.Width, _height, PixelFormat.Format32bppArgb);
        _pixels = new int[key.Width * _height];
        return true;
    }

    public void Dispose() => _view?.Dispose();
}
