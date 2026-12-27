using System.IO;
using TaskbarEQ.Native;

namespace TaskbarEQ;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(initiallyOwned: true, @"Local\TaskbarEQ.SingleInstance", out bool isFirstInstance);
        if (!isFirstInstance)
        {
            // Already running: open its menu instead, which also works when the taskbar has no room for the player.
            NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
            NativeMethods.PostMessage(NativeMethods.HWND_BROADCAST, TrayApp.WM_ShowMenu, IntPtr.Zero, IntPtr.Zero);
            return;
        }

        // Errors outside the player's own thread, such as while listening. The first kind ends the app.
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"Crashed: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => Log.Write($"Unhandled in the background: {e.Exception}");

        // Tells which version was running when a crash is looked into.
        Log.Write($"TaskbarEQ {typeof(Program).Assembly.GetName().Version?.ToString(3)} started");

        ApplicationConfiguration.Initialize();
        // There is no window to show an error dialog in; log instead of popping up WinForms' crash dialog.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Write($"Unhandled: {e.Exception}");
        DeleteOldSignIns();
        Autostart.FollowMove();
        Application.Run(new TrayApp());
    }

    /// <summary>Version 1.7 could sign in to Spotify and Tidal; nothing uses those sign-ins any more.</summary>
    private static void DeleteOldSignIns()
    {
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TaskbarEQ");
        foreach (string name in new[] { "Spotify.token", "Tidal.token" })
        {
            try
            {
                File.Delete(Path.Combine(folder, name));
            }
            catch (Exception)
            {
                // Not there, or in use: the next start tries again.
            }
        }
    }
}
