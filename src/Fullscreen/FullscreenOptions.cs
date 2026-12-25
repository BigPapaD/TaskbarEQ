namespace TaskbarEQ.Fullscreen;

/// <summary>The settings of the fullscreen visualizer at the moment it opens.</summary>
/// <param name="Strength">0..1: how fast everything moves and how large the sound waves are.</param>
/// <param name="Changes">Another preset from time to time; otherwise it begins with <paramref name="First"/> and stays there.</param>
/// <param name="First">The preset that was on last time.</param>
/// <param name="Display">Device name of the display to fill; null: all of them.</param>
internal sealed record FullscreenOptions(float Strength, bool Changes, string? First, string? Display)
{
    public static FullscreenOptions From(AppSettings s) => new(Math.Clamp(s.FullscreenStrength, 0, 100) / 100f,
        s.FullscreenChanges, s.FullscreenChanges ? null : s.FullscreenPreset, s.FullscreenDisplay);

    /// <summary>How fast time passes for the presets, 1 being normal.</summary>
    public float Speed => 0.4f + 0.6f * Strength;

    /// <summary>How large the sound waves are, 1 being the full height that the presets expect.</summary>
    public float WaveSize => 0.3f + 0.7f * Strength;

    /// <summary>The displays to fill, the most important one first.</summary>
    /// <param name="current">The display with the mouse; also used while the chosen one isn't connected.</param>
    public IReadOnlyList<string> Displays(IEnumerable<string> connected, string current)
    {
        var all = connected.OrderBy(d => d == current ? 0 : 1).ToList();
        if (Display is null) return all;
        return [all.Find(d => string.Equals(d, Display, StringComparison.OrdinalIgnoreCase)) ?? current];
    }
}
