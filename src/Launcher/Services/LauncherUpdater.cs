using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using Anomaly.Contracts;

namespace Anomaly.Launcher.Services;

/// <summary>A newer launcher than the running one, signed by the project.</summary>
public sealed record LauncherUpdate(Version Version, ClientDownload Download);

/// <summary>
/// Keeps the launcher up to date. On start it reads <c>launcher-build.json</c> (same shape as <see cref="ClientBuild"/>), accepts only a
/// newer version signed with the project's key, downloads it next to the running program, swaps the two and starts the new one.
/// Settings and the remembered login live in the data folder, so they survive.
/// </summary>
/// <param name="programPath">The running program: the single-file launcher, or the executable inside the macOS bundle.</param>
public sealed class LauncherUpdater(HttpClient http, string manifestUrl, string? officialKeyPem, Version current, string programPath)
{
    const long MaxUnpacked = 2L << 30;

    /// <summary>The key of this machine's launcher in the manifest; macOS launchers are built per processor.</summary>
    public static string? Platform =>
        OperatingSystem.IsWindows() ? "win-x64"
        : OperatingSystem.IsLinux() && RuntimeInformation.OSArchitecture == Architecture.X64 ? "linux-x64"
        : OperatingSystem.IsMacOS() ? (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64")
        : null;

    /// <summary>The newer launcher for <paramref name="platform"/>, or null if there is none, it is not newer or not signed, or the manifest is unreadable.</summary>
    public async Task<LauncherUpdate?> Check(string? platform, CancellationToken stop = default)
    {
        using var quick = CancellationTokenSource.CreateLinkedTokenSource(stop);
        quick.CancelAfter(TimeSpan.FromSeconds(8)); // the launcher waits for this before its first page, so an unreachable host must not stall it
        try
        {
            ClientBuild? build = await http.GetFromJsonAsync<ClientBuild>(manifestUrl, quick.Token);
            if (platform == null || build?.Downloads?.GetValueOrDefault(platform) is not { } download || !download.IsValid()
                || !Version.TryParse(build.Version, out Version? version) || version <= current
                || !BuildSignature.IsOfficial(officialKeyPem, build.Version, platform, download, BuildSignature.Launcher))
                return null;
            return new LauncherUpdate(version, download);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Downloads and verifies the update, replaces the running program and returns what to start. A single file (Windows, Linux) is the
    /// program itself; a zip containing an <c>.app</c> (macOS) replaces the whole bundle. The old program is renamed to <c>.old</c> and
    /// removed by <see cref="CleanUp"/> on the next start.
    /// </summary>
    public async Task<string> Apply(LauncherUpdate update, IProgress<double>? progress = null, CancellationToken stop = default)
    {
        bool bundle = update.Download.Executable.EndsWith(".app", StringComparison.OrdinalIgnoreCase);
        string target = bundle ? BundleOf(programPath) : programPath;
        string fresh = target + ".new", old = target + ".old";
        try
        {
            DeleteAny(fresh);
            if (!bundle)
            {
                await ClientInstaller.Download(http, update.Download, fresh, progress, stop);
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(fresh, File.GetUnixFileMode(fresh) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
                DeleteAny(old);
                File.Move(target, old); // a running program can be renamed but not overwritten
                try
                {
                    File.Move(fresh, target);
                }
                catch
                {
                    File.Move(old, target);
                    throw;
                }
                return target;
            }

            string zip = fresh + ".zip";
            try
            {
                await ClientInstaller.Download(http, update.Download, zip, progress, stop);
                progress?.Report(-1);
                using (ZipArchive archive = ZipFile.OpenRead(zip))
                    if (archive.Entries.Count > 100_000 || archive.Entries.Sum(entry => entry.Length) > MaxUnpacked)
                        throw new LauncherException("update_failed");
                ZipFile.ExtractToDirectory(zip, fresh); // rejects entries that would land outside the folder
            }
            finally
            {
                File.Delete(zip);
            }
            string app = Path.Combine(fresh, update.Download.Executable), program = Path.Combine(app, Path.GetRelativePath(target, programPath));
            if (!File.Exists(program))
                throw new LauncherException("update_failed");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(program, File.GetUnixFileMode(program) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
            DeleteAny(old);
            Directory.Move(target, old);
            try
            {
                Directory.Move(app, target);
            }
            catch
            {
                Directory.Move(old, target);
                throw;
            }
            DeleteAny(fresh);
            return target;
        }
        catch (Exception e) when (e is HttpRequestException or HttpIOException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            DeleteAny(fresh);
            throw new LauncherException("update_failed");
        }
        catch (LauncherException)
        {
            DeleteAny(fresh);
            throw new LauncherException("update_failed");
        }
    }

    /// <summary>Starts what <see cref="Apply"/> installed: a macOS bundle through <c>open</c>, anything else directly.</summary>
    public static void Start(string installed)
    {
        var start = installed.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? new ProcessStartInfo("open", ["-n", installed]) : new ProcessStartInfo(installed);
        start.UseShellExecute = false;
        start.WorkingDirectory = Path.GetDirectoryName(installed)!;
        Process.Start(start);
    }

    /// <summary>Removes leftovers of an earlier update. The previous launcher may still be exiting and holding its file, so it retries for a while.</summary>
    public async Task CleanUp()
    {
        string target = programPath.Contains(".app" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? BundleOf(programPath) : programPath;
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                DeleteAny(target + ".old");
                DeleteAny(target + ".new");
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(500);
            }
        }
    }

    /// <summary>The <c>.app</c> folder around the program (<c>X.app/Contents/MacOS/program</c>).</summary>
    static string BundleOf(string program)
    {
        string? bundle = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(program)));
        return bundle != null && bundle.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? bundle : throw new LauncherException("update_failed");
    }

    static void DeleteAny(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, true);
        else
            File.Delete(path);
    }
}
