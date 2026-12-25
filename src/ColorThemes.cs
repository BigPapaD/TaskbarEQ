using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace TaskbarEQ;

/// <summary>Visualizer colours for quiet, medium and loud (or low, middle and top).</summary>
internal readonly record struct Palette(Color Low, Color Mid, Color High);

internal static class ColorThemes
{
    /// <summary>The Winamp look: green at the bottom, through yellow, to red at the top.</summary>
    public static readonly Palette Classic =
        new(Color.FromArgb(24, 210, 64), Color.FromArgb(240, 222, 40), Color.FromArgb(238, 48, 32));

    public static readonly (ColorTheme Theme, string Name)[] All =
    [
        (ColorTheme.AlbumArt, "Album art"),
        (ColorTheme.Ocean, "Ocean"),
        (ColorTheme.Sunset, "Sunset"),
        (ColorTheme.Neon, "Neon"),
        (ColorTheme.Aurora, "Aurora"),
        (ColorTheme.Ember, "Ember"),
        (ColorTheme.Mono, "Mono"),
        (ColorTheme.Custom, "My colors"),
    ];

    /// <summary>The colours to draw with right now.</summary>
    /// <param name="album">Colours of the current cover, if there is one.</param>
    public static Palette Resolve(AppSettings settings, Palette? album, bool light) =>
        settings.UseColorTheme ? Get(settings.ColorTheme, settings, album, light) : Classic;

    public static Palette Get(ColorTheme theme, AppSettings settings, Palette? album, bool light) => theme switch
    {
        // Your own colours are used exactly as picked, and so is the fallback for songs without a picture.
        ColorTheme.Custom => new Palette(Parse(settings.CustomLow, Classic.Low), Parse(settings.CustomMid, Classic.Mid),
            Parse(settings.CustomHigh, Classic.High)),
        ColorTheme.AlbumArt => album is Palette p ? Readable(p, light) : Classic,
        ColorTheme.Ocean => Readable(Rgb(0x1E78FF, 0x14C8E6, 0xAAFFEB), light),
        ColorTheme.Sunset => Readable(Rgb(0x9646DC, 0xFF5082, 0xFFBE46), light),
        ColorTheme.Neon => Readable(Rgb(0x00E6FF, 0x965AFF, 0xFF32C8), light),
        ColorTheme.Aurora => Readable(Rgb(0x1EDC96, 0x32AAE6, 0xAA5AF0), light),
        ColorTheme.Ember => Readable(Rgb(0xC81E1E, 0xFF7814, 0xFFE678), light),
        ColorTheme.Mono => light ? Rgb(0x8C8C8C, 0x5A5A5A, 0x1E1E1E) : Rgb(0x828282, 0xBEBEBE, 0xFFFFFF),
        _ => Classic,
    };

    private static Palette Rgb(int low, int mid, int high) =>
        new(Color.FromArgb(255 << 24 | low), Color.FromArgb(255 << 24 | mid), Color.FromArgb(255 << 24 | high));

    public static Color Parse(string? text, Color fallback)
    {
        try
        {
            return text is { Length: 7 } && text[0] == '#' ? Color.FromArgb(255 << 24 | Convert.ToInt32(text[1..], 16)) : fallback;
        }
        catch (FormatException)
        {
            return fallback; // edited by hand
        }
    }

    public static string Format(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static Color Mix(Color a, Color b, float t) => Color.FromArgb(
        (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    public static float Brightness(Color c) => 0.3f * c.R + 0.59f * c.G + 0.11f * c.B;

    /// <summary>Keeps colours from sinking into the taskbar: not too dark on a dark one, not too pale on a light one.</summary>
    private static Palette Readable(Palette p, bool light) => new(Readable(p.Low, light), Readable(p.Mid, light), Readable(p.High, light));

    private static Color Readable(Color c, bool light)
    {
        const float darkest = 85, palest = 160;
        float brightness = Brightness(c);
        if (light) return brightness <= palest ? c : Mix(Color.Black, c, palest / brightness);
        int max = Math.Max(c.R, Math.Max(c.G, c.B));
        if (brightness < darkest && max >= 30)
        {
            // Brighten within the same hue first; white would turn a dark blue grey. (Near black has no real hue.)
            c = Mix(Color.Black, c, Math.Min(darkest / brightness, 255f / max));
            brightness = Brightness(c);
        }
        return brightness >= darkest ? c : Mix(c, Color.White, (darkest - brightness) / (255 - brightness));
    }
}

/// <summary>Picks three colours out of the album art. Remembers the result, so it can be asked in every frame.</summary>
internal sealed class AlbumColors
{
    private const int Size = 32;
    private const int KeepMs = 3000; // the next song's picture often arrives a moment after its title

    private Image? _source;
    private Palette? _palette;
    private long _seenAt;

    public Palette? Get(Image? cover)
    {
        if (cover is null)
        {
            // Not touched further: the controller has disposed the old picture by now.
            _source = null;
            return Environment.TickCount64 - _seenAt < KeepMs ? _palette : null;
        }
        _seenAt = Environment.TickCount64;
        if (!ReferenceEquals(cover, _source))
        {
            _source = cover;
            _palette = Pick(cover);
        }
        return _palette;
    }

    private static Palette Pick(Image cover)
    {
        var pixels = new int[Size * Size];
        using (var small = new Bitmap(Size, Size, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                g.DrawImage(cover, new Rectangle(0, 0, Size, Size));
            }
            var data = small.LockBits(new Rectangle(0, 0, Size, Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            small.UnlockBits(data);
        }

        // Group similar pixels. Vivid groups count for more than their size: on a mostly black cover the one
        // bright shape is what people remember.
        var groups = pixels.Select(p => Color.FromArgb(p)).Where(c => c.A > 128)
            .GroupBy(c => (c.R / 43, c.G / 43, c.B / 43))
            .Select(group =>
            {
                var color = Color.FromArgb((int)group.Average(c => c.R), (int)group.Average(c => c.G), (int)group.Average(c => c.B));
                int max = Math.Max(color.R, Math.Max(color.G, color.B)), min = Math.Min(color.R, Math.Min(color.G, color.B));
                float vivid = (max - min) / 255f;
                return (Color: color, Score: MathF.Sqrt(group.Count()) * (0.04f + vivid + 0.1f * max / 255f));
            })
            .OrderByDescending(x => x.Score)
            .ToList();
        if (groups.Count == 0) return ColorThemes.Classic;

        var picked = new List<Color>();
        float enough = groups[0].Score * 0.12f; // leaves out specks
        foreach (var (color, score) in groups)
        {
            if (score < enough || picked.Count == 3) break;
            if (picked.All(other => Distance(other, color) > 90)) picked.Add(color);
        }

        // A cover in one or two colours: shades of those make up the rest.
        if (picked.Count == 1)
        {
            picked.Add(ColorThemes.Mix(picked[0], Color.White, 0.35f));
            picked.Add(ColorThemes.Mix(picked[0], Color.White, 0.7f));
        }
        else if (picked.Count == 2)
        {
            picked.Add(ColorThemes.Mix(picked[0], picked[1], 0.5f));
        }
        picked.Sort((a, b) => ColorThemes.Brightness(a).CompareTo(ColorThemes.Brightness(b)));
        return new Palette(picked[0], picked[1], picked[2]);
    }

    private static float Distance(Color a, Color b)
    {
        int r = a.R - b.R, g = a.G - b.G, blue = a.B - b.B;
        return MathF.Sqrt(r * r + g * g + blue * blue);
    }
}
