namespace TaskbarEQ.Native;

/// <summary>Tells which program belongs to an app id from Windows' media controls.</summary>
internal static class AppNames
{
    // Firefox and its relatives use a number made from their folder.
    private static readonly string[] FirefoxFamily = ["firefox", "librewolf", "waterfox", "zen", "floorp"];

    public static bool Matches(string appId, string processName)
    {
        string process = Simplify(processName);
        if (process.Length == 0) return false;
        if (process == "tidalplayer") return appId.Contains("tidal", StringComparison.OrdinalIgnoreCase); // TIDAL's window and its sound are separate programs
        if (appId.Length == 16 && appId.All(char.IsAsciiHexDigit)) return FirefoxFamily.Contains(process);
        // Web apps installed from Edge have an id of their own, but Edge plays their sound.
        if (appId.Contains("_pd8mbgmqs65xy", StringComparison.OrdinalIgnoreCase)) return process == "msedge";

        int bang = appId.IndexOf('!');
        string id = bang > 0 ? appId[..bang] : appId;
        // A short name must be a whole word of the id ("vlc.exe"); a longer one may be part of a word, and may have
        // spaces that the id doesn't ("YouTube Music" and "com.github.th-ch.youtube-music").
        return id.Split(['.', '_', '-', ' ', '\\', '/']).Any(word => Simplify(word) == process)
            || process.Length >= 5 && Simplify(id).Contains(process);
    }

    private static string Simplify(string name) => new(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
