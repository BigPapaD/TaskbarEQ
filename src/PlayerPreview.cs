using System.Drawing.Drawing2D;

namespace TaskbarEQ;

/// <summary>
/// A piece of taskbar with the player in it, for the settings window. Shows the real song and sound while something
/// is playing, and otherwise a made-up song, so that every setting can be seen at work.
/// </summary>
internal sealed class PlayerPreview : Control
{
    private const int SwitchMs = 2000; // silence before the made-up sound takes over

    private readonly AppSettings _settings;
    private readonly IPlayback _media;
    private readonly SpectrumAnalyzer _spectrum;
    private readonly PlayerView _view;
    private readonly SampleSong _song = new();
    private readonly SpectrumAnalyzer _songSpectrum = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 30 };
    private long _lastFrame = Environment.TickCount64;
    private long _lastSound = -SwitchMs;

    public PlayerPreview(AppSettings settings, IPlayback media, SpectrumAnalyzer spectrum)
    {
        _settings = settings;
        _media = media;
        _spectrum = spectrum;
        _view = new PlayerView(settings);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
            | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        AccessibleRole = AccessibleRole.Graphic;
        AccessibleName = "Preview of the player";
        _timer.Tick += (_, _) => Advance();
        _timer.Start();
    }

    /// <summary>True while the preview shows what is really playing.</summary>
    public bool IsLive => _media.IsPlaying;

    /// <summary>Colours the album art theme takes from the picture in the preview.</summary>
    public Palette? AlbumPalette => _view.AlbumPalette((IsLive ? _media : _song).Cover);

    /// <summary>True while there is real sound to show, or was a moment ago.</summary>
    private bool HearsMusic
    {
        get
        {
            long now = Environment.TickCount64;
            if (IsLive && _spectrum.HasSignal) _lastSound = now;
            return IsLive && now - _lastSound < SwitchMs;
        }
    }

    private void Advance()
    {
        long now = Environment.TickCount64;
        float dt = Math.Min(0.1f, (now - _lastFrame) / 1000f);
        _lastFrame = now;
        if (!Visible || FindForm() is not { WindowState: not FormWindowState.Minimized }) return;
        if (!HearsMusic)
        {
            _song.Play(_songSpectrum, dt);
            _songSpectrum.Update(_settings.VisualizerMode, _settings.Bands, dt);
        }
        _view.AdvanceTitle(dt, true);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float s = DeviceDpi / 96f;
        bool light = Glyphs.IsLightTaskbar();
        g.Clear(Parent?.BackColor ?? BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using (var path = Glyphs.RoundedRect(new RectangleF(0, 0, Width, Height), 8 * s))
        using (var taskbar = new SolidBrush(light ? Color.FromArgb(238, 238, 238) : Color.FromArgb(28, 28, 28)))
        {
            g.FillPath(taskbar, path);
        }

        // Everything at its full size, like in a taskbar with plenty of room.
        int height = (int)(48 * s);
        _view.Scale = s;
        _view.Height = height;
        _view.ShowInfo = _settings.ShowCover || _settings.ShowTitle;
        _view.TextWidth = _settings.ShowTitle ? 170 * s : 0;
        _view.VizWidth = _settings.ShowVisualizer ? _view.PreferredVizWidth * s : 0;
        _view.ButtonWidth = 34 * s;
        _view.Buttons = _view.WantedButtons;
        _view.Arrange();

        IPlayback media = IsLive ? _media : _song;
        var spectrum = HearsMusic ? _spectrum : _songSpectrum;
        // Whole pixels, or the bars would blur.
        g.TranslateTransform((int)((Width - _view.ContentWidth) / 2), (Height - height) / 2);
        _view.Draw(g, media, spectrum, light, null);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _view.Dispose();
            _songSpectrum.Dispose();
            _song.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>A few looping bars of kick drum, bass line, chords and hi-hat, with a matching cover.</summary>
    private sealed class SampleSong : IPlayback, IDisposable
    {
        private const int Rate = 48000;
        private const double Beat = 0.5; // 120 bpm
        private static readonly double[] BassNotes = [55, 55, 65.4, 49];
        private static readonly double[] Melody = [440, 523.3, 659.3, 880, 784, 659.3, 523.3, 587.3];

        private readonly Random _random = new(1);
        private long _sample;

        public bool HasSession => true;
        public string? SourceName => "TaskbarEQ";
        public string? Title => "Sample song with a title too long to fit";
        public string? Artist => "Preview";
        public Image? Cover { get; } = Paint();
        public bool IsPlaying => true;
        public bool CanPrevious => true;
        public bool CanNext => true;
        public bool CanSeek => true;
        public TimeSpan Duration => TimeSpan.FromMinutes(3);
        public TimeSpan Position => TimeSpan.FromSeconds((60 + _sample / (double)Rate) % Duration.TotalSeconds);

        public void Play(SpectrumAnalyzer spectrum, float dt)
        {
            int count = (int)(dt * Rate);
            var left = new float[count];
            var right = new float[count];
            for (int i = 0; i < count; i++, _sample++)
            {
                double t = _sample / (double)Rate;
                double inBeat = t % Beat, inHalf = t % (Beat / 2);
                int beat = (int)(t / Beat), half = (int)(t / (Beat / 2));

                double kick = 0.6 * Math.Exp(-inBeat * 14) * Math.Sin(2 * Math.PI * (55 * inBeat + 4 * (1 - Math.Exp(-inBeat * 30))));
                double bass = 0.1 * Math.Sin(2 * Math.PI * BassNotes[beat / 4 % 4] * 2 * t);
                double note = Melody[half * 5 % 8], tone = 0;
                for (int overtone = 1; overtone <= 6; overtone++) tone += Math.Sin(2 * Math.PI * note * overtone * t) / (overtone * overtone);
                tone *= 0.16 * Math.Exp(-inHalf * 5);
                double hat = (_random.NextDouble() - 0.5) * 0.14 * Math.Exp(-((t + Beat / 2) % Beat) * 25);
                double pan = 0.5 + 0.4 * Math.Sin(t * 1.3);
                left[i] = (float)(kick + bass + hat + tone * (1.2 - pan));
                right[i] = (float)(kick + bass + hat + tone * (0.2 + pan));
            }
            spectrum.Feed(left, right);
        }

        private static Bitmap Paint()
        {
            const int size = 200;
            var cover = new Bitmap(size, size);
            using var g = Graphics.FromImage(cover);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var sky = new LinearGradientBrush(new Rectangle(0, 0, size, size), Color.FromArgb(58, 28, 113), Color.FromArgb(215, 60, 120), 90f);
            g.FillRectangle(sky, 0, 0, size, size);
            using var sun = new SolidBrush(Color.FromArgb(255, 175, 75));
            g.FillEllipse(sun, 50, 55, 100, 100);
            using var sea = new SolidBrush(Color.FromArgb(30, 60, 150));
            g.FillRectangle(sea, 0, 130, size, 70);
            return cover;
        }

        public void Dispose() => Cover?.Dispose();
    }
}
