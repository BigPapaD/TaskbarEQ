using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace TaskbarEQ.Fullscreen;

/// <summary>
/// The menu over the fullscreen visualizer for choosing a preset: a search, the folders with presets and a switch. It is drawn into a picture
/// that goes on top of the visualizer, because a normal menu would end up behind it or take its keyboard away.
/// </summary>
internal sealed class PresetMenu : IDisposable
{
    private const int ListRows = 14;
    private static readonly Color Back = Color.FromArgb(235, 22, 22, 26), Field = Color.FromArgb(255, 42, 42, 48);
    private static readonly Color Accent = Color.FromArgb(255, 88, 166, 255), Dim = Color.FromArgb(255, 165, 165, 175);
    private static readonly Color FolderColor = Color.FromArgb(255, 232, 190, 92);

    private readonly PresetMenuList _list = new(ListRows);
    private readonly float _row; // height of one
    private readonly Font _font, _small;
    private readonly RectangleF _search, _rows, _bar, _switch;
    private int _hover = -1;
    private float? _drag; // where in the scroll bar's handle the mouse holds it
    private int _wheel;
    private string? _playing;
    private bool _changes;
    private string? _message;

    /// <param name="screen">Size of the display that it opens on.</param>
    public PresetMenu(Size screen)
    {
        // As large as the display allows, so that it can be read from the sofa.
        _row = Math.Max(18, MathF.Round(Math.Min(screen.Height / 24f, screen.Width / 24f)));
        float gap = MathF.Round(_row * 0.4f), width = MathF.Round(_row * 22);
        _font = new Font("Segoe UI", _row * 0.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        _small = new Font("Segoe UI", _row * 0.4f, FontStyle.Regular, GraphicsUnit.Pixel);
        _search = new RectangleF(gap, gap, width - 2 * gap, _row * 1.25f);
        _rows = new RectangleF(gap, _search.Bottom + gap, width - 2.5f * gap - _row * 0.3f, _row * ListRows);
        _bar = new RectangleF(width - gap - _row * 0.3f, _rows.Top, _row * 0.3f, _rows.Height);
        _switch = new RectangleF(gap, _rows.Bottom + gap, width - 2 * gap, _row);
        var size = new Size((int)width, (int)(_switch.Bottom + _row * 0.8f + gap / 2));
        Bounds = new Rectangle((screen.Width - size.Width) / 2, (screen.Height - size.Height) / 2, size.Width, size.Height);
    }

    /// <summary>Where it is in the window, in pixels.</summary>
    public Rectangle Bounds { get; }

    /// <summary>Whether it looks different since <see cref="Draw"/>.</summary>
    public bool Changed { get; private set; } = true;

    /// <summary>A preset was chosen.</summary>
    public event Action<Preset>? Picked;

    /// <summary>The switch for changing presets automatically was clicked.</summary>
    public event Action? SwitchClicked;

    public event Action? CloseRequested;

    /// <summary>Fills the list and goes to the preset that is on.</summary>
    public void SetPresets(IEnumerable<Preset> presets, bool goToPlaying)
    {
        _list.SetPresets(presets);
        if (goToPlaying && _playing is not null) _list.GoTo(_playing);
        Changed = true;
    }

    /// <summary>Call whenever something may have changed.</summary>
    /// <param name="playing">The preset that is on.</param>
    /// <param name="changes">Whether they change automatically.</param>
    public void SetState(string? playing, bool changes)
    {
        if (playing == _playing && changes == _changes) return;
        (_playing, _changes) = (playing, changes);
        Changed = true;
    }

    /// <summary>Says something until the next choice.</summary>
    public void Say(string? message)
    {
        _message = message;
        Changed = true;
    }

    // ---------------------------------------------------------------- input, with places in pixels of the window

    public void KeyDown(Keys key)
    {
        switch (key)
        {
            case Keys.Escape: CloseRequested?.Invoke(); return;
            case Keys.Enter: Choose(); break;
            case Keys.Right: _list.Open(); break;
            case Keys.Left: _list.GoUp(); break;
            case Keys.Up: _list.Move(-1); break;
            case Keys.Down: _list.Move(1); break;
            case Keys.PageUp: _list.Move(-ListRows); break;
            case Keys.PageDown: _list.Move(ListRows); break;
            case Keys.Home: _list.Move(-int.MaxValue); break;
            case Keys.End: _list.Move(int.MaxValue); break;
            default: return;
        }
        Changed = true;
    }

    public void Type(char letter)
    {
        const char backspace = '\b', controlBackspace = '\x7f';
        if (letter is backspace or controlBackspace)
        {
            if (_list.Search.Length > 0) _list.Erase(letter == controlBackspace);
            else _list.GoUp();
        }
        else _list.Type(letter);
        Changed = true;
    }

    public void MouseDown(Point place)
    {
        if (!Bounds.Contains(place))
        {
            CloseRequested?.Invoke();
            return;
        }
        var at = Inside(place);
        int row = RowAt(at);
        if (row >= 0)
        {
            _list.SelectRow(row);
            Choose();
        }
        else if (at.X >= _rows.Right && at.Y >= _bar.Top && at.Y < _bar.Bottom && _list.LastTop > 0)
        {
            var handle = Handle();
            _drag = at.Y >= handle.Top && at.Y < handle.Bottom ? at.Y - handle.Top : handle.Height / 2;
            MouseMove(place);
        }
        else if (_switch.Contains(at)) SwitchClicked?.Invoke();
        Changed = true;
    }

    public void MouseMove(Point place)
    {
        var at = Inside(place);
        if (_drag is float held)
        {
            float free = _bar.Height - Handle().Height;
            _list.ScrollTo((int)MathF.Round((at.Y - held - _bar.Top) / free * _list.LastTop));
            Changed = true;
            return;
        }
        int hover = RowAt(at);
        if (hover == _hover) return;
        _hover = hover;
        Changed = true;
    }

    public void MouseUp() => _drag = null;

    /// <param name="delta">As Windows counts: 120 for a notch, away from the user.</param>
    public void Wheel(int delta)
    {
        _wheel += delta;
        int notches = _wheel / 40; // three rows for each; touchpads send small steps
        _wheel -= notches * 40;
        _list.ScrollTo(_list.Top - notches);
        Changed = true;
    }

    /// <summary>Opens the selected folder, or plays the selected preset.</summary>
    private void Choose()
    {
        if (_list.Open() || _list.Current?.Preset is not Preset preset) return;
        _message = null;
        Picked?.Invoke(preset);
    }

    private PointF Inside(Point place) => new(place.X - Bounds.X, place.Y - Bounds.Y);

    private int RowAt(PointF at)
    {
        if (!_rows.Contains(at)) return -1;
        int row = (int)((at.Y - _rows.Top) / _row);
        return row < ListRows && _list.Top + row < _list.Shown.Count ? row : -1;
    }

    private RectangleF Handle()
    {
        float height = Math.Max(_row, _bar.Height * ListRows / Math.Max(ListRows, _list.Shown.Count));
        float top = _list.LastTop == 0 ? 0 : (_bar.Height - height) * _list.Top / _list.LastTop;
        return new RectangleF(_bar.X, _bar.Top + top, _bar.Width, height);
    }

    // ---------------------------------------------------------------- picture

    public Bitmap Draw()
    {
        Changed = false;
        var picture = new Bitmap(Bounds.Width, Bounds.Height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(picture);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        Box(g, new RectangleF(0.5f, 0.5f, picture.Width - 1, picture.Height - 1), Back, _row * 0.35f);

        Box(g, _search, Field, _row * 0.2f);
        var inSearch = RectangleF.Inflate(_search, -_row * 0.35f, 0);
        if (_list.Search.Length == 0) Text(g, "Type to search all folders", _font, Dim, inSearch);
        else Text(g, _list.Search + "\u2502", _font, Color.White, inSearch, cutLeft: true);
        string count = $"{_list.Count:N0} preset{(_list.Count == 1 ? "" : "s")}";
        if (_list.Search.Length < 30) Text(g, count, _small, Dim, inSearch, right: true);

        for (int row = 0; row < ListRows && _list.Top + row < _list.Shown.Count; row++)
        {
            int index = _list.Top + row;
            var item = _list.Shown[index];
            var place = new RectangleF(_rows.X, _rows.Y + row * _row, _rows.Width, _row);
            // A folder with the preset that is on is marked too.
            bool playing = item.Preset is Preset preset ? preset.Id == _playing : !item.GoesUp && _list.IsPlayingInside(item, _playing);
            if (index == _list.Selected) Box(g, place, Color.FromArgb(255, 58, 62, 74), _row * 0.15f);
            else if (row == _hover) Box(g, place, Field, _row * 0.15f);
            if (item.GoesUp) Arrow(g, place, Dim);
            else if (item.Preset is null) FolderIcon(g, place, playing ? Accent : FolderColor);
            else if (playing)
            {
                float s = _row * 0.16f, x = place.X + _row * 0.45f, y = place.Y + _row / 2;
                using var brush = new SolidBrush(Accent);
                g.FillPolygon(brush, [new PointF(x - s, y - s * 1.2f), new PointF(x + s * 1.2f, y), new PointF(x - s, y + s * 1.2f)]);
            }
            float left = place.X + _row * 0.9f, note = place.Width * 0.2f;
            Text(g, item.Name, _font, item.GoesUp ? Dim : playing ? Accent : Color.White, RectangleF.FromLTRB(left, place.Top, place.Right - note - _row * 0.3f, place.Bottom));
            Text(g, item.Note, _small, Dim, RectangleF.FromLTRB(place.Right - note, place.Top, place.Right - _row * 0.2f, place.Bottom), right: true);
        }
        if (_list.Shown.Count == 0) Text(g, "No preset fits", _font, Dim, new RectangleF(_rows.X + _row * 0.9f, _rows.Y, _rows.Width - _row, _row));
        if (_list.LastTop > 0) Box(g, Handle(), Color.FromArgb(255, 110, 110, 120), _bar.Width / 2);

        var knob = new RectangleF(_switch.X + _row * 0.2f, _switch.Y + _row * 0.2f, _row * 1.1f, _row * 0.6f);
        Box(g, knob, _changes ? Accent : Color.FromArgb(255, 90, 90, 98), knob.Height / 2);
        float dot = knob.Height * 0.66f, rim = (knob.Height - dot) / 2;
        g.FillEllipse(Brushes.White, _changes ? knob.Right - rim - dot : knob.X + rim, knob.Y + rim, dot, dot);
        Text(g, "Change presets automatically", _font, Color.White, RectangleF.FromLTRB(knob.Right + _row * 0.4f, _switch.Y, _switch.Right, _switch.Bottom));
        Text(g, _message ?? "Click or Enter plays a preset, and it stays on.   Esc closes this menu.", _small, _message is null ? Dim : Color.FromArgb(255, 255, 190, 90),
            new RectangleF(_switch.X + _row * 0.2f, _switch.Bottom, _switch.Width - _row * 0.4f, _row * 0.8f));
        return picture;
    }

    /// <summary>Points back, in front of a row.</summary>
    private void Arrow(Graphics g, RectangleF row, Color color)
    {
        float s = _row * 0.17f, x = row.X + _row * 0.45f, y = row.Y + _row / 2;
        using var pen = new Pen(color, Math.Max(1.5f, _row * 0.07f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(pen, [new PointF(x + s * 0.5f, y - s), new PointF(x - s * 0.5f, y), new PointF(x + s * 0.5f, y + s)]);
    }

    private void FolderIcon(Graphics g, RectangleF row, Color color)
    {
        float w = _row * 0.52f, h = _row * 0.36f, x = row.X + _row * 0.2f, y = row.Y + (_row - h) / 2 + _row * 0.03f;
        Box(g, new RectangleF(x, y - _row * 0.08f, w * 0.45f, h * 0.6f), color, _row * 0.05f);
        Box(g, new RectangleF(x, y, w, h), color, _row * 0.05f);
    }

    private static void Box(Graphics g, RectangleF place, Color color, float radius)
    {
        using var path = Glyphs.RoundedRect(place, radius);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    private static void Text(Graphics g, string text, Font font, Color color, RectangleF place, bool right = false, bool cutLeft = false)
    {
        using var brush = new SolidBrush(color);
        using var format = new StringFormat(StringFormatFlags.NoWrap)
        {
            LineAlignment = StringAlignment.Center,
            Alignment = right ? StringAlignment.Far : StringAlignment.Near,
            Trimming = cutLeft ? StringTrimming.None : StringTrimming.EllipsisCharacter,
        };
        if (cutLeft)
        {
            // The end is where the user types.
            if (g.MeasureString(text, font, PointF.Empty, format).Width > place.Width) format.Alignment = StringAlignment.Far;
            g.SetClip(place);
        }
        g.DrawString(text, font, brush, place, format);
        g.ResetClip();
    }

    public void Dispose()
    {
        _font.Dispose();
        _small.Dispose();
    }
}
