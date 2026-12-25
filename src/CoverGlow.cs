using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace TaskbarEQ;

/// <summary>Accent lighting: a soft glow around the album art, each side in the colours of that side of the picture.</summary>
internal sealed class CoverGlow : IDisposable
{
    private const float Saturation = 1.6f;
    private const float MinBrightness = 190; // dark covers are brightened up to this on a dark taskbar...
    private const float MaxLift = 3; // ...but not endlessly, or a black cover would show coloured noise

    private Bitmap? _glow;
    private Image? _source;
    private (int Reach, bool Light) _key;

    /// <summary>Draws the glow around <paramref name="rect"/>, where the cover itself goes on top afterwards.</summary>
    /// <param name="cover">The original artwork; only identifies the picture.</param>
    /// <param name="scaled">The same artwork as a small square.</param>
    /// <param name="strength">1 is the normal glow; the beat pulse goes below and above that.</param>
    public void Draw(Graphics g, Image cover, Bitmap scaled, RectangleF rect, int reach, bool light, float strength)
    {
        if (reach < 2) return;
        if (_glow is null || !ReferenceEquals(_source, cover) || _key != (reach, light) || _glow.Width != scaled.Width + 2 * reach)
        {
            _glow?.Dispose();
            _glow = Build(scaled, reach, light);
            _source = cover;
            _key = (reach, light);
        }
        var target = RectangleF.Inflate(rect, reach, reach);
        if (Math.Abs(strength - 1) < 0.01f)
        {
            g.DrawImage(_glow, target);
            return;
        }
        using var attributes = new ImageAttributes();
        attributes.SetColorMatrix(new ColorMatrix { Matrix33 = strength });
        PointF[] corners = [target.Location, new(target.Right, target.Top), new(target.Left, target.Bottom)];
        g.DrawImage(_glow, corners, new RectangleF(0, 0, _glow.Width, _glow.Height), GraphicsUnit.Pixel, attributes);
    }

    private static Bitmap Build(Bitmap cover, int reach, bool light)
    {
        int size = cover.Width;
        int full = size + 2 * reach;
        var source = new int[size * size];
        var data = cover.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        Marshal.Copy(data.Scan0, source, 0, source.Length);
        cover.UnlockBits(data);

        // The picture, a little enlarged, blurred so that it reaches zero exactly at the edge of the bitmap.
        int grow = Math.Max(1, reach / 4);
        var channels = new float[4][];
        for (int c = 0; c < 4; c++)
        {
            var plane = new float[full * full];
            for (int y = reach - grow; y < reach + size + grow; y++)
            {
                int sy = Math.Clamp(y - reach, 0, size - 1);
                for (int x = reach - grow; x < reach + size + grow; x++)
                {
                    int sx = Math.Clamp(x - reach, 0, size - 1);
                    plane[y * full + x] = source[sy * size + sx] >> (8 * c) & 0xFF;
                }
            }
            int left = reach - grow;
            for (int pass = 3; pass > 0; pass--)
            {
                int radius = left / pass;
                left -= radius;
                if (radius == 0) continue;
                plane = Blur(Blur(plane, full, radius), full, radius); // each call also swaps rows and columns
            }
            channels[c] = plane;
        }

        var result = new int[full * full];
        for (int i = 0; i < result.Length; i++)
        {
            float a = channels[3][i];
            if (a < 0.5f) continue;
            float b = channels[0][i] / a * 255, g = channels[1][i] / a * 255, r = channels[2][i] / a * 255;
            float grey = 0.3f * r + 0.59f * g + 0.11f * b;
            r = Math.Max(0, grey + (r - grey) * Saturation);
            g = Math.Max(0, grey + (g - grey) * Saturation);
            b = Math.Max(0, grey + (b - grey) * Saturation);
            float max = Math.Max(1, Math.Max(r, Math.Max(g, b)));
            float lift = max > 255 ? 255 / max : light ? 1 : Math.Clamp(MinBrightness / max, 1, MaxLift);
            // A slower fall-off than the plain blur, so that the light is noticeable at this small size.
            int alpha = (int)(255 * MathF.Pow(Math.Min(1, a / 255), 0.6f));
            result[i] = alpha << 24 | (int)Math.Min(255, r * lift) << 16 | (int)Math.Min(255, g * lift) << 8 | (int)Math.Min(255, b * lift);
        }

        var glow = new Bitmap(full, full, PixelFormat.Format32bppArgb);
        data = glow.LockBits(new Rectangle(0, 0, full, full), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(result, 0, data.Scan0, result.Length);
        glow.UnlockBits(data);
        return glow;
    }

    /// <summary>Box blur along the rows; the result is transposed.</summary>
    private static float[] Blur(float[] plane, int size, int radius)
    {
        var result = new float[plane.Length];
        float scale = 1f / (2 * radius + 1);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float sum = 0;
                int to = Math.Min(size - 1, x + radius);
                for (int k = Math.Max(0, x - radius); k <= to; k++) sum += plane[y * size + k];
                result[x * size + y] = sum * scale;
            }
        }
        return result;
    }

    public void Dispose() => _glow?.Dispose();
}
