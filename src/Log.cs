using System.IO;

namespace TaskbarEQ;

/// <summary>Tiny diagnostic log in %LocalAppData%\TaskbarEQ\log.txt (kept small).</summary>
internal static class Log
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TaskbarEQ", "log.txt");

    private const long RepeatMs = 10 * 60 * 1000;

    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, long> Written = []; // when each message was last written

    /// <summary>Adds a line. The same message over and over, from something that keeps being retried, is written once in ten minutes.</summary>
    public static void Write(string message)
    {
        lock (Gate)
        {
            long now = Environment.TickCount64;
            if (Written.TryGetValue(message, out long at) && now - at < RepeatMs) return;
            if (Written.Count >= 100) Written.Clear();
            Written[message] = now;
            Append(message);
        }
    }

    private static void Append(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 256 * 1024) File.Delete(FilePath);
            File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch (Exception)
        {
            // Logging must never break the app.
        }
    }
}
