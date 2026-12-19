using System.Text;

namespace Anomaly.Launcher.Services;

/// <summary>One run's log of the game client. Godot writes <c>godot.log</c> for the current or last run and renames it with a time stamp when the next run starts.</summary>
public sealed record LogFile(string Path, DateTime Ended, long Size);

/// <summary>The game client's logs, for the player to read and send to the developers.</summary>
public static class GameLogs
{
    /// <summary>
    /// The client's log folder: <c>logs/</c> in Godot's user folder for the game (project.godot names it AnomalyStation), which is in
    /// %APPDATA% on Windows, ~/.local/share on Linux and ~/Library/Application Support on macOS.
    /// </summary>
    public static string Folder => Path.Combine(
        Environment.GetFolderPath(OperatingSystem.IsWindows() ? Environment.SpecialFolder.ApplicationData : Environment.SpecialFolder.LocalApplicationData),
        "AnomalyStation", "logs");

    /// <summary>The logs in <paramref name="folder"/>, newest first. A rotated file's name holds the time of the next run, so its last write time dates it.</summary>
    public static List<LogFile> List(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles("godot*.log")
                .Select(file => new LogFile(file.FullName, file.LastWriteTime, file.Length))
                .OrderByDescending(log => log.Ended).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The end of the log, at most <paramref name="maxBytes"/>, starting at a whole line; <c>Cut</c> is set when the beginning was dropped.</summary>
    public static (string Text, bool Cut) Tail(string path, int maxBytes)
    {
        using FileStream stream = Open(path);
        bool cut = stream.Length > maxBytes;
        if (cut)
            stream.Seek(-maxBytes, SeekOrigin.End);
        string text = new StreamReader(stream, Encoding.UTF8).ReadToEnd();
        if (cut && text.IndexOf('\n') is var line and >= 0)
            text = text[(line + 1)..];
        return (text, cut);
    }

    /// <summary>The whole log as sent to a developer, with the home folder (it contains the account name) replaced by <c>~</c>.</summary>
    public static string Shareable(string path, string home)
    {
        using FileStream stream = Open(path);
        string text = new StreamReader(stream, Encoding.UTF8).ReadToEnd();
        if (home.Length > 1)
            foreach (string form in new[] { home, home.Replace('\\', '/'), home.Replace('/', '\\') }.Distinct())
                text = text.Replace(form, "~", OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        return text;
    }

    /// <summary>The file name a log is sent under; it says what the log is and when it ran.</summary>
    public static string ShareName(LogFile log) => $"AnomalyStation-log-{log.Ended:yyyy-MM-dd-HHmm}.log";

    // The game may still be writing it.
    static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
}
