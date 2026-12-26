using Xunit;

namespace TaskbarEQ.Tests;

public sealed class DisplayPlanTests
{
    private static readonly string[] Taskbars = ["D1", "D2", "D3"]; // D1 is the main one

    private static IReadOnlyList<string> Plan(string[] chosen, string? refuge = null, params string[] covered) =>
        DisplayPlan.Displays(Taskbars, chosen, refuge, covered.Contains);

    [Fact]
    public void Shows_on_every_chosen_display()
    {
        Assert.Equal(["D1"], Plan([DisplayPlan.Main]));
        Assert.Equal(["D3", "D1"], Plan(["d3", DisplayPlan.Main]));
        Assert.Equal(["D1"], Plan([DisplayPlan.Main, "D1"])); // the same one twice
    }

    [Fact]
    public void Leaves_out_displays_without_a_taskbar_but_always_shows_somewhere()
    {
        Assert.Equal(["D2"], Plan(["D2", "D9"]));
        Assert.Equal(["D1"], Plan(["D9"]));
        Assert.Empty(DisplayPlan.Displays([], [DisplayPlan.Main], "D2", _ => true));
    }

    [Fact]
    public void Moves_while_a_fullscreen_app_covers_a_chosen_display()
    {
        Assert.Equal(["D1"], Plan(["D1"], "D2"));
        Assert.Equal(["D1", "D2"], Plan(["D1"], "D2", "D1"));
        Assert.Equal(["D3", "D1"], Plan(["D3"], DisplayPlan.Main, "D3"));
        Assert.Equal(["D1", "D2", "D3"], Plan(["D1", "D2"], "D3", "D2"));
    }

    [Fact]
    public void Stays_when_there_is_nowhere_to_go()
    {
        Assert.Equal(["D1"], Plan(["D1"], null, "D1"));
        Assert.Equal(["D1"], Plan(["D1"], "D9", "D1"));
        Assert.Equal(["D1"], Plan(["D1"], "D1", "D1"));
        Assert.Equal(["D1", "D2"], Plan(["D1", "D2"], "D2", "D1")); // it is there already
    }

    [Fact]
    public void An_app_on_another_display_moves_nothing()
    {
        Assert.Equal(["D1"], Plan(["D1"], "D2", "D2"));
        Assert.Equal(["D1"], Plan(["D1"], "D2", "D3"));
    }
}
