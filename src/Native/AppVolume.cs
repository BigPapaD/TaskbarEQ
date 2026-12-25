using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace TaskbarEQ.Native;

/// <summary>
/// Volume of single apps: the same sliders as in Windows' volume mixer. Finding an app's sound takes a moment, so what was
/// found is kept while the wheel turns. Call from a background thread, one call at a time.
/// </summary>
internal sealed class AppVolume : IDisposable
{
    private const float Step = 0.05f;
    private const long KeepMs = 3000; // an app may open another sound or move to another output

    private readonly List<MMDevice> _devices = [];
    private readonly List<AudioSessionControl> _sessions = [];
    private string? _foundFor;
    private long _usedAt;

    /// <summary>Makes one app louder or softer, on whichever output it plays.</summary>
    /// <param name="appId">The app as Windows' media controls name it.</param>
    /// <param name="notches">Of the mouse wheel; negative is softer.</param>
    /// <returns>The new level, or null when the app has no sound open.</returns>
    public float? Change(string appId, int notches)
    {
        bool known = _foundFor == appId && Environment.TickCount64 - _usedAt < KeepMs;
        try
        {
            if (known && Apply(notches) is float quick) return quick;
        }
        catch (Exception)
        {
            // The app closed its sound meanwhile: look again.
        }
        try
        {
            Find(appId);
            return Apply(notches);
        }
        catch (Exception ex)
        {
            Log.Write($"App volume failed: {ex.Message}");
            Dispose();
            return null;
        }
    }

    private float? Apply(int notches)
    {
        var open = _sessions.Where(s => s.State != AudioSessionState.AudioSessionStateExpired).ToList();
        // An app can leave silent sessions behind; the one that plays counts.
        var playing = open.Where(s => s.State == AudioSessionState.AudioSessionStateActive).ToList();
        var targets = playing.Count > 0 ? playing : open;
        if (targets.Count == 0) return null;

        float level = Math.Clamp(targets.Max(s => s.SimpleAudioVolume.Volume) + notches * Step, 0f, 1f);
        level = MathF.Round(level * 100) / 100;
        foreach (var session in targets)
        {
            var volume = session.SimpleAudioVolume;
            if (notches > 0 && volume.Mute) volume.Mute = false;
            volume.Volume = level;
        }
        _usedAt = Environment.TickCount64;
        return level;
    }

    private void Find(string appId)
    {
        Dispose();
        using var enumerator = new MMDeviceEnumerator();
        // Not just the default output: with Voicemeeter and the like, apps are often sent to another one.
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            _devices.Add(device);
            try
            {
                var found = device.AudioSessionManager.Sessions;
                for (int i = 0; i < found.Count; i++)
                {
                    var session = found[i];
                    if (Belongs(session, appId)) _sessions.Add(session); else session.Dispose();
                }
            }
            catch (Exception)
            {
                // This device went away; the app may be on another.
            }
        }
        _foundFor = appId;
    }

    /// <summary>Lets go of what was found.</summary>
    public void Dispose()
    {
        foreach (var session in _sessions) session.Dispose();
        foreach (var device in _devices) device.Dispose();
        _sessions.Clear();
        _devices.Clear();
        _foundFor = null;
    }

    private static bool Belongs(AudioSessionControl session, string appId)
    {
        try
        {
            if (session.State == AudioSessionState.AudioSessionStateExpired) return false;
            uint id = session.GetProcessID;
            if (id == 0) return false; // Windows' own sounds
            using var process = Process.GetProcessById((int)id);
            return IsPackage(id, appId) || AppNames.Matches(appId, process.ProcessName);
        }
        catch (Exception)
        {
            return false; // it just closed
        }
    }

    /// <summary>Store apps: compares "Publisher.App_hash" of the process with "Publisher.App_hash!App".</summary>
    private static bool IsPackage(uint processId, string appId)
    {
        int bang = appId.IndexOf('!');
        if (bang <= 0) return false;
        IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (process == IntPtr.Zero) return false;
        try
        {
            var name = new char[256];
            uint length = (uint)name.Length;
            return GetPackageFamilyName(process, ref length, name) == 0
                && appId.AsSpan(0, bang).Equals(name.AsSpan(0, (int)length - 1), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetPackageFamilyName(IntPtr process, ref uint length, [Out] char[] name);
}
