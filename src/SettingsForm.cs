using System.Diagnostics;
using System.IO;
using TaskbarEQ.Fullscreen;
using TaskbarEQ.Native;

namespace TaskbarEQ;

/// <summary>All settings in one window, with a preview at the top. Every change applies and is saved at once.</summary>
internal sealed class SettingsForm : Form
{
    private const int WindowWidth = 740, WindowHeight = 636; // sizes in this file are for 100% scaling
    private const int Margins = 20, NavWidth = 170, RowHeight = 54, RowGap = 4;

    /// <summary>The ones that came with MilkDrop.</summary>
    private const string PresetsPage = "https://github.com/projectM-visualizer/presets-milkdrop-original";

    private readonly AppSettings _settings;
    private readonly MediaController _media;
    private readonly SpectrumAnalyzer _spectrum;
    private readonly Action _changed;
    private readonly List<Action> _refreshers = [];
    private readonly List<Font> _fonts = [];
    private readonly Panel[] _pages = new Panel[6];
    private UiColors _colors = UiColors.Read();
    private PlayerPreview? _preview;
    private Font _hintFont = SystemFonts.DefaultFont;
    private int _fontDpi;
    private int _page;
    private int _y; // where the next card goes
    private bool _refreshing;

    /// <param name="changed">Called after every change, to save and apply it.</param>
    public SettingsForm(AppSettings settings, MediaController media, SpectrumAnalyzer spectrum, Action changed)
    {
        _settings = settings;
        _media = media;
        _spectrum = spectrum;
        _changed = changed;
        Text = "TaskbarEQ settings";
        Icon = Glyphs.AppIcon;
        AutoScaleMode = AutoScaleMode.None; // laid out by hand for each scaling
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) Close();
        };
        _media.Changed += OnMediaChanged;
    }

    private int S(float size) => (int)MathF.Round(size * DeviceDpi / 96f);

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Build();
        var area = Screen.FromControl(this).WorkingArea;
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        BeginInvoke(Build); // once Windows is done moving the window
    }

    /// <summary>Follows a switch between light and dark, or another accent colour.</summary>
    public void RefreshTheme()
    {
        if (!IsHandleCreated || UiColors.Read() == _colors) return;
        Build();
    }

    // ---------------------------------------------------------------- building the window

    private void Build()
    {
        if (IsDisposed) return;
        SuspendLayout();
        foreach (var control in Controls.Cast<Control>().ToList()) control.Dispose();
        _refreshers.Clear();
        _colors = UiColors.Read();
        NativeMethods.StyleFlyout(Handle, _colors.Dark);
        BackColor = _colors.Window;
        ForeColor = _colors.Text;
        if (_fontDpi != DeviceDpi)
        {
            // Only for another scaling: the Font property ignores a font equal to the one it has.
            var old = _fonts.ToList();
            _fonts.Clear();
            Font = MakeFont("Segoe UI", 14);
            _hintFont = MakeFont("Segoe UI", 12);
            foreach (var font in old) font.Dispose();
            _fontDpi = DeviceDpi;
        }

        int frame = Height - ClientSize.Height;
        int height = Math.Min(S(WindowHeight), Screen.FromControl(this).WorkingArea.Height - frame);
        ClientSize = new Size(S(WindowWidth), height);

        int width = S(WindowWidth - 2 * Margins);
        _preview = new PlayerPreview(_settings, _media, _spectrum) { Bounds = new Rectangle(S(Margins), S(Margins), width, S(76)) };
        Controls.Add(_preview);

        int top = S(Margins + 76 + 16);
        string[] names = ["Player", "Visualizer", "Colors and glow", "Audio", "Behavior", "Fullscreen visualizer"];
        var nav = new Panel { Bounds = new Rectangle(S(Margins), top, S(NavWidth), S(names.Length * 40)) };
        Controls.Add(nav);
        for (int i = 0; i < names.Length; i++)
        {
            int index = i;
            var tab = new TileButton(_colors, names[i]) { Bounds = new Rectangle(0, S(i * 40), S(NavWidth), S(36)), Checked = i == _page };
            tab.CheckedChanged += (_, _) =>
            {
                if (tab.Checked) ShowPage(index);
            };
            nav.Controls.Add(tab);

            int left = S(Margins + NavWidth + 16);
            var page = new Panel
            {
                // The scroll bar, if one is needed, goes into the window's margin.
                Bounds = new Rectangle(left, top, ClientSize.Width - left, height - top - S(8)),
                AutoScroll = true,
                Visible = i == _page,
            };
            _pages[i] = page;
            Controls.Add(page);
            _y = 0;
            switch (i)
            {
                case 0: BuildPlayer(page); break;
                case 1: BuildVisualizer(page); break;
                case 2: BuildColors(page); break;
                case 3: BuildAudio(page); break;
                case 4: BuildBehavior(page); break;
                case 5: BuildFullscreen(page); break;
            }
            if (_colors.Dark) SettingsPainting.Darken(page);
        }
        RefreshValues();
        ResumeLayout();
    }

    private Font MakeFont(string family, float size)
    {
        var font = new Font(family, S(size), GraphicsUnit.Pixel);
        _fonts.Add(font);
        return font;
    }

    private void ShowPage(int index)
    {
        _page = index;
        for (int i = 0; i < _pages.Length; i++) _pages[i].Visible = i == index;
    }

    private void BuildPlayer(Panel page)
    {
        Toggle(page, "Album art", null, () => _settings.ShowCover, v => _settings.ShowCover = v);
        Toggle(page, "Title and artist", null, () => _settings.ShowTitle, v => _settings.ShowTitle = v);
        Toggle(page, "Scroll long titles", "Titles that don't fit slide past while music plays", () => _settings.ScrollTitle,
            v => _settings.ScrollTitle = v, () => _settings.ShowTitle);
        Toggle(page, "Previous button", null, () => _settings.ShowPrevious, v => _settings.ShowPrevious = v);
        Toggle(page, "Play/pause button", null, () => _settings.ShowPlayPause, v => _settings.ShowPlayPause = v);
        Toggle(page, "Next button", null, () => _settings.ShowNext, v => _settings.ShowNext = v);
        Pick(page, "Next button action", "Skipping needs an app that supports it", () => _settings.ForwardAction, v => _settings.ForwardAction = v,
        [
            (ForwardAction.NextTrack, "Next track"),
            (ForwardAction.Skip10Seconds, "Skip ahead 10 seconds"),
            (ForwardAction.Skip30Seconds, "Skip ahead 30 seconds"),
        ], () => _settings.ShowNext);
    }

    private void BuildVisualizer(Panel page)
    {
        Toggle(page, "Visualizer", "Moves with the music; choose what it hears under Audio", () => _settings.ShowVisualizer, v => _settings.ShowVisualizer = v);
        Pick(page, "Mode", "Or click the visualizer in the taskbar", () => _settings.VisualizerMode, v => _settings.VisualizerMode = v,
            SettingNames.Modes, () => _settings.ShowVisualizer);
        Pick(page, "Bar style", "For the Bars mode", () => _settings.VisualizerStyle, v => _settings.VisualizerStyle = v,
        [
            (VisualizerStyle.Segmented, "Classic LED"),
            (VisualizerStyle.Normal, "Normal"),
            (VisualizerStyle.Fire, "Fire"),
            (VisualizerStyle.Line, "Line"),
        ], () => _settings.ShowVisualizer && _settings.VisualizerMode == VisualizerMode.Bars);
        Pick(page, "Number of bars", "For Bars and Mirrored bars", () => _settings.VisualizerBands, v => _settings.VisualizerBands = v,
            [(12, "12"), (16, "16"), (20, "20"), (28, "28"), (40, "40")],
            () => _settings.ShowVisualizer && _settings.UsesBarCount);
        Toggle(page, "Peak caps", "Small caps that stay up a moment after each peak", () => _settings.ShowPeaks, v => _settings.ShowPeaks = v,
            () => _settings.ShowVisualizer && _settings.UsesPeaks);
        Pick(page, "Width", null, () => _settings.VisualizerWidth, v => _settings.VisualizerWidth = v,
            [(VisualizerWidth.Small, "Narrow"), (VisualizerWidth.Medium, "Medium"), (VisualizerWidth.Large, "Wide")],
            () => _settings.ShowVisualizer);
    }

    private void BuildColors(Panel page)
    {
        const int tileHeight = 58, columns = 4;
        int rows = (ColorThemes.All.Length + columns - 1) / columns;
        var card = Card(page, "Color theme", "Off uses the classic green, yellow and red", RowHeight + rows * (tileHeight + 4) + 8);
        AddToggle(card, "Color theme", () => _settings.UseColorTheme, v => _settings.UseColorTheme = v);
        var tiles = new Panel
        {
            Bounds = new Rectangle(S(12), S(RowHeight), card.Width - S(24), S(rows * (tileHeight + 4))),
            BackColor = _colors.Card,
            AccessibleName = "Color theme",
        };
        card.Controls.Add(tiles);
        for (int i = 0; i < ColorThemes.All.Length; i++)
        {
            var (theme, name) = ColorThemes.All[i];
            int x = tiles.Width * (i % columns) / columns;
            var tile = new TileButton(_colors, name, () => ColorThemes.Get(theme, _settings, _preview?.AlbumPalette, Glyphs.IsLightTaskbar()))
            {
                Bounds = new Rectangle(x, S(i / columns * (tileHeight + 4)), tiles.Width / columns, S(tileHeight)),
            };
            tile.CheckedChanged += (_, _) =>
            {
                if (tile.Checked) Change(() => _settings.ColorTheme = theme);
            };
            tiles.Controls.Add(tile);
            _refreshers.Add(() =>
            {
                tile.Checked = _settings.ColorTheme == theme;
                tile.Invalidate();
            });
        }
        _refreshers.Add(() => tiles.Enabled = _settings.UseColorTheme);

        var own = Card(page, "My colors", "Quiet, medium and loud", RowHeight);
        (string Name, Func<Color> Get, Action<string> Set)[] parts =
        [
            ("Quiet", () => ColorThemes.Parse(_settings.CustomLow, ColorThemes.Classic.Low), v => _settings.CustomLow = v),
            ("Medium", () => ColorThemes.Parse(_settings.CustomMid, ColorThemes.Classic.Mid), v => _settings.CustomMid = v),
            ("Loud", () => ColorThemes.Parse(_settings.CustomHigh, ColorThemes.Classic.High), v => _settings.CustomHigh = v),
        ];
        for (int i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            var button = new ColorButton(_colors, part.Get, color => Change(() => part.Set(ColorThemes.Format(color))))
            {
                AccessibleName = $"{part.Name} color",
                Bounds = new Rectangle(own.Width - S(12) - S(52) * (parts.Length - i), S((RowHeight - 34) / 2), S(48), S(34)),
            };
            own.Controls.Add(button);
            _refreshers.Add(button.Invalidate);
        }
        _refreshers.Add(() => own.Enabled = _settings.UseColorTheme && _settings.ColorTheme == ColorTheme.Custom);

        Toggle(page, "Accent lighting", "A glow around the album art in its own colors", () => _settings.CoverGlow,
            v => _settings.CoverGlow = v, () => _settings.ShowCover);
        Toggle(page, "Beat pulse", "The glow brightens with the bass", () => _settings.BeatPulse, v => _settings.BeatPulse = v,
            () => _settings.ShowCover && _settings.CoverGlow);
    }

    private void BuildAudio(Panel page)
    {
        const int barHeight = 8;
        var device = Card(page, "Listen to", "Where the visualizer gets its sound; doesn't change where your music plays", RowHeight + 44);
        var choice = AddChoice(device, "Listen to", AudioChoices, below: true);

        var level = Card(page, "Sound level", null, RowHeight + barHeight + 12);
        var bar = new LevelBar(_colors, () => _spectrum.Loudness)
        {
            AccessibleName = "Sound level",
            Bounds = new Rectangle(S(14), S(RowHeight), level.Width - S(28), S(barHeight)),
        };
        long heardAt = 0;
        var listed = AudioDevices.List();
        bar.Updated += () =>
        {
            // Keeps the list fresh while this page is open, so that a device plugged in just now is in it.
            if (AudioDevices.List() is var devices && !ReferenceEquals(devices, listed))
            {
                listed = devices;
                choice.UpdateText();
            }
            long now = Environment.TickCount64;
            if (_spectrum.HasSignal) heardAt = now;
            level.Hint = AudioStatus(heard: now - heardAt < 1500);
        };
        level.Controls.Add(bar);
        _refreshers.Add(() => level.Hint = AudioStatus(heard: Environment.TickCount64 - heardAt < 1500));
    }

    private string AudioStatus(bool heard)
    {
        if (!_settings.ShowVisualizer && !_settings.PulseActive) return "Not listening, because the visualizer and beat pulse are off";
        if (_spectrum.AccessDenied) return "Blocked: allow desktop apps under Windows Settings > Privacy > Microphone";
        bool missing = _settings.AudioDevice is string id && AudioDevices.List() is { } devices && devices.All(d => d.Id != id);
        if (missing) return "This device isn't connected, so the default output is used for now";
        return heard ? "The visualizer hears sound" : "No sound. If music is playing, try another device above";
    }

    private List<Choice> AudioChoices()
    {
        var known = AudioDevices.List();
        var devices = known ?? [];
        var choices = new List<Choice>
        {
            new("Default output (automatic)", _settings.AudioDevice is null, () => Select(null, null)),
        };
        // The chosen device stays listed while it is unplugged.
        if (_settings.AudioDevice is string id && devices.All(d => d.Id != id))
        {
            choices.Add(new((_settings.AudioDeviceName ?? "Unknown device") + (known is null ? "" : " (not connected)"), true, () => { }));
        }
        AddGroup("Outputs", devices.Where(d => !d.IsInput));
        AddGroup("Inputs", devices.Where(d => d.IsInput));
        return choices;

        void AddGroup(string name, IEnumerable<AudioDevice> group)
        {
            var items = group.Select(d => new Choice(d.Name, d.Id == _settings.AudioDevice, () => Select(d.Id, d.Name))).ToList();
            if (items.Count == 0) return;
            choices.Add(new Choice(name, false, null));
            choices.AddRange(items);
        }

        void Select(string? device, string? name) => Change(() =>
        {
            _settings.AudioDevice = device;
            _settings.AudioDeviceName = name;
        });
    }

    private void BuildBehavior(Panel page)
    {
        AddChoice(Card(page, "Source", "The app that the player shows and controls", RowHeight), "Source", SourceChoices);
        Toggle(page, "Hide when nothing is playing", "It comes back when music starts, or from its icon near the clock",
            () => _settings.HideWhenIdle, v => _settings.HideWhenIdle = v);
        Pick(page, "Hide after", null, () => _settings.HideAfterSeconds, v => _settings.HideAfterSeconds = v,
            [(10, "10 seconds"), (30, "30 seconds"), (60, "1 minute"), (300, "5 minutes"), (900, "15 minutes")], () => _settings.HideWhenIdle);
        Toggle(page, "Pause in fullscreen games and apps", "Stops drawing and listening behind them", () => _settings.PauseInFullscreen,
            v => _settings.PauseInFullscreen = v);
        Pick(page, "Position", null, () => _settings.Placement, v => _settings.Placement = v,
            [(WidgetPlacement.Auto, "Automatic"), (WidgetPlacement.Left, "Left side"), (WidgetPlacement.Right, "Right side")]);
        AddChoice(Card(page, "Displays", "Tick every display that should show the player", RowHeight + 44), "Displays", DisplayChoices,
            below: true, several: true);
        AddChoice(Card(page, "Move when an app is fullscreen", "Until it closes or leaves fullscreen", RowHeight), "Move when an app is fullscreen",
            MoveChoices);
        Toggle(page, "Start with Windows", null, () => Autostart.IsEnabled, Autostart.Set);
    }

    private void BuildFullscreen(Panel page)
    {
        AddChoice(Card(page, "Display", "Open it from the right-click menu, or click and hold the visualizer", RowHeight + 44), "Display",
            FullscreenDisplayChoices, below: true);
        Toggle(page, "Change presets automatically", "Every 20 to 35 seconds. The arrow keys always work.", () => _settings.FullscreenChanges,
            v => _settings.FullscreenChanges = v);

        var presets = Card(page, "Your own MilkDrop presets", $"{PresetLibrary.BuiltIn.Count} are built in. Put more, and their textures, in this folder or folders inside it.", RowHeight + 44);
        int half = (presets.Width - S(22 + 8)) / 2;
        AddButton(presets, "Open the presets folder", new Rectangle(S(11), S(RowHeight - 2), half, S(36)), OpenPresetsFolder);
        AddButton(presets, "Find presets on GitHub", new Rectangle(presets.Width - S(11) - half, S(RowHeight - 2), half, S(36)),
            () => Open(PresetsPage));

        AddSlider(page, "Strength", "Speed, and the size of the sound waves", 10, 100, 5, v => $"{v}%",
            () => _settings.FullscreenStrength, v => _settings.FullscreenStrength = v);
        AddSlider(page, "Click and hold time", "How long to hold the visualizer to open it", AppSettings.ShortestHold, AppSettings.LongestHold, 1,
            v => $"{v} s", () => _settings.HoldSeconds, v => _settings.FullscreenHoldSeconds = v);
    }

    private void AddSlider(Panel page, string name, string note, int minimum, int maximum, int step, Func<int, string> describe,
        Func<int> get, Action<int> set)
    {
        var card = Card(page, name, note, RowHeight);
        var slider = new NumberSlider(_colors, minimum, maximum, step, describe)
        {
            AccessibleName = name,
            Bounds = new Rectangle(card.Width - S(12 + 220), S((RowHeight - 36) / 2), S(220), S(36)),
        };
        slider.ValueChanged += () => Change(() => set(slider.Value));
        card.Controls.Add(slider);
        _refreshers.Add(() => slider.Value = get());
    }

    private static void OpenPresetsFolder()
    {
        try
        {
            Directory.CreateDirectory(PresetLibrary.DefaultFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Could not make the presets folder: {ex.Message}");
            return;
        }
        Open(PresetLibrary.DefaultFolder);
    }

    /// <summary>Opens a folder or a web page the way Windows does.</summary>
    private static void Open(string what)
    {
        try
        {
            Process.Start(new ProcessStartInfo(what) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            Log.Write($"Could not open {what}: {ex.Message}");
        }
    }

    private List<Choice> FullscreenDisplayChoices()
    {
        var screens = Screen.AllScreens.OrderBy(s => s.Bounds.Left).ToList();
        var choices = new List<Choice>
        {
            new("All displays", _settings.FullscreenDisplay is null, () => Change(() => _settings.FullscreenDisplay = null)),
        };
        choices.AddRange(screens.Select(s => new Choice(TaskbarWidget.DisplayName(s), s.DeviceName == _settings.FullscreenDisplay,
            () => Change(() => _settings.FullscreenDisplay = s.DeviceName))));
        // The chosen display stays listed while it is off.
        if (_settings.FullscreenDisplay is string chosen && screens.All(s => s.DeviceName != chosen))
        {
            choices.Add(new("The chosen display (not connected)", true, () => { }));
        }
        return choices;
    }

    private List<Choice> SourceChoices()
    {
        var sources = _media.GetSources().ToList();
        // The chosen app stays listed while it is closed.
        if (_settings.PreferredSource is string id && !sources.Any(s => Same(s.AppId, id)))
        {
            sources.Add(new MediaSource(id, MediaController.FriendlyName(id)));
        }
        var choices = new List<Choice>
        {
            new("Whatever is playing", _settings.PreferredSource is null, () => Change(() => _settings.PreferredSource = null)),
        };
        choices.AddRange(sources.Select(s => new Choice(s.Name, Same(s.AppId, _settings.PreferredSource),
            () => Change(() => _settings.PreferredSource = s.AppId))));
        return choices;

        static bool Same(string a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private List<Choice> DisplayChoices() => TaskbarChoices(
        name => _settings.Displays.Any(d => DisplayPlan.Same(d, name)),
        name => Change(() => _settings.SwitchDisplay(name)),
        _settings.Displays);

    private List<Choice> MoveChoices()
    {
        string? chosen = _settings.MoveInFullscreen;
        var choices = new List<Choice> { new("Don't move", chosen is null, () => Change(() => _settings.MoveInFullscreen = null)) };
        choices.AddRange(TaskbarChoices(
            name => DisplayPlan.Same(name, chosen),
            name => Change(() => _settings.MoveInFullscreen = name),
            chosen is null ? [] : [chosen]));
        return choices;
    }

    /// <summary>Every display that has a taskbar, and the chosen ones without.</summary>
    private static List<Choice> TaskbarChoices(Func<string, bool> selected, Action<string> select, IEnumerable<string> chosen)
    {
        var screens = Screen.AllScreens.OrderBy(s => s.Bounds.Left).ToList();
        var taskbars = TaskbarWidget.FindTaskbars().Select(b => b.Screen.DeviceName).ToList();
        var choices = new List<Choice>();
        bool missing = false;
        foreach (var screen in screens)
        {
            string name = screen.Primary ? DisplayPlan.Main : screen.DeviceName, text = TaskbarWidget.DisplayName(screen);
            bool hasTaskbar = screen.Primary || taskbars.Contains(screen.DeviceName), isSelected = selected(name);
            missing |= !hasTaskbar;
            choices.Add(new(hasTaskbar ? text : $"{text}, no taskbar", isSelected, hasTaskbar || isSelected ? () => select(name) : null));
        }
        // A chosen display stays listed while it is off, or while it is the main one under its own name.
        choices.AddRange(chosen.Where(d => d != DisplayPlan.Main && !screens.Any(s => !s.Primary && DisplayPlan.Same(s.DeviceName, d)))
            .Select(d => new Choice(screens.Any(s => DisplayPlan.Same(s.DeviceName, d))
                ? $"Display {TaskbarWidget.DisplayNumber(d)} (now the main one)"
                : $"Display {TaskbarWidget.DisplayNumber(d)} (not connected)", true, () => select(d))).ToList());
        if (missing) choices.Add(new("Turn on the other taskbars in Windows...", false, () => Open("ms-settings:taskbar")));
        return choices;
    }

    // ---------------------------------------------------------------- cards

    private SettingCard Card(Panel page, string name, string? hint, int height)
    {
        var card = new SettingCard(_colors, name, hint, _hintFont, S(RowHeight))
        {
            Bounds = new Rectangle(0, _y, S(WindowWidth - 2 * Margins - NavWidth - 16), S(height)),
        };
        page.Controls.Add(card);
        _y += S(height + RowGap);
        return card;
    }

    private void Toggle(Panel page, string name, string? hint, Func<bool> get, Action<bool> set, Func<bool>? enabled = null)
    {
        var card = Card(page, name, hint, RowHeight);
        AddToggle(card, name, get, set);
        if (enabled is not null) _refreshers.Add(() => card.Enabled = enabled());
    }

    private void AddToggle(SettingCard card, string name, Func<bool> get, Action<bool> set)
    {
        var toggle = new ToggleSwitch(_colors)
        {
            AccessibleName = name,
            Bounds = new Rectangle(card.Width - S(12 + 46), S((RowHeight - 30) / 2), S(46), S(30)),
        };
        toggle.CheckedChanged += (_, _) => Change(() => set(toggle.Checked));
        card.Controls.Add(toggle);
        _refreshers.Add(() => toggle.Checked = get());
    }

    private void Pick<T>(Panel page, string name, string? hint, Func<T> get, Action<T> set, (T Value, string Name)[] options, Func<bool>? enabled = null)
    {
        var card = Card(page, name, hint, RowHeight);
        AddChoice(card, name, () => options
            .Select(o => new Choice(o.Name, EqualityComparer<T>.Default.Equals(o.Value, get()), () => Change(() => set(o.Value)))).ToList());
        if (enabled is not null) _refreshers.Add(() => card.Enabled = enabled());
    }

    private void AddButton(SettingCard card, string text, Rectangle bounds, Action click)
    {
        var button = new ActionButton(_colors) { Text = text, Bounds = bounds };
        button.Click += (_, _) => click();
        card.Controls.Add(button);
    }

    /// <param name="below">Below the text and as wide as the card, for long names.</param>
    /// <param name="several">More than one can be chosen.</param>
    private ChoiceButton AddChoice(SettingCard card, string name, Func<IReadOnlyList<Choice>> choices, bool below = false, bool several = false)
    {
        var button = new ChoiceButton(_colors, choices, several)
        {
            AccessibleName = name,
            Bounds = below
                ? new Rectangle(S(11), S(RowHeight - 2), card.Width - S(22), S(36))
                : new Rectangle(card.Width - S(12 + 220), S((RowHeight - 36) / 2), S(220), S(36)),
        };
        card.Controls.Add(button);
        _refreshers.Add(button.UpdateText);
        return button;
    }

    private void Change(Action set)
    {
        if (_refreshing) return;
        set();
        _changed(); // ends in RefreshValues
    }

    /// <summary>Shows the current settings, also after a change in the right-click menu.</summary>
    public void RefreshValues()
    {
        _refreshing = true;
        try
        {
            foreach (var refresh in _refreshers) refresh();
        }
        finally
        {
            _refreshing = false; // or no setting could be changed any more
        }
    }

    private void OnMediaChanged(object? sender, EventArgs e) => RefreshValues(); // another cover, another list of apps

    protected override void Dispose(bool disposing)
    {
        if (disposing) _media.Changed -= OnMediaChanged;
        base.Dispose(disposing);
        if (!disposing) return;
        foreach (var font in _fonts) font.Dispose();
    }
}
