using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Anomaly.Contracts;

namespace Anomaly.Launcher.Services;

/// <summary>
/// Who is logged in. "Remember me" stores the hub's refresh token (never the password) in <see cref="SecretFile"/> and logs in with it
/// on the next start.
/// </summary>
public sealed class Session(HubClient hub, string file)
{
    TokenResponse? _tokens;
    DateTimeOffset _expires;
    bool _remember;

    public string? Username { get; private set; }

    public async Task Login(string login, string password, bool remember)
    {
        TokenResponse tokens = await hub.Login(login, password);
        Username = (await hub.Me(tokens.AccessToken)).Username;
        Keep(tokens, remember);
    }

    /// <summary>Logs in with the stored token; false if there is none or the hub rejects it.</summary>
    public async Task<bool> Restore()
    {
        if (SecretFile.Read(file) is not { } refresh)
            return false;
        try
        {
            TokenResponse tokens = await hub.Refresh(refresh);
            Username = (await hub.Me(tokens.AccessToken)).Username;
            Keep(tokens, true);
            return true;
        }
        catch (LauncherException e)
        {
            // Rejected: forget it. Keep it when the hub is merely unreachable or failing (restart, proxy 502); it works again later.
            if (e.Code is "invalid_credentials" or "unauthorized")
                SecretFile.Delete(file);
            return false;
        }
    }

    /// <summary>A token for joining <paramref name="server"/> as this account.</summary>
    public async Task<string> GameToken(string server)
    {
        if (_tokens == null)
            throw new LauncherException("unauthorized");
        if (DateTimeOffset.UtcNow >= _expires - TimeSpan.FromMinutes(1))
            Keep(await hub.Refresh(_tokens.RefreshToken), _remember);
        return await hub.GameToken(_tokens.AccessToken, server);
    }

    /// <summary>Forgets the login here and asks the hub to end it everywhere; the task completes when the hub has answered.</summary>
    public async Task Logout()
    {
        if (_tokens is not { } tokens)
            return; // nobody is logged in; a login kept for a later start (hub was unreachable) stays
        _tokens = null;
        Username = null;
        SecretFile.Delete(file);
        try
        {
            await hub.Logout(tokens.RefreshToken);
        }
        catch (LauncherException)
        {
            // Hub unreachable: this computer has forgotten the login; it expires on its own in 30 days or on a password reset.
        }
    }

    void Keep(TokenResponse tokens, bool remember)
    {
        _tokens = tokens;
        _remember = remember;
        _expires = DateTimeOffset.UtcNow.AddSeconds(tokens.ExpiresIn);
        if (remember)
            SecretFile.Write(file, tokens.RefreshToken);
        else
            SecretFile.Delete(file);
    }
}

/// <summary>A secret on disk: sealed to the Windows account with DPAPI, elsewhere a file readable only by its owner.</summary>
public static class SecretFile
{
    public static void Write(string path, string secret)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] bytes = Encoding.UTF8.GetBytes(secret);
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllBytes(path, ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
            return;
        }
        // TODO: owner-only file, as SSH does for keys; move to the keyring (libsecret, Keychain) once the Linux and macOS launchers ship.
        File.Delete(path);
        using var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        });
        stream.Write(bytes);
    }

    public static string? Read(string path)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            return Encoding.UTF8.GetString(OperatingSystem.IsWindows() ? ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser) : bytes);
        }
        catch (Exception e) when (e is IOException or CryptographicException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>The launcher's saved settings (settings.json in its data folder).</summary>
public sealed class Settings
{
    string _path = "";

    public string? Language { get; set; }

    /// <summary>Hashes of the unofficial client builds the player agreed to run.</summary>
    public HashSet<string> AcceptedBuilds { get; set; } = [];

    /// <summary>Addresses of the starred servers; they head the list.</summary>
    public HashSet<string> Favorites { get; set; } = [];

    /// <summary>The Host tab's last choices; null means defaults.</summary>

    public int? HostPort { get; set; }
    public string? HostMap { get; set; }
    public string? HostPlayer { get; set; }

    public static Settings Load(string path)
    {
        Settings? settings = null;
        try
        {
            settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
        }
        settings ??= new Settings();
        settings._path = path;
        return settings;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, JsonSerializer.Serialize(this));
    }
}
