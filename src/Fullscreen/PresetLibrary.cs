using System.IO;

namespace TaskbarEQ.Fullscreen;

/// <summary>A MilkDrop preset.</summary>
/// <param name="Id">Its name for the ones that come with the app, its place in the presets folder for the others.</param>
internal sealed record Preset(string Id, Func<byte[]> Read, bool IsBuiltIn = false)
{
    /// <summary>The folder that the menu shows the ones that come with the app in.</summary>
    public const string BuiltInFolder = "Default";

    public string Name { get; } = IsBuiltIn ? Id : System.IO.Path.GetFileNameWithoutExtension(Id);

    /// <summary>The folder it is in, as a path inside the presets folder; "" if it is in none.</summary>
    public string Folder { get; } = IsBuiltIn ? BuiltInFolder : System.IO.Path.GetDirectoryName(Id) ?? "";

    /// <summary>What a search looks at: the folder and the name.</summary>
    public string Path { get; } = IsBuiltIn ? System.IO.Path.Combine(BuiltInFolder, Id) : Id;
}

/// <summary>The presets to play: the ones that come with the app, and the user's own in <see cref="DefaultFolder"/>.</summary>
internal static class PresetLibrary
{
    private const string BuiltInPrefix = "Preset:";
    private const long LargestPreset = 4 << 20; // real ones have up to a few hundred kilobytes

    public static string DefaultFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TaskbarEQ", "Presets");

    /// <summary>The presets that come with the app.</summary>
    public static IReadOnlyList<Preset> BuiltIn { get; } = typeof(PresetLibrary).Assembly.GetManifestResourceNames()
        .Where(n => n.StartsWith(BuiltInPrefix, StringComparison.Ordinal))
        .Order(StringComparer.Ordinal)
        .Select(n => new Preset(n[BuiltInPrefix.Length..], () => ReadResource(n), IsBuiltIn: true))
        .ToList();

    /// <summary>The presets in a folder and the folders inside it.</summary>
    public static List<Preset> Find(string folder)
    {
        var found = new List<Preset>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
        try
        {
            if (!Directory.Exists(folder)) return found;
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.milk", options))
            {
                if (file.Length is 0 or > LargestPreset) continue;
                string path = file.FullName;
                found.Add(new Preset(Path.GetRelativePath(folder, path), () => File.ReadAllBytes(path)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Could not read all presets: {ex.Message}");
        }
        return found;
    }

    private static byte[] ReadResource(string name)
    {
        using var stream = typeof(PresetLibrary).Assembly.GetManifestResourceStream(name)!;
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        return data;
    }
}
