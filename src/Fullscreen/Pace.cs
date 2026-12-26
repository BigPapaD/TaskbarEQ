namespace TaskbarEQ.Fullscreen;

/// <summary>Lowers the resolution on slow graphics chips until the picture runs smoothly.</summary>
/// <param name="scale">Part of the full resolution to begin with.</param>
internal sealed class Pace(float scale)
{
    private const int Frames = 45;
    private const float SlowFrame = 1 / 40f;

    private readonly float[] _times = new float[Frames];
    private int _count = -30; // the start is always bumpy
    private float _scale = scale;
    private float _bestScale, _bestTime; // the last step that made it faster
    private int _useless; // steps since then
    private bool _done;

    /// <summary>Call after every frame.</summary>
    /// <returns>The scale to go on with, if it should change.</returns>
    public float? Measure(float seconds)
    {
        if (_done || _count++ < 0) return null;
        _times[_count - 1] = seconds;
        if (_count < Frames) return null;
        _count = -5;
        // The one in the middle: a preset that takes long to load holds up a single frame, which says nothing about the others.
        Array.Sort(_times);
        float usual = _times[Frames / 2];
        if (usual < SlowFrame) return null;

        if (_bestTime == 0 || usual < _bestTime * 0.9f)
        {
            (_bestScale, _bestTime, _useless) = (_scale, usual, 0);
        }
        else if (++_useless == 2)
        {
            // Fewer pixels don't help, so they are not the problem (a 30 Hz monitor, for example). It takes two steps to
            // be sure, because a monitor only shows a frame at its next refresh, which can hide a small gain.
            _done = true;
            return _scale = _bestScale;
        }
        if (_scale < 0.2f)
        {
            _done = true;
            return null;
        }
        return _scale *= 0.7f;
    }
}
