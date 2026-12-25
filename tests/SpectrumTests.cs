using Xunit;

namespace TaskbarEQ.Tests;

public class SpectrumTests
{
    private const int Bars = 20;

    private static void Play(SpectrumAnalyzer spectrum, VisualizerMode mode, double frequency, float left, float right, int frames = 30)
    {
        long sample = 0;
        var l = new float[1440];
        var r = new float[1440];
        for (int f = 0; f < frames; f++)
        {
            for (int i = 0; i < l.Length; i++, sample++)
            {
                float wave = (float)Math.Sin(sample * 2 * Math.PI * frequency / 48000);
                l[i] = wave * left;
                r[i] = wave * right;
            }
            spectrum.Feed(l, r);
            spectrum.Update(mode, Bars, 0.03f);
        }
    }

    [Theory]
    [InlineData(60)]
    [InlineData(250)]
    [InlineData(1000)]
    [InlineData(8000)]
    public void A_note_lights_up_its_own_bar(double frequency)
    {
        var spectrum = new SpectrumAnalyzer();
        Play(spectrum, VisualizerMode.Bars, frequency, 0.3f, 0.3f);
        // The bars are evenly spaced by ear from 40 Hz to 16 kHz.
        int expected = (int)(Math.Log(frequency / 40) / Math.Log(16000.0 / 40) * Bars);
        int highest = Enumerable.Range(0, Bars).MaxBy(i => spectrum.Levels[i]);
        Assert.InRange(highest, expected - 1, expected + 1);
        Assert.True(spectrum.IsMoving);
    }

    [Fact]
    public void The_meter_tells_left_from_right()
    {
        var spectrum = new SpectrumAnalyzer();
        Play(spectrum, VisualizerMode.StereoMeter, 440, 0.5f, 0.02f);
        Assert.True(spectrum.Meter[0] > spectrum.Meter[1] + 0.3f);
    }

    [Theory]
    [InlineData(nameof(VisualizerMode.Bars))]
    [InlineData(nameof(VisualizerMode.Wave))]
    [InlineData(nameof(VisualizerMode.StereoMeter))]
    [InlineData(nameof(VisualizerMode.Spectrogram))]
    public void Comes_to_rest_when_the_sound_stops(string modeName)
    {
        var mode = Enum.Parse<VisualizerMode>(modeName);
        var spectrum = new SpectrumAnalyzer();
        Play(spectrum, mode, 440, 0.5f, 0.5f);
        Assert.True(spectrum.IsMoving);
        Thread.Sleep(700); // sound counts as stopped after a moment; peak caps wait a little longer
        for (int i = 0; i < 400; i++) spectrum.Update(mode, Bars, 0.03f);
        Assert.False(spectrum.IsMoving);
    }
}
