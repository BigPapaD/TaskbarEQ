using System.Drawing.Drawing2D;
using Microsoft.Win32;

namespace TaskbarEQ;

/// <summary>Icon glyphs from the Windows icon font plus a few drawing helpers.</summary>
internal static class Glyphs
{
    public const string Play = "";
    public const string Pause = "";
    public const string Previous = "";
    public const string Next = "";
    public const string FastForward = "\uEB9D";
    public const string MusicNote = "";

    public static readonly string FontFamilyName =
        IsFontInstalled("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    /// <summary>The app's icon in all its sizes.</summary>
    public static readonly Icon AppIcon = new(typeof(Glyphs).Assembly.GetManifestResourceStream("TaskbarEQ.ico")!);

    public static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0)
        {
            path.AddRectangle(r);
            return path;
        }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>True when the taskbar uses the light theme.</summary>
    public static bool IsLightTaskbar()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("SystemUsesLightTheme") is int v && v != 0;
    }

    private static bool IsFontInstalled(string name)
    {
        using var font = new Font(name, 10f);
        return string.Equals(font.Name, name, StringComparison.OrdinalIgnoreCase);
    }
}
