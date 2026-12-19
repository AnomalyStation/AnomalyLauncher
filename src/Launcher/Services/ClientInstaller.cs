using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Anomaly.Contracts;

namespace Anomaly.Launcher.Services;

/// <summary>
/// Keeps one game client per server (<c>clients/&lt;server&gt;/current</c>): downloads the build the server names, verifies its hash
/// before unpacking, replaces the previous build and starts it.
/// </summary>
public sealed class ClientInstaller(HttpClient http, string clientsDir, string? officialKeyPem)
{
    const long MaxUnpacked = 16L << 30;

    /// <summary>The key of this machine's download in a build, or null when there is no client for it.</summary>
    // One universal .app (arm64 and x64) serves every Mac.
    // TODO: ZipFile restores no symlinks; switch to ditto if a macOS build ever contains one.
    public static string? Platform =>
        OperatingSystem.IsWindows() ? "win-x64"
        : OperatingSystem.IsLinux() && RuntimeInformation.OSArchitecture == Architecture.X64 ? "linux-x64"
        : OperatingSystem.IsMacOS() ? "osx"
        : null;

    public static ClientDownload? DownloadFor(ClientBuild? build) =>
        Platform is { } platform && build?.Downloads.GetValueOrDefault(platform) is { } download && download.IsValid() ? download : null;

    /// <summary>True when the project's key signed this build; other builds run only after the player agrees.</summary>
    public bool IsOfficial(ClientBuild build, ClientDownload download) => BuildSignature.IsOfficial(officialKeyPem, build.Version, Platform ?? "", download);

    public string ClientsDir => clientsDir;

    public string FolderOf(string address) => Path.Combine(clientsDir, Regex.Replace(address.ToLowerInvariant(), "[^a-z0-9.-]", "_"));

    public bool IsInstalled(string address, ClientDownload download)
    {
        string folder = FolderOf(address);
        try
        {
            return File.ReadAllText(Path.Combine(folder, "installed.txt")).Trim().Equals(download.Sha256, StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(folder, "current", download.Executable));
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Downloads and installs; <paramref name="progress"/> reports 0..1 while downloading and -1 while unpacking.</summary>
    public async Task Install(string address, ClientDownload download, IProgress<double>? progress = null, CancellationToken stop = default)
    {
        if (!download.IsValid())
            throw new LauncherException("bad_build");
        string folder = FolderOf(address), zip = Path.Combine(folder, "download.tmp");
        string fresh = Path.Combine(folder, "new"), current = Path.Combine(folder, "current"), old = Path.Combine(folder, "old");
        try
        {
            Directory.CreateDirectory(folder);
            await Download(http, download, zip, progress, stop);
            progress?.Report(-1);
            await Task.Run(() =>
            {
                DeleteFolder(fresh);
                using (ZipArchive archive = ZipFile.OpenRead(zip))
                    if (archive.Entries.Count > 200_000 || archive.Entries.Sum(entry => entry.Length is >= 0 and <= MaxUnpacked ? entry.Length : MaxUnpacked + 1) > MaxUnpacked)
                        throw new LauncherException("bad_build");
                ZipFile.ExtractToDirectory(zip, fresh); // rejects entries that would land outside the folder
                string executable = Path.Combine(fresh, download.Executable);
                if (!File.Exists(executable))
                    throw new LauncherException("bad_build");
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(executable, File.GetUnixFileMode(executable) | UnixFileMode.UserExecute);

                // Move the old build aside with one rename; it fails as a whole while the game still runs from it.
                DeleteFolder(old);
                try
                {
                    if (Directory.Exists(current))
                        Directory.Move(current, old);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    throw new LauncherException("client_running");
                }
                Directory.Move(fresh, current);
                File.WriteAllText(Path.Combine(folder, "installed.txt"), download.Sha256);
                DeleteFolder(old);
            }, stop);
        }
        catch (InvalidDataException)
        {
            throw new LauncherException("bad_build");
        }
        catch (Exception e) when (e is HttpRequestException or HttpIOException) // refused or interrupted
        {
            throw new LauncherException("download_failed");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new LauncherException("install_failed");
        }
        finally
        {
            try
            {
                File.Delete(zip);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Starts the installed client for <paramref name="address"/>; the game token goes in the environment, not on the command line.</summary>
    public Process Launch(string address, ClientDownload download, string username, string token) =>
        Start(address, download, ["--connect=" + address, "--name=" + username], token);

    /// <summary>Starts the build installed under <paramref name="key"/>; without arguments the game opens its menu.</summary>
    public Process Start(string key, ClientDownload download, IEnumerable<string>? gameArgs = null, string? token = null)
    {
        string executable = Path.GetFullPath(Path.Combine(FolderOf(key), "current", download.Executable));
        var start = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = false };
        start.ArgumentList.Add("--"); // Godot's arguments end here; the game's follow
        foreach (string arg in gameArgs ?? [])
            start.ArgumentList.Add(arg);
        if (token != null)
            start.Environment["ANOMALY_GAME_TOKEN"] = token;
        try
        {
            return Process.Start(start) ?? throw new LauncherException("launch_failed");
        }
        catch (Exception e) when (e is Win32Exception or IOException)
        {
            throw new LauncherException("launch_failed");
        }
    }

    /// <summary>
    /// Starts the map editor shipped with the game: <c>editor/AnomalyEditor.exe</c> (Windows), <c>editor/AnomalyEditor.x86_64</c> (Linux)
    /// or <c>editor/Anomaly Editor.app</c> (macOS, next to the game's bundle). Fails if the version has none.
    /// </summary>
    public Process StartEditor(string key, ClientDownload download)
    {
        string game = Path.GetFullPath(Path.Combine(FolderOf(key), "current", download.Executable));
        string root = Path.GetDirectoryName(game)!;
        int bundle = root.IndexOf(".app" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        if (bundle >= 0) // macOS: X.app/Contents/MacOS/X; the editor folder is next to X.app
            root = Path.GetDirectoryName(root[..(bundle + 4)])!;
        string editor = Path.Combine(root, "editor");
        ProcessStartInfo? start = OperatingSystem.IsMacOS()
            ? Directory.Exists(Path.Combine(editor, "Anomaly Editor.app")) ? new ProcessStartInfo("open", ["-n", Path.Combine(editor, "Anomaly Editor.app")]) : null
            : new[] { "AnomalyEditor.exe", "AnomalyEditor.x86_64" }.Select(name => Path.Combine(editor, name)).FirstOrDefault(File.Exists) is { } program
                ? new ProcessStartInfo(program)
                : null;
        if (start == null)
            throw new LauncherException("no_editor");
        start.WorkingDirectory = editor;
        start.UseShellExecute = false;
        try
        {
            return Process.Start(start) ?? throw new LauncherException("launch_failed");
        }
        catch (Exception e) when (e is Win32Exception or IOException)
        {
            throw new LauncherException("launch_failed");
        }
    }

    /// <summary>Downloads <paramref name="download"/> to <paramref name="path"/>; fails unless the size and SHA-256 match the manifest.</summary>
    public static async Task Download(HttpClient http, ClientDownload download, string path, IProgress<double>? progress, CancellationToken stop)
    {
        using HttpResponseMessage response = await http.GetAsync(download.Url, HttpCompletionOption.ResponseHeadersRead, stop);
        response.EnsureSuccessStatusCode();
        await using Stream input = await response.Content.ReadAsStreamAsync(stop);
        await using FileStream output = File.Create(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[1 << 16];
        long total = 0;
        for (int read; (read = await input.ReadAsync(buffer, stop)) > 0;)
        {
            if ((total += read) > download.Size) // more than promised: stop before filling the disk
                throw new LauncherException("hash_mismatch");
            hash.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), stop);
            progress?.Report((double)total / download.Size);
        }
        if (total != download.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(download.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new LauncherException("hash_mismatch");
    }

    /// <summary>Removes what is installed under <paramref name="key"/>.</summary>
    public void Delete(string key)
    {
        try
        {
            DeleteFolder(FolderOf(key));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new LauncherException("client_running");
        }
    }

    static void DeleteFolder(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, true);
    }
}
