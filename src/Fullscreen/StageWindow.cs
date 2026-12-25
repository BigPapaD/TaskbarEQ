using System.Runtime.InteropServices;
using TaskbarEQ.Native;

namespace TaskbarEQ.Fullscreen;

/// <summary>
/// The fullscreen visualizer's window on one monitor, above the taskbar. The mouse pointer only shows while the menu is open.
/// </summary>
internal sealed class StageWindow : NativeWindow
{
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_TOPMOST = 0x8, CS_OWNDC = 0x20, DWMWA_CLOAK = 13, IDC_ARROW = 32512;
    private const int WM_CLOSE = 0x10, WM_ERASEBKGND = 0x14, WM_SETCURSOR = 0x20, WM_DISPLAYCHANGE = 0x7E;
    private const int WM_GETDLGCODE = 0x87, DLGC_WANTALLKEYS = 0x4;
    private const int WM_KEYDOWN = 0x100, WM_CHAR = 0x102;
    private const int WM_MOUSEMOVE = 0x200, WM_LBUTTONUP = 0x202, WM_RBUTTONDOWN = 0x204, WM_MOUSEWHEEL = 0x20A, WM_CAPTURECHANGED = 0x215;
    private static readonly IntPtr HWND_TOPMOST = -1;
    private readonly Rectangle _bounds;

    public StageWindow(Rectangle bounds)
    {
        _bounds = bounds;
        CreateHandle(new CreateParams
        {
            Caption = "TaskbarEQ",
            ClassStyle = CS_OWNDC,
            Style = WS_POPUP,
            ExStyle = WS_EX_TOPMOST | NativeMethods.WS_EX_TOOLWINDOW,
            X = bounds.X, Y = bounds.Y, Width = bounds.Width, Height = bounds.Height,
        });
    }

    public Size Size => _bounds.Size;
    public long ClickedAt { get; private set; }
    public bool DisplayChanged { get; private set; }

    /// <summary>A right-click or the M key asks for the menu.</summary>
    public event Action? MenuRequested;

    /// <summary>The menu while it is open, here or on another display: it gets the keyboard.</summary>
    public PresetMenu? Menu { get; set; }

    /// <summary>Whether the menu is open here, so that it gets the mouse too.</summary>
    public bool TakesMouse { get; set; }

    /// <summary>Opens it, but keeps it off the screen until <see cref="Uncover"/>: a new OpenGL window can be black for a moment.</summary>
    public void Show()
    {
        Cloak(true);
        NativeMethods.SetWindowPos(Handle, HWND_TOPMOST, _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height, NativeMethods.SWP_SHOWWINDOW);
    }

    public void Uncover() => Cloak(false);

    private void Cloak(bool on)
    {
        int value = on ? 1 : 0;
        _ = DwmSetWindowAttribute(Handle, DWMWA_CLOAK, ref value, sizeof(int));
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_ERASEBKGND:
                m.Result = 1;
                return;
            case WM_SETCURSOR:
                _ = SetCursor(Menu is null ? IntPtr.Zero : LoadCursor(IntPtr.Zero, IDC_ARROW));
                m.Result = 1;
                return;
            case NativeMethods.WM_LBUTTONDOWN:
                if (Menu is null) ClickedAt = Environment.TickCount64;
                else if (TakesMouse)
                {
                    NativeMethods.SetCapture(Handle); // the scroll bar is easy to slip off
                    Menu.MouseDown(Place(m.LParam));
                }
                else Menu.KeyDown(Keys.Escape);
                return;
            case WM_LBUTTONUP:
                NativeMethods.ReleaseCapture();
                return;
            case WM_CAPTURECHANGED:
                Menu?.MouseUp();
                return;
            case WM_RBUTTONDOWN:
                MenuRequested?.Invoke();
                return;
            case WM_MOUSEMOVE:
                if (TakesMouse) Menu?.MouseMove(Place(m.LParam));
                return;
            case WM_MOUSEWHEEL:
                Menu?.Wheel((short)(m.WParam.ToInt64() >> 16));
                return;
            case WM_GETDLGCODE:
                m.Result = DLGC_WANTALLKEYS; // otherwise Windows Forms treats this as a dialog and keeps the arrows, Enter and Esc
                return;
            case WM_KEYDOWN when Menu is not null:
                Menu.KeyDown((Keys)m.WParam.ToInt64());
                return;
            case WM_CHAR:
                char letter = (char)m.WParam.ToInt64();
                if (Menu is not null) Menu.Type(letter);
                else if (letter is 'm' or 'M') MenuRequested?.Invoke();
                return;
            case WM_DISPLAYCHANGE or WM_CLOSE:
                DisplayChanged = true;
                return;
        }
        base.WndProc(ref m);
    }

    private static Point Place(IntPtr packed) => new((short)packed.ToInt64(), (short)(packed.ToInt64() >> 16));

    [DllImport("user32.dll")]
    private static extern IntPtr SetCursor(IntPtr cursor);

    [DllImport("user32.dll", EntryPoint = "LoadCursorW")]
    private static extern IntPtr LoadCursor(IntPtr module, IntPtr name);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
