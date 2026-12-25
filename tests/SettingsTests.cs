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
