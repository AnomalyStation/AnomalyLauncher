using System.IO.Compression;
using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Anomaly.Contracts;
using Anomaly.Launcher.Services;

namespace Anomaly.Launcher.Tests;

sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop) => Task.FromResult(respond(request));
}

public sealed class InstallerTests : IDisposable
{
    const string Address = "play.example.org:7777";

    readonly string _dir = Directory.CreateTempSubdirectory("anomaly-launcher-test-").FullName;
    readonly Dictionary<string, byte[]> _files = new();
    readonly ClientInstaller _installer;

    public InstallerTests() => _installer = new ClientInstaller(
        new HttpClient(new StubHandler(request => _files.TryGetValue(request.RequestUri!.AbsoluteUri, out byte[]? body)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
            : new HttpResponseMessage(HttpStatusCode.NotFound))),
        _dir, null);

    public void Dispose() => Directory.Delete(_dir, true);

    static byte[] Zip(params (string Name, string Text)[] entries)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
            foreach ((string name, string text) in entries)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }
        return memory.ToArray();
    }

    /// <summary>Publishes a zip at a URL and returns the matching download entry.</summary>
    ClientDownload Publish(string url, byte[] zip, string executable = "game/client.exe")
    {
        _files[url] = zip;
        return new ClientDownload(url, Convert.ToHexString(SHA256.HashData(zip)), zip.Length, executable);
    }

    string Current(string file) => Path.Combine(_installer.FolderOf(Address), "current", file);

    async Task<string> Refused(ClientDownload download) => (await Assert.ThrowsAsync<LauncherException>(() => _installer.Install(Address, download))).Code;

    [Fact]
    public async Task AClientIsInstalledPerServerAndReplacedByItsNextBuild()
    {
        ClientDownload first = Publish("https://cdn.example.org/1.zip", Zip(("game/client.exe", "v1"), ("game/old.txt", "only in v1")));
        Assert.False(_installer.IsInstalled(Address, first));
        var progress = new List<double>();
        await _installer.Install(Address, first, new SynchronousProgress(progress.Add));
        Assert.True(_installer.IsInstalled(Address, first));
        Assert.Equal("v1", File.ReadAllText(Current("game/client.exe")));
        Assert.Contains(1.0, progress);
        Assert.Equal(-1, progress[^1]);

        // Each server gets its own client folder.
        Assert.False(_installer.IsInstalled("other.example.org:7777", first));
        Assert.NotEqual(_installer.FolderOf(Address), _installer.FolderOf("other.example.org:7777"));
        string odd = _installer.FolderOf("..\\../X:1"); // any address maps to one plain folder inside the clients folder
        Assert.Equal(_dir, Path.GetDirectoryName(odd));
        Assert.Matches("^[a-z0-9._-]+$", Path.GetFileName(odd));

        ClientDownload second = Publish("https://cdn.example.org/2.zip", Zip(("game/client.exe", "v2")));
        Assert.False(_installer.IsInstalled(Address, second));
        await _installer.Install(Address, second);
        Assert.True(_installer.IsInstalled(Address, second));
        Assert.False(_installer.IsInstalled(Address, first));
        Assert.Equal("v2", File.ReadAllText(Current("game/client.exe")));
        Assert.False(File.Exists(Current("game/old.txt")), "the earlier build is replaced, not merged into");
        Assert.Equal(["current", "installed.txt"], Directory.GetFileSystemEntries(_installer.FolderOf(Address)).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task AVersionWithoutAMapEditorSaysSo()
    {
        ClientDownload game = Publish("https://cdn.example.org/noeditor.zip", Zip(("game/client.exe", "v1")));
        await _installer.Install(Address, game, null);
        Assert.Equal("no_editor", Assert.Throws<LauncherException>(() => _installer.StartEditor(Address, game)).Code);
    }

    [Fact]
    public async Task ADownloadThatIsNotWhatWasPromisedIsNotInstalled()
    {
        ClientDownload good = Publish("https://cdn.example.org/good.zip", Zip(("game/client.exe", "good")));
        await _installer.Install(Address, good);

        byte[] other = Zip(("game/client.exe", "tampered"));
        _files["https://cdn.example.org/bad.zip"] = other;
        Assert.Equal("hash_mismatch", await Refused(good with { Url = "https://cdn.example.org/bad.zip", Size = other.Length }));
        Assert.Equal("hash_mismatch", await Refused(good with { Size = good.Size - 1 })); // longer than declared
        Assert.Equal("download_failed", await Refused(good with { Url = "https://cdn.example.org/missing.zip" }));
        Assert.Equal("bad_build", await Refused(good with { Url = "file:///C:/Windows/notepad.exe" }));
        Assert.Equal("bad_build", await Refused(good with { Executable = "..\\..\\outside.exe" }));
        Assert.Equal("bad_build", await Refused(Publish("https://cdn.example.org/noexe.zip", Zip(("game/readme.txt", "no program")))));
        Assert.Equal("bad_build", await Refused(Publish("https://cdn.example.org/notzip.zip", "not a zip"u8.ToArray())));

        // The installed build is untouched.
        Assert.True(_installer.IsInstalled(Address, good));
        Assert.Equal("good", File.ReadAllText(Current("game/client.exe")));
    }

    [Fact]
    public async Task AZipCannotWriteOutsideItsFolder()
    {
        ClientDownload slip = Publish("https://cdn.example.org/slip.zip", Zip(("game/client.exe", "x"), ("../../escaped.txt", "out")));
        await Assert.ThrowsAnyAsync<Exception>(() => _installer.Install(Address, slip));
        Assert.False(_installer.IsInstalled(Address, slip));
        Assert.Empty(Directory.GetFiles(_dir, "escaped.txt", SearchOption.AllDirectories));
        Assert.False(File.Exists(Path.Combine(_dir, "..", "escaped.txt")));
    }

    [Fact]
    public async Task TheMacOSClientInstallsWithItsProgramInsideItsBundle()
    {
        // The macOS zip layout: an .app bundle with spaces in folder names and the executable deep inside.
        const string program = "macos/SpaceStation3D.app/Contents/MacOS/SpaceStation3D";
        ClientDownload mac = Publish("https://cdn.example.org/mac.zip",
            Zip((program, "game"), ("macos/Anomaly Editor.app/Contents/MacOS/AnomalyEditor", "editor"), ("macos/maps/metastation.ss3dmap", "map")), program);
        await _installer.Install(Address, mac);
        Assert.True(_installer.IsInstalled(Address, mac));
        Assert.Equal("game", File.ReadAllText(Current(program)));
        Assert.True(File.Exists(Current("macos/maps/metastation.ss3dmap")));
    }

    [Fact]
    public void OnlyABuildSignedByTheProjectsKeyIsOfficial()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256), stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var installer = new ClientInstaller(new HttpClient(), _dir, key.ExportSubjectPublicKeyInfoPem());
        string platform = ClientInstaller.Platform ?? "";
        string hash = new string('a', 64);
        var unsigned = new ClientDownload("https://cdn.example.org/x.zip", hash, 10, BuildSignature.OfficialExecutable(BuildSignature.Client, platform)!);
        ClientBuild Build(ClientDownload download) => new("1.2.3", new() { [platform] = download });

        ClientDownload signed = unsigned with { Signature = BuildSignature.Sign(key, "1.2.3", platform, hash) };
        Assert.True(installer.IsOfficial(Build(signed), signed));
        Assert.False(installer.IsOfficial(Build(unsigned), unsigned));
        Assert.False(installer.IsOfficial(Build(signed), signed with { Sha256 = new string('b', 64) })); // signature of another zip
        Assert.False(installer.IsOfficial(new ClientBuild("9.9.9", new()), signed)); // signature of another version
        Assert.False(installer.IsOfficial(Build(signed), signed with { Executable = "game/other-program.exe" })); // another file in the signed zip
        ClientDownload forged = unsigned with { Signature = BuildSignature.Sign(stranger, "1.2.3", platform, hash) };
        Assert.False(installer.IsOfficial(Build(forged), forged));
        Assert.False(installer.IsOfficial(Build(signed), signed with { Signature = "not base64!" }));
        Assert.False(_installer.IsOfficial(Build(signed), signed), "with no key configured nothing is official");
    }

    [Theory]
    [InlineData("win-x64", "server-win-x64/run-server.cmd")]
    [InlineData("linux-x64", "server-linux-x64/run-server.sh")]
    [InlineData("osx-arm64", "server-osx-arm64/run-server.sh")]
    public void ASignedServerIsOfficialOnEachSystemItIsPublishedFor(string platform, string executable)
    {
        // Same layout as the game's tools/publish-server.sh writes.
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string hash = new string('a', 64);
        var server = new ClientDownload("https://cdn.example.org/server.zip", hash, 10, executable,
            BuildSignature.Sign(key, "1.2.3", platform, hash, BuildSignature.Server));
        Assert.True(BuildSignature.IsOfficial(key.ExportSubjectPublicKeyInfoPem(), "1.2.3", platform, server, BuildSignature.Server));
        Assert.False(BuildSignature.IsOfficial(key.ExportSubjectPublicKeyInfoPem(), "1.2.3", platform, server), "a server's signature is not a client's");
    }

    [Fact]
    public async Task TheGameStartsWithTheServerTheNameAndTheTokenInItsEnvironment()
    {
        // A script stands in for the game and records its arguments.
        bool windows = OperatingSystem.IsWindows();
        string executable = windows ? "game/client.cmd" : "game/client.sh";
        string script = windows
            ? "@echo %* > started.txt\r\n@echo %ANOMALY_GAME_TOKEN% >> started.txt\r\n"
            : "#!/bin/sh\necho \"$@\" > started.txt\necho \"$ANOMALY_GAME_TOKEN\" >> started.txt\n";
        ClientDownload download = Publish("https://cdn.example.org/script.zip", Zip((executable, script)), executable);
        await _installer.Install(Address, download);

        using var game = _installer.Launch(Address, download, "alice", "the-token");
        await game.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token);
        string[] started = File.ReadAllLines(Current("game/started.txt")).Select(line => line.Trim()).ToArray();
        Assert.Equal(["-- --connect=play.example.org:7777 --name=alice", "the-token"], started);
    }

    [Fact]
    public void BothLanguagesHaveEveryTextTheScreensUse()
    {
        Dictionary<string, string> english = Loc.Load("en"), russian = Loc.Load("ru");
        Assert.Equal(english.Keys.Order(), russian.Keys.Order());
        foreach ((string key, string text) in english)
            Assert.Equal(Regex.Matches(text, @"\{\d\}").Count, Regex.Matches(russian[key], @"\{\d\}").Count);

        string source = Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "src", "Launcher");
        var used = Directory.EnumerateFiles(source, "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".axaml") || file.EndsWith(".cs")).Where(file => !file.Contains("obj") && !file.Contains("bin"))
            .SelectMany(file => Regex.Matches(File.ReadAllText(file), @"\{l:T (\w+)\}|Loc\.(?:Get|Format)\(""(\w+)""").Select(m => m.Groups[1].Value + m.Groups[2].Value))
            .Distinct().ToList();
        Assert.NotEmpty(used);
        Assert.DoesNotContain(used, key => !english.ContainsKey(key));
    }

    static string ThisFile([CallerFilePath] string path = "") => path;

    sealed class SynchronousProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
