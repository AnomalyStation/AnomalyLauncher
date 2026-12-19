using System.Reflection;

namespace Anomaly.Launcher;

/// <summary>
/// Release build settings, passed by tools/build-launcher.sh as build properties (<c>-p:HubUrl</c>, <c>-p:UpdateUrl</c>,
/// <c>-p:DiscordUrl</c>) and as the file <c>src/Launcher/official-public.pem</c> (the project's public key).
/// </summary>
public static class Config
{
    static string? Built(string name) =>
        typeof(Config).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == name)?.Value is { Length: > 0 } value ? value : null;

    /// <summary>
    /// The hub's address; anything but localhost must be https. A development build falls back to ANOMALY_HUB_URL, then the local hub.
    /// A release build ignores the variable.
    /// </summary>
    public static string HubUrl => Built("HubUrl") ?? Environment.GetEnvironmentVariable("ANOMALY_HUB_URL") ?? "http://localhost:5080";

    /// <summary>
    /// Where a release build looks for a newer launcher: the signed launcher-build.json of the latest GitHub release
    /// (see tools/sign-release.sh). Empty in development builds, which never update themselves.
    /// </summary>
    public static string? UpdateUrl => Built("UpdateUrl");

    /// <summary>The game's GitHub repository, whose releases the Versions tab lists.</summary>
    public const string GameRepo = "AnomalyStation/AnomalyStation";

    public static string DiscordUrl => Built("DiscordUrl") ?? "https://discord.gg/";

    /// <summary>The project's YouTube channel, linked from the header.</summary>
    public const string YouTubeUrl = "https://www.youtube.com/@AnomalyStation3D";

    /// <summary>Public key (PEM) that signs official client builds. Empty without official-public.pem, so every build counts as unofficial.</summary>
    public static string OfficialKeyPem
    {
        get
        {
            using Stream? stream = typeof(Config).Assembly.GetManifestResourceStream("official-public.pem");
            return stream == null ? "" : new StreamReader(stream).ReadToEnd();
        }
    }

    /// <summary>Settings, the kept login and the game clients.</summary>
    public static string DataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AnomalyLauncher");
}
