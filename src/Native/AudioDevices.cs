using NAudio.CoreAudioApi;

namespace TaskbarEQ.Native;

/// <summary>Something the visualizer can listen to: an output (what it plays) or an input (what it records).</summary>
internal sealed record AudioDevice(string Id, string Name, bool IsInput);

/// <summary>The connected sound devices.</summary>
internal static class AudioDevices
{
    private const int CacheMs = 2000; // the settings window asks again after every change

    private static volatile IReadOnlyList<AudioDevice>? s_devices;
    private static long s_listedAt = -CacheMs;
    private static int s_listing;

    /// <summary>
    /// The connected devices as last seen, outputs first; null before the first look. Never waits: an old list is
    /// brought up to date in the background, for the next time.
    /// </summary>
    public static IReadOnlyList<AudioDevice>? List()
    {
        if (Environment.TickCount64 - Interlocked.Read(ref s_listedAt) >= CacheMs && Interlocked.Exchange(ref s_listing, 1) == 0)
        {
            Task.Run(() =>
            {
                s_devices = Look();
                Interlocked.Exchange(ref s_listedAt, Environment.TickCount64);
                Volatile.Write(ref s_listing, 0);
            });
        }
        return s_devices;
    }

    private static IReadOnlyList<AudioDevice> Look()
    {
        var devices = new List<AudioDevice>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var flow in new[] { DataFlow.Render, DataFlow.Capture })
            {
                foreach (var device in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
                {
                    using (device)
                    {
                        devices.Add(new AudioDevice(device.ID, device.FriendlyName, flow == DataFlow.Capture));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Listing the sound devices failed: {ex.Message}");
        }
        return devices.OrderBy(d => d.IsInput).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// The device with this id, or the default output if there is no id or that device isn't connected.
    /// Throws when there is no output at all.
    /// </summary>
    public static MMDevice Open(MMDeviceEnumerator enumerator, string? id)
    {
        if (id is not null)
        {
            try
            {
                var device = enumerator.GetDevice(id);
                if (device.State == DeviceState.Active) return device;
                device.Dispose();
            }
            catch (Exception)
            {
                // Its driver was removed.
            }
        }
        return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
    }
}
