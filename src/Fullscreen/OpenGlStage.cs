using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace TaskbarEQ.Fullscreen;

/// <summary>
/// OpenGL for the fullscreen visualizer: one picture that projectM draws to, shown in every window. It begins and ends
/// as the desktop that was there before. All calls must come from the thread that made it.
/// </summary>
internal sealed unsafe class OpenGlStage : IDisposable
{
    /// <summary>One window.</summary>
    private sealed class Output
    {
        public IntPtr Window, Device;
        public Size Size;
        public uint Desktop, Hint, Overlay; // 0: there is no overlay
        public RectangleF HintArea, OverlayArea;
    }

    private const float MaxFramesPerSecond = 90; // many presets move by the frame, so more would make them race

    private readonly List<Output> _outputs = [];
    private readonly IntPtr _context;
    private readonly uint _program, _vertices, _framebuffer;
    private readonly int _areaAt, _hintAreaAt, _amountsAt;
    private uint _picture;

    /// <param name="window">The first window, whose monitor sets the pace. It must have a device context of its own (CS_OWNDC).</param>
    public OpenGlStage(IntPtr window, Size size, Bitmap desktop, Bitmap hint, RectangleF hintArea)
    {
        IntPtr first = IntPtr.Zero;
        try
        {
            IntPtr device = OpenDevice(window);
            first = wglCreateContext(device); // only to ask for a newer one
            if (first == IntPtr.Zero || !wglMakeCurrent(device, first)) throw new NotSupportedException("OpenGL doesn't start");
            var create = (delegate* unmanaged<IntPtr, IntPtr, int*, IntPtr>)Find("wglCreateContextAttribsARB");
            int* version = stackalloc int[] { WGL_CONTEXT_MAJOR_VERSION, 3, WGL_CONTEXT_MINOR_VERSION, 3, WGL_CONTEXT_PROFILE_MASK, 1, 0 };
            _context = create(device, IntPtr.Zero, version);
            if (_context == IntPtr.Zero || !wglMakeCurrent(device, _context)) throw new NotSupportedException("There is no OpenGL 3.3");

            _program = BuildProgram();
            fixed (uint* id = &_vertices) Gl.GenVertexArrays(1, id);
            fixed (uint* id = &_framebuffer) Gl.GenFramebuffers(1, id);
            _areaAt = Uniform("area");
            _hintAreaAt = Uniform("hintArea");
            _amountsAt = Uniform("amounts");
            Add(window, device, size, desktop, hint, hintArea);

            int rate = GetDeviceCaps(device, VREFRESH);
            if (rate < 24) rate = 60; // 0 and 1 mean "the usual"
            _interval = Math.Max(1, (int)MathF.Ceiling(rate / MaxFramesPerSecond));
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            if (first != IntPtr.Zero) wglDeleteContext(first);
        }
    }

    private readonly int _interval; // monitor refreshes per frame

    /// <summary>Whether the processor does the drawing.</summary>
    public bool IsSoftware => Marshal.PtrToStringAnsi(glGetString(GL_RENDERER)) is string name
        && (name.Contains("llvmpipe", StringComparison.OrdinalIgnoreCase) || name.Contains("software", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase));

    public string Description => $"{Marshal.PtrToStringAnsi(glGetString(GL_RENDERER))}, OpenGL {Marshal.PtrToStringAnsi(glGetString(GL_VERSION))}";

    /// <summary>The OpenGL framebuffer to draw to.</summary>
    public uint Framebuffer => _framebuffer;

    public Size PictureSize { get; private set; }

    /// <summary>Another window with the same picture.</summary>
    public void Add(IntPtr window, Size size, Bitmap desktop, Bitmap hint, RectangleF hintArea) =>
        Add(window, OpenDevice(window), size, desktop, hint, hintArea);

    private void Add(IntPtr window, IntPtr device, Size size, Bitmap desktop, Bitmap hint, RectangleF hintArea)
    {
        MakeCurrent(device);
        // Only the first window waits for its monitor, or the monitors would wait for each other.
        var swapInterval = (delegate* unmanaged<int, int>)wglGetProcAddress("wglSwapIntervalEXT");
        if (swapInterval != null) _ = swapInterval(_outputs.Count == 0 ? _interval : 0);
        _outputs.Add(new Output { Window = window, Device = device, Size = size, Desktop = Upload(desktop), Hint = Upload(hint), HintArea = hintArea });
    }

    /// <summary>Changes the resolution of the picture; it is black until something is drawn.</summary>
    public void Resize(Size size)
    {
        MakeCurrent(_outputs[0].Device);
        PictureSize = size;
        if (_picture != 0) Delete(ref _picture);
        _picture = NewTexture();
        glTexImage2D(GL_TEXTURE_2D, 0, GL_RGBA8, size.Width, size.Height, 0, GL_BGRA, GL_UNSIGNED_BYTE, null);
        Gl.BindFramebuffer(GL_FRAMEBUFFER, _framebuffer);
        Gl.FramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, _picture, 0);
        glClearColor(0, 0, 0, 1);
        glClear(GL_COLOR_BUFFER_BIT);
    }

    /// <summary>Puts a picture on top of one of the windows, instead of the one before.</summary>
    /// <param name="index">Which window, in the order they were added.</param>
    /// <param name="area">Where, as a part of the window.</param>
    public void SetOverlay(int index, Bitmap? picture, RectangleF area)
    {
        var o = _outputs[index];
        MakeCurrent(o.Device);
        if (o.Overlay != 0) Delete(ref o.Overlay);
        if (picture is not null) o.Overlay = Upload(picture);
        o.OverlayArea = area;
    }

    /// <summary>Call before drawing to <see cref="Framebuffer"/>.</summary>
    public void Begin() => MakeCurrent(_outputs[0].Device);

    /// <summary>Shows the picture in all windows and waits for the first one's monitor.</summary>
    /// <param name="visible">0 is the desktop as it was, 1 the picture.</param>
    /// <param name="hint">How visible the hint is.</param>
    public void Show(float visible, float hint)
    {
        for (int i = _outputs.Count - 1; i >= 0; i--)
        {
            var o = _outputs[i];
            MakeCurrent(o.Device);
            // projectM leaves all sorts of things switched on.
            Gl.BindFramebuffer(GL_FRAMEBUFFER, 0);
            glViewport(0, 0, o.Size.Width, o.Size.Height);
            glDisable(GL_BLEND);
            glDisable(GL_DEPTH_TEST);
            glDisable(GL_CULL_FACE);
            glDisable(GL_SCISSOR_TEST);
            glColorMask(1, 1, 1, 1);
            Gl.UseProgram(_program);
            Gl.BindVertexArray(_vertices);
            Bind(0, _picture);
            Bind(1, o.Desktop);
            Bind(2, o.Overlay != 0 ? o.Overlay : o.Hint); // one on top is enough
            var top = o.Overlay != 0 ? o.OverlayArea : o.HintArea;

            // Fills the window; what sticks out on another shape of monitor is cut off on both sides.
            float window = o.Size.Width / (float)o.Size.Height, picture = PictureSize.Width / (float)PictureSize.Height;
            float width = Math.Min(1, window / picture), height = Math.Min(1, picture / window);
            Gl.Uniform4f(_areaAt, (1 - width) / 2, (1 - height) / 2, width, height);
            Gl.Uniform4f(_hintAreaAt, top.X, top.Y, top.Width, top.Height);
            Gl.Uniform4f(_amountsAt, visible, o.Overlay != 0 ? visible : hint, 0, 0);
            glDrawArrays(GL_TRIANGLES, 0, 3);
            SwapBuffers(o.Device);
        }
    }

    public void Dispose()
    {
        if (_context == IntPtr.Zero) return;
        wglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
        wglDeleteContext(_context); // and everything in it
    }

    private static void Bind(uint unit, uint texture)
    {
        Gl.ActiveTexture(GL_TEXTURE0 + unit);
        Gl.BindSampler(unit, 0);
        glBindTexture(GL_TEXTURE_2D, texture);
    }

    private void MakeCurrent(IntPtr device)
    {
        if (!wglMakeCurrent(device, _context)) throw new InvalidOperationException("OpenGL can't draw in a window");
    }

    private static IntPtr OpenDevice(IntPtr window)
    {
        IntPtr device = GetDC(window);
        var format = new PIXELFORMATDESCRIPTOR
        {
            Size = (ushort)sizeof(PIXELFORMATDESCRIPTOR), Version = 1,
            Flags = PFD_DRAW_TO_WINDOW | PFD_SUPPORT_OPENGL | PFD_DOUBLEBUFFER, ColorBits = 24,
        };
        int index = ChoosePixelFormat(device, format);
        if (index == 0 || !SetPixelFormat(device, index, format)) throw new NotSupportedException("OpenGL can't draw in a window");
        return device;
    }

    private static uint NewTexture()
    {
        uint texture;
        glGenTextures(1, &texture);
        Gl.ActiveTexture(GL_TEXTURE0);
        glBindTexture(GL_TEXTURE_2D, texture);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);
        return texture;
    }

    private static uint Upload(Bitmap bitmap)
    {
        uint texture = NewTexture();
        var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            // The first row is the top one here, which OpenGL calls the bottom; the shader reads it that way round.
            glTexImage2D(GL_TEXTURE_2D, 0, GL_RGBA8, data.Width, data.Height, 0, GL_BGRA, GL_UNSIGNED_BYTE, (void*)data.Scan0);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
        return texture;
    }

    private static void Delete(ref uint texture)
    {
        fixed (uint* id = &texture) glDeleteTextures(1, id);
        texture = 0;
    }

    private const string VertexShader = """
        #version 330 core
        out vec2 place; // from the top left
        void main()
        {
            place = vec2(gl_VertexID == 1 ? 2.0 : 0.0, gl_VertexID == 2 ? 2.0 : 0.0);
            gl_Position = vec4(place.x * 2.0 - 1.0, 1.0 - place.y * 2.0, 0.0, 1.0);
        }
        """;

    private const string PixelShader = """
        #version 330 core
        uniform sampler2D picture, desktop, hint;
        uniform vec4 area, hintArea, amounts;
        in vec2 place;
        out vec4 color;
        void main()
        {
            vec3 now = texture(picture, area.xy + vec2(place.x, 1.0 - place.y) * area.zw).rgb;
            now = mix(texture(desktop, place).rgb, now, amounts.x);
            vec2 at = (place - hintArea.xy) / hintArea.zw;
            if (at == clamp(at, 0.0, 1.0))
            {
                vec4 label = texture(hint, at) * amounts.y;
                now = now * (1.0 - label.a) + label.rgb;
            }
            color = vec4(now, 1.0);
        }
        """;

    private static uint BuildProgram()
    {
        uint program = Gl.CreateProgram();
        foreach (var (kind, source) in new[] { (GL_VERTEX_SHADER, VertexShader), (GL_FRAGMENT_SHADER, PixelShader) })
        {
            uint shader = Gl.CreateShader(kind);
            IntPtr text = Marshal.StringToCoTaskMemUTF8(source);
            Gl.ShaderSource(shader, 1, &text, null);
            Marshal.FreeCoTaskMem(text);
            Gl.CompileShader(shader);
            Gl.AttachShader(program, shader);
            Gl.DeleteShader(shader); // goes with the program
        }
        Gl.LinkProgram(program);
        int linked;
        Gl.GetProgramiv(program, GL_LINK_STATUS, &linked);
        if (linked == 0) throw new InvalidOperationException("The graphics driver doesn't accept the shader");
        Gl.UseProgram(program);
        string[] textures = ["picture", "desktop", "hint"];
        for (int i = 0; i < textures.Length; i++) Gl.Uniform1i(Uniform(program, textures[i]), i);
        return program;
    }

    private int Uniform(string name) => Uniform(_program, name);

    private static int Uniform(uint program, string name)
    {
        IntPtr text = Marshal.StringToCoTaskMemUTF8(name);
        int at = Gl.GetUniformLocation(program, text);
        Marshal.FreeCoTaskMem(text);
        return at;
    }

    private static IntPtr Find(string name)
    {
        IntPtr function = wglGetProcAddress(name);
        return function is 0 or 1 or 2 or 3 or -1 ? throw new NotSupportedException($"This OpenGL has no {name}") : function;
    }

    /// <summary>What newer versions added; they can only be looked up while there is a context.</summary>
    private static class Gl
    {
        public static readonly delegate* unmanaged<int, uint*, void> GenVertexArrays = (delegate* unmanaged<int, uint*, void>)Find("glGenVertexArrays");
        public static readonly delegate* unmanaged<uint, void> BindVertexArray = (delegate* unmanaged<uint, void>)Find("glBindVertexArray");
        public static readonly delegate* unmanaged<int, uint*, void> GenFramebuffers = (delegate* unmanaged<int, uint*, void>)Find("glGenFramebuffers");
        public static readonly delegate* unmanaged<uint, uint, void> BindFramebuffer = (delegate* unmanaged<uint, uint, void>)Find("glBindFramebuffer");
        public static readonly delegate* unmanaged<uint, uint, uint, uint, int, void> FramebufferTexture2D =
            (delegate* unmanaged<uint, uint, uint, uint, int, void>)Find("glFramebufferTexture2D");
        public static readonly delegate* unmanaged<uint, void> ActiveTexture = (delegate* unmanaged<uint, void>)Find("glActiveTexture");
        public static readonly delegate* unmanaged<uint, uint, void> BindSampler = (delegate* unmanaged<uint, uint, void>)Find("glBindSampler");
        public static readonly delegate* unmanaged<uint, uint> CreateShader = (delegate* unmanaged<uint, uint>)Find("glCreateShader");
        public static readonly delegate* unmanaged<uint, int, IntPtr*, int*, void> ShaderSource =
            (delegate* unmanaged<uint, int, IntPtr*, int*, void>)Find("glShaderSource");
        public static readonly delegate* unmanaged<uint, void> CompileShader = (delegate* unmanaged<uint, void>)Find("glCompileShader");
        public static readonly delegate* unmanaged<uint, void> DeleteShader = (delegate* unmanaged<uint, void>)Find("glDeleteShader");
        public static readonly delegate* unmanaged<uint> CreateProgram = (delegate* unmanaged<uint>)Find("glCreateProgram");
        public static readonly delegate* unmanaged<uint, uint, void> AttachShader = (delegate* unmanaged<uint, uint, void>)Find("glAttachShader");
        public static readonly delegate* unmanaged<uint, void> LinkProgram = (delegate* unmanaged<uint, void>)Find("glLinkProgram");
        public static readonly delegate* unmanaged<uint, uint, int*, void> GetProgramiv = (delegate* unmanaged<uint, uint, int*, void>)Find("glGetProgramiv");
        public static readonly delegate* unmanaged<uint, void> UseProgram = (delegate* unmanaged<uint, void>)Find("glUseProgram");
        public static readonly delegate* unmanaged<uint, IntPtr, int> GetUniformLocation = (delegate* unmanaged<uint, IntPtr, int>)Find("glGetUniformLocation");
        public static readonly delegate* unmanaged<int, int, void> Uniform1i = (delegate* unmanaged<int, int, void>)Find("glUniform1i");
        public static readonly delegate* unmanaged<int, float, float, float, float, void> Uniform4f =
            (delegate* unmanaged<int, float, float, float, float, void>)Find("glUniform4f");
    }

    private const int WGL_CONTEXT_MAJOR_VERSION = 0x2091, WGL_CONTEXT_MINOR_VERSION = 0x2092, WGL_CONTEXT_PROFILE_MASK = 0x9126;
    private const uint PFD_DOUBLEBUFFER = 0x1, PFD_DRAW_TO_WINDOW = 0x4, PFD_SUPPORT_OPENGL = 0x20;
    private const int VREFRESH = 116;
    private const uint GL_TRIANGLES = 0x4, GL_COLOR_BUFFER_BIT = 0x4000, GL_RENDERER = 0x1F01, GL_VERSION = 0x1F02;
    private const uint GL_CULL_FACE = 0xB44, GL_DEPTH_TEST = 0xB71, GL_BLEND = 0xBE2, GL_SCISSOR_TEST = 0xC11;
    private const uint GL_TEXTURE_2D = 0xDE1, GL_UNSIGNED_BYTE = 0x1401, GL_BGRA = 0x80E1, GL_TEXTURE0 = 0x84C0;
    private const uint GL_TEXTURE_MAG_FILTER = 0x2800, GL_TEXTURE_MIN_FILTER = 0x2801, GL_TEXTURE_WRAP_S = 0x2802, GL_TEXTURE_WRAP_T = 0x2803;
    private const int GL_LINEAR = 0x2601, GL_CLAMP_TO_EDGE = 0x812F, GL_RGBA8 = 0x8058;
    private const uint GL_FRAMEBUFFER = 0x8D40, GL_COLOR_ATTACHMENT0 = 0x8CE0;
    private const uint GL_FRAGMENT_SHADER = 0x8B30, GL_VERTEX_SHADER = 0x8B31, GL_LINK_STATUS = 0x8B82;

    [StructLayout(LayoutKind.Sequential)]
    private struct PIXELFORMATDESCRIPTOR
    {
        public ushort Size, Version;
        public uint Flags;
        public byte PixelType, ColorBits, RedBits, RedShift, GreenBits, GreenShift, BlueBits, BlueShift, AlphaBits, AlphaShift;
        public byte AccumBits, AccumRedBits, AccumGreenBits, AccumBlueBits, AccumAlphaBits, DepthBits, StencilBits, AuxBuffers, LayerType, Reserved;
        public uint LayerMask, VisibleMask, DamageMask;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(IntPtr device, int index);
    [DllImport("gdi32.dll")] private static extern int ChoosePixelFormat(IntPtr device, in PIXELFORMATDESCRIPTOR format);
    [DllImport("gdi32.dll")] private static extern bool SetPixelFormat(IntPtr device, int index, in PIXELFORMATDESCRIPTOR format);
    [DllImport("gdi32.dll")] private static extern bool SwapBuffers(IntPtr device);
    [DllImport("opengl32.dll")] private static extern IntPtr wglCreateContext(IntPtr device);
    [DllImport("opengl32.dll")] private static extern bool wglDeleteContext(IntPtr context);
    [DllImport("opengl32.dll")] private static extern bool wglMakeCurrent(IntPtr device, IntPtr context);
    [DllImport("opengl32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr wglGetProcAddress(string name);
    [DllImport("opengl32.dll")] private static extern IntPtr glGetString(uint name);
    [DllImport("opengl32.dll")] private static extern void glViewport(int x, int y, int width, int height);
    [DllImport("opengl32.dll")] private static extern void glClearColor(float red, float green, float blue, float alpha);
    [DllImport("opengl32.dll")] private static extern void glClear(uint buffers);
    [DllImport("opengl32.dll")] private static extern void glColorMask(byte red, byte green, byte blue, byte alpha);
    [DllImport("opengl32.dll")] private static extern void glDisable(uint what);
    [DllImport("opengl32.dll")] private static extern void glDrawArrays(uint shape, int first, int count);
    [DllImport("opengl32.dll")] private static extern void glGenTextures(int count, uint* textures);
    [DllImport("opengl32.dll")] private static extern void glDeleteTextures(int count, uint* textures);
    [DllImport("opengl32.dll")] private static extern void glBindTexture(uint kind, uint texture);
    [DllImport("opengl32.dll")] private static extern void glTexParameteri(uint kind, uint name, int value);
    [DllImport("opengl32.dll")] private static extern void glTexImage2D(uint kind, int level, int inside, int width, int height, int border,
        uint format, uint type, void* pixels);
}
