namespace TaskbarEQ;

/// <summary>Decides which displays show the player.</summary>
internal static class DisplayPlan
{
    /// <summary>Stands for the main display in the settings, whichever that is at the moment.</summary>
    public const string Main = "Main";

    public static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The chosen displays, plus <paramref name="refuge"/> while something fullscreen covers one of them. The player also
    /// stays where it is covered: it can't be seen there, and it notices when the display is free again.
    /// </summary>
    /// <param name="taskbars">Device names of the displays that have a taskbar, the main one first.</param>
    /// <param name="chosen">From the settings. Without any that has a taskbar, the player goes to the main display.</param>
    /// <param name="refuge">Where the player moves to; null: nowhere.</param>
    /// <param name="covered">Tells whether something fullscreen covers the player on a display.</param>
    public static IReadOnlyList<string> Displays(IReadOnlyList<string> taskbars, IEnumerable<string> chosen, string? refuge,
        Func<string, bool> covered)
    {
        if (taskbars.Count == 0) return [];
        var displays = chosen.Select(Find).OfType<string>().Distinct().ToList();
        if (displays.Count == 0) displays.Add(taskbars[0]);
        if (refuge is not null && Find(refuge) is string free && !displays.Contains(free) && displays.Any(covered)) displays.Add(free);
        return displays;

        string? Find(string display) => display == Main ? taskbars[0] : taskbars.FirstOrDefault(t => Same(t, display));
    }
}
