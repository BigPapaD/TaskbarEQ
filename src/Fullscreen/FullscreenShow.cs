using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using TaskbarEQ.Native;

namespace TaskbarEQ.Fullscreen;

/// <summary>
/// The fullscreen visualizer: one window on every display it fills, on top of everything, taskbar included,
/// in which projectM plays MilkDrop presets.
/// It runs on its own thread, because the player's thread is tied to Explorer's: waiting for the monitor there would
/// make the taskbar stutter. Esc or a click ends it, and so does switching to a window that it covers; with a display
/// left free, you can go on working there.
/// </summary>
internal sealed class FullscreenShow : IDisposable
{
    private const float IntroSeconds = 1.2f, OutroSeconds = 0.25f, HintSeconds = 5;
    private const float BlendSeconds = 2.5f, QuickBlendSeconds = 0.8f; // on its own, and at the press of a key
    private const int IgnoreClicksMs = 1000; // right after the one that opened it
    private const float MaxPixels = 2560 * 1440; // more only costs power, nothing here is that sharp
    private const float SlowFrame = 1 / 40f, FastestFrame = 1 / 95f;

    private Thread? _thread;
    private volatile bool _stop;
    private string? _device;
    private FullscreenOptions? _options;

    public bool IsRunning => _thread is { IsAlive: true };

    /// <summary>Raised on the visualizer's own thread when it closes, with the preset that was on.</summary>
    public event Action<string>? Closed;

    /// <summary>Gets the slow part of starting out of the way.</summary>
    public static void Prepare() => Task.Run(() =>
    {
        try
        {
            ProjectM.Load();
            PresetLibrary.Find(PresetLibrary.DefaultFolder); // Windows remembers the folder
        }
        catch (Exception ex)
        {
            Log.Write($"Could not prepare the fullscreen visualizer: {ex.Message}"); // opening it says so to the user
        }
    });

    /// <param name="device">What to listen to, as in the settings.</param>
    public void Start(string? device, FullscreenOptions options)
    {
        if (IsRunning) return;
        _device = device;
        _options = options;
        _stop = false;
        _thread = new Thread(Run) { IsBackground = true, Name = "Fullscreen visualizer" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public void Dispose()
    {
        _stop = true;
        _thread?.Join(3000);
    }

    private void Run()
    {
        var windows = new List<StageWindow>();
        try
        {
            using var spectrum = new SpectrumAnalyzer { Device = _device };
            Play(spectrum, windows);
        }
        catch (Exception ex)
        {
            Log.Write($"The fullscreen visualizer ended: {ex}");
            CloseAll();
            if (ex is NotSupportedException)
            {
                MessageBox.Show("The fullscreen visualizer needs a graphics card and driver with OpenGL 3.3. Installing the newest driver "
                    + "from the maker of your graphics card may help.", "TaskbarEQ", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        finally
        {
            CloseAll();
            SetThreadExecutionState(ES_CONTINUOUS);
        }

        void CloseAll()
        {
            foreach (var window in windows) window.DestroyHandle();
            windows.Clear();
        }
    }

    private void Play(SpectrumAnalyzer spectrum, List<StageWindow> windows)
    {
        // The first one gets the keyboard and sets the pace.
        var options = _options!;
        var connected = Screen.AllScreens;
        var screens = options.Displays(connected.Select(s => s.DeviceName), Screen.FromPoint(Cursor.Position).DeviceName)
            .Select(name => connected.First(s => s.DeviceName == name)).ToList();
        bool everywhere = screens.Count == connected.Length;
        var pictures = screens.Select(s => Capture(s.Bounds)).ToList();
        foreach (var screen in screens) windows.Add(new StageWindow(screen.Bounds));
        using var stage = OpenStage(screens, windows, pictures);
        Log.Write($"Fullscreen visualizer: {stage.Description}");

        var full = screens[0].Bounds.Size;
        float scale = stage.IsSoftware ? 0.25f : Math.Min(1, MathF.Sqrt(MaxPixels / ((float)full.Width * full.Height)));
        stage.Resize(Scaled(full, scale));
        using var projectM = new ProjectM(stage.PictureSize, PresetLibrary.DefaultFolder);

        // The user's own presets join in when they have been found, which may take a moment if there are thousands.
        var playlist = new PresetPlaylist(options.Changes, Random.Shared);
        var search = Task.Run(() => PresetLibrary.Find(PresetLibrary.DefaultFolder));
        search.Wait(300);
        var known = PresetLibrary.BuiltIn.AsEnumerable();
        bool searching = !search.IsCompletedSuccessfully;
        playlist.Add(searching ? known : known.Concat(search.Result), options.First);
        ShowCurrent(projectM, playlist, 0);

        spectrum.Start();
        SetThreadExecutionState(ES_CONTINUOUS | ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED);
        var sound = new float[4096];
        var loudness = new WaveGain();
        var pace = new Pace(scale);
        bool hadFocus = false;
        foreach (int key in new[] { VK_ESCAPE, VK_SPACE, VK_LEFT, VK_RIGHT }) _ = GetAsyncKeyState(key); // forgets earlier taps
        float outro = 0, time = 0, rate = 60;
        double presetTime = 0;
        long started = Environment.TickCount64;
        var clock = Stopwatch.StartNew();
        bool shown = false;

        while (outro < 1)
        {
            Application.DoEvents();
            // The monitor sets the pace. Without it (switched off, or a driver set not to wait) this would run as fast as it can.
            while (shown && clock.Elapsed.TotalSeconds < FastestFrame) Thread.Sleep(1);
            float elapsed = (float)clock.Elapsed.TotalSeconds;
            clock.Restart();
            float dt = Math.Min(0.1f, elapsed);

            spectrum.CheckDevice();
            int count = spectrum.ReadNew(sound);
            if (!spectrum.HasSignal)
            {
                // Windows sends nothing at all during silence, and projectM would go on with the last bit of sound.
                count = Math.Min(sound.Length / 2, (int)(dt * 48000));
                Array.Clear(sound, 0, count * 2);
            }
            var heard = sound.AsSpan(0, count * 2);
            loudness.Apply(heard, dt, options.WaveSize);
            projectM.Hear(heard);

            if (searching && search.IsCompleted)
            {
                searching = false;
                if (search.IsCompletedSuccessfully) playlist.Add(search.Result);
            }
            if (playlist.IsOver(dt))
            {
                playlist.Step(1);
                ShowCurrent(projectM, playlist, BlendSeconds * options.Speed);
            }

            time += dt;
            presetTime += dt * options.Speed;
            rate += (1 / Math.Max(dt, 0.001f) - rate) * 0.1f;
            stage.Begin();
            projectM.Draw(presetTime, (int)MathF.Round(rate), stage.Framebuffer);
            float intro = Math.Min(1, time / IntroSeconds);
            float hint = Math.Clamp(time * 3 - 1, 0f, 1f) * Math.Clamp(HintSeconds - time, 0f, 1f);
            stage.Show(shown ? Smooth(intro) * (1 - Smooth(outro)) : 0, hint * (1 - outro));

            if (!shown)
            {
                // Only now, with the first picture (still the plain desktop) in them, so that nothing flickers.
                shown = true;
                time = 0;
                foreach (var window in windows) window.Show();
                stage.Show(0, 0);
                foreach (var window in windows) window.Uncover();
                NativeMethods.SetForegroundWindow(windows[0].Handle);
            }
            else if (pace.Measure(elapsed) is float better)
            {
                stage.Resize(Scaled(full, better));
                projectM.Resize(stage.PictureSize);
            }

            IntPtr foreground = GetForegroundWindow();
            bool focus = windows.Any(w => w.Handle == foreground);
            hadFocus |= focus;
            // Asked for directly, because Windows doesn't always hand over the keyboard. That is done in every frame, so that
            // a key pressed for another window is forgotten.
            bool listens = focus || everywhere || !hadFocus;
            bool escape = GetAsyncKeyState(VK_ESCAPE) != 0; // down now or tapped since the last frame
            int steps = (Tapped(VK_RIGHT) ? 1 : 0) + (Tapped(VK_SPACE) ? 1 : 0) - (Tapped(VK_LEFT) ? 1 : 0);
            if (listens && steps != 0)
            {
                playlist.Step(Math.Sign(steps));
                ShowCurrent(projectM, playlist, QuickBlendSeconds * options.Speed);
            }
            bool leave = _stop
                || escape && listens
                || windows.Any(w => w.DisplayChanged || w.ClickedAt > started + IgnoreClicksMs)
                || hadFocus && !focus && foreground != IntPtr.Zero && (everywhere || Covers(screens, foreground));
            if (_stop) break;
            if (leave || outro > 0) outro += dt / OutroSeconds;
        }
        if (!_stop && playlist.Current is Preset last) Closed?.Invoke(last.Id);
    }

    private static OpenGlStage OpenStage(List<Screen> screens, List<StageWindow> windows, List<Bitmap> pictures)
    {
        OpenGlStage? stage = null;
        try
        {
            for (int i = 0; i < screens.Count; i++)
            {
                var size = screens[i].Bounds.Size;
                using var hint = DrawHint(size.Height);
                var area = new RectangleF(0.5f - hint.Width / 2f / size.Width, 0.1f, hint.Width / (float)size.Width, hint.Height / (float)size.Height);
                if (stage is null) stage = new OpenGlStage(windows[i].Handle, size, pictures[i], hint, area);
                else stage.Add(windows[i].Handle, size, pictures[i], hint, area);
            }
            return stage!;
        }
        catch
        {
            stage?.Dispose();
            throw;
        }
        finally
        {
            foreach (var picture in pictures) picture.Dispose();
        }
    }

    /// <summary>Puts on the playlist's current preset, or the first one after it that works.</summary>
    private static void ShowCurrent(ProjectM projectM, PresetPlaylist playlist, float blendSeconds)
    {
        while (playlist.Current is Preset preset)
        {
            string? problem;
            try
            {
                problem = projectM.Show(preset.Read(), blendSeconds);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problem = ex.Message; // deleted meanwhile, for example
            }
            if (problem is null) return;
            Log.Write($"Skipped the preset {preset.Id}: {problem}");
            playlist.Drop();
        }
    }

    private static Size Scaled(Size size, float scale) =>
        new(Math.Max(16, (int)(size.Width * scale)), Math.Max(16, (int)(size.Height * scale)));

    private static float Smooth(float x) => Math.Clamp(x, 0, 1) is var t ? t * t * (3 - 2 * t) : 0;

    /// <summary>
    /// Brings the sound waves to the same height for loud and quiet recordings. The gain drops at once and recovers over a few
    /// seconds, so beats and quiet passages still look different.
    /// </summary>
    private sealed class WaveGain
    {
        private float _peak;

        public void Apply(Span<float> sound, float dt, float size)
        {
            float loudest = 0;
            foreach (float sample in sound) loudest = Math.Max(loudest, Math.Abs(sample));
            _peak = Math.Max(loudest, _peak * MathF.Exp(-0.4f * dt));
            float gain = 0.95f * size / Math.Max(_peak, 0.1f);
            for (int i = 0; i < sound.Length; i++) sound[i] *= gain;
        }
    }

    /// <summary>Lowers the resolution on slow graphics chips until the picture runs smoothly.</summary>
    private sealed class Pace(float scale)
    {
        private const int Frames = 45;
        private float _scale = scale;
        private float _sum, _before;
        private int _count = -30; // the start is always bumpy
        private bool _done;

        public float? Measure(float seconds)
        {
            if (_done || ++_count <= 0) return null;
            _sum += seconds;
            if (_count < Frames) return null;
            float average = _sum / Frames;
            _sum = 0;
            _count = -5;
            if (average < SlowFrame) return null;
            // Fewer pixels didn't help last time, so they are not the problem (a 30 Hz monitor, for example).
            if (_scale < 0.2f || _before > 0 && average > _before * 0.9f)
            {
                _done = true;
                return null;
            }
            _before = average;
            return _scale *= 0.7f;
        }
    }

    private static bool Tapped(int key) => (GetAsyncKeyState(key) & 1) != 0;

    /// <summary>Whether this window is hidden behind the visualizer. The desktop and the taskbars belong to no display in particular.</summary>
    private static bool Covers(List<Screen> screens, IntPtr window)
    {
        var name = new char[64];
        string kind = new(name, 0, GetClassName(window, name, name.Length));
        return kind is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            && screens.Any(s => s.DeviceName == Screen.FromHandle(window).DeviceName);
    }

    private static Bitmap Capture(Rectangle bounds)
    {
        var picture = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
        try
        {
            using var g = Graphics.FromImage(picture);
            g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Then it fades in from black.
        }
        return picture;
    }

    private static Bitmap DrawHint(int screenHeight)
    {
        const string text = "Esc to leave   \u2022   \u2190 \u2192 for another preset";
        float size = screenHeight / 45f;
        var picture = new Bitmap((int)(size * 24), (int)(size * 2.4f), PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(picture);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        using var font = new Font("Segoe UI", size, FontStyle.Regular, GraphicsUnit.Pixel);
        using var path = Glyphs.RoundedRect(new RectangleF(1, 1, picture.Width - 2, picture.Height - 2), size * 1.2f);
        using var back = new SolidBrush(Color.FromArgb(170, 0, 0, 0));
        g.FillPath(back, path);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, font, Brushes.White, new RectangleF(0, 0, picture.Width, picture.Height), format);
        return picture;
    }

    /// <summary>Covers one monitor, above the taskbar and without a mouse pointer.</summary>
    private sealed class StageWindow : NativeWindow
    {
        private const int WS_POPUP = unchecked((int)0x80000000);
        private const int WS_EX_TOPMOST = 0x8, CS_OWNDC = 0x20, DWMWA_CLOAK = 13;
        private const int WM_ERASEBKGND = 0x14, WM_SETCURSOR = 0x20, WM_DISPLAYCHANGE = 0x7E;
        private const int WM_RBUTTONDOWN = 0x204, WM_CLOSE = 0x10;
        private static readonly IntPtr HWND_TOPMOST = -1;
        private readonly Rectangle _bounds;

        public StageWindow(Rectangle bounds)
        {
            _bounds = bounds;
            CreateHandle(new CreateParams
            {
                Caption = "TaskbarEQ",
                ClassStyle = CS_OWNDC,
                Style = WS_POPUP,
                ExStyle = WS_EX_TOPMOST | NativeMethods.WS_EX_TOOLWINDOW,
                X = bounds.X, Y = bounds.Y, Width = bounds.Width, Height = bounds.Height,
            });
        }

        public long ClickedAt { get; private set; }
        public bool DisplayChanged { get; private set; }

        /// <summary>Opens it, but keeps it off the screen until <see cref="Uncover"/>: a new OpenGL window can be black for a moment.</summary>
        public void Show()
        {
            Cloak(true);
            NativeMethods.SetWindowPos(Handle, HWND_TOPMOST, _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height, NativeMethods.SWP_SHOWWINDOW);
        }

        public void Uncover() => Cloak(false);

        private void Cloak(bool on)
        {
            int value = on ? 1 : 0;
            _ = DwmSetWindowAttribute(Handle, DWMWA_CLOAK, ref value, sizeof(int));
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case WM_ERASEBKGND:
                    m.Result = 1;
                    return;
                case WM_SETCURSOR:
                    SetCursor(IntPtr.Zero);
                    m.Result = 1;
                    return;
                case NativeMethods.WM_LBUTTONDOWN or WM_RBUTTONDOWN:
                    ClickedAt = Environment.TickCount64;
                    return;
                case WM_DISPLAYCHANGE or WM_CLOSE:
                    DisplayChanged = true;
                    return;
            }
            base.WndProc(ref m);
        }
    }

    private const int VK_ESCAPE = 0x1B, VK_SPACE = 0x20, VK_LEFT = 0x25, VK_RIGHT = 0x27;
    private const uint ES_CONTINUOUS = 0x80000000, ES_DISPLAY_REQUIRED = 0x2, ES_SYSTEM_REQUIRED = 0x1;

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")]
    private static extern int GetClassName(IntPtr window, [Out] char[] name, int size);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCursor(IntPtr cursor);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}
