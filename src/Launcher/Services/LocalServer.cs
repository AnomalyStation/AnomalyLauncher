using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Anomaly.Contracts;

namespace Anomaly.Launcher.Services;

/// <summary>Stopping: the server is asked to quit, finishes its tick and saves; right after loading this can take a minute or more.</summary>
public enum HostState { Stopped, Starting, Ready, Stopping, Failed }

/// <summary>What a hosted server runs and how its host joins it.</summary>
/// <param name="ClientKey">Installer key of the same version's game client (<c>version-&lt;version&gt;</c>).</param>
/// <param name="JoinWhenReady">Start the game as soon as the server accepts players.</param>
public sealed record HostRun(string Version, int Port, string Map, string Player, string ClientKey, ClientDownload Client,
    bool JoinWhenReady);

/// <summary>
/// A game server run by the launcher on this computer: one at a time, without a console window, with its output kept for display and
/// written to a log file. It is ready once it prints that joins are open, and stops through its console's quit command, which ends
/// the round cleanly. It lives as long as the launcher, so logging out or in does not stop it.
/// </summary>
public sealed class LocalServer(string hostDir) : IDisposable
{
    const int MaxLines = 1000;

    readonly object _gate = new();
    readonly Queue<string> _lines = new();
    Process? _process;
    StreamWriter? _log;
    bool _stopping;

    public HostState State { get; private set; }
    public HostRun? Run { get; private set; }
    public DateTime StartedAt { get; private set; }
    public int? ExitCode { get; private set; }

    /// <summary>The server's data between runs (characters, database, round state) and its logs.</summary>
    public string HostDir => hostDir;

    public string LogFolder => Path.Combine(hostDir, "logs");

    /// <summary>The log file of the current or last run.</summary>
    public string? LogPath { get; private set; }

    /// <summary>The state changed; raised on the server's output threads.</summary>
    public event Action? Changed;

    /// <summary>A line of the server's output; raised on the server's output threads.</summary>
    public event Action<string>? Line;

    public bool IsRunning => State is HostState.Starting or HostState.Ready or HostState.Stopping;

    /// <summary>The last lines of the server's output, oldest first.</summary>
    public string[] Lines()
    {
        lock (_gate)
            return [.. _lines];
    }

    /// <summary>The server's line when it starts accepting players (ServerHost.World: "joins open at tick N").</summary>
    public static bool IsReadyLine(string line) => line.StartsWith("joins open", StringComparison.Ordinal);

    /// <summary>The command line of a hosted server; its data lives in the launcher's folder so it survives server upgrades.</summary>
    public static List<string> Arguments(HostRun run, string hostDir, string clientBuildFile)
    {
        string data = Path.Combine(hostDir, "data");
        return
        [
            "--port", run.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--map", run.Map,
            "--status", // friends' launchers query it to know what to download
            "--client-build", clientBuildFile,
            "--database", Path.Combine(data, "anomaly.sqlite"),
            "--player-saves", Path.Combine(data, "player_saves"),
            "--npc-saves", Path.Combine(data, "npc_saves"),
            "--persistence-saves", Path.Combine(data, "persistence"),
            "--bug-reports", Path.Combine(data, "bug_reports"),
        ];
    }

    /// <summary>Starts the server installed in <paramref name="folder"/> (its <c>current</c> folder) for <paramref name="run"/>.</summary>
    /// <param name="clientBuild">The same version's client manifest; the status passes it on to friends' launchers.</param>
    public void Start(string folder, ClientDownload server, ClientBuild clientBuild, HostRun run)
    {
        // Start the program next to the run-server script, with the environment the script sets: cmd would mangle an argument
        // containing & or ^ (such as a folder path) when expanding %*.
        string script = Path.GetFullPath(Path.Combine(folder, "current", server.Executable));
        string home = Path.GetDirectoryName(script)!;
        if (!File.Exists(Path.Combine(home, "maps", "map_jsons", run.Map + ".json"))) // versions from before the map was converted
            throw new LauncherException("host_no_map");
        string program = Path.Combine(home, OperatingSystem.IsWindows() ? "Anomaly.Server.exe" : "Anomaly.Server");
        string executable = File.Exists(program) ? program : script;
        Directory.CreateDirectory(Path.Combine(hostDir, "data"));
        string clientBuildFile = Path.Combine(hostDir, "client-build.json");
        File.WriteAllText(clientBuildFile, JsonSerializer.Serialize(clientBuild, JsonSerializerOptions.Web));
        var start = new ProcessStartInfo(executable) { WorkingDirectory = home };
        foreach (string arg in Arguments(run, hostDir, clientBuildFile))
            start.ArgumentList.Add(arg);
        start.Environment["ANOMALY_TGSTATION"] = Path.Combine(home, "tgstation"); // same as run-server
        Start(start, run);
    }

    /// <summary>Starts <paramref name="start"/> as the hosted server; the launcher owns its output and input.</summary>
    public void Start(ProcessStartInfo start, HostRun run)
    {
        lock (_gate)
        {
            if (IsRunning)
                throw new InvalidOperationException("A server is already running.");
            (start.UseShellExecute, start.CreateNoWindow) = (false, true);
            (start.RedirectStandardOutput, start.RedirectStandardError, start.RedirectStandardInput) = (true, true, true);
            (start.StandardOutputEncoding, start.StandardErrorEncoding) = (Encoding.UTF8, Encoding.UTF8);
            _lines.Clear();
            Directory.CreateDirectory(LogFolder);
            LogPath = Path.Combine(LogFolder, $"server-{DateTime.Now:yyyy-MM-dd-HHmmss}.log");
            _log = new StreamWriter(LogPath, false, Encoding.UTF8) { AutoFlush = true };
            var process = new Process { StartInfo = start, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => Add(process, e.Data);
            process.ErrorDataReceived += (_, e) => Add(process, e.Data);
            process.Exited += (_, _) => Ended(process);
            try
            {
                process.Start();
            }
            catch (Exception e) when (e is Win32Exception or IOException)
            {
                _log.Dispose();
                _log = null;
                throw new LauncherException("host_failed");
            }
            (_process, _stopping, Run, ExitCode, StartedAt, State) = (process, false, run, null, DateTime.Now, HostState.Starting);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        Changed?.Invoke();
    }

    void Add(Process process, string? line)
    {
        if (line == null)
            return;
        bool ready = false;
        lock (_gate)
        {
            if (process != _process)
                return;
            _lines.Enqueue(line);
            while (_lines.Count > MaxLines)
                _lines.Dequeue();
            _log?.WriteLine(line);
            if (State == HostState.Starting && IsReadyLine(line) && !_stopping)
                (State, ready) = (HostState.Ready, true);
        }
        Line?.Invoke(line);
        if (ready)
            Changed?.Invoke();
    }

    void Ended(Process process)
    {
        process.WaitForExit(); // read the output to its end first
        lock (_gate)
        {
            if (process != _process)
                return;
            ExitCode = process.ExitCode;
            State = _stopping || process.ExitCode == 0 ? HostState.Stopped : HostState.Failed;
            _log?.Dispose();
            (_log, _process) = (null, null);
            process.Dispose();
        }
        Changed?.Invoke();
    }

    /// <summary>Asks the server to quit; ends it if it has not stopped within <paramref name="wait"/>.</summary>
    public Task Stop(TimeSpan? wait = null)
    {
        Process? process;
        lock (_gate)
        {
            if ((process = _process) == null)
                return Task.CompletedTask;
            _stopping = true;
            State = HostState.Stopping;
        }
        Changed?.Invoke();
        try
        {
            process.StandardInput.WriteLine("quit");
            process.StandardInput.Flush();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException)
        {
            // input is gone; the server is ended below
        }
        return Task.Run(() =>
        {
            try
            {
                if (!process.WaitForExit(wait ?? TimeSpan.FromMinutes(2)))
                    process.Kill(entireProcessTree: true);
            }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception or ObjectDisposedException)
            {
                // it has already exited
            }
        });
    }

    // TODO: a crashed launcher leaves its server running and holding the port; a Windows job object would end it.
    /// <summary>The launcher is closing: asks the server to quit and ends it if it has not stopped within a few seconds.</summary>
    public void Dispose() => Stop(TimeSpan.FromSeconds(15)).Wait();

    /// <summary>False when something on this computer already listens on the port (another server, perhaps started by hand).</summary>
    public static bool PortFree(int port)
    {
        try
        {
            using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, port));
            var tcp = new TcpListener(IPAddress.Any, port);
            tcp.Start();
            tcp.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>
    /// This computer's addresses on its local network (behind the router), which machines on the same network join at. VPN addresses
    /// are left out; a player using a VPN knows them.
    /// </summary>
    public static List<string> LanAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                    && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp)
                    && !(n.Name + " " + n.Description).Contains("VPN", StringComparison.OrdinalIgnoreCase))
                .Select(n => n.GetIPProperties())
                // a virtual adapter (WSL, Hyper-V) usually has no gateway; keep only networks that reach a router
                .Where(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
                .SelectMany(p => p.UnicastAddresses)
                .Where(a => IsLocalNetwork(a.Address))
                .Select(a => a.Address.ToString()).Distinct().ToList();
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    /// <summary>An IPv4 address of a local network (RFC 1918: 10/8, 172.16/12, 192.168/16); VPNs such as Radmin and Hamachi hand out others.</summary>
    public static bool IsLocalNetwork(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
            return false;
        byte[] b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
    }
}
