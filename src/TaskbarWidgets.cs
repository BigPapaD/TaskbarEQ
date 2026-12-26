using static TaskbarEQ.Native.NativeMethods;

namespace TaskbarEQ;

/// <summary>
/// The player on every display that should show it: the chosen ones, and the one it moves to while something fullscreen
/// covers it. They all show the same, so the rest of the app treats them as one player.
/// </summary>
internal sealed class TaskbarWidgets : IDisposable
{
    private readonly MediaController _media;
    private readonly AppSettings _settings;
    private readonly SpectrumAnalyzer _spectrum;
    private readonly Dictionary<string, TaskbarWidget> _widgets = new(StringComparer.OrdinalIgnoreCase); // by device name
    private readonly WinEventProc _onWinEvent; // must stay referenced while hooked
    private readonly IntPtr[] _hooks;
    private bool _idle;
    private string? _statusText;

    public TaskbarWidgets(MediaController media, AppSettings settings, SpectrumAnalyzer spectrum)
    {
        _media = media;
        _settings = settings;
        _spectrum = spectrum;

        // Taskbar icons come and go with windows, so look at the taskbars right after those events.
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
        foreach (var widget in _widgets.Values) widget.ProbeSoon();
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
    public string? StatusText
    {
        get => _statusText;
        set
        {
            _statusText = value;
            foreach (var widget in _widgets.Values) widget.StatusText = value;
        }
    }

    /// <summary>Fades the player out while nothing is playing, and back in.</summary>
    public bool Idle
    {
        get => _idle;
        set
        {
            _idle = value;
            foreach (var widget in _widgets.Values) widget.Idle = value;
        }
    }

    /// <summary>True when nobody can see the player, because something fullscreen covers it everywhere (and the setting to pause then is on).</summary>
    public bool Covered => _widgets.Count > 0 && _widgets.Values.All(w => w.Covered);

    /// <summary>True when the analyzer can currently be seen in a taskbar.</summary>
    public bool VisualizerVisible => _widgets.Values.Any(w => w.VisualizerVisible && !w.Covered);

    /// <summary>True when the glow around the album art can currently be seen and moves with the bass.</summary>
    public bool PulseVisible => _widgets.Values.Any(w => w.PulseVisible && !w.Covered);

    /// <summary>True while the mouse is over the player.</summary>
    public bool MouseOver => _widgets.Values.Any(w => w.MouseOver);

    /// <summary>True when a long title is moving or about to.</summary>
    public bool TitleScrolling => _widgets.Values.Any(w => w.TitleScrolling);

    /// <summary>Puts the player on the displays that should show it now, and takes it off the others.</summary>
    public void Attach()
    {
        var bars = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        foreach (var (tray, screen) in TaskbarWidget.FindTaskbars())
        {
            if (bars.TryAdd(screen.DeviceName, tray)) names.Add(screen.DeviceName);
        }
        if (names.Count == 0) return; // Explorer is restarting

        var displays = DisplayPlan.Displays(names, _settings.Displays, _settings.MoveInFullscreen,
            display => _widgets.TryGetValue(display, out var widget) && widget.HiddenByFullscreen);
        foreach (string display in _widgets.Keys.Where(d => !displays.Contains(d, StringComparer.OrdinalIgnoreCase)).ToList())
        {
            _widgets.Remove(display, out var widget);
            widget!.Dispose();
        }
        foreach (string display in displays)
        {
            if (!_widgets.TryGetValue(display, out var widget)) _widgets[display] = widget = Create();
            widget.Attach(bars[display]);
        }
    }

    private TaskbarWidget Create()
    {
        var widget = new TaskbarWidget(_media, _settings, _spectrum, _idle) { StatusText = _statusText };
        widget.PartClicked += part => PartClicked?.Invoke(part);
        widget.ContextMenuRequested += point => ContextMenuRequested?.Invoke(point);
        widget.WheelScrolled += (delta, onTitle) => WheelScrolled?.Invoke(delta, onTitle);
        widget.HoldNoticed += () => HoldNoticed?.Invoke();
        widget.HoldCompleted += () => HoldCompleted?.Invoke();
        widget.SeekRequested += fraction => SeekRequested?.Invoke(fraction);
        return widget;
    }

    /// <summary>Called twice a second: keeps the player attached, positioned and on the right displays.</summary>
    public void Tick(bool animating)
    {
        foreach (var widget in _widgets.Values) widget.Tick(animating);
        Attach();
    }

    /// <summary>Shows a short text in place of the artist for a moment.</summary>
    public void ShowNotice(string text)
    {
        foreach (var widget in _widgets.Values) widget.ShowNotice(text);
    }

    public void AdvanceTitle(float dt)
    {
        foreach (var widget in _widgets.Values) widget.AdvanceTitle(dt);
    }

    public void Render()
    {
        foreach (var widget in _widgets.Values) widget.Render();
    }

    /// <summary>Recomputes size and position from the current taskbar layouts.</summary>
    public void UpdateLayout()
    {
        foreach (var widget in _widgets.Values) widget.UpdateLayout();
    }

    /// <summary>Re-reads the light/dark setting.</summary>
    public void RefreshTheme()
    {
        foreach (var widget in _widgets.Values) widget.RefreshTheme();
    }

    public void Dispose()
    {
        foreach (var hook in _hooks) UnhookWinEvent(hook);
        foreach (var widget in _widgets.Values) widget.Dispose();
        _widgets.Clear();
    }
}
