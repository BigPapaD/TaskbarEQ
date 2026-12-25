using TaskbarEQ.Native;
using Xunit;

namespace TaskbarEQ.Tests;

/// <summary>Which program's volume the mouse wheel changes.</summary>
public class AppNamesTests
{
    [Theory]
    [InlineData("Spotify.exe", "Spotify")]
    [InlineData("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify")]
    [InlineData("Chrome", "chrome")]
    [InlineData("MSEdge", "msedge")]
    [InlineData("music.youtube.com-12345678_pd8mbgmqs65xy!App", "msedge")]
    [InlineData("308046B0AF4A39CB", "firefox")]
    [InlineData("com.github.th-ch.youtube-music", "YouTube Music")]
    [InlineData("vlc.exe", "vlc")]
    [InlineData("com.squirrel.TIDAL.TIDAL", "TIDALPlayer")]
    public void Finds_the_program_of_an_app(string appId, string process) => Assert.True(AppNames.Matches(appId, process));

    [Theory]
    [InlineData("Spotify.exe", "chrome")]
    [InlineData("Chrome", "msedge")]
    [InlineData("308046B0AF4A39CB", "chrome")]
    [InlineData("Spotify.exe", "TIDALPlayer")]
    [InlineData("SomePlayer.exe", "play")] // short names only as whole words
    [InlineData("Spotify.exe", "")]
    public void Leaves_other_programs_alone(string appId, string process) => Assert.False(AppNames.Matches(appId, process));
}
