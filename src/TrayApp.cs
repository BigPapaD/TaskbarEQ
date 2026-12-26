using System.Diagnostics;
using Microsoft.Win32;
using TaskbarEQ.Native;
using TaskbarEQ.Fullscreen;

namespace TaskbarEQ;

/// <summary>Windowless application: owns the player in the taskbars, the media controller, the analyzer and the menu.</summary>
internal sealed class TrayApp : ApplicationContext
{
    private const float WheelVolumeStep = 0.02f;
    // ~30 fps for the analyzer. Windows rounds timers up to multiples of 15.6 ms, so 30 gives 31 ms; 33 would give 47.
    private const int FrameMs = 30;

    private readonly AppSettings _settings = AppSettings.Load();
    private readonly Control _invoker = new();
    private readonly MediaController _media;
    private readonly SpectrumAnalyzer _spectrum = new();
    private readonly TaskbarWidgets _widget;
    private readonly FullscreenShow _fullscreen = new();
    private bool _warning; // about flashing lights, on the screen now
    private readonly MessageWindow _messages = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 500 };
    private readonly System.Windows.Forms.Timer _frameTimer = new() { Interval = FrameMs };
    private readonly Stopwatch _frameClock = Stopwatch.StartNew();
    private ContextMenuStrip _menu = new();
    private int _wheelDelta;
    private bool _wheelOnTitle;
    private int _volumeNotches; // still to do
    private bool _changingVolume;
    private int _appVolumeNotches;
    private bool _changingAppVolume;
    private readonly AppVolume _appVolume = new();
    private bool _closing;
    private bool _listening;
    private readonly NotifyIcon _icon = new() { Icon = Glyphs.AppIcon, Text = "TaskbarEQ: click to show the player" };
    private SettingsForm? _settingsForm;
    private long _lastActive = Environment.TickCount64;

    /// <summary>Sent by a second instance: open the menu at the mouse pointer.</summary>
    public static readonly int WM_ShowMenu = (int)NativeMethods.RegisterWindowMessage("TaskbarEQ.ShowMenu");

    public TrayApp()
    {
        _ = _invoker.Handle; // gives the media controller a UI-thread marshalling target

        _media = new MediaController(_invoker);
        _media.SetPreferredApp(_settings.PreferredSource);
        _spectrum.Device = _settings.AudioDevice;

        _widget = new TaskbarWidgets(_media, _settings, _spectrum);
        _widget.PartClicked += OnPartClicked;
        _widget.ContextMenuRequested += p => _menu.Show(p, ToolStripDropDownDirection.AboveRight);
        _widget.WheelScrolled += OnWheel;
        _widget.HoldNoticed += FullscreenShow.Prepare;
        _widget.HoldCompleted += OpenFullscreen;
        _fullscreen.Closed += (preset, changes) => _invoker.BeginInvoke(() =>
        {
            _settings.FullscreenPreset = preset;
            if (changes is bool switched) _settings.FullscreenChanges = switched; // or it may have changed in the settings window meanwhile
            _settings.Save();
            if (SettingsOpen) _settingsForm!.RefreshValues();
        });
        _widget.SeekRequested += fraction =>
            RunAsync(() => _media.SeekAsync(TimeSpan.FromTicks((long)(_media.Duration.Ticks * (double)fraction))));
        _media.Changed += (_, _) =>
        {
            UpdateIdle(); // comes back as soon as music starts
            _widget.Render();
        };
        // The way to the player and its menu while it is hidden.
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) Wake();
        };

        // Explorer restarted: our child windows died with the old taskbars.
        _messages.TaskbarCreated += () => _widget.Attach();
        _messages.ShowMenuRequested += () =>
        {
            NativeMethods.SetForegroundWindow(_messages.Handle); // lets a click elsewhere close the menu
            _menu.Show(Cursor.Position, ToolStripDropDownDirection.AboveRight);
        };
        // Start moving as soon as sound arrives (raised on the capture thread).
        _spectrum.SignalStarted += () =>
        {
            if (_closing) return;
            try
            {
                _invoker.BeginInvoke(new Action(UpdateAnimation));
            }
            catch (InvalidOperationException)
            {
                // Shutting down.
            }
        };

        BuildMenu();
        _spectrum.Update(_settings.VisualizerMode, _settings.Bands, 0); // so the idle floor line shows before the first sound
        _widget.Attach();

        _timer.Tick += (_, _) =>
        {
            _spectrum.CheckDevice();
            _widget.Tick(_frameTimer.Enabled);
            UpdateIdle();
            UpdateListening();
            UpdateAnimation();
        };
        _timer.Start();
        _frameTimer.Tick += (_, _) => OnFrame();

        UpdateListening();

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        _ = InitializeMediaAsync();
    }

    private async Task InitializeMediaAsync()
    {
        // Windows' media service may not be up yet right after signing in: keep trying, less and less often.
        for (int delay = 2; !_closing; delay = Math.Min(delay * 2, 30))
        {
            try
            {
                await _media.InitializeAsync();
                _widget.StatusText = null;
                return;
            }
            catch (Exception ex)
            {
                Log.Write($"Media controls unavailable, retrying in {delay} s: {ex.Message}");
                _widget.StatusText = "Media controls unavailable";
                _widget.Render();
            }
            await Task.Delay(TimeSpan.FromSeconds(delay));
        }
    }

    // ---------------------------------------------------------------- hiding while nothing is playing

    /// <summary>Hides the player once nothing has been playing for a while, and brings it back when something does.</summary>
    private void UpdateIdle()
    {
        bool active = !_settings.HideWhenIdle || _media.IsPlaying || SettingsOpen || _menu.Visible || _widget.MouseOver
            || _widget.StatusText is not null; // without Windows' media controls we can't tell
        long now = Environment.TickCount64;
        if (active) _lastActive = now;
        bool idle = now - _lastActive >= _settings.HideAfterSeconds * 1000L;
        if (idle == _widget.Idle) return;
        _widget.Idle = idle;
        _icon.Visible = idle;
        UpdateListening();
        UpdateAnimation();
    }

    /// <summary>Shows a hidden player for as long as if something had just stopped playing.</summary>
    private void Wake()
    {
        _lastActive = Environment.TickCount64;
        UpdateIdle();
    }

    private bool SettingsOpen => _settingsForm is { IsDisposed: false };

    private void OpenSettings()
    {
        if (!SettingsOpen)
        {
            _settingsForm = new SettingsForm(_settings, _media, _spectrum, SaveAndRelayout);
            _settingsForm.Show();
        }
        Wake();
        if (_settingsForm!.WindowState == FormWindowState.Minimized) _settingsForm.WindowState = FormWindowState.Normal;
        _settingsForm.Activate();
        UpdateAnimation();
    }

    private void OpenFullscreen()
    {
        if (_warning) return;
        if (!_settings.FullscreenWarned)
        {
            _warning = true; // the player goes on working behind the question
            var answer = MessageBox.Show("The fullscreen visualizer can show flashing lights and fast patterns. They may trigger seizures in "
                + "people with photosensitive epilepsy.\n\nEsc or a click closes it. Open it now?", "TaskbarEQ",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1, MessageBoxOptions.DefaultDesktopOnly);
            _warning = false;
            if (answer != DialogResult.OK) return;
            _settings.FullscreenWarned = true;
            _settings.Save();
        }
        _fullscreen.Start(_settings.AudioDevice, FullscreenOptions.From(_settings));
    }

    // ---------------------------------------------------------------- analyzer animation

    /// <summary>Captures sound only while something moves with it that can be seen: not behind a fullscreen game or while hidden.</summary>
    private void UpdateListening()
    {
        bool want = (_settings.ShowVisualizer || _settings.PulseActive) && !_widget.Covered && !_widget.Idle;
        if (want == _listening) return;
        _listening = want;
        if (want) _spectrum.Start(); else _spectrum.Stop();
    }

    private bool SoundMoving => _listening && !_widget.Covered
        && ((_widget.VisualizerVisible || SettingsOpen) && (_spectrum.HasSignal || _spectrum.IsMoving)
            || _widget.PulseVisible && (_spectrum.HasSignal || _spectrum.IsPulsing));

    /// <summary>Runs the 30 fps timer only while there is something to animate, so an idle player costs nothing.</summary>
    private void UpdateAnimation()
    {
        bool want = SoundMoving || _widget.TitleScrolling;
        if (want && !_frameTimer.Enabled)
        {
            _frameClock.Restart();
            _frameTimer.Start();
        }
    }

    private void OnFrame()
    {
        float dt = Math.Min(0.1f, (float)_frameClock.Elapsed.TotalSeconds);
        _frameClock.Restart();
        if (_listening) _spectrum.Update(_settings.VisualizerMode, _settings.Bands, dt);
        _widget.AdvanceTitle(dt);
        _widget.Render();

        // Bars and glow have settled and no title is on the move: stop redrawing.
        if (!SoundMoving && !_widget.TitleScrolling)
        {
            _frameTimer.Stop();
            _widget.Render();
        }
    }

    // ---------------------------------------------------------------- buttons

    private void OnPartClicked(WidgetPart part)
    {
        switch (part)
        {
            case WidgetPart.Previous: RunAsync(_media.PreviousAsync); break;
            case WidgetPart.PlayPause: RunAsync(_media.PlayPauseAsync); break;
            case WidgetPart.Next: RunAsync(ForwardAsync); break;
            case WidgetPart.Visualizer: NextMode(); break;
        }
    }

    private Task ForwardAsync()
    {
        var skip = _settings.ForwardAction switch
        {
            ForwardAction.Skip10Seconds => TimeSpan.FromSeconds(10),
            ForwardAction.Skip30Seconds => TimeSpan.FromSeconds(30),
            _ => TimeSpan.Zero,
        };
        // Apps that cannot seek (some browsers, radio streams) fall back to "next track".
        if (skip == TimeSpan.Zero || !_media.CanSeek) return _media.NextAsync();
        var target = _media.Position + skip;
        return target >= _media.Duration ? _media.NextAsync() : _media.SeekAsync(target);
    }

    private void NextMode()
    {
        _settings.VisualizerMode = (VisualizerMode)(((int)_settings.VisualizerMode + 1) % Enum.GetValues<VisualizerMode>().Length);
        SaveAndRelayout();
    }

    /// <summary>A mouse sends 120 per notch; touchpads send many small amounts, which add up to a notch.</summary>
    private void OnWheel(int delta, bool onTitle)
    {
        if (Math.Sign(delta) != Math.Sign(_wheelDelta) || onTitle != _wheelOnTitle) _wheelDelta = 0;
        _wheelOnTitle = onTitle;
        _wheelDelta += delta;
        int notches = _wheelDelta / 120;
        if (notches == 0) return;
        _wheelDelta -= notches * 120;
        if (onTitle && _media.HasSession) ChangeAppVolume(notches); else ChangeVolume(notches);
    }

    /// <summary>Changes only the app that plays the music. Finding its sound takes a moment, so not on this thread.</summary>
    private void ChangeAppVolume(int notches)
    {
        _appVolumeNotches += notches;
        if (!_changingAppVolume) RunAsync(ChangeAppVolumeAsync);
    }

    private async Task ChangeAppVolumeAsync()
    {
        _changingAppVolume = true;
        try
        {
            while (_appVolumeNotches != 0 && _media.SourceAppId is string app)
            {
                int notches = _appVolumeNotches;
                _appVolumeNotches = 0;
                float? level = await Task.Run(() => _appVolume.Change(app, notches));
                if (_closing) return;
                string name = MediaController.FriendlyName(app);
                _widget.ShowNotice(level is float l ? $"{name} volume {l * 100:0}%" : $"No sound from {name} yet");
            }
        }
        finally
        {
            _appVolumeNotches = 0;
            _changingAppVolume = false;
        }
    }

    /// <summary>Not on this thread either: a sound device can be slow to answer.</summary>
    private void ChangeVolume(int notches)
    {
        _volumeNotches += notches;
        if (!_changingVolume) RunAsync(ChangeVolumeAsync);
    }

    private async Task ChangeVolumeAsync()
    {
        _changingVolume = true;
        try
        {
            while (_volumeNotches != 0 && !_closing)
            {
                float delta = _volumeNotches * WheelVolumeStep;
                _volumeNotches = 0;
                await Task.Run(() => ChangeSystemVolume(delta));
            }
        }
        finally
        {
            _volumeNotches = 0;
            _changingVolume = false;
        }
    }

    private static void ChangeSystemVolume(float delta)
    {
        if (SystemVolume.Get() is not (float level, bool muted)) return;
        if (muted && delta > 0) SystemVolume.SetMuted(false);
        SystemVolume.SetLevel(level + delta);
    }

    // ---------------------------------------------------------------- menu

    private void BuildMenu()
    {
        _menu.Dispose();
        _menu = new ContextMenuStrip();

        var source = new ToolStripMenuItem("Source");
        source.DropDownItems.Add("…");
        source.DropDownOpening += (_, _) => FillSourceItems(source.DropDownItems);

        // Visualizer
        var viz = new ToolStripMenuItem("Visualizer");
        var vizOn = Check("Show visualizer", () => _settings.ShowVisualizer, v => _settings.ShowVisualizer = v);
        viz.DropDownItems.Add(vizOn);
        viz.DropDownItems.Add(new ToolStripSeparator());
        foreach (var (mode, label) in SettingNames.Modes)
        {
            viz.DropDownItems.Add(Radio(label, () => _settings.VisualizerMode == mode, () => _settings.VisualizerMode = mode));
        }

        var theme = new ToolStripMenuItem("Color theme");
        theme.DropDownItems.Add(Check("Use a color theme", () => _settings.UseColorTheme, v => _settings.UseColorTheme = v));
        theme.DropDownItems.Add(new ToolStripSeparator());
        foreach (var (value, label) in ColorThemes.All)
        {
            // Picking one also switches the themes on.
            theme.DropDownItems.Add(Radio(label, () => _settings.UseColorTheme && _settings.ColorTheme == value, () =>
            {
                _settings.ColorTheme = value;
                _settings.UseColorTheme = true;
            }));
        }

        var autostart = new ToolStripMenuItem("Start with Windows") { CheckOnClick = true };
        autostart.CheckedChanged += (_, _) =>
        {
            if (autostart.Checked == Autostart.IsEnabled) return;
            Autostart.Set(autostart.Checked);
            if (SettingsOpen) _settingsForm!.RefreshValues();
        };
        _menu.Opening += (_, _) =>
        {
            autostart.Checked = Autostart.IsEnabled;
            FullscreenShow.Prepare(); // in case that is what the menu was opened for
        };

        var glow = Check("Accent lighting", () => _settings.CoverGlow, v => _settings.CoverGlow = v);
        var pulse = Check("Beat pulse", () => _settings.BeatPulse, v => _settings.BeatPulse = v);
        _menu.Opening += (_, _) =>
        {
            glow.Enabled = _settings.ShowCover;
            pulse.Enabled = _settings.ShowCover && _settings.CoverGlow;
        };

        // Only what is changed often; the settings window has everything.
        _menu.Items.AddRange(new ToolStripItem[]
        {
            source,
            viz,
            theme,
            new ToolStripMenuItem("Fullscreen visualizer", null, (_, _) => OpenFullscreen()),
            new ToolStripSeparator(),
            Check("Show album art", () => _settings.ShowCover, v => _settings.ShowCover = v),
            Check("Show title", () => _settings.ShowTitle, v => _settings.ShowTitle = v),
            glow,
            pulse,
            Check("Hide when nothing is playing", () => _settings.HideWhenIdle, v => _settings.HideWhenIdle = v),
            autostart,
            new ToolStripSeparator(),
            new ToolStripMenuItem("Settings...", null, (_, _) => OpenSettings()),
            new ToolStripMenuItem("Exit", null, (_, _) => ExitThread()),
        });
        _icon.ContextMenuStrip = _menu;
    }

    /// <summary>A checkbox item bound to a setting; saves and re-lays out on change.</summary>
    private ToolStripMenuItem Check(string text, Func<bool> get, Action<bool> set)
    {
        var item = new ToolStripMenuItem(text) { Checked = get() };
        item.Click += (_, _) =>
        {
            set(!get());
            SaveAndRelayout();
        };
        _menu.Opening += (_, _) => item.Checked = get();
        return item;
    }

    /// <summary>One option of a group; its check mark is refreshed whenever the submenu opens.</summary>
    private ToolStripMenuItem Radio(string text, Func<bool> isSelected, Action select)
    {
        var item = new ToolStripMenuItem(text) { Checked = isSelected() };
        item.Click += (_, _) =>
        {
            select();
            SaveAndRelayout();
        };
        _menu.Opening += (_, _) => item.Checked = isSelected();
        return item;
    }

    private void FillSourceItems(ToolStripItemCollection items)
    {
        items.Clear();
        var auto = new ToolStripMenuItem("Automatic (whatever is playing)") { Checked = _settings.PreferredSource is null };
        auto.Click += (_, _) => SelectSource(null);
        items.Add(auto);
        items.Add(new ToolStripSeparator());

        var sources = _media.GetSources();
        if (sources.Count == 0) items.Add(new ToolStripMenuItem("No media apps open") { Enabled = false });
        foreach (var s in sources)
        {
            bool active = string.Equals(s.AppId, _media.SourceAppId, StringComparison.OrdinalIgnoreCase);
            var item = new ToolStripMenuItem(active ? $"{s.Name}  ●" : s.Name)
            {
                Checked = string.Equals(s.AppId, _settings.PreferredSource, StringComparison.OrdinalIgnoreCase),
                ToolTipText = s.AppId,
            };
            item.Click += (_, _) => SelectSource(s.AppId);
            items.Add(item);
        }
    }

    private void SelectSource(string? appId)
    {
        _settings.PreferredSource = appId;
        SaveAndRelayout();
    }

    private void SaveAndRelayout()
    {
        _settings.EnsureSomethingVisible();
        _settings.Save();
        if (_media.PreferredAppId != _settings.PreferredSource) _media.SetPreferredApp(_settings.PreferredSource);
        _spectrum.Device = _settings.AudioDevice;
        _widget.Attach(); // moves to other displays if those were chosen
        UpdateIdle();
        UpdateListening();
        if (_settings.ShowVisualizer) _spectrum.Update(_settings.VisualizerMode, _settings.Bands, 0); // a new mode or bar count shows at once
        _widget.UpdateLayout();
        _widget.Render();
        UpdateAnimation();
        if (SettingsOpen) _settingsForm!.RefreshValues();
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        // Light/dark switch or DPI change: redraw on the UI thread.
        _invoker.BeginInvoke(new Action(() =>
        {
            _widget.RefreshTheme();
            _widget.UpdateLayout();
            _widget.Render();
            if (SettingsOpen) _settingsForm!.RefreshTheme();
        }));
    }

    private static async void RunAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            // Media apps come and go; a failed command is not worth a crash.
            Log.Write($"Command failed: {ex.Message}");
        }
    }

    protected override void Dispose(bool disposing)
    {
        _closing = true;
        if (disposing)
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _timer.Dispose();
            _settingsForm?.Dispose();
            _icon.Dispose();
            _frameTimer.Dispose();
            _fullscreen.Dispose();
            _spectrum.Dispose();
            _widget.Dispose();
            _media.Dispose();
            _menu.Dispose();
            _messages.DestroyHandle();
            _invoker.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>Hidden top-level window that receives the "TaskbarCreated" broadcast.</summary>
    private sealed class MessageWindow : NativeWindow
    {
        private static readonly int WM_TaskbarCreated = (int)NativeMethods.RegisterWindowMessage("TaskbarCreated");

        public MessageWindow() => CreateHandle(new CreateParams { Caption = "TaskbarEQ.Messages" });

        public event Action? TaskbarCreated;
        public event Action? ShowMenuRequested;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_TaskbarCreated) TaskbarCreated?.Invoke();
            else if (m.Msg == WM_ShowMenu) ShowMenuRequested?.Invoke();
            base.WndProc(ref m);
        }
    }
}
