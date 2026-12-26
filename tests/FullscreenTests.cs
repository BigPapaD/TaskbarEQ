using System.Text;
using TaskbarEQ.Fullscreen;
using Xunit;

namespace TaskbarEQ.Tests;

public sealed class FullscreenTests : IDisposable
{
    private const string One = @"\\.\DISPLAY1", Two = @"\\.\DISPLAY2", Three = @"\\.\DISPLAY3";
    private readonly string _folder = Directory.CreateTempSubdirectory("TaskbarEQ-presets").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static FullscreenOptions Options(string? display = null) =>
        FullscreenOptions.From(new AppSettings { FullscreenDisplay = display });

    [Fact]
    public void Fills_every_display_starting_with_the_one_in_use() =>
        Assert.Equal([Two, One, Three], Options().Displays([One, Two, Three], Two));

    [Fact]
    public void Fills_only_the_chosen_display() => Assert.Equal([Three], Options(display: Three).Displays([One, Two, Three], Two));

    [Fact]
    public void Uses_the_display_in_use_while_the_chosen_one_is_not_connected() =>
        Assert.Equal([Two], Options(display: Three).Displays([One, Two], Two));

    [Fact]
    public void Full_strength_is_normal_speed()
    {
        Assert.Equal(1, FullscreenOptions.From(new AppSettings { FullscreenStrength = 100 }).Speed, 3);
        Assert.InRange(FullscreenOptions.From(new AppSettings { FullscreenStrength = 0 }).Speed, 0.1f, 0.5f);
    }

    private static List<Preset> Presets(int count, string name = "p") => Enumerable.Range(0, count).Select(i => new Preset($"{name}{i}", () => [])).ToList();

    private static PresetPlaylist Playlist(int count, bool changes = true, string? first = null)
    {
        var playlist = new PresetPlaylist(changes, new Random(1));
        playlist.Add(Presets(count), first);
        return playlist;
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(8)]
    public void Every_preset_comes_once_before_any_comes_again(int count)
    {
        var playlist = Playlist(count);
        string? before = null;
        for (int round = 0; round < 50; round++)
        {
            var seen = new HashSet<string>();
            for (int i = 0; i < count; i++)
            {
                Assert.NotEqual(before, playlist.Current!.Id);
                before = playlist.Current.Id;
                Assert.True(seen.Add(before));
                playlist.Step(1);
            }
        }
    }

    [Fact]
    public void Back_returns_to_the_preset_before()
    {
        var playlist = Playlist(8);
        var seen = new List<string>();
        for (int i = 0; i < 6; i++)
        {
            seen.Add(playlist.Current!.Id);
            playlist.Step(1);
        }
        for (int i = 5; i >= 0; i--)
        {
            playlist.Step(-1);
            Assert.Equal(seen[i], playlist.Current!.Id);
        }
        playlist.Step(-1); // before the first one
        Assert.NotEqual(seen[0], playlist.Current!.Id);
    }

    [Fact]
    public void Presets_that_are_found_later_leave_the_current_one_on()
    {
        var playlist = Playlist(8);
        playlist.Step(1);
        string now = playlist.Current!.Id;
        playlist.Add(Presets(100, "found"), "found3");
        Assert.Equal(now, playlist.Current!.Id);
        var next = new List<string>();
        for (int i = 0; i < 20; i++)
        {
            playlist.Step(1);
            next.Add(playlist.Current!.Id);
        }
        Assert.Contains(next, id => id.StartsWith("found"));
    }

    [Fact]
    public void Begins_with_the_last_preset_if_it_is_still_there()
    {
        Assert.Equal("p5", Playlist(8, first: "p5").Current!.Id);
        Assert.NotNull(Playlist(8, first: "deleted").Current);
    }

    [Fact]
    public void Broken_presets_are_left_out()
    {
        var playlist = Playlist(3);
        playlist.Step(1);
        playlist.Step(1);
        for (int left = 2; left >= 0; left--)
        {
            string broken = playlist.Current!.Id;
            playlist.Drop();
            Assert.Equal(left, playlist.Count);
            Assert.NotEqual(broken, playlist.Current?.Id);
        }
        playlist.Step(1); // nothing left, and nothing goes wrong
        Assert.Null(playlist.Current);
    }

    [Fact]
    public void Changes_the_preset_every_20_to_35_seconds_unless_switched_off()
    {
        int Changes(bool changes)
        {
            var playlist = Playlist(8, changes);
            int count = 0;
            for (int i = 0; i < 600 * 60; i++)
            {
                if (!playlist.IsOver(1 / 60f)) continue;
                playlist.Step(1);
                count++;
            }
            return count;
        }
        Assert.InRange(Changes(true), 600 / 35, 600 / 20);
        Assert.Equal(0, Changes(false));
    }

    [Fact]
    public void A_chosen_preset_stays_on_until_the_next_key()
    {
        var playlist = Playlist(8);
        playlist.Step(1);
        playlist.Step(1);
        string before = playlist.Current!.Id;
        foreach (string id in new[] { playlist.All[0].Id, playlist.All[7].Id })
        {
            playlist.Pick(id);
            Assert.Equal(id, playlist.Current!.Id);
            Assert.False(playlist.IsChanging);
            Assert.True(playlist.Changes); // the setting is not touched
            Assert.False(playlist.IsOver(1000));
            playlist.Step(-1);
            Assert.Equal(before, playlist.Current!.Id);
            Assert.True(playlist.IsChanging);
        }
        Assert.Equal(8, playlist.All.Distinct().Count());
        playlist.Pick("missing");
        Assert.Equal(before, playlist.Current!.Id);
    }

    [Fact]
    public void The_switch_shows_and_sets_whether_presets_change()
    {
        var playlist = Playlist(8);
        playlist.Switch();
        Assert.False(playlist.Changes);
        playlist.Switch();
        Assert.True(playlist.IsChanging);
        playlist.Pick("p3");
        playlist.Switch(); // it looked switched off
        Assert.True(playlist.IsChanging);
    }

    /// <summary>A playlist without changes that begins while the user's own presets are still being looked for.</summary>
    private static PresetPlaylist WaitingFor(string first)
    {
        var playlist = new PresetPlaylist(false, new Random(1));
        playlist.Add(Presets(8), first, moreToCome: true);
        return playlist;
    }

    [Fact]
    public void Goes_on_with_the_last_preset_when_it_is_found_late()
    {
        var playlist = WaitingFor("found30");
        Assert.Equal("found30", playlist.Last); // also if it closes before that
        Assert.True(playlist.Add(Presets(100, "found")));
        Assert.Equal("found30", playlist.Current!.Id);
        Assert.Equal(108, playlist.All.Select(p => p.Id).Distinct().Count());
        playlist.Step(1);
        Assert.Equal(playlist.Current!.Id, playlist.Last);
    }

    [Fact]
    public void A_late_find_does_not_replace_what_was_chosen_meanwhile()
    {
        foreach (var choose in new Action<PresetPlaylist>[] { p => p.Step(1), p => p.Pick(p.Current!.Id), p => p.Switch() })
        {
            var playlist = WaitingFor("found30");
            choose(playlist);
            string on = playlist.Current!.Id;
            Assert.False(playlist.Add(Presets(100, "found")));
            Assert.Equal(on, playlist.Current!.Id);
            Assert.Equal(on, playlist.Last);
        }
    }

    [Fact]
    public void Forgets_the_last_preset_when_it_was_deleted()
    {
        var playlist = WaitingFor("deleted");
        Assert.False(playlist.Add(Presets(100, "found")));
        Assert.Equal(playlist.Current!.Id, playlist.Last);
    }

    /// <summary>Runs for a while and returns the scale it ends with.</summary>
    /// <param name="frame">Seconds that a frame takes, by its number and the scale.</param>
    private static float ScaleAfter(int frames, Func<int, float, float> frame)
    {
        var pace = new Pace(1);
        float scale = 1;
        for (int i = 0; i < frames; i++) scale = pace.Measure(frame(i, scale)) ?? scale;
        return scale;
    }

    [Fact]
    public void Slow_presets_to_load_do_not_lower_the_resolution() =>
        Assert.Equal(1, ScaleAfter(5000, (i, _) => i % 300 == 200 ? 0.8f : 1 / 60f));

    [Fact]
    public void A_slow_monitor_keeps_the_full_resolution() => Assert.Equal(1, ScaleAfter(1000, (_, _) => 1 / 30f));

    [Fact]
    public void A_slow_graphics_chip_gets_fewer_pixels()
    {
        // 60 ms for all of them, shown at the next refresh of a 60 Hz monitor.
        float Frame(float scale) => MathF.Ceiling(0.06f * scale * scale * 60) / 60;
        float scale = ScaleAfter(1000, (_, s) => Frame(s));
        Assert.InRange(scale, 0.2f, 0.75f);
        Assert.True(Frame(scale) < 0.025f, $"Still {Frame(scale) * 1000:0} ms at {scale:0.00}");
    }

    /// <summary>Folders are written with / here.</summary>
    private static PresetMenuList MenuList(params string[] own)
    {
        var list = new PresetMenuList(5);
        list.SetPresets(own.Select(o => new Preset(o.Replace('/', Path.DirectorySeparatorChar) + ".milk", () => []))
            .Append(new Preset("Zebra", () => [], IsBuiltIn: true)));
        return list;
    }

    private static string[] Names(PresetMenuList list) => list.Shown.Select(r => r.Name.Replace(Path.DirectorySeparatorChar, '/')).ToArray();

    private static void Type(PresetMenuList list, string text)
    {
        foreach (char c in text) list.Type(c);
    }

    [Fact]
    public void The_menu_shows_the_folders_and_the_built_in_presets_in_one_called_default()
    {
        var list = MenuList("loose", "Pack/b", "Pack/A", "Pack/Inner/c", "Packed/d", "a/e");
        Assert.Equal(["Default", "a", "Pack", "Packed", "loose"], Names(list));
        Assert.Equal(["1", "1", "3", "1", ""], list.Shown.Select(r => r.Note));
        Assert.Equal(7, list.Count);

        Assert.True(list.Open());
        Assert.Equal(["Default", "Zebra"], Names(list));
        Assert.Equal("Zebra", list.Current!.Preset!.Id); // not the way back
        Assert.False(list.Open()); // it is no folder
        Assert.True(list.GoUp());
        Assert.False(list.GoUp());

        list.Move(2);
        list.Open();
        Assert.Equal(["Pack", "Inner", "A", "b"], Names(list));
        Assert.Equal(3, list.Count);
        list.Open();
        Assert.Equal(["Pack/Inner", "c"], Names(list));
        list.Move(-1);
        Assert.True(list.Open()); // the way back
        Assert.Equal("Inner", list.Current!.Name);
        list.GoUp();
        Assert.Equal("Pack", list.Current!.Name);
    }

    [Fact]
    public void A_folder_of_the_user_called_default_is_the_same_one()
    {
        var list = MenuList("default/mine");
        Assert.Equal("2", Assert.Single(list.Shown).Note);
        list.Open();
        Assert.Equal(["mine", "Zebra"], Names(list)[1..]);
    }

    [Fact]
    public void The_menu_searches_names_and_folders_in_all_folders()
    {
        var list = MenuList("Pack/Own 7", "Pack/Own 17", "Pack/Own 8", "Other/Own 7");
        Type(list, "7 pack");
        Assert.Equal(["Own 17", "Own 7"], Names(list));
        Assert.Equal("Pack", list.Current!.Note);
        Assert.Equal(2, list.Count);
        Type(list, "zz");
        Assert.Null(list.Current);
        list.Move(1); // nothing there, and nothing goes wrong
        Assert.False(list.Open());
        list.Erase(all: true);
        Assert.Equal(["Default", "Other", "Pack"], Names(list));

        Type(list, "default");
        Assert.Equal(["Zebra"], Names(list));
        list.Erase(all: true); // goes to where the found one is
        Assert.Equal(("Default", "Zebra"), (list.Folder, list.Current!.Name));
    }

    [Fact]
    public void The_menu_goes_to_the_preset_that_is_on()
    {
        var list = MenuList("Pack/Inner/c", "Pack/Inner/d", "Pack/e");
        string id = Path.Combine("Pack", "Inner", "d.milk");
        Assert.Equal([false, true], list.Shown.Select(r => list.IsPlayingInside(r, id)));
        list.GoTo(id);
        Assert.Equal(["Pack/Inner", "c", "d"], Names(list));
        Assert.Equal("d", list.Current!.Name);
        list.SetPresets([new Preset(Path.Combine("Pack", "e.milk"), () => [])]); // the inner folder is gone
        Assert.Equal(["Pack", "e"], Names(list));
    }

    [Fact]
    public void The_selection_stays_in_view_and_survives_a_longer_list()
    {
        var list = MenuList(Enumerable.Range(0, 20).Select(i => $"Own {i}").ToArray());
        list.Move(int.MaxValue);
        Assert.Equal((20, 16), (list.Selected, list.Top));
        list.Move(-1);
        Assert.Equal((19, 16), (list.Selected, list.Top));
        list.Move(-int.MaxValue);
        Assert.Equal((0, 0), (list.Selected, list.Top));
        list.ScrollTo(99);
        Assert.Equal((0, 16), (list.Selected, list.Top));
        list.SelectRow(4);
        string selected = list.Current!.Preset!.Id;
        list.SetPresets(Enumerable.Range(0, 500).Select(i => new Preset($"Own {i}.milk", () => [])));
        Assert.Equal(selected, list.Current!.Preset!.Id);
        Assert.InRange(list.Selected - list.Top, 0, 4);
    }

    [Fact]
    public void Some_presets_are_built_in()
    {
        Assert.True(PresetLibrary.BuiltIn.Count >= 8);
        Assert.All(PresetLibrary.BuiltIn, p => Assert.StartsWith("MILKDROP_PRESET_VERSION=", Encoding.ASCII.GetString(p.Read())));
    }

    [Fact]
    public void Finds_presets_in_the_folder_and_inside_it()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "pack"));
        File.WriteAllText(Path.Combine(_folder, "one.milk"), "text");
        File.WriteAllText(Path.Combine(_folder, "pack", "two.MILK"), "text either");
        File.WriteAllText(Path.Combine(_folder, "empty.milk"), "");
        File.WriteAllText(Path.Combine(_folder, "picture.jpg"), "x");
        var all = PresetLibrary.Find(_folder);
        Assert.Equal(["one.milk", Path.Combine("pack", "two.MILK")], all.Select(p => p.Id).Order());
        Assert.Equal("text", Encoding.UTF8.GetString(all.Single(p => p.Id == "one.milk").Read()));
        Assert.Empty(PresetLibrary.Find(Path.Combine(_folder, "missing")));
    }

    [Fact]
    public void New_sound_is_read_once()
    {
        using var spectrum = new SpectrumAnalyzer();
        var buffer = new float[2000];
        Assert.Equal(0, spectrum.ReadNew(buffer));
        float[] left = Enumerable.Range(0, 1500).Select(i => i / 1500f).ToArray();
        spectrum.Feed(left.AsSpan(0, 300), left.AsSpan(0, 300));
        Assert.Equal(300, spectrum.ReadNew(buffer));
        Assert.Equal(left[299], buffer[598]);
        Assert.Equal(0, spectrum.ReadNew(buffer));
        spectrum.Feed(left, new float[1500]);
        Assert.Equal(1000, spectrum.ReadNew(buffer)); // the newest ones
        Assert.Equal((left[500], 0f), (buffer[0], buffer[1]));
        Assert.Equal((left[1499], 0f), (buffer[1998], buffer[1999]));
    }
}
