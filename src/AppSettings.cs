using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace TaskbarEQ;

/// <summary>What the visualizer shows. A click on it moves to the next one, in this order.</summary>
internal enum VisualizerMode { Bars, Wave, FilledWave, MirroredBars, Curve, StereoMeter, Spectrogram }

/// <summary>Looks of the plain bars: LED segments, or solid bars coloured Normal / Fire / Line.</summary>
internal enum VisualizerStyle { Segmented, Normal, Fire, Line }

internal enum VisualizerWidth { Small, Medium, Large }

/// <summary>Where the visualizer's colours come from while color themes are on.</summary>
internal enum ColorTheme { AlbumArt, Ocean, Sunset, Neon, Aurora, Ember, Mono, Custom }

/// <summary>The side of the taskbar that the player goes to.</summary>
internal enum WidgetPlacement
{
    Auto,
    Left,
    Right,
}

/// <summary>What the forward button does.</summary>
internal enum ForwardAction { NextTrack, Skip10Seconds, Skip30Seconds }

internal sealed class AppSettings
{
    private static readonly string DefaultPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TaskbarEQ", "settings.json");

    private string _file = DefaultPath;

    private static string BackupOf(string file) => file + ".bak"; // the settings before the last change

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public string? PreferredSource { get; set; }
    public WidgetPlacement Placement { get; set; } = WidgetPlacement.Auto;
    public bool ShowCover { get; set; } = true;
    public bool ShowTitle { get; set; } = true;

    /// <summary>A glow around the album art in its own colours.</summary>
    public bool CoverGlow { get; set; } = true;

    /// <summary>The glow brightens with the bass.</summary>
    public bool BeatPulse { get; set; } = true;

    [JsonIgnore]
    public bool PulseActive => BeatPulse && CoverGlow && ShowCover;

    /// <summary>Titles that don't fit slide past instead of ending in "...".</summary>
    public bool ScrollTitle { get; set; } = true;

    /// <summary>Stop drawing and listening while something fullscreen covers the taskbar.</summary>
    public bool PauseInFullscreen { get; set; } = true;

    /// <summary>Take the player off the taskbar when nothing has been playing for a while.</summary>
    /// <remarks>
    /// Was on by default and stored as "HideWhenIdle" up to version 1.9.0, in every settings file. The new name makes
    /// those files start over with it off.
    /// </remarks>
    [JsonPropertyName("AutoHide")]
    public bool HideWhenIdle { get; set; }
    public int HideAfterSeconds { get; set; } = 60;

    // ---- visualizer colours; without a theme they are the classic green, yellow and red
    public bool UseColorTheme { get; set; } = true;
    public ColorTheme ColorTheme { get; set; } = ColorTheme.AlbumArt;
    public string CustomLow { get; set; } = "#00B4FF";
    public string CustomMid { get; set; } = "#8C5AFF";
    public string CustomHigh { get; set; } = "#FF4BA0";

    // ---- what the visualizer listens to
    /// <summary>Id of the output or input; null = the default output, also when Windows switches to another one.</summary>
    public string? AudioDevice { get; set; }

    /// <summary>Its name, to show while it isn't connected.</summary>
    public string? AudioDeviceName { get; set; }

    // ---- visualizer and buttons
    public bool ShowVisualizer { get; set; } = true;
    public VisualizerMode VisualizerMode { get; set; } = VisualizerMode.Bars;
    public VisualizerStyle VisualizerStyle { get; set; } = VisualizerStyle.Segmented;
    public int VisualizerBands { get; set; } = 20;
    public VisualizerWidth VisualizerWidth { get; set; } = VisualizerWidth.Medium;
    public bool ShowPeaks { get; set; } = true;
    public bool ShowPrevious { get; set; }
    public bool ShowPlayPause { get; set; } = true;
    public bool ShowNext { get; set; } = true;
    public ForwardAction ForwardAction { get; set; } = ForwardAction.NextTrack;

    // ---- fullscreen visualizer
    /// <summary>Device name of the display it fills; null = all of them.</summary>
    public string? FullscreenDisplay { get; set; }

    /// <summary>Another preset from time to time; otherwise only with the arrow keys.</summary>
    public bool FullscreenChanges { get; set; } = true;

    /// <summary>The preset that was on last.</summary>
    public string? FullscreenPreset { get; set; }

    /// <summary>The warning about flashing lights has been shown.</summary>
    public bool FullscreenWarned { get; set; }

    /// <summary>How fast it moves and how large the sound waves are, in percent.</summary>
    public int FullscreenStrength { get; set; } = 75;

    /// <summary>How many seconds to hold the mouse button down on the visualizer to open it.</summary>
    public int FullscreenHoldSeconds { get; set; } = 5;

    public const int ShortestHold = 1, LongestHold = 10;

    [JsonIgnore]
    public int HoldSeconds => Math.Clamp(FullscreenHoldSeconds, ShortestHold, LongestHold);

    /// <summary>Frequency bands the current mode needs; the bar count setting is for the two bar modes.</summary>
    [JsonIgnore]
    public int Bands => VisualizerMode switch
    {
        VisualizerMode.Curve => 24,
        VisualizerMode.Spectrogram => 32,
        _ => VisualizerBands,
    };

    /// <summary>The number of bars only matters to these modes.</summary>
    [JsonIgnore]
    public bool UsesBarCount => VisualizerMode is VisualizerMode.Bars or VisualizerMode.MirroredBars;

    [JsonIgnore]
    public bool UsesPeaks => UsesBarCount || VisualizerMode == VisualizerMode.StereoMeter;

    // ---- displays: device names such as \\.\DISPLAY2, or DisplayPlan.Main
    /// <summary>The displays whose taskbars show the player; never empty.</summary>
    public List<string> Displays { get; set; } = [];

    /// <summary>Where the player goes while something fullscreen covers it; null = it stays.</summary>
    public string? MoveInFullscreen { get; set; }

    /// <summary>The only display with the player, as stored up to version 1.18. Only read, to fill <see cref="Displays"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Monitor { get; set; }

    /// <summary>Shows the player on this display too, or no longer. The last one stays.</summary>
    public void SwitchDisplay(string display)
    {
        if (Displays.RemoveAll(d => DisplayPlan.Same(d, display)) == 0 || Displays.Count == 0) Displays.Add(display);
    }

    /// <param name="file">Where they are kept; the tests use a file of their own.</param>
    public static AppSettings Load(string? file = null)
    {
        file ??= DefaultPath;
        var settings = Read(file) ?? Read(BackupOf(file)) ?? new AppSettings();
        settings._file = file;
        settings.Displays = (settings.Displays ?? []).Where(d => !string.IsNullOrEmpty(d)).ToList();
        if (settings.Displays.Count == 0) settings.Displays.Add(settings.Monitor ?? DisplayPlan.Main);
        settings.Monitor = null;
        settings.EnsureSomethingVisible();
        return settings;
    }

    /// <summary>Reads a settings file; null if there is none or it is damaged. Leaves out values that make no sense.</summary>
    private static AppSettings? Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject values) return null;
            foreach (var (name, value) in values.ToList())
            {
                try
                {
                    _ = new JsonObject { [name] = value?.DeepClone() }.Deserialize<AppSettings>(JsonOptions);
                }
                catch (JsonException)
                {
                    // Edited by hand, or from another version: only this setting goes back to its default.
                    Log.Write($"Ignored the setting {name} in {Path.GetFileName(path)}");
                    values.Remove(name);
                }
            }
            return values.Deserialize<AppSettings>(JsonOptions);
        }
        catch (Exception ex)
        {
            Log.Write($"Could not read {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// The player itself is the only way to reach the menu, so it must never be switched off completely:
    /// with everything hidden, the play/pause button comes back.
    /// </summary>
    public void EnsureSomethingVisible()
    {
        if (!ShowCover && !ShowTitle && !ShowVisualizer && !ShowPrevious && !ShowPlayPause && !ShowNext) ShowPlayPause = true;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            // Never half a file: the new one is complete before it takes the place of the old one, which becomes the backup.
            string complete = _file + ".tmp";
            File.WriteAllText(complete, JsonSerializer.Serialize(this, JsonOptions));
            if (File.Exists(_file)) File.Replace(complete, _file, BackupOf(_file), ignoreMetadataErrors: true);
            else File.Move(complete, _file);
        }
        catch (Exception ex)
        {
            // Not worth bothering the user about.
            Log.Write($"Could not save the settings: {ex.Message}");
        }
    }
}

internal static class SettingNames
{
    public static readonly (VisualizerMode, string)[] Modes =
    [
        (VisualizerMode.Bars, "Bars"),
        (VisualizerMode.Wave, "Wave (oscilloscope)"),
        (VisualizerMode.FilledWave, "Filled wave"),
        (VisualizerMode.MirroredBars, "Mirrored bars"),
        (VisualizerMode.Curve, "Smooth curve"),
        (VisualizerMode.StereoMeter, "Stereo level meter"),
        (VisualizerMode.Spectrogram, "Scrolling spectrogram"),
    ];
}
