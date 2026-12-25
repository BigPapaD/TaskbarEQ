using System.IO;
using Microsoft.Win32;

namespace TaskbarEQ;

/// <summary>Starting with Windows, through the current user's Run key.</summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "TaskbarEQ";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            key.SetValue(ValueName, CommandFor(Environment.ProcessPath!));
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

    private static string CommandFor(string exe) => $"\"{exe}\"";
}
