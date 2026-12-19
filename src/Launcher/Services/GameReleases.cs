using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Anomaly.Contracts;

namespace Anomaly.Launcher.Services;

/// <summary>A game release on GitHub, with the manifests of its client and server builds when it has them.</summary>
public sealed record GameRelease(string Tag, DateTimeOffset Published, string? ClientManifest, string? ServerManifest)
{
    /// <summary>The version in the release's builds and changelog: the tag without the leading v.</summary>
    public string Version => Tag.TrimStart('v');
}

/// <summary>
/// The game's releases, read from GitHub without the hub. Each has <c>client-build.json</c> (tools/publish-clients.sh) and, from the
/// release that introduced it, <c>server-build.json</c> (tools/publish-server.sh). Downloads are verified like a server's: the hash
/// always, the project's signature to run without asking.
/// </summary>
public sealed class GameReleases(HttpClient http, string repo)
{
    const int MaxNotes = 20_000;

    sealed record Asset([property: JsonPropertyName("name")] string Name, [property: JsonPropertyName("browser_download_url")] string Url);

    sealed record Release(
        [property: JsonPropertyName("tag_name")] string Tag,
        [property: JsonPropertyName("published_at")] DateTimeOffset? Published,
        [property: JsonPropertyName("draft")] bool Draft,
        [property: JsonPropertyName("assets")] List<Asset>? Assets);

    /// <summary>Releases with a client manifest, newest first.</summary>
    public async Task<List<GameRelease>> List(CancellationToken stop = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/releases?per_page=50");
            request.Headers.UserAgent.ParseAdd("AnomalyLauncher"); // GitHub's API rejects requests without a User-Agent
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using HttpResponseMessage response = await http.SendAsync(request, stop);
            response.EnsureSuccessStatusCode();
            List<Release> releases = await response.Content.ReadFromJsonAsync<List<Release>>(stop) ?? [];
            return releases
                .Where(r => !r.Draft && r.Tag is { Length: > 0 and <= 64 })
                .Select(r => new GameRelease(r.Tag, r.Published ?? default, AssetUrl(r, "client-build.json"), AssetUrl(r, "server-build.json")))
                .Where(r => r.ClientManifest != null)
                .OrderByDescending(r => r.Published).ToList();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or NotSupportedException)
        {
            throw new LauncherException("releases_failed");
        }
    }

    static string? AssetUrl(Release release, string name) =>
        release.Assets?.FirstOrDefault(a => a.Name == name)?.Url is { } url && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps ? url : null;

    /// <summary>A build manifest with malformed downloads dropped; null if it cannot be read.</summary>
    public async Task<ClientBuild?> Manifest(string url, CancellationToken stop = default)
    {
        try
        {
            ClientBuild? build = await http.GetFromJsonAsync<ClientBuild>(url, stop);
            if (build is not { Version: { Length: > 0 and <= 32 }, Downloads: not null })
                return null;
            return build with { Downloads = build.Downloads.Where(d => d.Key is { Length: <= 32 } && d.Value?.IsValid() == true).ToDictionary() };
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>What changed in <paramref name="release"/>: its section of the game's CHANGELOG.md at its tag; empty if not found.</summary>
    public async Task<string> Notes(GameRelease release, CancellationToken stop = default)
    {
        try
        {
            string changelog = await http.GetStringAsync($"https://raw.githubusercontent.com/{repo}/{Uri.EscapeDataString(release.Tag)}/CHANGELOG.md", stop);
            return Section(changelog, release.Version);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return "";
        }
    }

    /// <summary>The body under <c>## [version]</c>, up to the next version's heading.</summary>
    public static string Section(string changelog, string version)
    {
        int start = changelog.IndexOf($"## [{version}]", StringComparison.Ordinal);
        if (start < 0)
            return "";
        start = changelog.IndexOf('\n', start) is var line and >= 0 ? line + 1 : changelog.Length;
        int end = changelog.IndexOf("\n## [", start, StringComparison.Ordinal);
        string section = changelog[start..(end < 0 ? changelog.Length : end)].Trim();
        return section.Length <= MaxNotes ? section : section[..MaxNotes] + "…";
    }
}
