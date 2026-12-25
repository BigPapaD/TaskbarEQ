using NAudio.CoreAudioApi;
using NAudio.Wave;
using TaskbarEQ.Native;

namespace TaskbarEQ;

/// <summary>
/// The sound data behind every visualizer mode. Listens to whatever an output is playing (WASAPI loopback, so it works
/// with every app and needs no driver) or to an input, and depending on the mode turns it into bar
/// heights with falling peak caps (FFT), a steady waveform, left/right loudness or a scrolling history.
/// Everything public is called from one thread and never waits for a sound device: those can take seconds to answer, and
/// the player's thread is tied to Explorer's, so the taskbar would wait along. The devices are opened, closed and checked
/// in the background, and the sound arrives on a thread of its own.
/// </summary>
internal sealed class SpectrumAnalyzer : IDisposable
{
    private const int CaptureBufferMs = 40; // NAudio polls at half of this, so new audio arrives at least once per frame
    private const float SplitFrequency = 400f; // bars below this use the long window
    private const float MinFrequency = 40f;
    private const float MaxFrequency = 16000f;
    private const float FloorDb = -62f; // bar height 0
    private const float CeilingDb = -8f; // bar height 1
    private const float TiltDbPerOctave = 3f; // music rolls off at the top end; lift it so all bars move
    private const float FallPerSecond = 1.6f; // bar fall speed, in full heights per second
    private const float PeakHoldSeconds = 0.45f;
    private const float PeakFallPerSecond = 0.55f;
    private const float WaveSeconds = 0.018f; // stretch of sound shown by the wave
    private const float WaveFadePerSecond = 5f; // how fast the wave flattens when the sound stops
    private const float MeterSeconds = 0.05f;
    private const float MeterFloorDb = -40f; // meter empty
    private const float MeterCeilingDb = -4f; // meter full
    private const float BassFrom = 40f, BassTo = 140f; // kick drum and bass, for the beat pulse
    private const float PulseFallPerSecond = 7f; // how fast a beat fades, exponentially
    private const float QuietestBass = 0.01f; // softer than this is not enlarged to a full pulse
    private const float Silence = 1e-4f;
    private const long ChannelMemoryMs = 2000;
    private const int E_ACCESSDENIED = unchecked((int)0x80070005);
    public const int HistoryColumns = 160; // scrolling spectrogram: one column per frame, about 5 seconds

    private readonly object _lock = new();
    private volatile Ring _ring = new(48000); // a new one for every device
    private Ring _shown; // the one that Update works with; the lock guards its contents
    private long _lastDataTicks;
    private float _loudness;
    private long[] _channelHeard = []; // when each channel last had sound

    // Two transforms of the same audio: a short one that follows beats closely, and a four times longer one
    // that can tell low notes apart. Sizes follow the sample rate so both cover the same time on any device.
    private Spectrum _short = new(2048, 0.5);
    private Spectrum _long = new(8192, 0.75);

    // What the background work has to bring about.
    private volatile string? _wantedDevice;
    private volatile bool _wanted;
    private int _syncs; // requests since the background work last began; above 0 while it runs
    private long _nextDeviceCheck;

    // Only for the background work, which runs one at a time.
    private Capture? _capture;
    private string? _captureFor; // the wanted device it was opened for
    private string? _deviceId; // the one in use
    private long _retryAt;

    private int _sampleRate; // of _shown

    private Ring? _readFrom; // for ReadNew
    private long _read;

    private VisualizerMode _mode;
    private readonly float[] _wave = new float[128];
    private float _waveFade; // 1 while sound plays, then runs down to 0
    private float _wavePeak; // recent loudest sample, for the automatic gain
    private float[] _waveSource = [];
    private readonly float[] _meter = new float[2];
    private readonly float[] _meterPeaks = new float[2];
    private readonly float[] _meterHold = new float[2];
    private float[][] _history = [];
    private int _historyPos;

    private float _bassPeak; // recent loudest bass, for the automatic gain
    private float _bassAverage;
    private float _pulse; // 1 right on a beat
    private float _pulseMix; // 0 = steady glow, 1 = the glow follows the beat

    private float[] _levels = [];
    private float[] _peaks = [];
    private float[] _peakHold = [];
    private float[] _bandLo = []; // in Hz
    private float[] _bandHi = [];
    private float[] _bandTilt = [];
    private int _bandsFor;
    private int _bandsRate;

    public SpectrumAnalyzer()
    {
        _shown = _ring;
        SetSampleRate(_shown.Rate);
    }

    /// <summary>Raised on the capture thread when sound arrives after silence.</summary>
    public event Action? SignalStarted;

    /// <summary>The newest bit of sound from one device.</summary>
    private sealed class Ring
    {
        public readonly int Rate;
        public readonly int ShortSize = 2048;
        public readonly float[] Mono, Left, Right; // same position and length
        public int Pos;
        public long Total; // samples so far

        public Ring(int rate)
        {
            Rate = rate;
            while (ShortSize < 16384 && rate / (float)ShortSize > 30) ShortSize *= 2; // ~43 ms
            Mono = new float[ShortSize * 4];
            Left = new float[Mono.Length];
            Right = new float[Mono.Length];
        }

        public void Add(float mono, float left, float right)
        {
            Mono[Pos] = mono;
            Left[Pos] = left;
            Right[Pos] = right;
            Pos = (Pos + 1) % Mono.Length;
            Total++;
        }
    }

    private void SetSampleRate(int rate)
    {
        _sampleRate = rate;
        int shortSize = _shown.ShortSize;
        if (_short.Size != shortSize)
        {
            _short = new Spectrum(shortSize, 0.5);
            _long = new Spectrum(shortSize * 4, 0.75); // peak near the newest audio, so bass doesn't lag behind
        }
    }

    /// <summary>Current bar heights, 0..1.</summary>
    public IReadOnlyList<float> Levels => _levels;

    /// <summary>Current peak cap heights, 0..1.</summary>
    public IReadOnlyList<float> Peaks => _peaks;

    /// <summary>The waveform, -1..1, left to right.</summary>
    public IReadOnlyList<float> Wave => _wave;

    /// <summary>Loudness of the left and right channel, 0..1.</summary>
    public IReadOnlyList<float> Meter => _meter;

    public IReadOnlyList<float> MeterPeaks => _meterPeaks;

    /// <summary>Bar heights of an earlier frame (0 = newest) in the spectrogram mode; empty when there is none.</summary>
    public IReadOnlyList<float> History(int age) =>
        age < _history.Length ? _history[(_historyPos + _history.Length - 1 - age) % _history.Length] : [];

    /// <summary>Brightness of the album glow with beat pulse: 1 is the normal glow, dimmer between beats, brighter on them.</summary>
    public float GlowLevel => 1 + _pulseMix * (0.5f + 0.9f * _pulse - 1);

    /// <summary>True while the glow still has to settle after the music stopped.</summary>
    public bool IsPulsing => _pulseMix > 0;

    /// <summary>True while any bar or peak is still above the floor (so the display must keep animating).</summary>
    public bool IsMoving { get; private set; }

    /// <summary>True when audio arrived in the last moment.</summary>
    public bool HasSignal => Environment.TickCount64 - Interlocked.Read(ref _lastDataTicks) < 250;

    /// <summary>Loudest sample of the newest bit of sound, 0..1.</summary>
    public float Loudness => HasSignal ? Volatile.Read(ref _loudness) : 0;

    /// <summary>True when Windows' privacy settings keep us from listening to the chosen input.</summary>
    public bool AccessDenied => _accessDenied;

    private volatile bool _accessDenied;

    /// <summary>Id of the output or input to listen to; null follows the default output.</summary>
    public string? Device
    {
        get => _wantedDevice;
        set
        {
            if (value == _wantedDevice) return;
            _wantedDevice = value;
            Interlocked.Exchange(ref _lastDataTicks, 0); // what the old device played says nothing about this one
            if (_wanted) Sync();
        }
    }

    public void Start()
    {
        _wanted = true;
        Sync();
    }

    public void Stop()
    {
        _wanted = false;
        Sync();
        ClearDisplay();
        _pulse = _pulseMix = _bassAverage = 0;
    }

    private void ClearDisplay()
    {
        Array.Clear(_levels);
        Array.Clear(_peaks);
        Array.Clear(_wave);
        Array.Clear(_meter);
        Array.Clear(_meterPeaks);
        _waveFade = 0;
        _history = [];
        IsMoving = false;
    }

    /// <summary>Takes made-up sound (48 kHz) instead of what the speakers play, for the preview in the settings window.</summary>
    public void Feed(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        lock (_lock)
        {
            for (int i = 0; i < left.Length; i++) _ring.Add((left[i] + right[i]) / 2, left[i], right[i]);
        }
        Interlocked.Exchange(ref _lastDataTicks, Environment.TickCount64);
    }

    /// <summary>
    /// Call every few seconds: follows changes of the default output, moves to the default output while the chosen
    /// device is unplugged and back when it returns, and recovers from errors.
    /// </summary>
    public void CheckDevice()
    {
        if (!_wanted || Environment.TickCount64 < _nextDeviceCheck) return;
        _nextDeviceCheck = Environment.TickCount64 + 3000;
        Sync();
    }

    /// <summary>Has the background work look at what is wanted, now or right after what it is doing.</summary>
    private void Sync()
    {
        if (Interlocked.Increment(ref _syncs) == 1) Task.Run(SyncDevice);
    }

    private void SyncDevice()
    {
        int seen;
        do
        {
            seen = Volatile.Read(ref _syncs);
            try
            {
                SyncOnce();
            }
            catch (Exception ex)
            {
                Log.Write($"Sound device trouble: {ex}");
            }
        }
        while (Interlocked.CompareExchange(ref _syncs, 0, seen) != seen); // asked again meanwhile
    }

    private void SyncOnce()
    {
        if (!_wanted)
        {
            StopCapture();
            _captureFor = null;
            _retryAt = 0;
            return;
        }
        string? wanted = _wantedDevice;
        if (_capture is { HasStopped: true })
        {
            // Device unplugged / exclusive mode / format change. A moment's rest, or a device that keeps failing would keep us busy.
            _accessDenied = _capture.StoppedBy?.HResult == E_ACCESSDENIED;
            StopCapture();
            _retryAt = Environment.TickCount64 + 1000;
        }
        if (wanted != _captureFor)
        {
            _captureFor = wanted;
            _retryAt = 0;
            StartCapture(wanted);
        }
        else if (_capture is null)
        {
            if (Environment.TickCount64 >= _retryAt) StartCapture(wanted);
        }
        else if (CurrentDeviceId(wanted) is string current && current != _deviceId)
        {
            Log.Write($"Sound device changed to {current}; restarting capture");
            StartCapture(wanted);
        }
    }

    private static string? CurrentDeviceId(string? wanted)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = AudioDevices.Open(enumerator, wanted);
            return device.ID;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void StartCapture(string? wanted)
    {
        StopCapture();
        _accessDenied = false;
        Capture? capture = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var device = AudioDevices.Open(enumerator, wanted);
            _deviceId = device.ID;
            capture = new Capture(device);
            var format = capture.WaveFormat;
            _ring = capture.Ring = new Ring(format.SampleRate);
            capture.DataAvailable += OnDataAvailable;
            capture.RecordingStopped += OnRecordingStopped;
            capture.StartRecording();
            _capture = capture;
            Log.Write($"Listening to {(device.DataFlow == DataFlow.Capture ? "input" : "output")} {device.FriendlyName}: {format}");
        }
        catch (Exception ex)
        {
            Log.Write($"Listening failed: {ex.Message}");
            _accessDenied = ex.HResult == E_ACCESSDENIED;
            Release(capture);
            _retryAt = Environment.TickCount64 + 5000;
        }
    }

    private void StopCapture()
    {
        var capture = _capture;
        _capture = null;
        Release(capture);
    }

    private void Release(Capture? capture)
    {
        if (capture is null) return;
        capture.DataAvailable -= OnDataAvailable;
        capture.RecordingStopped -= OnRecordingStopped;
        try
        {
            capture.StopRecording();
        }
        catch (Exception)
        {
        }
        capture.Dispose();
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        // Cleaned up in the background; a later CheckDevice starts again.
        if (e.Exception is not null) Log.Write($"Listening stopped: {e.Exception.Message}");
        if (sender is not Capture capture) return;
        capture.StoppedBy = e.Exception;
        capture.HasStopped = true;
        Sync();
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (sender is not Capture { Ring: Ring ring } capture || e.BytesRecorded == 0) return;
        var format = capture.Format;

        int channels = Math.Max(1, format.Channels);
        int bytesPerSample = format.BitsPerSample / 8;
        int frameBytes = bytesPerSample * channels;
        if (frameBytes == 0) return;
        bool isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat
            || (format is WaveFormatExtensible ext && ext.SubFormat == NAudio.Dmo.AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT);

        var buffer = e.Buffer;
        int frames = e.BytesRecorded / frameBytes;
        float loudest = 0;
        lock (_lock)
        {
            int inUse = ChannelsInUse(buffer, frames, channels, bytesPerSample, isFloat);
            for (int f = 0; f < frames; f++)
            {
                int offset = f * frameBytes;
                float sum = 0, left = 0, right = 0;
                for (int c = 0; c < channels; c++)
                {
                    float sample = ReadSample(buffer, offset + c * bytesPerSample, bytesPerSample, isFloat);
                    sum += sample;
                    if (c == 0) left = right = sample; // mono fills both sides
                    else if (c == 1) right = sample;
                }
                float mono = sum / inUse;
                loudest = Math.Max(loudest, Math.Abs(mono));
                ring.Add(mono, left, right);
            }
        }

        // WASAPI loopback delivers silence as "no packets" (or as zeros), so remember when real audio last arrived.
        if (loudest <= Silence || !ReferenceEquals(ring, _ring)) return;
        Volatile.Write(ref _loudness, loudest);
        bool started = !HasSignal;
        Interlocked.Exchange(ref _lastDataTicks, Environment.TickCount64);
        if (started) SignalStarted?.Invoke();
    }

    /// <summary>
    /// How many channels the sound is spread over. Voicemeeter's devices have eight, and stereo music uses only two of
    /// them: averaging over all eight would make it look four times too quiet.
    /// </summary>
    private int ChannelsInUse(byte[] buffer, int frames, int channels, int bytesPerSample, bool isFloat)
    {
        if (channels <= 2) return channels;
        if (_channelHeard.Length != channels)
        {
            _channelHeard = new long[channels];
            Array.Fill(_channelHeard, -ChannelMemoryMs);
        }
        long now = Environment.TickCount64;
        int count = 0;
        for (int c = 0; c < channels; c++)
        {
            for (int f = 0; f < frames; f++)
            {
                if (Math.Abs(ReadSample(buffer, (f * channels + c) * bytesPerSample, bytesPerSample, isFloat)) <= Silence) continue;
                _channelHeard[c] = now;
                break;
            }
            if (now - _channelHeard[c] < ChannelMemoryMs) count++;
        }
        return Math.Max(2, count);
    }

    private static float ReadSample(byte[] b, int i, int bytes, bool isFloat)
    {
        if (isFloat && bytes == 4) return BitConverter.ToSingle(b, i);
        return bytes switch
        {
            2 => BitConverter.ToInt16(b, i) / 32768f,
            3 => ((b[i] << 8 | b[i + 1] << 16 | b[i + 2] << 24) >> 8) / 8388608f,
            4 => BitConverter.ToInt32(b, i) / 2147483648f,
            _ => 0f,
        };
    }

    /// <summary>Advances the animation by <paramref name="dt"/> seconds using the latest audio.</summary>
    public void Update(VisualizerMode mode, int bands, float dt)
    {
        if (mode != _mode)
        {
            _mode = mode;
            ClearDisplay();
        }
        if (!ReferenceEquals(_shown, _ring))
        {
            _shown = _ring;
            SetSampleRate(_shown.Rate);
        }
        EnsureBands(Math.Clamp(bands, 4, 64));

        bool signal = HasSignal;
        if (signal)
        {
            lock (_lock) _short.Load(_shown.Mono, _shown.Pos);
            _short.Transform();
        }
        UpdatePulse(signal, dt);
        IsMoving = mode switch
        {
            VisualizerMode.Wave or VisualizerMode.FilledWave => UpdateWave(signal, dt),
            VisualizerMode.StereoMeter => UpdateMeter(signal, dt),
            VisualizerMode.Spectrogram => UpdateHistory(UpdateBars(signal, dt)),
            _ => UpdateBars(signal, dt),
        };
    }

    /// <summary>Takes the sound that came in since the last call, at 44.1 to 72 kHz. If there is more than fits, the oldest is left out.</summary>
    /// <param name="stereo">Filled with left and right in turns.</param>
    /// <returns>How many pairs.</returns>
    public int ReadNew(Span<float> stereo)
    {
        lock (_lock)
        {
            var ring = _ring;
            if (!ReferenceEquals(ring, _readFrom)) (_readFrom, _read) = (ring, ring.Total);
            int step = Math.Max(1, (int)Math.Round(ring.Rate / 48000.0)); // 96 and 192 kHz are brought down
            int most = Math.Min(stereo.Length / 2, ring.Mono.Length / step);
            long from = Math.Max(_read, ring.Total - (long)most * step);
            int count = (int)((ring.Total - from) / step);
            for (int i = 0; i < count; i++)
            {
                float left = 0, right = 0;
                for (int k = 0; k < step; k++)
                {
                    int at = (int)((from + i * step + k) % ring.Mono.Length);
                    left += ring.Left[at];
                    right += ring.Right[at];
                }
                stereo[2 * i] = left / step;
                stereo[2 * i + 1] = right / step;
            }
            _read = from + (long)count * step;
            return count;
        }
    }

    /// <summary>
    /// Follows the bass relative to how loud it usually is in this song, so that quiet music pulses too and a
    /// constant bass note doesn't simply leave the glow at full brightness.
    /// </summary>
    private void UpdatePulse(bool signal, float dt)
    {
        _pulse *= MathF.Exp(-PulseFallPerSecond * dt);
        _pulseMix = Math.Clamp(_pulseMix + (signal ? 3f : -3f) * dt, 0f, 1f); // no jump when the music starts or stops
        if (!signal) return;

        float bass = MathF.Pow(10, _short.PeakDb(BassFrom / _sampleRate, BassTo / _sampleRate) / 20);
        _bassPeak = Math.Max(bass, _bassPeak * MathF.Exp(-0.25f * dt));
        float level = bass / Math.Max(_bassPeak, QuietestBass);
        _bassAverage += (level - _bassAverage) * Math.Min(1f, dt / 0.8f);
        _pulse = Math.Max(_pulse, Math.Clamp((level - 0.7f * _bassAverage) * 1.4f, 0f, 1f));
    }

    private bool UpdateWave(bool signal, float dt)
    {
        if (!signal)
        {
            // Flatten what is on screen.
            float before = _waveFade;
            _waveFade = Math.Max(0f, _waveFade - WaveFadePerSecond * dt);
            float shrink = before > 0 ? _waveFade / before : 0f;
            for (int i = 0; i < _wave.Length; i++) _wave[i] *= shrink;
            return _waveFade > 0;
        }

        int window = (int)(_sampleRate * WaveSeconds);
        if (_waveSource.Length != window * 2) _waveSource = new float[window * 2];
        lock (_lock)
        {
            var ring = _shown.Mono;
            int from = _shown.Pos + ring.Length - _waveSource.Length;
            for (int i = 0; i < _waveSource.Length; i++) _waveSource[i] = ring[(from + i) % ring.Length];
        }

        // Start where the (smoothed) sound crosses zero going up, at the strongest such swing. That keeps a steady
        // note standing still instead of jumping about in every frame.
        int smooth = Math.Max(1, _sampleRate / 2000);
        float sum = 0, best = 0, low = 0;
        int start = window, crossing = -1;
        float previous = 0, high = 0;
        for (int i = 0; i < window + smooth; i++)
        {
            sum += _waveSource[i];
            if (i < smooth) continue;
            sum -= _waveSource[i - smooth];
            if (previous <= 0 && sum > 0 && i > smooth)
            {
                crossing = i - smooth / 2;
                high = 0;
            }
            if (sum <= 0 && previous > 0) low = 0;
            if (sum < low) low = sum;
            if (crossing >= 0 && sum > high)
            {
                high = sum;
                if (high - low > best * 1.05f)
                {
                    best = high - low;
                    start = crossing;
                }
            }
            previous = sum;
        }
        start = Math.Clamp(start, 0, window);

        float loudest = 0;
        for (int i = 0; i < window; i++) loudest = Math.Max(loudest, Math.Abs(_waveSource[start + i]));
        // Quiet recordings are enlarged up to four times. The gain drops at once and recovers over a few seconds,
        // so beats and quiet passages still look different.
        _wavePeak = Math.Max(loudest, _wavePeak * MathF.Exp(-0.4f * dt));
        float gain = 0.95f / Math.Max(_wavePeak, 0.24f);

        for (int i = 0; i < _wave.Length; i++)
        {
            int a = start + i * window / _wave.Length, b = Math.Max(a + 1, start + (i + 1) * window / _wave.Length);
            float total = 0;
            for (int k = a; k < b; k++) total += _waveSource[k];
            _wave[i] = Math.Clamp(total / (b - a) * gain, -1f, 1f);
        }
        _waveFade = 1;
        return true;
    }

    private bool UpdateMeter(bool signal, float dt)
    {
        float now = Environment.TickCount64 / 1000f;
        bool moving = false;
        for (int c = 0; c < 2; c++)
        {
            float target = 0;
            if (signal)
            {
                int n = (int)(_sampleRate * MeterSeconds);
                double power = 0;
                lock (_lock)
                {
                    var ring = c == 0 ? _shown.Left : _shown.Right;
                    for (int i = 1; i <= n; i++)
                    {
                        float v = ring[(_shown.Pos + ring.Length - i) % ring.Length];
                        power += v * v;
                    }
                }
                float db = 10f * (float)Math.Log10(power / n + 1e-12);
                target = Math.Clamp((db - MeterFloorDb) / (MeterCeilingDb - MeterFloorDb), 0f, 1f);
            }
            moving |= Follow(_meter, _meterPeaks, _meterHold, c, target, now, dt);
        }
        return moving;
    }

    /// <summary>Adds the current bars to the scrolling picture. Moves on until the last sound has scrolled away.</summary>
    private bool UpdateHistory(bool moving)
    {
        if (_history.Length == 0 || _history[0].Length != _levels.Length)
        {
            _history = new float[HistoryColumns][];
            for (int i = 0; i < _history.Length; i++) _history[i] = new float[_levels.Length];
            _historyPos = 0;
        }
        _levels.CopyTo(_history[_historyPos], 0);
        _historyPos = (_historyPos + 1) % _history.Length;
        return moving || _history.Any(column => column.Any(level => level > 0.001f));
    }

    private bool UpdateBars(bool signal, float dt)
    {
        if (signal)
        {
            lock (_lock) _long.Load(_shown.Mono, _shown.Pos);
            _long.Transform();
        }

        bool moving = false;
        float now = Environment.TickCount64 / 1000f;
        for (int b = 0; b < _levels.Length; b++)
        {
            float target = 0;
            if (signal)
            {
                float center = MathF.Sqrt(_bandLo[b] * _bandHi[b]);
                var spectrum = center < SplitFrequency ? _long : _short;
                float db = spectrum.PeakDb(_bandLo[b] / _sampleRate, _bandHi[b] / _sampleRate) + _bandTilt[b];
                target = Math.Clamp((db - FloorDb) / (CeilingDb - FloorDb), 0f, 1f);
            }

            moving |= Follow(_levels, _peaks, _peakHold, b, target, now, dt);
        }
        return moving;
    }

    /// <summary>
    /// Bars jump up instantly and fall smoothly, like Winamp; their peak caps wait a moment first.
    /// Returns true while either is above zero.
    /// </summary>
    private static bool Follow(float[] levels, float[] peaks, float[] hold, int i, float target, float now, float dt)
    {
        levels[i] = Math.Max(Math.Max(target, levels[i] - FallPerSecond * dt), 0f);
        if (levels[i] >= peaks[i])
        {
            peaks[i] = levels[i];
            hold[i] = now + PeakHoldSeconds;
        }
        else if (now > hold[i])
        {
            peaks[i] = Math.Max(levels[i], peaks[i] - PeakFallPerSecond * dt);
        }
        return levels[i] > 0.001f || peaks[i] > 0.001f;
    }

    private void EnsureBands(int bands)
    {
        if (bands == _bandsFor && _sampleRate == _bandsRate) return;
        _bandsFor = bands;
        _bandsRate = _sampleRate;
        _levels = new float[bands];
        _peaks = new float[bands];
        _peakHold = new float[bands];
        _bandLo = new float[bands];
        _bandHi = new float[bands];
        _bandTilt = new float[bands];

        float top = Math.Min(MaxFrequency, _sampleRate * 0.49f);
        double ratio = Math.Pow(top / MinFrequency, 1.0 / bands);
        for (int b = 0; b < bands; b++)
        {
            double lo = MinFrequency * Math.Pow(ratio, b);
            double hi = lo * ratio;
            _bandLo[b] = (float)lo;
            _bandHi[b] = (float)hi;
            double center = Math.Sqrt(lo * hi);
            _bandTilt[b] = (float)(TiltDbPerOctave * Math.Log2(center / 1000.0));
        }
    }

    /// <summary>Lets go of the device, without waiting for it.</summary>
    public void Dispose()
    {
        _wanted = false;
        Sync();
    }

    /// <summary>
    /// Records what an output plays or an input delivers. NAudio's own loopback class always uses a 100 ms buffer,
    /// which delivers audio only 20 times a second.
    /// </summary>
    private sealed class Capture(MMDevice device) : WasapiCapture(device, false, CaptureBufferMs)
    {
        private readonly bool _isOutput = device.DataFlow == DataFlow.Render;
        private WaveFormat? _format;

        /// <summary>Where its sound goes.</summary>
        public Ring? Ring;

        /// <summary>Set when it ended by itself.</summary>
        public volatile bool HasStopped;
        public Exception? StoppedBy;

        public WaveFormat Format => _format ??= WaveFormat;

        protected override AudioClientStreamFlags GetAudioClientStreamFlags() =>
            (_isOutput ? AudioClientStreamFlags.Loopback : AudioClientStreamFlags.None) | base.GetAudioClientStreamFlags();
    }
}

/// <summary>Level per frequency of the newest <see cref="Size"/> samples.</summary>
internal sealed class Spectrum
{
    private readonly float[] _window;
    private readonly float[] _re;
    private readonly float[] _im;
    private readonly float[] _db;
    private readonly int[] _bitReverse;
    private readonly float _scale;

    /// <param name="size">Number of samples, a power of two.</param>
    /// <param name="peakAt">Where the window is highest: 0.5 is a plain Hann window, higher favours newer audio.</param>
    public Spectrum(int size, double peakAt)
    {
        Size = size;
        _window = new float[size];
        _re = new float[size];
        _im = new float[size];
        _db = new float[size / 2 + 1];
        _bitReverse = new int[size];

        double sum = 0;
        int bits = (int)Math.Log2(size);
        for (int i = 0; i < size; i++)
        {
            double t = i / (double)(size - 1);
            double phase = t < peakAt ? 0.5 * t / peakAt : 0.5 + 0.5 * (t - peakAt) / (1 - peakAt);
            _window[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * phase));
            sum += _window[i];
            for (int b = 0; b < bits; b++) _bitReverse[i] |= ((i >> b) & 1) << (bits - 1 - b);
        }
        _scale = (float)(2 / sum);
    }

    public int Size { get; }

    /// <summary>Copies the newest samples from a ring buffer whose oldest sample is at <paramref name="ringPos"/>.</summary>
    public void Load(float[] ring, int ringPos)
    {
        int start = ringPos + ring.Length - Size;
        for (int i = 0; i < Size; i++) _re[_bitReverse[i]] = ring[(start + i) % ring.Length] * _window[i];
        Array.Clear(_im);
    }

    public void Transform()
    {
        Fft(_re, _im);
        for (int k = 0; k < _db.Length; k++)
        {
            float mag = MathF.Sqrt(_re[k] * _re[k] + _im[k] * _im[k]) * _scale;
            _db[k] = 20f * MathF.Log10(mag + 1e-9f);
        }
    }

    /// <summary>
    /// Loudest level between two frequencies, given as fractions of the sample rate. Bands narrower than the
    /// spacing of the measured points are read off in between them, so every bar shows its own frequency.
    /// </summary>
    public float PeakDb(float from, float to)
    {
        float lo = from * Size, hi = to * Size;
        float peak = Math.Max(At(lo), At(hi));
        for (int k = (int)MathF.Ceiling(lo); k <= hi && k < _db.Length; k++) peak = Math.Max(peak, _db[k]);
        return peak;
    }

    private float At(float bin)
    {
        int k = Math.Clamp((int)bin, 0, _db.Length - 2);
        return _db[k] + (_db[k + 1] - _db[k]) * Math.Clamp(bin - k, 0f, 1f);
    }

    /// <summary>In-place radix-2 FFT; the input must already be in bit-reversed order.</summary>
    private static void Fft(float[] re, float[] im)
    {
        int n = re.Length;
        for (int size = 2; size <= n; size <<= 1)
        {
            int half = size >> 1;
            double theta = -2 * Math.PI / size;
            float wr = (float)Math.Cos(theta), wi = (float)Math.Sin(theta);
            for (int start = 0; start < n; start += size)
            {
                float cr = 1, ci = 0;
                for (int k = 0; k < half; k++)
                {
                    int a = start + k, b = a + half;
                    float tr = re[b] * cr - im[b] * ci;
                    float ti = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - tr;
                    im[b] = im[a] - ti;
                    re[a] += tr;
                    im[a] += ti;
                    float ncr = cr * wr - ci * wi;
                    ci = cr * wi + ci * wr;
                    cr = ncr;
                }
            }
        }
    }
}
