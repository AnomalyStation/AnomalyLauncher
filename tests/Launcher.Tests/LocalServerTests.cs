using System.Diagnostics;
using Anomaly.Contracts;
using Anomaly.Launcher.Services;

namespace Anomaly.Launcher.Tests;

/// <summary>Hosted server lifecycle: start, ready, stop through the console, and failure.</summary>
public sealed class LocalServerTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("anomaly-launcher-test-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    static readonly HostRun Run = new("1.28.0", 7790, "metastation_tall", "Alice", "version-1.28.0",
        new ClientDownload("https://example.org/c.zip", new string('a', 64), 1, "Game.exe"), JoinWhenReady: false);

    /// <summary>A fake server: prints the real one's output, waits for a console line, then exits with <paramref name="code"/>.</summary>
    public static ProcessStartInfo FakeServer(bool ready, int code, bool waits = true)
    {
        string lines = ready ? "booting the world" + Sep + "joins open at tick 12 (the Master initialized; the lobby)" : "loading the station";
        string wait = waits ? (OperatingSystem.IsWindows() ? "& set /p line=" : "; read line") : "";
        return OperatingSystem.IsWindows() // no space before &: cmd's echo would print it
            ? new ProcessStartInfo("cmd.exe", $"/c echo {lines.Replace(Sep, "& echo ")}{wait}& exit {code}")
            : new ProcessStartInfo("/bin/sh", ["-c", $"echo '{lines.Replace(Sep, "'; echo '")}'{wait}; exit {code}"]);
    }

    const string Sep = "\u0001";

    [Fact]
    public async Task ItIsReadyAtTheServersLineAndStopsCleanlyOnQuit()
    {
        var server = new LocalServer(_dir);
        var states = new System.Collections.Concurrent.ConcurrentQueue<HostState>();
        server.Changed += () => states.Enqueue(server.State);
        server.Start(FakeServer(ready: true, code: 0), Run);
        Assert.True(server.IsRunning);
        await Until(() => server.State == HostState.Ready);
        Assert.Contains(server.Lines(), line => line.StartsWith("joins open"));
        Assert.Throws<InvalidOperationException>(() => server.Start(FakeServer(true, 0), Run)); // only one at a time

        await server.Stop();
        await Until(() => states.Contains(HostState.Stopped)); // the state is set before Changed is raised
        Assert.Equal(0, server.ExitCode);
        // Stopping lasts until the server has saved and exited, which can take a minute.
        Assert.Equal([HostState.Starting, HostState.Ready, HostState.Stopping, HostState.Stopped], states);
        Assert.Contains("joins open", File.ReadAllText(server.LogPath!)); // the log stays on disk
    }

    [Fact]
    public async Task AServerThatEndsByItselfWithAnErrorHasFailed()
    {
        var server = new LocalServer(_dir);
        server.Start(FakeServer(ready: false, code: 3, waits: false), Run);
        await Until(() => server.State == HostState.Failed);
        Assert.Equal(3, server.ExitCode);
        Assert.Equal(["loading the station"], server.Lines());
    }

    [Fact]
    public void AVersionWithoutTheMapIsNotStarted()
    {
        string home = Path.Combine(_dir, "server", "current", "server-win-x64");
        Directory.CreateDirectory(Path.Combine(home, "maps", "map_jsons"));
        File.WriteAllText(Path.Combine(home, "maps", "map_jsons", "metastation.json"), "{}");
        var download = new ClientDownload("https://example.org/s.zip", new string('b', 64), 1, "server-win-x64/run-server.cmd");
        var server = new LocalServer(_dir);
        var e = Assert.Throws<LauncherException>(() => server.Start(Path.Combine(_dir, "server"), download, new ClientBuild("1.28.0", new()), Run));
        Assert.Equal("host_no_map", e.Code);
        Assert.False(server.IsRunning);
    }

    [Fact]
    public void TheServerKeepsItsDataInTheLaunchersFolderAndAnswersTheLaunchers()
    {
        List<string> args = LocalServer.Arguments(Run, _dir, "client-build.json");
        Assert.Equal(["--port", "7790", "--map", "metastation_tall", "--status", "--client-build", "client-build.json"], args[..7]);
        foreach (string kept in new[] { "--database", "--player-saves", "--npc-saves", "--persistence-saves", "--bug-reports" })
            Assert.StartsWith(Path.Combine(_dir, "data"), args[args.IndexOf(kept) + 1]);
        Assert.True(LocalServer.IsReadyLine("joins open at tick 40 (the Master initialized; no lobby: the round is in progress)"));
        Assert.False(LocalServer.IsReadyLine("status tick=40 joins=open"));
    }

    [Theory]
    [InlineData("192.168.0.104", true)]
    [InlineData("10.0.0.5", true)]
    [InlineData("172.20.1.2", true)]
    [InlineData("172.32.1.2", false)]
    [InlineData("26.151.205.209", false)] // Radmin VPN
    [InlineData("25.1.2.3", false)] // Hamachi
    [InlineData("8.8.8.8", false)]
    public void OnlyALocalNetworksAddressIsOffered(string address, bool local) =>
        Assert.Equal(local, LocalServer.IsLocalNetwork(System.Net.IPAddress.Parse(address)));

    [Fact]
    public void ABusyPortIsSeen()
    {
        using var taken = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0));
        int port = ((System.Net.IPEndPoint)taken.Client.LocalEndPoint!).Port;
        Assert.False(LocalServer.PortFree(port));
    }

    static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 1000 && !done(); i++)
            await Task.Delay(10);
        Assert.True(done(), "the server did not get there in time");
    }
}
