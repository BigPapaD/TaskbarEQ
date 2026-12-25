using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace TaskbarEQ.Fullscreen;

/// <summary>
/// projectM, which plays MilkDrop presets with OpenGL (https://github.com/projectM-visualizer/projectm).
/// Everything here needs the thread's OpenGL context.
/// </summary>
internal sealed class ProjectM : IDisposable
{
    private const string Library = "libprojectM-4.dll";
    private readonly IntPtr _handle;
    private readonly SwitchFailed _onFailed; // kept, because projectM holds on to it
    private string? _failure;

    static ProjectM() => NativeLibrary.SetDllImportResolver(typeof(ProjectM).Assembly, FindLibrary);

    /// <summary>
    /// A library beside the exe comes before the one packed inside it, so that everyone can use their own build of projectM,
    /// as its license (LGPL) wants.
    /// </summary>
    private static IntPtr FindLibrary(string name, Assembly assembly, DllImportSearchPath? path)
    {
        if (name != Library) return IntPtr.Zero;
        string own = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? "", Library);
        return File.Exists(own) ? NativeLibrary.Load(own) : IntPtr.Zero; // zero: the usual way
    }

    /// <summary>Unpacks and loads the library ahead of time.</summary>
    public static void Load() => projectm_get_version_components(out _, out _, out _);

    /// <param name="texturePath">Where the pictures are that presets use, folders inside it included.</param>
    public ProjectM(Size size, string texturePath)
    {
        _handle = projectm_create();
        if (_handle == IntPtr.Zero) throw new InvalidOperationException("projectM could not start");
        _onFailed = (_, message, _) => _failure = Marshal.PtrToStringUTF8(message) ?? "";
        projectm_set_preset_switch_failed_event_callback(_handle, _onFailed, IntPtr.Zero);
        projectm_set_preset_locked(_handle, true); // PresetPlaylist decides
        projectm_set_hard_cut_enabled(_handle, false);
        IntPtr path = Marshal.StringToCoTaskMemUTF8(texturePath);
        projectm_set_texture_search_paths(_handle, in path, 1);
        Marshal.FreeCoTaskMem(path);
        Resize(size);
    }

    public void Resize(Size size) => projectm_set_window_size(_handle, (nuint)size.Width, (nuint)size.Height);

    /// <param name="preset">The text of a .milk file.</param>
    /// <param name="blendSeconds">How long the change takes; 0 for at once.</param>
    /// <returns>What is wrong with the preset, or null if it is on now.</returns>
    public string? Show(byte[] preset, double blendSeconds)
    {
        _failure = null;
        projectm_set_soft_cut_duration(_handle, blendSeconds);
        projectm_load_preset_data(_handle, [.. preset, 0], blendSeconds > 0);
        return _failure;
    }

    /// <param name="stereo">New sound, left and right in turns, -1..1.</param>
    public unsafe void Hear(ReadOnlySpan<float> stereo)
    {
        fixed (float* samples = stereo) projectm_pcm_add_float(_handle, samples, (uint)stereo.Length / 2, 2);
    }

    /// <param name="time">Seconds since the start, in the time of the presets.</param>
    /// <param name="framebuffer">The OpenGL framebuffer to draw to.</param>
    public void Draw(double time, int framesPerSecond, uint framebuffer)
    {
        projectm_set_frame_time(_handle, time);
        projectm_set_fps(_handle, framesPerSecond);
        projectm_opengl_render_frame_fbo(_handle, framebuffer);
    }

    public void Dispose() => projectm_destroy(_handle);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SwitchFailed(IntPtr file, IntPtr message, IntPtr data);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void projectm_get_version_components(out int major, out int minor, out int patch);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr projectm_create();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void projectm_destroy(IntPtr instance);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void projectm_set_preset_switch_failed_event_callback(IntPtr instance, SwitchFailed callback, IntPtr data);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void projectm_set_preset_locked(IntPtr instance, [MarshalAs(UnmanagedType.I1)] bool locked);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void projectm_set_hard_cut_enabled(IntPtr instance, [MarshalAs(UnmanagedType.I1)] bool enabled);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void projectm_set_soft_cut_duration(IntPtr instance, double seconds);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void projectm_set_texture_search_paths(IntPtr instance, in IntPtr paths, nuint count);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void projectm_set_window_size(IntPtr instance, nuint width, nuint height);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void projectm_load_preset_data(IntPtr instance, byte[] data, [MarshalAs(UnmanagedType.I1)] bool smooth);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern unsafe void projectm_pcm_add_float(IntPtr instance, float* samples, uint count, int channels);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void projectm_set_frame_time(IntPtr instance, double seconds);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void projectm_set_fps(IntPtr instance, int framesPerSecond);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void projectm_opengl_render_frame_fbo(IntPtr instance, uint framebuffer);
}
