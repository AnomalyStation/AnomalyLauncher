using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Anomaly.Contracts;
using Anomaly.Launcher.Services;

namespace Anomaly.Launcher.Tests;

public sealed class UpdaterTests : IDisposable
{
    const string ManifestUrl = "https://hub.example.org/download/launcher-build.json", Platform = "win-x64";

    readonly string _dir = Directory.CreateTempSubdirectory("anomaly-launcher-test-").FullName;
    readonly Dictionary<string, byte[]> _files = new();
    readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    readonly HttpClient _http;

    public UpdaterTests() => _http = new HttpClient(new StubHandler(request => _files.TryGetValue(request.RequestUri!.AbsoluteUri, out byte[]? body)
        ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
        : new HttpResponseMessage(HttpStatusCode.NotFound)));

    public void Dispose()
    {
        _key.Dispose();
        Directory.Delete(_dir, true);
    }

    LauncherUpdater Updater(string program, string version = "0.2.0") =>
        new(_http, ManifestUrl, _key.ExportSubjectPublicKeyInfoPem(), Version.Parse(version), program);

    /// <summary>Publishes a launcher build and a manifest signed as <paramref name="kind"/> by <paramref name="signer"/>.</summary>
    ClientDownload Publish(string version, byte[] file, string executable = "AnomalyLauncher.exe", ECDsa? signer = null, string kind = BuildSignature.Launcher)
    {
        string url = $"https://hub.example.org/download/{version}/{executable.Replace(' ', '-')}", sha = Convert.ToHexStringLower(SHA256.HashData(file));
        _files[url] = file;
        var download = new ClientDownload(url, sha, file.Length, executable, BuildSignature.Sign(signer ?? _key, version, Platform, sha, kind));
        _files[ManifestUrl] = JsonContent.Create(new ClientBuild(version, new() { [Platform] = download })).ReadAsByteArrayAsync().Result;
        return download;
    }

    string Program(string text)
    {
        string program = Path.Combine(_dir, "AnomalyLauncher.exe");
        File.WriteAllText(program, text);
        return program;
    }

    [Fact]
    public async Task OnlyANewerLauncherSignedAsALauncherIsTaken()
    {
        string program = Program("0.2.0");
        Assert.Null(await Updater(program).Check(Platform)); // no manifest

        Publish("0.2.0", "same"u8.ToArray());
        Assert.Null(await Updater(program).Check(Platform));
        Publish("0.1.9", "older"u8.ToArray());
        Assert.Null(await Updater(program).Check(Platform));

        using ECDsa stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Publish("0.3.0", "forged"u8.ToArray(), signer: stranger);
        Assert.Null(await Updater(program).Check(Platform));
        Publish("0.3.0", "a game client"u8.ToArray(), kind: BuildSignature.Client); // valid signature, wrong kind
        Assert.Null(await Updater(program).Check(Platform));

        ClientDownload good = Publish("0.3.0", "new"u8.ToArray());
        Assert.Null(await Updater(program).Check("linux-x64")); // no build for this platform
        LauncherUpdate? update = await Updater(program).Check(Platform);
        Assert.Equal((new Version(0, 3, 0), good), (update?.Version, update?.Download));
    }

    [Fact]
    public async Task TheProgramIsSwappedAndTheOldOneCleanedUpOnTheNextStart()
    {
        string program = Program("old launcher");
        Publish("0.3.0", "new launcher"u8.ToArray());
        LauncherUpdater updater = Updater(program);
        LauncherUpdate update = (await updater.Check(Platform))!;

        Assert.Equal(program, await updater.Apply(update));
        Assert.Equal("new launcher", File.ReadAllText(program));
        Assert.Equal("old launcher", File.ReadAllText(program + ".old"));
        await Updater(program, "0.3.0").CleanUp();
        Assert.Equal(["AnomalyLauncher.exe"], Directory.GetFileSystemEntries(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task ABuildThatIsNotThePromisedOneChangesNothing()
    {
        string program = Program("old launcher");
        ClientDownload download = Publish("0.3.0", "new launcher"u8.ToArray());
        _files[download.Url] = "tampered on the way"u8.ToArray();

        var failure = await Assert.ThrowsAsync<LauncherException>(() => Updater(program).Apply(new LauncherUpdate(new Version(0, 3, 0), download)));
        Assert.Equal("update_failed", failure.Code);
        Assert.Equal("old launcher", File.ReadAllText(program));
        Assert.Equal(["AnomalyLauncher.exe"], Directory.GetFileSystemEntries(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task AMacBundleIsReplacedWhole()
    {
        string bundle = Path.Combine(_dir, "Anomaly Launcher.app"), program = Path.Combine(bundle, "Contents", "MacOS", "Anomaly.Launcher");
        Directory.CreateDirectory(Path.GetDirectoryName(program)!);
        File.WriteAllText(program, "old launcher");
        File.WriteAllText(Path.Combine(bundle, "Contents", "only-in-old.txt"), "");
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
            using (var writer = new StreamWriter(zip.CreateEntry("Anomaly Launcher.app/Contents/MacOS/Anomaly.Launcher").Open(), Encoding.UTF8))
                writer.Write("new launcher");
        ClientDownload download = Publish("0.3.0", memory.ToArray(), "Anomaly Launcher.app");
        LauncherUpdater updater = Updater(program);

        Assert.Equal(bundle, await updater.Apply(new LauncherUpdate(new Version(0, 3, 0), download)));
        Assert.Equal("new launcher", File.ReadAllText(program));
        Assert.False(File.Exists(Path.Combine(bundle, "Contents", "only-in-old.txt")), "the bundle is replaced, not merged into");
        await updater.CleanUp();
        Assert.Equal(["Anomaly Launcher.app"], Directory.GetFileSystemEntries(_dir).Select(Path.GetFileName));
    }
}
