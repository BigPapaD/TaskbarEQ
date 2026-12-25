namespace TaskbarEQ.Fullscreen;

/// <summary>What the preset menu lists: every preset that fits the search, which one is selected and how far it is scrolled.</summary>
/// <param name="rows">How many fit in the menu at once.</param>
internal sealed class PresetMenuList(int rows)
{
    private const int LongestSearch = 60;
    private List<Preset> _all = [];
    private List<Preset> _shown = [];

    public int Rows => rows;
    public string Search { get; private set; } = "";
    public IReadOnlyList<Preset> Shown => _shown;

    /// <summary>Counted in <see cref="Shown"/>; -1 if nothing fits the search.</summary>
    public int Selected { get; private set; } = -1;

    /// <summary>The first one that is visible.</summary>
    public int Top { get; private set; }

    public int LastTop => Math.Max(0, _shown.Count - rows);

    public Preset? Current => Selected < 0 ? null : _shown[Selected];

    /// <summary>Changes what there is to choose from; the search and the selected preset stay.</summary>
    public void SetPresets(IEnumerable<Preset> presets)
    {
        string? selected = Current?.Id;
        _all = presets.OrderBy(p => p.IsBuiltIn ? 0 : 1).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(p => p.Id, StringComparer.Ordinal).ToList();
        Filter();
        if (selected is not null) Select(selected);
    }

    /// <summary>Selects this preset and brings it into the middle, if it fits the search.</summary>
    public void Select(string id)
    {
        int at = _shown.FindIndex(p => p.Id == id);
        if (at < 0) return;
        Selected = at;
        Top = Math.Clamp(at - rows / 2, 0, LastTop);
    }

    public void SelectRow(int row)
    {
        if (row >= 0 && row < rows && Top + row < _shown.Count) Selected = Top + row;
    }

    public void Type(char letter)
    {
        if (char.IsControl(letter) || Search.Length >= LongestSearch || letter == ' ' && Search.Length == 0) return;
        Search += letter;
        Filter();
    }

    /// <summary>Takes back the last letter, or all of them.</summary>
    public void Erase(bool all)
    {
        if (Search.Length == 0) return;
        string? selected = Current?.Id;
        // An emoji is two chars, and half of one can't be drawn.
        int last = Search.Length > 1 && char.IsLowSurrogate(Search[^1]) ? 2 : 1;
        Search = all ? "" : Search[..^last];
        Filter();
        if (selected is not null) Select(selected);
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

    private void Filter()
    {
        var words = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _shown = _all.Where(p => words.All(w => p.Id.Contains(w, StringComparison.CurrentCultureIgnoreCase))).ToList();
        Selected = _shown.Count > 0 ? 0 : -1;
        Top = 0;
    }
}
