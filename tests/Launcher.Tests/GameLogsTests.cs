using Anomaly.Launcher.Services;

namespace Anomaly.Launcher.Tests;

public sealed class GameLogsTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("anomaly-launcher-test-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    string Log(string name, string text, DateTime ended)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        File.SetLastWriteTime(path, ended);
        return path;
    }

    [Fact]
    public void RunsAreListedNewestFirstByWhenTheyEnded()
    {
        // A rotated log is named after the following run, so its name is a run too late.
        Log("godot2026-12-11T09.54.45.log", "a", new DateTime(2026, 12, 10, 22, 37, 0));
        Log("godot.log", "c", new DateTime(2026, 12, 11, 10, 10, 0));
        Log("godot2026-12-11T09.58.55.log", "b", new DateTime(2026, 12, 11, 9, 54, 0));
        Log("other.txt", "not a log", DateTime.Now);

        Assert.Equal(["godot.log", "godot2026-12-11T09.58.55.log", "godot2026-12-11T09.54.45.log"], GameLogs.List(_dir).Select(log => Path.GetFileName(log.Path)));
        Assert.Empty(GameLogs.List(Path.Combine(_dir, "missing")));
        Assert.Equal("AnomalyStation-log-2026-12-11-1010.log", GameLogs.ShareName(GameLogs.List(_dir)[0]));
    }

    [Fact]
    public void ALongLogShowsItsEndFromAWholeLineAndCopiesWhole()
    {
        string path = Log("godot.log", string.Concat(Enumerable.Range(0, 1000).Select(i => $"line {i}\n")), DateTime.Now);
        (string text, bool cut) = GameLogs.Tail(path, 100);
        Assert.True(cut);
        Assert.StartsWith("line ", text);
        Assert.EndsWith("line 999\n", text);
        Assert.Equal((File.ReadAllText(path), false), GameLogs.Tail(path, 1 << 20));
    }

    [Fact]
    public void TheHomeFolderIsHiddenInTheSharedCopyInEitherSlash()
    {
        string path = Log("godot.log", @"loaded C:\Users\alice\AppData\x and C:/Users/alice/AppData/y, not C:\Users\alicea", DateTime.Now);
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) // the game is still writing it
            Assert.Equal(@"loaded ~\AppData\x and ~/AppData/y, not ~a", GameLogs.Shareable(path, @"C:\Users\alice"));
    }
}
