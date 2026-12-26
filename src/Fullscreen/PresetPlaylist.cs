namespace TaskbarEQ.Fullscreen;

/// <summary>Which preset is on and when the next one comes: in random order, and each of them once before any comes again.</summary>
/// <param name="changes">Whether they change by themselves.</param>
internal sealed class PresetPlaylist(bool changes, Random random)
{
    private const float MinSeconds = 20, MaxSeconds = 35;

    private readonly List<Preset> _order = []; // up to _current what was on, then what comes
    private int _current;
    private float _left = MaxSeconds;
    private bool _changes = changes;
    private string? _awaited; // the one to begin with, while it hasn't been found yet
    private bool _picked; // the current one was chosen, so it stays

    public int Count => _order.Count;
    public IReadOnlyList<Preset> All => _order;

    /// <summary>The setting, whether or not a chosen preset is staying on right now.</summary>
    public bool Changes => _changes;

    /// <summary>Whether another preset will come by itself.</summary>
    public bool IsChanging => _changes && !_picked;

    public Preset? Current => _order.Count == 0 ? null : _order[_current];

    /// <summary>Id of the preset to begin with next time: the one that is on, unless the one asked for is still being looked for.</summary>
    public string? Last => _awaited ?? Current?.Id;

    /// <summary>Mixes these into what comes next.</summary>
    /// <param name="first">The one to begin with, if nothing has been on yet.</param>
    /// <param name="moreToCome">Whether <paramref name="first"/> may still come with a later call. It goes on then, unless
    /// something else was chosen meanwhile.</param>
    /// <returns>True if another preset is on now.</returns>
    public bool Add(IEnumerable<Preset> presets, string? first = null, bool moreToCome = false)
    {
        bool begins = _order.Count == 0;
        first ??= _awaited;
        _order.AddRange(presets);
        Shuffle(begins ? 0 : _current + 1);
        int chosen = begins && first is not null ? _order.FindIndex(p => p.Id == first) : -1;
        if (chosen > 0) (_order[0], _order[chosen]) = (_order[chosen], _order[0]);
        if (begins)
        {
            _awaited = moreToCome && chosen < 0 ? first : null;
            return _order.Count > 0;
        }

        int late = _awaited is null ? -1 : _order.FindIndex(p => p.Id == _awaited);
        _awaited = null;
        if (late < 0) return false;
        GoTo(late);
        return true;
    }

    /// <summary>Goes to this preset, which then stays on until <see cref="Step"/> or <see cref="Switch"/>.</summary>
    public void Pick(string id)
    {
        int at = _order.FindIndex(p => p.Id == id);
        if (at < 0) return;
        _picked = true;
        _awaited = null;
        GoTo(at);
    }

    private void GoTo(int at)
    {
        if (at == _current) return;
        // It becomes the next one, so that going back leads to the one that was on.
        var preset = _order[at];
        _order.RemoveAt(at);
        if (at < _current) _current--;
        _order.Insert(++_current, preset);
    }

    /// <summary>Switches changing by itself on or off.</summary>
    public void Switch()
    {
        _changes = !IsChanging;
        _picked = false;
        _awaited = null;
        _left = MinSeconds;
    }

    /// <summary>Goes forward (1) or back (-1).</summary>
    public void Step(int by)
    {
        _picked = false;
        _awaited = null;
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
    public bool IsOver(float dt) => IsChanging && (_left -= dt) <= 0;

    private void Shuffle(int from)
    {
        for (int i = _order.Count - 1; i > from; i--)
        {
            int j = random.Next(from, i + 1);
            (_order[i], _order[j]) = (_order[j], _order[i]);
        }
    }
}
