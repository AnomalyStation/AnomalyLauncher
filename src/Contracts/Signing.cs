using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Anomaly.Contracts;

/// <summary>
/// Signature over a build's kind, version, platform and file hash (ECDSA P-256, SHA-256, DER, base64). The kind prevents a
/// signed game client from being accepted as a launcher update.
/// </summary>
public static class BuildSignature
{
    public const string Client = "anomaly-client-v1", Launcher = "anomaly-launcher-v1", Server = "anomaly-server-v1";

    public static byte[] Payload(string version, string platform, string sha256, string kind = Client) =>
        Encoding.UTF8.GetBytes($"{kind}\n{version}\n{platform}\n{sha256.ToLowerInvariant()}");

    public static string Sign(ECDsa key, string version, string platform, string sha256, string kind = Client) =>
        Convert.ToBase64String(key.SignData(Payload(version, platform, sha256, kind), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));

    /// <summary>
    /// The executable an official build must start. The signature covers the zip, not the manifest's <c>executable</c>, so the
    /// path is pinned here; a renamed executable makes the build unofficial until this list is updated.
    /// </summary>
    public static string? OfficialExecutable(string kind, string platform) => (kind, platform) switch
    {
        (Client, "win-x64") => "win-x64/AnomalyStation.exe",
        (Client, "linux-x64") => "linux-x64/AnomalyStation.x86_64",
        (Client, "osx") => "macos/Anomaly Station.app/Contents/MacOS/Anomaly Station",
        (Server, "win-x64") => "server-win-x64/run-server.cmd",
        (Server, "linux-x64") => "server-linux-x64/run-server.sh",
        (Server, "osx-arm64") => "server-osx-arm64/run-server.sh",
        (Launcher, "win-x64") => "AnomalyLauncher.exe",
        (Launcher, "linux-x64") => "AnomalyLauncher",
        (Launcher, "osx-arm64" or "osx-x64") => "Anomaly Launcher.app",
        _ => null,
    };

    /// <summary>
    /// True when the download is signed with the given key and names the expected executable (<see cref="OfficialExecutable"/>).
    /// </summary>
    public static bool IsOfficial(string? publicKeyPem, string version, string platform, ClientDownload download, string kind = Client)
    {
        if (string.IsNullOrWhiteSpace(publicKeyPem) || string.IsNullOrEmpty(download.Signature) || download.Executable != OfficialExecutable(kind, platform))
            return false;
        try
        {
            using ECDsa key = ECDsa.Create();
            key.ImportFromPem(publicKeyPem);
            return key.VerifyData(Payload(version, platform, download.Sha256, kind), Convert.FromBase64String(download.Signature), HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (Exception e) when (e is FormatException or CryptographicException or ArgumentException)
        {
            return false;
        }
    }
}

public record GameIdentity(string UserId, string Username);

/// <summary>
/// Short-lived ES256 JWT naming the account and the one server it is for. The hub signs it; a game server verifies it offline
/// with the hub's public key.
/// </summary>
public static class GameToken
{
    static readonly string Header = Base64Url.EncodeToString("""{"alg":"ES256","typ":"JWT"}"""u8);

    record Claims(
        [property: JsonPropertyName("sub")] string Sub,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("aud")] string Aud,
        [property: JsonPropertyName("iat")] long Iat,
        [property: JsonPropertyName("exp")] long Exp);

    public static string Create(ECDsa key, GameIdentity who, string audience, DateTimeOffset now, TimeSpan lifetime)
    {
        var claims = new Claims(who.UserId, who.Username, audience, now.ToUnixTimeSeconds(), (now + lifetime).ToUnixTimeSeconds());
        string signed = Header + "." + Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(claims));
        return signed + "." + Base64Url.EncodeToString(key.SignData(Encoding.ASCII.GetBytes(signed), HashAlgorithmName.SHA256));
    }

    /// <summary>The identity in the token, or null if it is invalid, expired or issued for another audience.</summary>
    public static GameIdentity? Verify(ECDsa key, string? token, string audience, DateTimeOffset now)
    {
        string[] parts = (token ?? "").Split('.');
        if (parts.Length != 3 || parts[0] != Header) // only ES256 is accepted
            return null;
        try
        {
            if (!key.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), Base64Url.DecodeFromChars(parts[2]), HashAlgorithmName.SHA256))
                return null;
            Claims? claims = JsonSerializer.Deserialize<Claims>(Base64Url.DecodeFromChars(parts[1]));
            long time = now.ToUnixTimeSeconds();
            if (claims is not { Sub.Length: > 0, Name.Length: > 0 } || claims.Aud != audience || time >= claims.Exp || claims.Iat > time + 60)
                return null;
            return new GameIdentity(claims.Sub, claims.Name);
        }
        catch (Exception e) when (e is FormatException or JsonException or CryptographicException)
        {
            return null;
        }
    }
}
