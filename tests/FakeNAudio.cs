// Not everything here is used; it only has to look like the real library.
#pragma warning disable CS0649, CS9113

using System.Collections.Concurrent;
using NAudio.CoreAudioApi;
using NAudio.Wave;

// The few parts of NAudio that SpectrumAnalyzer and AudioDevices use, with made-up devices that can be slow or vanish.
// The threads work as in NAudio 2.2.1.

namespace NAudio.Dmo
{
    internal static class AudioMediaSubtypes
    {
        public static readonly Guid MEDIASUBTYPE_IEEE_FLOAT = Guid.NewGuid();
    }
}

namespace NAudio.Wave
{
    internal enum WaveFormatEncoding { IeeeFloat }

    internal class WaveFormat
    {
        public int SampleRate, Channels = 2, BitsPerSample = 32;
        public WaveFormatEncoding Encoding;
    }

    internal sealed class WaveFormatExtensible : WaveFormat
    {
        public Guid SubFormat;
    }

    internal sealed class WaveInEventArgs(byte[] buffer, int bytes) : EventArgs
    {
        public byte[] Buffer => buffer;
        public int BytesRecorded => bytes;
    }

    internal sealed class StoppedEventArgs(Exception? exception) : EventArgs
    {
        public Exception? Exception => exception;
    }
}

namespace NAudio.CoreAudioApi
{
    internal enum DataFlow { Render, Capture }

    [Flags]
    internal enum DeviceState { Active = 1, Unplugged = 8 }

    internal enum Role { Multimedia }

    [Flags]
    internal enum AudioClientStreamFlags { None, Loopback }

    /// <summary>The sound devices of the made-up PC.</summary>
    internal static class FakePc
    {
        public static volatile int SlownessMs;
        public static volatile string DefaultDevice = "a";
        public static readonly ConcurrentDictionary<string, bool> Unplugged = new();
        public static int OpenNow;

        public static readonly IReadOnlyDictionary<string, int> Rates = new Dictionary<string, int> { ["a"] = 48000, ["b"] = 192000, ["c"] = 8000 };

        /// <summary>The thread that must never use a device, and whether it did.</summary>
        public static volatile int PlayerThread;
        public static volatile bool PlayerUsedDevice;

        public static void Wait()
        {
            if (Environment.CurrentManagedThreadId == PlayerThread) PlayerUsedDevice = true;
            if (SlownessMs > 0) Thread.Sleep(SlownessMs);
        }
    }

    internal sealed class MMDevice(string id) : IDisposable
    {
        public string ID => id;
        public string FriendlyName => $"Device {id}";
        public DataFlow DataFlow => DataFlow.Render;
        public DeviceState State => FakePc.Unplugged.ContainsKey(id) ? DeviceState.Unplugged : DeviceState.Active;

        public void Dispose()
        {
        }
    }

    internal sealed class MMDeviceEnumerator : IDisposable
    {
        public MMDeviceEnumerator() => FakePc.Wait();

        public MMDevice GetDevice(string id) => new(id);

        public MMDevice GetDefaultAudioEndpoint(DataFlow flow, Role role) =>
            FakePc.Unplugged.ContainsKey(FakePc.DefaultDevice) ? throw new InvalidOperationException("Element not found") : new(FakePc.DefaultDevice);

        public IEnumerable<MMDevice> EnumerateAudioEndPoints(DataFlow flow, DeviceState state) => flow == DataFlow.Capture ? []
            : FakePc.Rates.Keys.Where(id => !FakePc.Unplugged.ContainsKey(id)).Select(id => new MMDevice(id));

        public void Dispose()
        {
        }
    }

    /// <summary>Plays a steady note.</summary>
    internal class WasapiCapture(MMDevice device, bool useEventSync, int bufferMs) : IDisposable
    {
        private const int Stopped = 0, Starting = 1, Capturing = 2, Stopping = 3;

        private readonly SynchronizationContext? _context = SynchronizationContext.Current;
        private readonly int _rate = FakePc.Rates[device.ID];
        private Thread? _thread;
        private volatile int _state;

        public event EventHandler<WaveInEventArgs>? DataAvailable;
        public event EventHandler<StoppedEventArgs>? RecordingStopped;

        public WaveFormat WaveFormat => new() { SampleRate = _rate };

        protected virtual AudioClientStreamFlags GetAudioClientStreamFlags() => AudioClientStreamFlags.None;

        public void StartRecording()
        {
            FakePc.Wait();
            _state = Starting;
            Interlocked.Increment(ref FakePc.OpenNow);
            _thread = new Thread(Record) { IsBackground = true };
            _thread.Start();
        }

        private void Record()
        {
            Exception? error = null;
            Interlocked.CompareExchange(ref _state, Capturing, Starting);
            var samples = new float[_rate / 100 * 2];
            var bytes = new byte[samples.Length * 4];
            long time = 0;
            while (_state == Capturing)
            {
                Thread.Sleep(5);
                if (FakePc.Unplugged.ContainsKey(device.ID))
                {
                    error = new InvalidOperationException("Device gone");
                    break;
                }
                for (int i = 0; i < samples.Length; i += 2, time++)
                {
                    samples[i] = samples[i + 1] = (float)Math.Sin(time * 2 * Math.PI * 440 / _rate) * 0.5f;
                }
                Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
                DataAvailable?.Invoke(this, new WaveInEventArgs(bytes, bytes.Length));
            }
            Interlocked.Decrement(ref FakePc.OpenNow);
            _thread = null;
            _state = Stopped;
            if (RecordingStopped is not { } stopped) return;
            if (_context is null) stopped(this, new StoppedEventArgs(error));
            else _context.Post(_ => stopped(this, new StoppedEventArgs(error)), null);
        }

        public void StopRecording()
        {
            if (_state != Stopped) _state = Stopping;
        }

        public void Dispose()
        {
            StopRecording();
            var thread = _thread;
            thread?.Join();
        }
    }
}
