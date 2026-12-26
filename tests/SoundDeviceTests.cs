using System.Diagnostics;
using NAudio.CoreAudioApi;
using TaskbarEQ.Native;
using Xunit;

namespace TaskbarEQ.Tests;

/// <summary>
/// The player's thread is tied to the taskbar's, so it must never wait for a sound device. These tests share one
/// made-up PC; xUnit runs the tests of one class one after the other.
/// </summary>
public sealed class SoundDeviceTests : IDisposable
{
    private const int LongestWaitMs = 200; // a busy test PC needs some room; the made-up device takes 400 for every step

    private readonly SpectrumAnalyzer _spectrum = new();
    private double _longestWait;

    public SoundDeviceTests()
    {
        FakePc.DefaultDevice = "a";
        FakePc.Unplugged.Clear();
        FakePc.SlownessMs = 0;
        FakePc.PlayerThread = 0;
        FakePc.PlayerUsedDevice = false;
    }

    public void Dispose() => _spectrum.Dispose();

    /// <summary>Does something as the player's thread would.</summary>
    private void Do(Action action)
    {
        long from = Stopwatch.GetTimestamp();
        action();
        _longestWait = Math.Max(_longestWait, Stopwatch.GetElapsedTime(from).TotalMilliseconds);
    }

    /// <summary>Runs the player until something is so, or for ten seconds.</summary>
    private void Until(string what, Func<bool> done)
    {
        for (long end = Environment.TickCount64 + 10000; !done();)
        {
            Assert.True(Environment.TickCount64 < end, $"Not within ten seconds: {what}");
            Frame();
        }
    }

    private void Frame()
    {
        Do(_spectrum.CheckDevice);
        Do(() => _spectrum.Update(VisualizerMode.Bars, 20, 0.01f));
        Thread.Sleep(5);
    }

    private bool HearsOne => _spectrum.HasSignal && Volatile.Read(ref FakePc.OpenNow) == 1;
    private static bool AllClosed => Volatile.Read(ref FakePc.OpenNow) == 0;

    [Fact]
    public void A_slow_device_never_holds_up_the_player()
    {
        FakePc.SlownessMs = 400;
        FakePc.PlayerThread = Environment.CurrentManagedThreadId;
        // A busy test PC can stall for longer than this now and then, but waiting for the device would show every time.
        for (int attempt = 1; attempt == 1 || _longestWait >= LongestWaitMs && attempt <= 3; attempt++)
        {
            _longestWait = 0;
            UseSlowDevices();
            Assert.False(FakePc.PlayerUsedDevice, "The player's thread used a sound device itself");
        }
        Assert.True(_longestWait < LongestWaitMs, $"The player waited {_longestWait:0} ms, three times in a row");
    }

    private void UseSlowDevices()
    {
        Do(() => _spectrum.Device = null);
        Do(() => AudioDevices.List());
        Do(_spectrum.Start);
        Until("hears the default device", () => HearsOne);
        Do(() => _spectrum.Device = "b");
        Until("closes the default device", () => AllClosed);
        Until("hears the chosen device", () => HearsOne);
        Do(_spectrum.Stop);
        Until("lets go of the device", () => AllClosed);
    }

    [Fact]
    public void Uses_the_default_device_while_the_chosen_one_is_unplugged()
    {
        _spectrum.Device = "b";
        _spectrum.Start();
        Until("hears the chosen device", () => HearsOne);
        FakePc.Unplugged["b"] = true;
        Until("notices that it is gone", () => AllClosed);
        Until("hears the default device", () => HearsOne);
        FakePc.Unplugged["a"] = true; // so what is heard next can only be the chosen one
        FakePc.Unplugged.TryRemove("b", out _);
        Until("leaves the default device", () => AllClosed);
        Until("hears the chosen device again", () => HearsOne);
    }

    [Fact]
    public void Survives_a_storm_of_switches()
    {
        var random = new Random(3);
        string?[] devices = [null, "a", "b", "c"];
        for (int i = 0; i < 200; i++)
        {
            if (random.Next(4) == 0) _spectrum.Stop();
            else
            {
                _spectrum.Start();
                _spectrum.Device = devices[random.Next(devices.Length)];
            }
            FakePc.DefaultDevice = random.Next(2) == 0 ? "a" : "c";
            for (int frames = random.Next(3); frames > 0; frames--) Frame();
        }
        _spectrum.Device = "c";
        _spectrum.Start();
        Thread.Sleep(100);
        Until("hears one device", () => HearsOne);
        _spectrum.Dispose();
        Until("lets go of it", () => AllClosed);
    }

    [Fact]
    public void Lists_the_devices_in_the_background()
    {
        Until("lists the devices", () => AudioDevices.List() is { Count: 3 });
        Assert.Equal(["Device a", "Device b", "Device c"], AudioDevices.List()!.Select(d => d.Name));
    }
}
