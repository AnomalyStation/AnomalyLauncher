using System.Net;
using System.Net.Http.Json;
using Anomaly.Contracts;
using Anomaly.Launcher.Services;

namespace Anomaly.Launcher.Tests;

public sealed class GameReleasesTests
{
    /// <summary>A fake GitHub serving one repository's releases, manifests and changelog.</summary>
    public static HttpClient FakeGitHub(string platform) => new(new StubHandler(request => request.RequestUri!.AbsoluteUri switch
    {
        "https://api.github.com/repos/owner/game/releases?per_page=50" => Json(new object[]
        {
            Release("v1.23.0-pre-alpha", "2026-12-06T11:47:27Z", false, "client-build.json"),
            Release("v1.24.0-pre-alpha", "2026-12-09T10:00:00Z", false, "client-build.json", "server-build.json"),
            Release("v1.25.0-pre-alpha", "2026-12-10T10:00:00Z", true, "client-build.json"), // draft
            Release("Server v1.12.0-pre-alpha", "2026-11-22T23:46:13Z", false), // no client manifest
        }),
        "https://example.org/v1.24.0-pre-alpha/client-build.json" => Json(new ClientBuild("1.24.0-pre-alpha", new()
        {
            [platform] = new("https://example.org/client.zip", new string('a', 64), 462_433_753, "win-x64/AnomalyStation.exe"),
            ["bad"] = new("file:///etc/passwd", "x", 1, "../x"),
        })),
        "https://example.org/v1.24.0-pre-alpha/server-build.json" => Json(new ClientBuild("1.24.0-pre-alpha", new()
        {
            [LauncherUpdater.Platform ?? "win-x64"] = new("https://example.org/server.zip", new string('b', 64), 59_696_825, "server-win-x64/run-server.cmd"),
        })),
        "https://example.org/v1.23.0-pre-alpha/client-build.json" => Json(new ClientBuild("1.23.0-pre-alpha", new()
        {
            [platform] = new("https://example.org/client-old.zip", new string('c', 64), 400_000_000, "win-x64/AnomalyStation.exe"),
        })),
        "https://raw.githubusercontent.com/owner/game/v1.24.0-pre-alpha/CHANGELOG.md" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Changelog) },
        _ => new HttpResponseMessage(HttpStatusCode.NotFound),
    }));

    const string Changelog = "# Changelog\n\n## [Unreleased]\n\n- Not out yet.\n\n## [1.24.0-pre-alpha] - 2026-12-09\n\n### Added\n\n- Drug trips move.\n\n### Fixed\n\n- Rollies roll.\n\n## [1.23.1-pre-alpha] - 2026-12-06\n\n- Older.\n";

    static object Release(string tag, string published, bool draft, params string[] assets) => new
    {
        tag_name = tag,
        published_at = published,
        draft,
        assets = assets.Select(name => new { name, browser_download_url = $"https://example.org/{tag}/{name}" }),
    };

    static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    [Fact]
    public async Task ReleasesWithAClientAreListedNewestFirstWithTheirManifestsAndNotes()
    {
        var releases = new GameReleases(FakeGitHub("win-x64"), "owner/game");
        List<GameRelease> list = await releases.List();
        Assert.Equal(["1.24.0-pre-alpha", "1.23.0-pre-alpha"], list.Select(r => r.Version));
        Assert.NotNull(list[0].ServerManifest);
        Assert.Null(list[1].ServerManifest);

        ClientBuild? build = await releases.Manifest(list[0].ClientManifest!);
        Assert.Equal(["win-x64"], build!.Downloads.Keys); // malformed download dropped
        Assert.Null(await releases.Manifest("https://example.org/missing.json"));

        Assert.Equal("### Added\n\n- Drug trips move.\n\n### Fixed\n\n- Rollies roll.", await releases.Notes(list[0]));
        Assert.Equal("", await releases.Notes(list[1])); // no changelog at this tag
        await Assert.ThrowsAsync<LauncherException>(() => new GameReleases(FakeGitHub("win-x64"), "owner/other").List());
    }
}
