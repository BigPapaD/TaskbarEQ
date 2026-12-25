using Xunit;

namespace TaskbarEQ.Tests;

public class SessionChoiceTests
{
    private sealed class Session(string app, bool playing)
    {
        public string App => app;
        public bool Playing = playing;
    }

    private static readonly SessionChoice<Session> Choice = new(s => s.App, s => s.Playing);

    /// <summary>What is on display after the sessions changed.</summary>
    private static Session? Next(Session? shown, Session[] all, Session? current, string? preferred = null)
    {
        var picked = Choice.Pick(all, current, shown, shown?.App, preferred);
        return Choice.ShouldSwitch(picked, shown, shown?.App) ? picked : shown;
    }

    private readonly Session _first = new("player.exe", false), _second = new("Player.exe", false), _other = new("other.exe", false);

    [Fact]
    public void Nothing_open_shows_nothing()
    {
        Assert.Null(Next(null, [], null));
        Assert.Null(Next(_first, [], null));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("player.exe")]
    public void Moves_to_the_second_copy_when_that_one_plays(string? preferred)
    {
        _second.Playing = true;
        Assert.Same(_second, Next(_first, [_first, _second], _first, preferred));
        Assert.Same(_second, Next(_first, [_first, _second], _second, preferred));
    }

    [Fact]
    public void Stays_with_a_copy_that_plays()
    {
        _first.Playing = _second.Playing = true;
        Assert.Same(_second, Next(_second, [_first, _second], _first));
        Assert.Same(_second, Next(_second, [_first, _second], _first, "player.exe"));
        // Also when the list of sessions changes and everything is looked at anew.
        Assert.Same(_second, Choice.Pick([_first, _second], null, _second, _second.App, "player.exe"));
    }

    [Fact]
    public void Stays_with_the_copy_that_was_paused_last()
    {
        Assert.Same(_second, Next(_second, [_first, _second], _first));
        Assert.Same(_second, Choice.Pick([_first, _second], _first, _second, _second.App, null));
    }

    [Fact]
    public void A_new_object_for_the_same_session_changes_nothing()
    {
        Assert.Same(_first, Next(_first, [new Session("player.exe", false)], null));
        _first.Playing = true;
        Assert.Same(_first, Next(_first, [new Session("player.exe", true)], null));
    }

    [Fact]
    public void Follows_whichever_app_plays()
    {
        _other.Playing = true;
        Assert.Same(_other, Next(_first, [_first, _other], _first));
        _other.Playing = false;
        Assert.Same(_other, Next(_other, [_first, _other], _first));
    }

    [Fact]
    public void The_chosen_app_wins_while_it_is_open()
    {
        _other.Playing = true;
        Assert.Same(_first, Next(_other, [_other, _first], _other, "PLAYER.EXE"));
        Assert.Same(_other, Next(_first, [_other], _other, "player.exe"));
    }
}
