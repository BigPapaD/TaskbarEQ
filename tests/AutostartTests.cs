using Xunit;

namespace TaskbarEQ.Tests;

public sealed class AutostartTests
{
    private const string Here = @"C:\Apps\TaskbarEQ.exe";
    private const string Elsewhere = @"D:\Old place\TaskbarEQ.exe";

    [Fact]
    public void A_moved_app_is_outdated() => Assert.True(Autostart.IsOutdated($"\"{Elsewhere}\"", Here, _ => false));

    [Fact]
    public void Another_copy_that_still_exists_is_left_alone() =>
        Assert.False(Autostart.IsOutdated($"\"{Elsewhere}\"", Here, path => path == Elsewhere));

    [Theory]
    [InlineData(null, false)] // Windows makes the note when it is switched for the first time
    [InlineData(new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, false)]
    [InlineData(new byte[] { 6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, false)]
    [InlineData(new byte[] { 3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 }, true)] // the rest is when
    [InlineData(new byte[0], false)]
    public void Notices_when_it_is_switched_off_in_Task_Manager(byte[]? note, bool off) => Assert.Equal(off, Autostart.IsSwitchedOff(note));

    [Theory]
    [InlineData("\"C:\\Apps\\TaskbarEQ.exe\"")]
    [InlineData("c:\\apps\\taskbareq.exe")]
    public void This_copy_is_never_outdated(string command) => Assert.False(Autostart.IsOutdated(command, Here, _ => false));
}
