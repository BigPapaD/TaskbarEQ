using System.IO;

namespace TaskbarEQ.Fullscreen;

/// <summary>A row of the preset menu: a preset, or a folder to open.</summary>
/// <param name="Name">What it says.</param>
/// <param name="Note">Said at the right: how many presets are in the folder, or where a found preset comes from.</param>
/// <param name="Folder">The folder that it opens, "" for the outermost one; null for a preset.</param>
/// <param name="GoesUp">Whether that is the folder around the one that is open.</param>
internal sealed record PresetMenuRow(string Name, string Note, Preset? Preset, string? Folder = null, bool GoesUp = false)
{
    public bool IsSameAs(PresetMenuRow other) => Preset?.Id == other.Preset?.Id && SameFolder(Folder, other.Folder);

    public static bool SameFolder(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// What the preset menu lists: the folders and presets in the folder that is open, or every preset that fits the search. Also
/// which row is selected and how far it is scrolled.
/// </summary>
/// <param name="rows">How many fit in the menu at once.</param>
internal sealed class PresetMenuList(int rows)
{
    private const int LongestSearch = 60;
    private List<Preset> _all = [];
    private List<PresetMenuRow> _shown = [];

    public string Search { get; private set; } = "";

    /// <summary>The folder that is open, "" for the outermost one.</summary>
    public string Folder { get; private set; } = "";

    public IReadOnlyList<PresetMenuRow> Shown => _shown;

    /// <summary>How many presets fit the search, or are in the open folder and the ones inside it.</summary>
    public int Count { get; private set; }

    /// <summary>Counted in <see cref="Shown"/>; -1 if nothing fits the search.</summary>
    public int Selected { get; private set; } = -1;

    /// <summary>The first one that is visible.</summary>
    public int Top { get; private set; }

    public int LastTop => Math.Max(0, _shown.Count - rows);

    public PresetMenuRow? Current => Selected < 0 ? null : _shown[Selected];

    /// <summary>Changes what there is to choose from; the search, the folder and the selected row stay.</summary>
    public void SetPresets(IEnumerable<Preset> presets)
    {
        _all = presets.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.Id, StringComparer.Ordinal).ToList();
        while (Folder.Length > 0 && !_all.Any(p => IsInside(p, Folder))) Folder = Parent(Folder);
        Refill(Current);
    }

    /// <summary>Opens the folder with this preset and selects it.</summary>
    public void GoTo(string id)
    {
        if (_all.Find(p => p.Id == id) is not Preset preset) return;
        Search = "";
        Folder = preset.Folder;
        Refill(new PresetMenuRow("", "", preset));
    }

    /// <summary>Opens the selected folder.</summary>
    /// <returns>False if a preset is selected, or nothing.</returns>
    public bool Open()
    {
        if (Current is not { Folder: string folder } row) return false;
        if (row.GoesUp) return GoUp();
        Folder = folder;
        Refill(null);
        return true;
    }

    /// <summary>Goes to the folder around the one that is open, and selects the one it comes from.</summary>
    /// <returns>False if there is none, or while searching.</returns>
    public bool GoUp()
    {
        if (Folder.Length == 0 || Search.Length > 0) return false;
        string from = Folder;
        Folder = Parent(from);
        Refill(new PresetMenuRow("", "", null, from));
        return true;
    }

    public void SelectRow(int row)
    {
        if (row >= 0 && row < rows && Top + row < _shown.Count) Selected = Top + row;
    }

    public void Type(char letter)
    {
        if (char.IsControl(letter) || Search.Length >= LongestSearch || letter == ' ' && Search.Length == 0) return;
        Search += letter;
        Refill(null);
    }

    /// <summary>Takes back the last letter, or all of them. Without a search left, the folder with the selected preset opens.</summary>
    public void Erase(bool all)
    {
        if (Search.Length == 0) return;
        var selected = Current;
        // An emoji is two chars, and half of one can't be drawn.
        int last = Search.Length > 1 && char.IsLowSurrogate(Search[^1]) ? 2 : 1;
        Search = all ? "" : Search[..^last];
        if (Search.Length == 0 && selected?.Preset is Preset preset) Folder = preset.Folder;
        Refill(selected);
    }

    /// <summary>Moves the selection, and the list along with it.</summary>
    public void Move(int by)
    {
        if (_shown.Count == 0) return;
        Selected = (int)Math.Clamp((long)Selected + by, 0, _shown.Count - 1);
        Top = Math.Clamp(Top, Math.Max(0, Selected - rows + 1), Selected);
    }

    /// <summary>Scrolls without moving the selection.</summary>
    public void ScrollTo(int top) => Top = Math.Clamp(top, 0, LastTop);

    /// <param name="select">The row to select and bring into the middle, if it is still there.</param>
    private void Refill(PresetMenuRow? select)
    {
        _shown = Search.Length > 0 ? Found() : InFolder();
        int at = select is null ? -1 : _shown.FindIndex(r => r.IsSameAs(select));
        // Otherwise the first one, but not the way back.
        Selected = at >= 0 ? at : Math.Min(_shown.Count - 1, _shown.Count > 0 && _shown[0].GoesUp ? 1 : 0);
        Top = at >= 0 ? Math.Clamp(at - rows / 2, 0, LastTop) : 0;
    }

    private List<PresetMenuRow> Found()
    {
        var words = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var found = _all.Where(p => words.All(w => p.Path.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(p => p.IsBuiltIn ? 0 : 1).Select(p => new PresetMenuRow(p.Name, Path.GetFileName(p.Folder), p)).ToList();
        Count = found.Count;
        return found;
    }

    private List<PresetMenuRow> InFolder()
    {
        var folders = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // with the number of presets inside
        var presets = new List<PresetMenuRow>();
        int start = Folder.Length == 0 ? 0 : Folder.Length + 1;
        Count = 0;
        foreach (var preset in _all)
        {
            if (!IsInside(preset, Folder)) continue;
            Count++;
            if (preset.Folder.Length == Folder.Length)
            {
                presets.Add(new PresetMenuRow(preset.Name, "", preset));
                continue;
            }
            int end = preset.Folder.IndexOf(Path.DirectorySeparatorChar, start);
            string folder = end < 0 ? preset.Folder : preset.Folder[..end];
            folders[folder] = folders.GetValueOrDefault(folder) + 1;
        }

        var list = new List<PresetMenuRow>();
        if (Folder.Length > 0) list.Add(new PresetMenuRow(Folder, "Back", null, Parent(Folder), GoesUp: true));
        list.AddRange(folders.OrderBy(f => PresetMenuRow.SameFolder(f.Key, Preset.BuiltInFolder) ? 0 : 1)
            .ThenBy(f => f.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(f => new PresetMenuRow(Path.GetFileName(f.Key), f.Value.ToString("N0"), null, f.Key)));
        list.AddRange(presets);
        return list;
    }

    public bool IsPlayingInside(PresetMenuRow row, string? playing) =>
        row.Folder is string folder && _all.Find(p => p.Id == playing) is Preset preset && IsInside(preset, folder);

    private static string Parent(string folder) => Path.GetDirectoryName(folder) ?? "";

    private static bool IsInside(Preset preset, string folder) => folder.Length == 0
        || preset.Folder.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
            && (preset.Folder.Length == folder.Length || preset.Folder[folder.Length] == Path.DirectorySeparatorChar);
}
