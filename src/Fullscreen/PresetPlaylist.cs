namespace TaskbarEQ.Fullscreen;

/// <summary>Which preset is on and when the next one comes: in random order, and each of them once before any comes again.</summary>
/// <param name="changes">Whether they change by themselves.</param>
internal sealed class PresetPlaylist(bool changes, Random random)
{
    private const float MinSeconds = 20, MaxSeconds = 35;

    private readonly List<Preset> _order = []; // up to _current what was on, then what comes
    private int _current;
    private float _left = MaxSeconds;

    public int Count => _order.Count;

    public Preset? Current => _order.Count == 0 ? null : _order[_current];

    /// <summary>Mixes these into what comes next.</summary>
    /// <param name="first">The one to begin with, if it is among them and nothing has been on yet.</param>
    public void Add(IEnumerable<Preset> presets, string? first = null)
    {
        bool begins = _order.Count == 0;
        _order.AddRange(presets);
        Shuffle(begins ? 0 : _current + 1);
        int chosen = begins && first is not null ? _order.FindIndex(p => p.Id == first) : -1;
        if (chosen > 0) (_order[0], _order[chosen]) = (_order[chosen], _order[0]);
    }

    /// <summary>Goes forward (1) or back (-1).</summary>
    public void Step(int by)
    {
        _left = MinSeconds + random.NextSingle() * (MaxSeconds - MinSeconds);
        if (_order.Count < 2) return;
        int next = _current + by;
        if (next >= _order.Count)
        {
            // Once around. The last one stays out of the first half, so that it doesn't come again right away.
            var last = _order[^1];
            _order.RemoveAt(_order.Count - 1);
            Shuffle(0);
            _order.Insert(random.Next((_order.Count + 1) / 2, _order.Count + 1), last);
            next = 0;
        }
        _current = next < 0 ? _order.Count - 1 : next;
    }

    /// <summary>Takes out the one that is on, because it doesn't work; the next one moves up.</summary>
    public void Drop()
    {
        if (_order.Count == 0) return;
        _order.RemoveAt(_current);
        if (_current >= _order.Count) _current = 0;
    }

    /// <summary>Whether it is time for the next one.</summary>
    public bool IsOver(float dt) => changes && (_left -= dt) <= 0;

    private void Shuffle(int from)
    {
        for (int i = _order.Count - 1; i > from; i--)
        {
            int j = random.Next(from, i + 1);
            (_order[i], _order[j]) = (_order[j], _order[i]);
        }
    }
}
