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
    [InlineData("\"C:\\Apps\\TaskbarEQ.exe\"")]
    [InlineData("c:\\apps\\taskbareq.exe")]
    public void This_copy_is_never_outdated(string command) => Assert.False(Autostart.IsOutdated(command, Here, _ => false));
}
