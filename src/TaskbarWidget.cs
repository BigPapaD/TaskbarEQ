using System.Drawing.Imaging;
using static TaskbarEQ.Native.NativeMethods;
using TaskbarEQ.Fullscreen;

namespace TaskbarEQ;

internal enum WidgetPart
{
    None,
    Info,
    Visualizer,
    Previous,
    PlayPause,
    Next,
    Progress,
}

/// <summary>
/// A layered child window hosted inside the Windows taskbar (Shell_TrayWnd), drawn with per-pixel alpha so it
/// blends with the taskbar itself. Nothing ever pops up: album art, title, the spectrum analyzer and the
/// buttons are all drawn right in the taskbar.
/// The taskbar-embedding approach is adapted from TaskbarPlayer by RDirven (MIT licence).
/// </summary>
internal sealed class TaskbarWidget : NativeWindow, IDisposable
{
    private const float MinButtonWidth = 26;
    private const int ProbeAfterEventMs = 1500; // covers the taskbar's own animation
    private const int IdleProbeMs = 5000;
    private const float FadeOutMs = 700;
    private const float FadeInMs = 200;
    private const int NoticeMs = 1500;

    private readonly MediaController _media;
    private readonly AppSettings _settings;
    private readonly SpectrumAnalyzer _spectrum;
    private readonly PlayerView _view;
    private readonly HoldGesture _hold = new();

    private IntPtr _tray;
    private Rectangle _bounds;
    private float _scale = 1f;
    private bool _idle;
    private float _opacity = 1; // moves to 0 when idle, and back
    private long _fadedAt;
    private readonly System.Windows.Forms.Timer _fadeTimer = new() { Interval = 15 };
    private bool _hasRoom;
    private TaskbarLayout? _layout;
    private bool _probing;
    private bool _probed; // at least one probe of this taskbar finished
    private long _attachedAt;
    private Size _layoutTraySize;
    private long _probeUntil;
    private long _nextProbe;
    private readonly WinEventProc _onWinEvent; // must stay referenced while hooked
    private readonly IntPtr[] _hooks;
    private bool? _autoUsesLeft;
    private bool _trackingMouse;
    private long _noticeUntil;

    private Bitmap? _frame; // reused: the analyzer redraws ~30 times a second
    private bool _light = Glyphs.IsLightTaskbar();

    public TaskbarWidget(MediaController media, AppSettings settings, SpectrumAnalyzer spectrum)
    {
        _media = media;
        _settings = settings;
        _spectrum = spectrum;
        _view = new PlayerView(settings);
        _fadeTimer.Tick += (_, _) => Fade();

        _hold.Changed += () =>
        {
            _view.HoldWarning = _hold.Warning;
            Render();
        };
        _hold.WarningShown += () => HoldNoticed?.Invoke();
        _hold.Completed += () =>
        {
            _view.Pressed = WidgetPart.None;
            ReleaseCapture();
            HoldCompleted?.Invoke();
        };

        // Taskbar icons come and go with windows, so look at the taskbar right after those events.
        _onWinEvent = OnWinEvent;
        _hooks =
        [
            SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _onWinEvent, 0, 0),
            SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_HIDE, IntPtr.Zero, _onWinEvent, 0, 0),
        ];
    }

    private void OnWinEvent(IntPtr hook, uint eventId, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || idChild != 0 || hwnd == IntPtr.Zero) return; // windows only, not their contents
        if (eventId != EVENT_SYSTEM_FOREGROUND && GetAncestor(hwnd, GA_PARENT) != GetDesktopWindow()) return;
        _probeUntil = Environment.TickCount64 + ProbeAfterEventMs;
    }

    public event Action<WidgetPart>? PartClicked;
    public event Action<Point>? ContextMenuRequested;

    /// <summary>The mouse wheel moved by this much; the second argument tells whether the mouse is on the track name.</summary>
    public event Action<int, bool>? WheelScrolled;

    /// <summary>The visualizer has been held down so long that its bar appeared.</summary>
    public event Action? HoldNoticed;

    /// <summary>...and then until the bar was full.</summary>
    public event Action? HoldCompleted;

    /// <summary>The user clicked or dragged on the timeline; the argument is the target position (0..1).</summary>
    public event Action<float>? SeekRequested;

    /// <summary>Text shown when no media session is available (e.g. API failure).</summary>
    public string? StatusText { get; set; }

    /// <summary>Shows a short text in place of the artist for a moment.</summary>
    public void ShowNotice(string text)
    {
        _view.Notice = text;
        _noticeUntil = Environment.TickCount64 + NoticeMs;
        Render();
    }

    /// <summary>True when the analyzer can currently be seen in the taskbar.</summary>
    public bool VisualizerVisible => IsAttached && !Idle && _view.VizWidth > 0;

    /// <summary>True when the glow around the album art can currently be seen and moves with the bass.</summary>
    public bool PulseVisible => IsAttached && !Idle && _view.ShowInfo && _settings.PulseActive && _media.Cover is not null;

    /// <summary>True while the mouse is over the player.</summary>
    public bool MouseOver => _trackingMouse;

    /// <summary>
    /// Fades the player out while nothing is playing. It keeps its place in the taskbar, so it can return at once,
    /// also halfway through the fade.
    /// </summary>
    public bool Idle
    {
        get => _idle;
        set
        {
            if (value == _idle) return;
            if (value)
            {
                ForgetMouse();
                Render(); // the picture that fades
            }
            _idle = value;
            if (!value)
            {
                RefreshTheme();
                Render(); // before it shows, or the old picture would flash up
                ShowOrHide();
            }
            _fadedAt = Environment.TickCount64;
            _fadeTimer.Start();
        }
    }

    private bool ShouldShow => _hasRoom && (!Idle || _opacity > 0);

    private void ShowOrHide()
    {
        if (!IsAttached) return;
        SetWindowPos(Handle, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE
            | (ShouldShow ? SWP_SHOWWINDOW : SWP_HIDEWINDOW));
    }

    private void Fade()
    {
        long now = Environment.TickCount64;
        float ms = now - _fadedAt;
        _fadedAt = now;
        _opacity = Math.Clamp(_opacity + (Idle ? -ms / FadeOutMs : ms / FadeInMs), 0f, 1f);
        if (IsAttached && _frame is not null) UpdateLayered(Handle, _frame, _opacity);
        if (_opacity > 0 && Idle || _opacity < 1 && !Idle) return;
        _fadeTimer.Stop();
        ShowOrHide();
    }

    /// <summary>True while something fullscreen hides the taskbar (and the setting to pause then is on).</summary>
    public bool Covered { get; private set; }

    /// <summary>True when a long title is moving or about to.</summary>
    public bool TitleScrolling => IsAttached && !Covered && !Idle && _view.TitleScrolling(_media.IsPlaying);

    public void AdvanceTitle(float dt)
    {
        if (TitleScrolling) _view.AdvanceTitle(dt, _media.IsPlaying);
    }

    public bool IsAttached => Handle != IntPtr.Zero && IsWindow(Handle) && _tray != IntPtr.Zero && IsWindow(_tray);

    /// <summary>Creates (or re-creates after an Explorer restart) the child window inside the taskbar.</summary>
    public bool Attach()
    {
        IntPtr tray = FindTray();
        if (tray == IntPtr.Zero) return false;

        if (Handle != IntPtr.Zero)
        {
            if (IsWindow(Handle) && tray == _tray) return true;
            if (IsWindow(Handle)) DestroyHandle(); else ReleaseHandle();
        }

        _tray = tray;
        _bounds = Rectangle.Empty;
        ForgetMouse(); // the old window can no longer tell when the mouse leaves it
        ForgetLayout();
        _autoUsesLeft = null;
        try
        {
            CreateHandle(new CreateParams
            {
                Caption = "TaskbarEQ",
                Parent = tray,
                Style = WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS,
                ExStyle = WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW,
                Width = 1,
                Height = 1,
            });
        }
        catch (Exception ex)
        {
            Log.Write($"Attach to taskbar 0x{tray:X} failed: {ex}");
            _tray = IntPtr.Zero;
            return false;
        }
        Log.Write($"Attached to taskbar 0x{tray:X}, widget 0x{Handle:X}");
        UpdateLayout();
        return true;
    }

    private void ForgetMouse()
    {
        _trackingMouse = false;
        _hold.End();
        _view.SeekFraction = null;
        _view.Hover = _view.Pressed = WidgetPart.None;
    }

    private void ForgetLayout()
    {
        _layout = null;
        _probed = false;
        _attachedAt = Environment.TickCount64;
        _probeUntil = _attachedAt + 5000; // a new taskbar takes a moment to fill
    }

    /// <summary>All taskbars: the main one plus one per extra monitor (when shown on all displays).</summary>
    public static IReadOnlyList<(IntPtr Tray, Screen Screen)> FindTaskbars()
    {
        var bars = new List<(IntPtr, Screen)>();
        IntPtr primary = FindWindow("Shell_TrayWnd", null);
        if (primary != IntPtr.Zero) bars.Add((primary, Screen.FromHandle(primary)));

        IntPtr secondary = IntPtr.Zero;
        while ((secondary = FindWindowEx(IntPtr.Zero, secondary, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
        {
            if (IsWindowVisible(secondary)) bars.Add((secondary, Screen.FromHandle(secondary)));
        }
        return bars;
    }

    /// <summary>The displays the player can go to. The device is what the setting stores: null for the main display.</summary>
    public static IEnumerable<(string Name, string? Device, bool Selected)> Displays(AppSettings settings) =>
        FindTaskbars().Select(b => b.Screen).OrderBy(s => s.Bounds.Left).Select(s =>
        {
            bool selected = settings.Monitor is string device
                ? string.Equals(device, s.DeviceName, StringComparison.OrdinalIgnoreCase)
                : s.Primary;
            return (DisplayName(s), s.Primary ? null : s.DeviceName, selected);
        });

    public static string DisplayName(Screen s)
    {
        string number = new(s.DeviceName.Where(char.IsDigit).ToArray());
        return s.Primary ? $"Main display ({number})" : $"Display {number} ({s.Bounds.Width}\u00D7{s.Bounds.Height})";
    }

    private IntPtr FindTray()
    {
        var bars = FindTaskbars();
        if (bars.Count == 0) return IntPtr.Zero;
        if (_settings.Monitor is string device)
        {
            foreach (var (tray, screen) in bars)
            {
                if (string.Equals(screen.DeviceName, device, StringComparison.OrdinalIgnoreCase)) return tray;
            }
        }
        return bars[0].Tray;
    }

    /// <summary>Called twice a second: keeps the widget attached, positioned and its progress line current.</summary>
    public void Tick(bool animating)
    {
        if (!IsAttached || FindTray() != _tray)
        {
            Attach();
            return;
        }
        if (_view.Notice is not null && Environment.TickCount64 >= _noticeUntil)
        {
            _view.Notice = null;
            Render();
        }
        bool wasCovered = Covered;
        Covered = _settings.PauseInFullscreen && IsHiddenByFullscreen();
        if (Covered) return;
        if (wasCovered)
        {
            RefreshTheme();
            _nextProbe = 0;
            Render(); // the song may have changed meanwhile
        }
        long now = Environment.TickCount64;
        if (now < _probeUntil || now >= _nextProbe)
        {
            _nextProbe = now + IdleProbeMs;
            ProbeTaskbar();
        }
        if (RefreshTheme()) Render();
        bool moved = UpdateLayout();
        // Explorer occasionally re-orders its own children; stay on top of the XAML content.
        SetWindowPos(Handle, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        // While the analyzer animates it redraws everything anyway.
        if (!moved && !animating && _media.IsPlaying && _media.Duration > TimeSpan.Zero) Render();
    }

    /// <summary>
    /// Looks at what is really on screen where the player should be. That also works for a game on one monitor while
    /// the user is busy on another, and it doesn't mistake a maximized window or the desktop for a fullscreen app.
    /// </summary>
    private bool IsHiddenByFullscreen()
    {
        if (!GetWindowRect(Handle, out var rect)) return false;
        var widget = rect.ToRectangle();
        var screen = Screen.FromHandle(_tray).Bounds;
        // Several points, because a game overlay may sit on top of one of them.
        foreach (float part in new[] { 0.5f, 0.1f, 0.9f })
        {
            var point = new POINT
            {
                X = Math.Clamp(widget.Left + (int)(widget.Width * part), screen.Left, screen.Right - 1),
                Y = Math.Clamp(widget.Top + widget.Height / 2, screen.Top, screen.Bottom - 1),
            };
            IntPtr window = GetAncestor(WindowFromPoint(point), GA_ROOT);
            if (window == IntPtr.Zero) continue;
            if (window == _tray) return false;
            if (GetWindowRect(window, out var r) && r.ToRectangle().Contains(screen) && !IsCloaked(window)) return true;
        }
        return false;
    }

    private async void ProbeTaskbar()
    {
        if (_probing) return;
        _probing = true;
        try
        {
            IntPtr tray = _tray;
            if (!GetWindowRect(tray, out var before)) return;
            var layout = await Task.Run(() => TaskbarProbe.Probe(tray));
            if (tray != _tray || !GetWindowRect(tray, out var after)) return;
            var rect = after.ToRectangle();
            if (rect != before.ToRectangle())
            {
                _nextProbe = 0; // it moved while we looked (auto-hide): look again
                return;
            }
            _probed = true;
            // Explorer is sometimes too busy to answer. Keep the last good answer then, unless the taskbar changed size.
            if (layout is not null)
            {
                _layout = layout.Offset(-rect.X, -rect.Y);
                _layoutTraySize = rect.Size;
            }
            UpdateLayout();
        }
        finally
        {
            _probing = false;
        }
    }

    /// <summary>Re-reads the light/dark setting. Returns true if it changed.</summary>
    public bool RefreshTheme()
    {
        bool light = Glyphs.IsLightTaskbar();
        if (light == _light) return false;
        _light = light;
        return true;
    }

    /// <summary>Recomputes size and position from the current taskbar layout. Returns true if it changed.</summary>
    public bool UpdateLayout()
    {
        if (!IsAttached || !GetWindowRect(_tray, out var trayRect)) return false;
        var tray = trayRect.ToRectangle();

        uint dpi = GetDpiForWindow(_tray);
        _scale = dpi == 0 ? 1f : dpi / 96f;
        float s = _scale;
        int margin = (int)(8 * s);

        Rectangle band;
        Rectangle gap;
        bool alignLeft;
        if (_layout is not null && _layoutTraySize != tray.Size) ForgetLayout(); // resolution or scaling changed
        bool measured = _layout is not null;
        if (measured)
        {
            var layout = _layout!.Offset(tray.X, tray.Y);
            band = layout.Band;
            bool useLeft = ChooseLeftGap(layout, s);
            gap = useLeft ? layout.LeftGap : layout.RightGap;
            alignLeft = useLeft;
        }
        else
        {
            // Don't guess while the first look at the taskbar is still under way.
            if (!_probed && Environment.TickCount64 - _attachedAt < 3000) return false;

            // Fallback (Windows 10, or UI Automation unavailable): classic child windows.
            Rectangle notify = ChildScreenRect("TrayNotifyWnd") ?? new Rectangle(tray.Right, tray.Top, 0, tray.Height);
            Rectangle tasks = ChildScreenRect("ReBarWindow32") ?? new Rectangle(tray.Left, tray.Top, 0, tray.Height);
            band = Rectangle.FromLTRB(tray.Left, tasks.Top, tray.Right, tasks.Bottom);
            gap = Rectangle.FromLTRB(tasks.Right, band.Top, Math.Max(tasks.Right, notify.Left), band.Bottom);
            alignLeft = false;
        }

        int height = band.Height;
        float available = gap.Width - 2 * margin;

        // When space is tight the title goes first, then the analyzer, then the cover, then the buttons one by one.
        // The Windows 10 task area always reports the whole taskbar as used, so there the buttons sit at its empty end.
        var buttons = _view.WantedButtons;
        if (measured)
        {
            foreach (var part in new[] { WidgetPart.Previous, WidgetPart.Next, WidgetPart.PlayPause })
            {
                if (buttons.Count * MinButtonWidth * s <= available) break;
                buttons.Remove(part);
            }
        }
        int buttonCount = buttons.Count;
        float buttonWidth = Math.Clamp(available / Math.Max(1, buttonCount), MinButtonWidth * s, 34 * s);
        float buttonsWidth = buttonCount * buttonWidth;
        float remaining = available - buttonsWidth;

        float vizWidth = 0;
        if (_settings.ShowVisualizer)
        {
            vizWidth = Math.Min(_view.PreferredVizWidth * s, remaining - 6 * s);
            if (vizWidth < 40 * s) vizWidth = 0;
            remaining -= vizWidth + (vizWidth > 0 ? 6 * s : 0);
        }

        _view.Scale = s;
        float infoFixed = _view.InfoFixedWidth(height);
        float textWidth = 0;
        bool showInfo;
        if (_settings.ShowTitle)
        {
            textWidth = Math.Min(170 * s, remaining - infoFixed - 6 * s);
            showInfo = textWidth >= 70 * s;
            if (!showInfo && _settings.ShowCover && remaining >= infoFixed + 6 * s)
            {
                showInfo = true; // cover only
                textWidth = 0;
            }
        }
        else
        {
            showInfo = _settings.ShowCover && remaining >= infoFixed + 6 * s;
        }
        if (!showInfo) textWidth = 0;

        float infoWidth = showInfo ? infoFixed + textWidth : 0;
        float content = (showInfo ? infoWidth + 6 * s : 0) + (vizWidth > 0 ? vizWidth + 6 * s : 0) + buttonsWidth;
        if (buttonCount == 0) content -= 6 * s; // no trailing gap without buttons
        bool visible = content >= 1; // no room at all: hide rather than cover the app icons
        int width = Math.Max(1, (int)Math.Ceiling(content));
        int x = alignLeft ? gap.Left + margin : gap.Right - margin - width;

        var bounds = new Rectangle(x - tray.Left, band.Top - tray.Top, width, height);

        bool changed = bounds != _bounds || showInfo != _view.ShowInfo || Math.Abs(textWidth - _view.TextWidth) > 0.5f
            || Math.Abs(vizWidth - _view.VizWidth) > 0.5f || !buttons.SequenceEqual(_view.Buttons);
        if (!changed) return false;

        _bounds = bounds;
        _hasRoom = visible;
        _view.Height = height;
        _view.ShowInfo = showInfo;
        _view.TextWidth = textWidth;
        _view.VizWidth = vizWidth;
        _view.ButtonWidth = buttonWidth;
        _view.Buttons = buttons;
        _view.Arrange();
        SetWindowPos(Handle, HWND_TOP, bounds.X, bounds.Y, bounds.Width, bounds.Height,
            SWP_NOACTIVATE | (ShouldShow ? SWP_SHOWWINDOW : SWP_HIDEWINDOW));
        Render();
        return true;
    }

    private bool ChooseLeftGap(TaskbarLayout layout, float s)
    {
        int left = layout.LeftGap.Width;
        int right = layout.RightGap.Width;
        float needed = Math.Max(1, _view.WantedButtons.Count) * MinButtonWidth * s + 16 * s;
        switch (_settings.Placement)
        {
            // The chosen side can be full (e.g. "left" with left-aligned icons): use the other one then.
            case WidgetPlacement.Left: return left >= needed || right < needed;
            case WidgetPlacement.Right: return right < needed && left >= needed;
        }

        if (_autoUsesLeft is not bool current)
        {
            current = left > right;
        }
        else
        {
            // Hysteresis: only switch sides when the other side is clearly roomier.
            int mine = current ? left : right;
            int other = current ? right : left;
            float minimum = 3 * 26 * s + 16 * s;
            if (other > mine + 40 * s || (mine < minimum && other >= minimum)) current = !current;
        }
        _autoUsesLeft = current;
        return current;
    }

    private Rectangle? ChildScreenRect(string className)
    {
        IntPtr child = FindWindowEx(_tray, IntPtr.Zero, className, null);
        if (child == IntPtr.Zero || !IsWindowVisible(child) || !GetWindowRect(child, out var r)) return null;
        return r.ToRectangle();
    }

    // ---------------------------------------------------------------- drawing

    public void Render()
    {
        if (!IsAttached || Covered || Idle || _bounds.Width <= 0 || _bounds.Height <= 0) return;
        if (_frame is null || _frame.Width != _bounds.Width || _frame.Height != _bounds.Height)
        {
            _frame?.Dispose();
            _frame = new Bitmap(_bounds.Width, _bounds.Height, PixelFormat.Format32bppArgb);
        }
        using (var g = Graphics.FromImage(_frame))
        {
            // Alpha 1 keeps the whole widget clickable while being visually transparent.
            g.Clear(Color.FromArgb(1, 0, 0, 0));
            _view.Draw(g, _media, _spectrum, _light, StatusText);
        }
        UpdateLayered(Handle, _frame, _opacity);
    }

    // ---------------------------------------------------------------- input

    private static Point PointFromLParam(IntPtr lParam)
    {
        long v = lParam.ToInt64();
        return new Point((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF));
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_MOUSEACTIVATE:
                m.Result = MA_NOACTIVATE;
                return;

            case WM_MOUSEMOVE:
            {
                if (!_trackingMouse)
                {
                    TrackMouseLeave(Handle);
                    _trackingMouse = true;
                }
                var p = PointFromLParam(m.LParam);
                if (_view.SeekFraction is not null)
                {
                    _view.SeekFraction = _view.FractionAt(p.X);
                    Render();
                    return;
                }
                SetHover(_view.HitTest(p, _media.CanSeek));
                return;
            }

            case WM_MOUSELEAVE:
                _trackingMouse = false;
                if (_view.SeekFraction is not null || _view.Pressed == WidgetPart.Visualizer) return; // dragging or holding with capture
                _view.Pressed = WidgetPart.None;
                SetHover(WidgetPart.None);
                return;

            case WM_LBUTTONDOWN:
            {
                var p = PointFromLParam(m.LParam);
                _view.Pressed = _view.HitTest(p, _media.CanSeek);
                if (_view.Pressed == WidgetPart.Progress)
                {
                    SetCapture(Handle);
                    _view.SeekFraction = _view.FractionAt(p.X);
                }
                else if (_view.Pressed == WidgetPart.Visualizer)
                {
                    SetCapture(Handle); // a small slip of the mouse doesn't end a long press
                    _hold.Begin();
                }
                Render();
                return;
            }

            case WM_LBUTTONUP:
            {
                var p = PointFromLParam(m.LParam);
                if (_view.SeekFraction is not null)
                {
                    float target = _view.FractionAt(p.X);
                    _view.Pressed = WidgetPart.None;
                    _view.SeekFraction = null;
                    ReleaseCapture();
                    SeekRequested?.Invoke(target);
                    SetHover(_view.HitTest(p, _media.CanSeek));
                    Render();
                    return;
                }
                bool longPress = _hold.End(); // which isn't a click
                var pressed = _view.Pressed;
                _view.Pressed = WidgetPart.None;
                ReleaseCapture();
                var part = _view.HitTest(p, _media.CanSeek);
                bool click = !longPress && part != WidgetPart.None && part == pressed;
                SetHover(part);
                Render();
                if (click) PartClicked?.Invoke(part);
                return;
            }

            case WM_CAPTURECHANGED:
                // Something took the mouse away halfway through a press or a drag: drop it, or the timeline would go on
                // following the mouse. After an ordinary release there is nothing left to drop.
                if (m.LParam == Handle) break;
                _hold.End();
                if (_view.Pressed == WidgetPart.None && _view.SeekFraction is null) break;
                _view.Pressed = WidgetPart.None;
                _view.SeekFraction = null;
                if (!_trackingMouse) _view.Hover = WidgetPart.None;
                Render();
                break;

            case WM_RBUTTONUP:
            {
                var p = PointFromLParam(m.LParam);
                GetWindowRect(Handle, out var window);
                ContextMenuRequested?.Invoke(new Point(window.Left + p.X, window.Top + p.Y));
                return;
            }

            case WM_MOUSEWHEEL:
            {
                var p = PointFromLParam(m.LParam); // on the screen, unlike the other mouse messages
                GetWindowRect(Handle, out var window);
                WheelScrolled?.Invoke((short)((m.WParam.ToInt64() >> 16) & 0xFFFF),
                    _view.IsTitle(new Point(p.X - window.Left, p.Y - window.Top)));
                m.Result = IntPtr.Zero;
                return;
            }
        }
        base.WndProc(ref m);
    }

    private void SetHover(WidgetPart part)
    {
        if (part == _view.Hover) return;
        _view.Hover = part;
        Render();
    }

    public void Dispose()
    {
        foreach (var hook in _hooks) UnhookWinEvent(hook);
        _frame?.Dispose();
        _fadeTimer.Dispose();
        _view.Dispose();
        _hold.Dispose();
        if (Handle != IntPtr.Zero)
        {
            if (IsWindow(Handle)) DestroyHandle(); else ReleaseHandle();
        }
    }
}
