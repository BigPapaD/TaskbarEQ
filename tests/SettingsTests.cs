using Xunit;

namespace TaskbarEQ.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("TaskbarEQ-tests-").FullName;
    private string SettingsFile => Path.Combine(_folder, "settings.json");
    private string Backup => SettingsFile + ".bak";

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private AppSettings LoadFrom(string json)
    {
        File.WriteAllText(SettingsFile, json);
        return AppSettings.Load(SettingsFile);
    }

    [Fact]
    public void The_fullscreen_visualizer_fills_every_display_and_changes_by_itself_at_first()
    {
        var settings = AppSettings.Load(SettingsFile);
        Assert.Null(settings.FullscreenDisplay);
        Assert.False(settings.FullscreenWarned);
    }

    [Fact]
    public void Settings_of_the_old_rave_mode_do_no_harm()
    {
        var settings = LoadFrom("""{ "RaveStrobes": true, "ShowTitle": false, "RaveStrength": 40 }""");
        Assert.False(settings.ShowTitle);
        Assert.Equal(75, settings.FullscreenStrength);
    }

    [Theory]
    [InlineData("{}", 5)]
    [InlineData("""{ "FullscreenHoldSeconds": 2 }""", 2)]
    [InlineData("""{ "FullscreenHoldSeconds": 0 }""", AppSettings.ShortestHold)]
    [InlineData("""{ "FullscreenHoldSeconds": 999 }""", AppSettings.LongestHold)]
    public void The_hold_time_stays_within_reason(string json, int seconds) => Assert.Equal(seconds, LoadFrom(json).HoldSeconds);

    [Fact]
    public void Everything_comes_back_after_saving()
    {
        var settings = AppSettings.Load(SettingsFile);
        settings.FullscreenPreset = "Vortex";
        settings.FullscreenDisplay = @"\\.\DISPLAY2";
        settings.ShowCover = false;
        settings.VisualizerMode = VisualizerMode.Curve;
        settings.ColorTheme = ColorTheme.Ember;
        settings.PreferredSource = "Spotify.exe";
        settings.Save();

        var again = AppSettings.Load(SettingsFile);
        Assert.Equal("Vortex", again.FullscreenPreset);
        Assert.Equal(@"\\.\DISPLAY2", again.FullscreenDisplay);
        Assert.False(again.ShowCover);
        Assert.Equal(VisualizerMode.Curve, again.VisualizerMode);
        Assert.Equal(ColorTheme.Ember, again.ColorTheme);
        Assert.Equal("Spotify.exe", again.PreferredSource);
    }

    [Theory]
    [InlineData("{}", DisplayPlan.Main)]
    [InlineData("""{ "Monitor": null }""", DisplayPlan.Main)]
    [InlineData("""{ "Monitor": "Display2" }""", "Display2")]
    [InlineData("""{ "Displays": null }""", DisplayPlan.Main)]
    [InlineData("""{ "Displays": [null, "Display3"], "Monitor": "Display2" }""", "Display3")]
    public void The_display_of_older_versions_is_kept(string json, string display)
    {
        var settings = LoadFrom(json);
        Assert.Equal([display], settings.Displays);
        settings.Save();
        Assert.DoesNotContain("\"Monitor\"", File.ReadAllText(SettingsFile));
        Assert.Equal([display], AppSettings.Load(SettingsFile).Displays);
    }

    [Fact]
    public void Displays_can_be_added_and_removed_but_one_always_stays()
    {
        var settings = AppSettings.Load(SettingsFile);
        settings.SwitchDisplay("Display2");
        settings.MoveInFullscreen = "Display3";
        settings.Save();
        settings = AppSettings.Load(SettingsFile);
        Assert.Equal([DisplayPlan.Main, "Display2"], settings.Displays);
        Assert.Equal("Display3", settings.MoveInFullscreen);

        settings.SwitchDisplay(DisplayPlan.Main);
        settings.SwitchDisplay("display2");
        Assert.Single(settings.Displays);
    }

    [Fact]
    public void Bad_values_reset_only_themselves()
    {
        var settings = LoadFrom("""{ "ShowTitle": false, "VisualizerMode": "Future", "FullscreenStrength": "x", "ColorTheme": null, "Unknown": [1] }""");
        Assert.False(settings.ShowTitle);
        Assert.Equal(VisualizerMode.Bars, settings.VisualizerMode);
        Assert.Equal(75, settings.FullscreenStrength);
        Assert.Equal(ColorTheme.AlbumArt, settings.ColorTheme);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("\0\0\0\0\0\0")]
    [InlineData("""{ "ShowTitle": tr""")]
    public void A_damaged_file_falls_back_to_the_backup(string damaged)
    {
        var settings = AppSettings.Load(SettingsFile);
        settings.ShowTitle = false;
        settings.FullscreenStrength = 50;
        settings.Save();
        settings.FullscreenStrength = 55;
        settings.Save();
        Assert.True(File.Exists(Backup));

        settings = LoadFrom(damaged);
        Assert.False(settings.ShowTitle);
        Assert.Equal(50, settings.FullscreenStrength);

        settings.FullscreenStrength = 60;
        settings.Save();
        Assert.Equal(60, AppSettings.Load(SettingsFile).FullscreenStrength);
    }

    [Fact]
    public void Defaults_when_the_backup_is_damaged_too()
    {
        File.WriteAllText(Backup, "x");
        var settings = LoadFrom("x");
        Assert.True(settings.ShowTitle);
    }

    [Fact]
    public void The_player_can_never_be_switched_off_completely()
    {
        var settings = LoadFrom("""{ "ShowCover": false, "ShowTitle": false, "ShowVisualizer": false, "ShowPlayPause": false, "ShowNext": false }""");
        Assert.True(settings.ShowPlayPause);
    }
}
