using System.Text.RegularExpressions;

namespace Anomaly.Contracts;

/// <summary>A client zip at <paramref name="Url"/> containing <paramref name="Executable"/>.</summary>
/// <param name="Signature">See <see cref="BuildSignature"/>; null on an unofficial build.</param>
public record ClientDownload(string Url, string Sha256, long Size, string Executable, string? Signature = null)
{
    public const long MaxSize = 8L << 30;

    /// <summary>Checks that every field is well formed.</summary>
    public bool IsValid() =>
        Url is { Length: <= 2048 } && Uri.TryCreate(Url, UriKind.Absolute, out Uri? uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
        && Sha256 != null && Regex.IsMatch(Sha256, "^[0-9a-fA-F]{64}\\z")
        && Size is > 0 and <= MaxSize
        && IsSafeRelativePath(Executable)
        && Signature is null or { Length: <= 512 };

    static bool IsSafeRelativePath(string? path) =>
        path is { Length: > 0 and <= 260 } && !Path.IsPathRooted(path) && !path.Contains(':')
        && !path.Split('/', '\\').Any(part => part is "" or "." or "..");
}

/// <summary>The client a server requires; <paramref name="Downloads"/> is keyed by platform (<c>win-x64</c>, <c>linux-x64</c>, <c>osx</c>).</summary>
public record ClientBuild(string Version, Dictionary<string, ClientDownload> Downloads);

/// <summary>The response of a game server's <c>GET /status</c>.</summary>
/// <param name="RoundSeconds">Null in the lobby.</param>
/// <param name="Mode">Free text set by the server owner.</param>
public record ServerStatus(string Name, string Description, int Players, int MaxPlayers, int? RoundSeconds, ClientBuild? Build, string Mode = "", string Map = "")
{
    public const int MaxNameLength = 64, MaxDescriptionLength = 2000, MaxLineLength = 64;

    /// <summary>Clamps untrusted server input and drops malformed downloads.</summary>
    public ServerStatus Sanitized()
    {
        ClientBuild? build = null;
        if (Build is { Version: { Length: > 0 and <= 32 }, Downloads: not null })
        {
            var valid = Build.Downloads.Where(d => d.Key is { Length: <= 32 } && d.Value?.IsValid() == true).Take(8).ToDictionary(d => d.Key, d => d.Value);
            if (valid.Count > 0)
                build = new ClientBuild(OneLine(Build.Version, 32), valid);
        }
        return new ServerStatus(OneLine(Name, MaxNameLength), Cut(Description, MaxDescriptionLength), Math.Max(0, Players), Math.Max(0, MaxPlayers),
            RoundSeconds is { } s ? Math.Max(0, s) : null, build, OneLine(Mode, MaxLineLength), OneLine(Map, MaxLineLength));
    }

    static string Cut(string? text, int max) => (text ?? "").Length <= max ? text ?? "" : text![..max];

    static string OneLine(string? text, int max) => Cut(new string((text ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim(), max);
}

/// <summary>A row of the hub's server list; <paramref name="Status"/> is the last one seen.</summary>
/// <param name="Banner">A name under the hub's <c>/banners/</c> (<see cref="ServerBanner"/>), or null.</param>
public record ServerEntry(string Address, bool Online, ServerStatus Status, string? Banner = null);

/// <summary>A PNG or JPEG banner, named by the SHA-256 of its content.</summary>
public static class ServerBanner
{
    public const int MaxBytes = 1 << 20, MaxSide = 4096;

    public static bool IsName(string? name) => name != null && Regex.IsMatch(name, "^[0-9a-f]{64}\\.(png|jpg)\\z");

    public static string NameOf(ReadOnlySpan<byte> data, string extension) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(data)) + extension;
}

public static class ServerAddress
{
    public const int DefaultPort = 7777;

    /// <summary>Normalizes "host" or "host:port" to lower-case "host:port"; null if it is not a valid host name or IP address.</summary>
    public static string? Normalize(string? input)
    {
        input = input?.Trim();
        if (string.IsNullOrEmpty(input) || input.Length > 255 || input.IndexOfAny(['/', '\\', '?', '#', '@', ' ', '%']) >= 0)
            return null;
        if (!Uri.TryCreate("tcp://" + input, UriKind.Absolute, out Uri? uri) || uri.HostNameType == UriHostNameType.Unknown || uri.Host.Length == 0)
            return null;
        int port = uri.Port == -1 ? DefaultPort : uri.Port;
        return port is < 1 or > 65535 ? null : uri.Host.ToLowerInvariant() + ":" + port; // Uri.Host keeps IPv6 brackets
    }
}
