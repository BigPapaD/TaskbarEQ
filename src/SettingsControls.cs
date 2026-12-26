using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TaskbarEQ;

/// <summary>Colours of the settings window: follows the Windows app theme and accent colour.</summary>
internal sealed record UiColors(bool Dark, Color Window, Color Card, Color CardHover, Color Border, Color Text, Color Dim, Color Accent, Color OnAccent)
{
    public static UiColors Read()
    {
        using var themes = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        bool dark = themes?.GetValue("AppsUseLightTheme") is int v && v == 0;
        using var dwm = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
        Color accent = dwm?.GetValue("AccentColor") is int abgr
            ? Color.FromArgb(abgr & 0xFF, abgr >> 8 & 0xFF, abgr >> 16 & 0xFF)
            : Color.FromArgb(0, 120, 212);
        // Windows does the same: a lighter shade on dark windows, a deeper one on light windows.
        float brightness = ColorThemes.Brightness(accent);
        if (dark && brightness < 150) accent = ColorThemes.Mix(accent, Color.White, (150 - brightness) / (255 - brightness));
        if (!dark && brightness > 125) accent = ColorThemes.Mix(Color.Black, accent, 125 / brightness);
        return dark
            ? new UiColors(true, Color.FromArgb(32, 32, 32), Color.FromArgb(43, 43, 43), Color.FromArgb(55, 55, 55),
                Color.FromArgb(72, 72, 72), Color.White, Color.FromArgb(176, 176, 176), accent, Color.Black)
            : new UiColors(false, Color.FromArgb(243, 243, 243), Color.White, Color.FromArgb(234, 234, 234),
                Color.FromArgb(204, 204, 204), Color.FromArgb(27, 27, 27), Color.FromArgb(96, 96, 96), accent, Color.White);
    }
}

/// <summary>An on/off switch. A real checkbox underneath, so keyboard and screen readers work as usual.</summary>
internal sealed class ToggleSwitch : CheckBox
{
    private readonly UiColors _colors;

    public ToggleSwitch(UiColors colors)
    {
        _colors = colors;
        AutoSize = false;
        Cursor = Cursors.Hand;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float s = DeviceDpi / 96f;
        g.Clear(_colors.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var track = new RectangleF(3 * s, (Height - 20 * s) / 2, 40 * s, 20 * s);
        using var path = Glyphs.RoundedRect(track, 10 * s);
        Color edge = Enabled ? _colors.Dim : _colors.Border;
        if (Checked)
        {
            using var fill = new SolidBrush(Enabled ? _colors.Accent : _colors.Border);
            g.FillPath(fill, path);
        }
        else
        {
            using var pen = new Pen(edge, s);
            g.DrawPath(pen, path);
        }
        float knob = 12 * s;
        float x = Checked ? track.Right - knob - 4 * s : track.Left + 4 * s;
        using var dot = new SolidBrush(!Checked ? edge : Enabled ? _colors.OnAccent : _colors.Card);
        g.FillEllipse(dot, x, track.Top + 4 * s, knob, knob);
        SettingsPainting.Focus(g, this, _colors, track, 12 * s);
    }
}

/// <param name="Select">What a click does; null for a heading above the choices that follow.</param>
internal sealed record Choice(string Text, bool Selected, Action? Select);

/// <summary>A plain button in the window's colours.</summary>
internal sealed class ActionButton : Button
{
    private readonly UiColors _colors;

    public ActionButton(UiColors colors)
    {
        _colors = colors;
        Cursor = Cursors.Hand;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float s = DeviceDpi / 96f;
        g.Clear(_colors.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(3 * s, 3 * s, Width - 6 * s, Height - 6 * s);
        bool hovering = ClientRectangle.Contains(PointToClient(Cursor.Position));
        SettingsPainting.Box(g, rect, 4 * s, hovering ? _colors.CardHover : _colors.Window, _colors.Border, s);
        TextRenderer.DrawText(g, Text, Font, Rectangle.Round(rect), _colors.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        SettingsPainting.Focus(g, this, _colors, rect, 5 * s);
    }
}

/// <summary>Shows the current choice, or several; a click lists all of them.</summary>
internal sealed class ChoiceButton : Button
{
    private readonly UiColors _colors;
    private readonly Func<IReadOnlyList<Choice>> _choices;
    private readonly bool _several;
    private ContextMenuStrip? _list;
    private long _closedAt;

    /// <param name="several">More than one can be chosen, so the list stays open after a click.</param>
    public ChoiceButton(UiColors colors, Func<IReadOnlyList<Choice>> choices, bool several = false)
    {
        _colors = colors;
        _choices = choices;
        _several = several;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.ComboBox;
        UpdateText();
    }

    public void UpdateText()
    {
        var selected = _choices().Where(c => c.Selected).Select(c => c.Text);
        Text = _several ? string.Join(", ", selected) : selected.FirstOrDefault() ?? "";
        Invalidate();
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Down) PerformClick();
        base.OnKeyDown(e);
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        if (Environment.TickCount64 - _closedAt < 200) return; // this very click closed the open list
        _list?.Dispose();
        _list = new ContextMenuStrip { Font = Font, Renderer = new ListRenderer(_colors), MinimumSize = new Size(Width, 0) };
        foreach (var choice in _choices())
        {
            // "&" would underline the next letter.
            var item = new ToolStripMenuItem(choice.Text.Replace("&", "&&")) { Checked = choice.Selected, ForeColor = _colors.Text, Enabled = choice.Select is not null };
            item.Click += (_, _) =>
            {
                choice.Select?.Invoke();
                if (_several) UpdateChecks();
            };
            item.Tag = choice.Text;
            _list.Items.Add(item);
        }
        if (_several)
        {
            _list.Closing += (_, args) => args.Cancel = args.CloseReason == ToolStripDropDownCloseReason.ItemClicked;
        }
        _list.Closed += (_, _) => _closedAt = Environment.TickCount64;
        _list.Show(this, new Point(0, Height));
    }

    /// <summary>Ticks what is chosen now in the open list.</summary>
    private void UpdateChecks()
    {
        var selected = _choices().Where(c => c.Selected).Select(c => c.Text).ToHashSet();
        foreach (var item in _list!.Items.OfType<ToolStripMenuItem>()) item.Checked = selected.Contains((string)item.Tag!);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float s = DeviceDpi / 96f;
        g.Clear(_colors.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(3 * s, 3 * s, Width - 6 * s, Height - 6 * s);
        SettingsPainting.Box(g, rect, 4 * s, Hovering && Enabled ? _colors.CardHover : _colors.Window, _colors.Border, s);
        Color ink = Enabled ? _colors.Text : _colors.Border;
        var text = Rectangle.Round(RectangleF.FromLTRB(rect.Left + 8 * s, rect.Top, rect.Right - 24 * s, rect.Bottom));
        TextRenderer.DrawText(g, Text, Font, text, ink,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        using var pen = new Pen(ink, 1.3f * s);
        float x = rect.Right - 14 * s, y = rect.Top + rect.Height / 2;
        g.DrawLines(pen, [new PointF(x - 4 * s, y - 2 * s), new PointF(x, y + 2 * s), new PointF(x + 4 * s, y - 2 * s)]);
        SettingsPainting.Focus(g, this, _colors, rect, 5 * s);
    }

    private bool Hovering => Enabled && ClientRectangle.Contains(PointToClient(Cursor.Position));

    protected override void Dispose(bool disposing)
    {
        if (disposing) _list?.Dispose();
        base.Dispose(disposing);
    }

    private sealed class ListRenderer(UiColors colors) : ToolStripProfessionalRenderer(new ListColors(colors))
    {
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            // Windows' grey for disabled items is hard to read on a dark list.
            if (e.Item.Enabled) base.OnRenderItemText(e);
            else TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, colors.Dim, e.TextFormat);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var g = e.Graphics;
            var r = e.ImageRectangle;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(colors.Accent, Math.Max(1.5f, r.Width / 9f));
            g.DrawLines(pen,
            [
                new PointF(r.Left + r.Width * 0.2f, r.Top + r.Height * 0.52f),
                new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.74f),
                new PointF(r.Left + r.Width * 0.82f, r.Top + r.Height * 0.28f),
            ]);
        }
    }

    private sealed class ListColors(UiColors colors) : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => colors.Card;
        public override Color ImageMarginGradientBegin => colors.Card;
        public override Color ImageMarginGradientMiddle => colors.Card;
        public override Color ImageMarginGradientEnd => colors.Card;
        public override Color MenuBorder => colors.Border;
        public override Color MenuItemBorder => colors.CardHover;
        public override Color MenuItemSelected => colors.CardHover;
        public override Color MenuItemSelectedGradientBegin => colors.CardHover;
        public override Color MenuItemSelectedGradientEnd => colors.CardHover;
    }
}

/// <summary>A page name at the left of the window, or a color theme: one of a group is always selected.</summary>
internal sealed class TileButton : RadioButton
{
    private readonly UiColors _colors;
    private readonly Func<Palette>? _palette;
    private bool _hovering;

    /// <param name="palette">The colours to show above the name; null for a plain page name.</param>
    public TileButton(UiColors colors, string text, Func<Palette>? palette = null)
    {
        _colors = colors;
        _palette = palette;
        Text = text;
        AutoSize = false;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hovering = true;
        base.OnMouseEnter(e);
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hovering = false;
        base.OnMouseLeave(e);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float s = DeviceDpi / 96f;
        g.Clear(Parent?.BackColor ?? _colors.Window);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(2 * s, 2 * s, Width - 4 * s, Height - 4 * s);
        Color ink = Enabled ? _colors.Text : _colors.Border;
        if (_palette is null)
        {
            if (Checked || _hovering) SettingsPainting.Box(g, rect, 5 * s, Checked ? _colors.CardHover : _colors.Card, null, s);
            if (Checked)
            {
                using var accent = new SolidBrush(_colors.Accent);
                using var bar = Glyphs.RoundedRect(new RectangleF(rect.Left, rect.Top + rect.Height / 2 - 8 * s, 3 * s, 16 * s), 1.5f * s);
                g.FillPath(accent, bar);
            }
            var text = Rectangle.Round(RectangleF.FromLTRB(rect.Left + 12 * s, rect.Top, rect.Right, rect.Bottom));
            TextRenderer.DrawText(g, Text, Font, text, ink, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
        else
        {
            SettingsPainting.Box(g, rect, 5 * s, _hovering && Enabled ? _colors.CardHover : _colors.Window,
                Checked && Enabled ? _colors.Accent : _colors.Border, Checked && Enabled ? 2 * s : s);
            var p = _palette();
            var strip = new RectangleF(rect.Left + 8 * s, rect.Top + 8 * s, rect.Width - 16 * s, 16 * s);
            var around = strip;
            around.Inflate(1, 1); // the gradient would start over right at the edge
            using var blend = new LinearGradientBrush(around, p.Low, p.High, LinearGradientMode.Horizontal)
            {
                InterpolationColors = new ColorBlend
                {
                    Colors = new[] { p.Low, p.Mid, p.High }.Select(c => Color.FromArgb(Enabled ? 255 : 70, c)).ToArray(),
                    Positions = [0f, 0.5f, 1f],
                },
            };
            using var path = Glyphs.RoundedRect(strip, 3 * s);
            g.FillPath(blend, path);
            var text = Rectangle.Round(RectangleF.FromLTRB(rect.Left, strip.Bottom + 2 * s, rect.Right, rect.Bottom - 2 * s));
            TextRenderer.DrawText(g, Text, Font, text, ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
        SettingsPainting.Focus(g, this, _colors, rect, 6 * s);
    }
}

/// <summary>One of your own theme colours; a click opens the Windows colour picker.</summary>
internal sealed class ColorButton(UiColors colors, Func<Color> get, Action<Color> set) : Button
{
    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        using var dialog = new ColorDialog { Color = get(), FullOpen = true };
        if (dialog.ShowDialog(FindForm()) == DialogResult.OK) set(dialog.Color);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float s = DeviceDpi / 96f;
        g.Clear(colors.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(3 * s, 3 * s, Width - 6 * s, Height - 6 * s);
        SettingsPainting.Box(g, rect, 4 * s, Enabled ? get() : Color.FromArgb(70, get()), colors.Border, s);
        SettingsPainting.Focus(g, this, colors, rect, 5 * s);
    }
}

/// <summary>A rounded card with a name, an explanation and room for a control at the right.</summary>
internal sealed class SettingCard : Panel
{
    private readonly UiColors _colors;
    private readonly string _name;
    private string? _hint;
    private readonly Font _hintFont;
    private readonly float _textHeight;

    /// <param name="textHeight">Height of the part with the text, when something else goes below it.</param>
    public SettingCard(UiColors colors, string name, string? hint, Font hintFont, float textHeight)
    {
        _colors = colors;
        _name = name;
        _hint = hint;
        _hintFont = hintFont;
        _textHeight = textHeight;
        BackColor = colors.Card;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? Hint
    {
        get => _hint;
        set
        {
            if (value == _hint) return;
            _hint = value;
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float s = DeviceDpi / 96f;
        g.Clear(_colors.Window);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        SettingsPainting.Box(g, new RectangleF(0, 0, Width, Height), 6 * s, _colors.Card, null, s);

        const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
        int left = (int)(14 * s);
        int width = Width - left - (int)(8 * s);
        int nameHeight = Font.Height, hintHeight = _hint is null ? 0 : _hintFont.Height;
        int y = (int)((_textHeight - nameHeight - hintHeight) / 2);
        TextRenderer.DrawText(g, _name, Font, new Rectangle(left, y, width, nameHeight), Enabled ? _colors.Text : _colors.Dim, flags);
        if (_hint is not null)
        {
            TextRenderer.DrawText(g, _hint, _hintFont, new Rectangle(left, y + nameHeight, width, hintHeight), _colors.Dim, flags);
        }
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Invalidate(true);
    }
}

/// <summary>A number to choose, which it says at the right. Works with the mouse and the arrow keys.</summary>
internal sealed class NumberSlider : Control
{
    private readonly UiColors _colors;
    private readonly int _minimum, _maximum, _step;
    private readonly Func<int, string> _describe;
    private int _value;

    /// <param name="describe">The number with its unit.</param>
    public NumberSlider(UiColors colors, int minimum, int maximum, int step, Func<int, string> describe)
    {
        _colors = colors;
        (_minimum, _maximum, _step, _describe) = (minimum, maximum, step, describe);
        _value = maximum;
        AccessibleDescription = describe(maximum);
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.Slider;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
            | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
        TabStop = true;
    }

    public event Action? ValueChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => _value;
        set
        {
            value = Math.Clamp(value, _minimum, _maximum);
            if (value == _value) return;
            _value = value;
            AccessibleDescription = _describe(value);
            Invalidate();
            ValueChanged?.Invoke();
        }
    }

    private RectangleF Track
    {
        get
        {
            float s = DeviceDpi / 96f;
            return new RectangleF(12 * s, Height / 2f - 2 * s, Width - (12 + 58) * s, 4 * s);
        }
    }

    private void MoveTo(int x)
    {
        var track = Track;
        float value = _minimum + (x - track.Left) / track.Width * (_maximum - _minimum);
        Value = (int)MathF.Round(value / _step) * _step;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Focus();
        MoveTo(e.X);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (e.Button == MouseButtons.Left) MoveTo(e.X);
    }

    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.KeyCode)
        {
            case Keys.Left or Keys.Down: Value -= _step; break;
            case Keys.Right or Keys.Up: Value += _step; break;
            case Keys.Home: Value = _minimum; break;
            case Keys.End: Value = _maximum; break;
        }
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float s = DeviceDpi / 96f;
        g.Clear(_colors.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var track = Track;
        float x = track.Left + track.Width * (_value - _minimum) / (_maximum - _minimum);
        SettingsPainting.Box(g, track, 2 * s, _colors.Border, null, s);
        if (x > track.Left) SettingsPainting.Box(g, RectangleF.FromLTRB(track.Left, track.Top, x, track.Bottom), 2 * s, _colors.Accent, null, s);
        float knob = 8 * s;
        var circle = new RectangleF(x - knob, Height / 2f - knob, 2 * knob, 2 * knob);
        using (var ring = new SolidBrush(_colors.CardHover)) g.FillEllipse(ring, circle);
        circle.Inflate(-3 * s, -3 * s);
        using (var dot = new SolidBrush(_colors.Accent)) g.FillEllipse(dot, circle);
        var text = Rectangle.Round(RectangleF.FromLTRB(track.Right + 10 * s, 0, Width - 4 * s, Height));
        TextRenderer.DrawText(g, _describe(_value), Font, text, _colors.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPadding);
        SettingsPainting.Focus(g, this, _colors, new RectangleF(2 * s, 4 * s, Width - 4 * s, Height - 8 * s), 5 * s);
    }
}

/// <summary>Shows how loud the sound is that the visualizer hears right now.</summary>
internal sealed class LevelBar : Control
{
    private const float FloorDb = -50f;

    private readonly UiColors _colors;
    private readonly Func<float> _loudness;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 45 };
    private float _level;

    /// <param name="loudness">Loudest sample just now, 0..1.</param>
    public LevelBar(UiColors colors, Func<float> loudness)
    {
        _colors = colors;
        _loudness = loudness;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        SetStyle(ControlStyles.Selectable, false);
        AccessibleRole = AccessibleRole.ProgressBar;
        _timer.Tick += (_, _) => Advance();
        _timer.Start();
    }

    /// <summary>Raised many times a second while the bar can be seen.</summary>
    public event Action? Updated;

    private void Advance()
    {
        if (!Visible) return;
        Updated?.Invoke();
        float db = 20f * MathF.Log10(_loudness() + 1e-9f);
        float level = Math.Max(Math.Clamp(1 - db / FloorDb, 0f, 1f), _level - 0.06f);
        if (level == _level) return;
        _level = level;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_colors.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        SettingsPainting.Box(g, new RectangleF(0, 0, Width, Height), Height / 2f, _colors.Border, null, 1);
        if (_level > 0) SettingsPainting.Box(g, new RectangleF(0, 0, Math.Max(Height, Width * _level), Height), Height / 2f, _colors.Accent, null, 1);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}

internal static partial class SettingsPainting
{
    public static void Box(Graphics g, RectangleF rect, float radius, Color fill, Color? border, float line)
    {
        using var path = Glyphs.RoundedRect(rect, radius);
        using var brush = new SolidBrush(fill);
        g.FillPath(brush, path);
        if (border is not Color color) return;
        using var pen = new Pen(color, line);
        g.DrawPath(pen, path);
    }

    /// <summary>Marks the control that the keyboard works on; Windows only asks for that once Tab was used.</summary>
    public static void Focus(Graphics g, Control control, UiColors colors, RectangleF rect, float radius)
    {
        if (!control.Focused || !ShowsFocus(control)) return;
        rect.Inflate(1.5f, 1.5f);
        using var path = Glyphs.RoundedRect(rect, radius);
        using var pen = new Pen(colors.Text, 1.5f);
        g.DrawPath(pen, path);
    }

    private static bool ShowsFocus(Control control) => (SendMessage(control.Handle, WM_QUERYUISTATE, 0, 0) & UISF_HIDEFOCUS) == 0;

    /// <summary>Gives the scroll bar and title bar their dark look.</summary>
    public static void Darken(Control control) => _ = SetWindowTheme(control.Handle, "DarkMode_Explorer", null);

    private const int WM_QUERYUISTATE = 0x0129;
    private const int UISF_HIDEFOCUS = 1;

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(IntPtr hWnd, int msg, nint wParam, nint lParam);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hWnd, string? app, string? idList);
}
