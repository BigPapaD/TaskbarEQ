using System.IO;
using Microsoft.Win32;

namespace TaskbarEQ;

/// <summary>Starting with Windows, through the current user's Run key.</summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    // Where Windows notes what was switched off in Task Manager or its settings. The Run key stays as it is then.
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ValueName = "TaskbarEQ";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            if (key?.GetValue(ValueName) is not string) return false;
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
            return !IsSwitchedOff(approved?.GetValue(ValueName));
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            key.SetValue(ValueName, CommandFor(Environment.ProcessPath!));
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
            approved?.DeleteValue(ValueName, throwOnMissingValue: false); // without a note it is on
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }

    /// <summary>Points Windows to this copy when the one it would start has been moved or deleted.</summary>
    public static void FollowMove()
    {
        try
        {
            if (Environment.ProcessPath is not string exe) return;
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(ValueName) is not string command || !IsOutdated(command, exe, File.Exists)) return;
            key.SetValue(ValueName, CommandFor(exe));
            Log.Write("The app was moved; Windows now starts it from its new place");
        }
        catch (Exception ex)
        {
            Log.Write($"Could not check the start with Windows: {ex.Message}");
        }
    }

    /// <summary>
    /// True when the command starts another file than <paramref name="exe"/> and that file is gone. While it is still
    /// there, that copy is the one the user chose, and this may be a test build.
    /// </summary>
    internal static bool IsOutdated(string command, string exe, Func<string, bool> exists)
    {
        string registered = command.Trim().Trim('"');
        return !registered.Equals(exe, StringComparison.OrdinalIgnoreCase) && !exists(registered);
    }

    /// <summary>Whether Windows' note says that it doesn't start this app: the first byte is odd then.</summary>
    internal static bool IsSwitchedOff(object? note) => note is byte[] { Length: > 0 } bytes && (bytes[0] & 1) != 0;

    private static string CommandFor(string exe) => $"\"{exe}\"";
}
