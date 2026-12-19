using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using Anomaly.Contracts;
using Anomaly.Launcher.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Anomaly.Launcher.ViewModels;

/// <summary>A map the Host tab offers: the server's map json name and its display name.</summary>
public sealed record MapChoice(string Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>An address friends join the hosted server at, with its copy button.</summary>
public sealed class AddressRow(string address, Action<string> copy)
{
    public string Address => address;
    public IRelayCommand Copy => new RelayCommand(() => copy(address));
}

/// <summary>
/// The Host tab: a game server on this computer (<see cref="LocalServer"/>) running the version chosen on the Versions tab. Shows the
/// settings, the server's state in plain words (starting, ready, stopped, failed), the addresses friends join at, and its log.
/// Starting it (the downloads, via the home page's dialog) is <see cref="HomeViewModel"/>'s job; joining and stopping are here.
/// </summary>
public partial class HostViewModel : ViewModelBase
{
    public const int DefaultPort = 7777;

    /// <summary>
    /// The playable stations the server ships, plus the deathmatch arena (its map enables the mode). Test maps (armory, showroom,
    /// multiz_debug, outpost) are left out.
    /// </summary>
    public static IReadOnlyList<MapChoice> Maps { get; } =
    [
        new("metastation_tall", "MetaStation Tall"), new("metastation", "MetaStation"), new("tramstation", "Tramstation"),
        new("northstar", "NorthStar"), new("deathmatch_arena", "Deathmatch Arena"),
    ];

    static readonly IBrush StoppedBrush = Brush.Parse("#83909D"), StartingBrush = Brush.Parse("#FFD044"), ReadyBrush = Brush.Parse("#78D768"),
        FailedBrush = Brush.Parse("#FF7B86"), StoppingBrush = Brush.Parse("#BAC3CD");

    readonly LocalServer _server;
    readonly HubClient _hub;
    readonly Settings _settings;
    readonly ClientInstaller _clients;
    readonly DispatcherTimer _timer;
    HostState _shown;
    volatile bool _newLines;
    int _ticks;

    public HostViewModel(LocalServer server, HubClient hub, Settings settings, ClientInstaller clients, string? username)
    {
        (_server, _hub, _settings, _clients) = (server, hub, settings, clients);
        Port = (settings.HostPort ?? DefaultPort).ToString(CultureInfo.InvariantCulture);
        Map = Maps.FirstOrDefault(m => m.Id == settings.HostMap) ?? Maps[0];
        Player = username ?? settings.HostPlayer ?? "";
        server.Changed += OnServerChanged;
        server.Line += OnLine;
        Loc.Changed += ShowState;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick());
        _timer.Start();
        _shown = server.State;
        ShowState();
        ShowLog();
    }

    public LocalServer Server => _server;
    public bool IsWindows => OperatingSystem.IsWindows();

    [ObservableProperty]
    public partial string Port { get; set; }

    [ObservableProperty]
    public partial MapChoice Map { get; set; }

    /// <summary>The host's own name in the game.</summary>
    [ObservableProperty]
    public partial string Player { get; set; }

    [ObservableProperty]
    public partial bool JoinWhenReady { get; set; } = true;

    [ObservableProperty]
    public partial string? Error { get; set; }

    /// <summary>Result of the last copy.</summary>
    [ObservableProperty]
    public partial string? Notice { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStarting), nameof(IsReady), nameof(IsRunning), nameof(IsIdle), nameof(HasState), nameof(ShowFirewall), nameof(CanStop), nameof(IsBusy))]
    public partial HostState State { get; set; }

    /// <summary>The state box shows while a server runs or after it failed.</summary>
    public bool HasState => State != HostState.Stopped;

    /// <summary>Windows asks about network access when the server first starts; the box says so.</summary>
    public bool ShowFirewall => IsStarting && IsWindows;

    public bool IsStarting => State == HostState.Starting;
    public bool IsReady => State == HostState.Ready;
    public bool IsRunning => State is HostState.Starting or HostState.Ready or HostState.Stopping;
    public bool IsIdle => !IsRunning;
    public bool CanStop => State is HostState.Starting or HostState.Ready;

    /// <summary>Loading or shutting down: the box shows a progress bar.</summary>
    public bool IsBusy => State is HostState.Starting or HostState.Stopping;

    [ObservableProperty]
    public partial string StateTitle { get; set; } = "";

    [ObservableProperty]
    public partial string StateText { get; set; } = "";

    [ObservableProperty]
    public partial IBrush StateBrush { get; set; } = StoppedBrush;

    [ObservableProperty]
    public partial string LogText { get; set; } = "";

    [ObservableProperty]
    public partial bool HasLog { get; set; }

    public ObservableCollection<AddressRow> Addresses { get; } = [];

    [ObservableProperty]
    public partial bool NoAddresses { get; set; }

    [ObservableProperty]
    public partial string AddressHint { get; set; } = "";

    /// <summary>Null when the settings can start a server, otherwise what to fix. <paramref name="port"/> is the port to use.</summary>
    public string? Check(out int port)
    {
        if (!int.TryParse(Port.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1024 or > 65535)
            return Loc.Get("Host_BadPort");
        if (Player.Trim().Length == 0)
            return Loc.Get("Host_NeedName");
        return null;
    }

    /// <summary>Starts the server of an installed version with these settings, which are saved for next time.</summary>
    public void Begin(string version, string serverFolder, ClientDownload server, ClientBuild clientBuild, string clientKey, ClientDownload client, int port)
    {
        (_settings.HostPort, _settings.HostMap, _settings.HostPlayer) = (port, Map.Id, Player.Trim());
        _settings.Save();
        (Error, Notice) = (null, null);
        _server.Start(serverFolder, server, clientBuild, new HostRun(version, port, Map.Id, Player.Trim(), clientKey, client, JoinWhenReady));
    }

    /// <summary>Stops listening to the server: the page is being replaced (a logout) but the server keeps running.</summary>
    public void Detach()
    {
        _timer.Stop();
        _server.Changed -= OnServerChanged;
        _server.Line -= OnLine;
        Loc.Changed -= ShowState;
    }

    void OnLine(string line) => _newLines = true; // shown by the timer, not per line: a boot prints thousands

    void OnServerChanged() => Dispatcher.UIThread.Post(() =>
    {
        HostState was = _shown;
        _shown = _server.State;
        if (_shown == HostState.Starting)
            Error = null;
        ShowState();
        ShowLog();
        if (was == HostState.Starting && _shown == HostState.Ready && _server.Run is { JoinWhenReady: true })
            Play();
    });

    void Tick()
    {
        _ticks++;
        if (_newLines)
            ShowLog();
        if (State == HostState.Ready && _ticks % 5 == 0)
            _ = ShowPlayers();
    }

    void ShowLog()
    {
        _newLines = false;
        string[] lines = _server.Lines();
        LogText = string.Join('\n', lines);
        HasLog = lines.Length > 0;
    }

    void ShowState()
    {
        State = _server.State;
        StateBrush = State switch
        {
            HostState.Starting => StartingBrush,
            HostState.Ready => ReadyBrush,
            HostState.Failed => FailedBrush,
            HostState.Stopping => StoppingBrush,
            _ => StoppedBrush,
        };
        StateTitle = Loc.Get(State switch
        {
            HostState.Starting => "Host_StateStarting",
            HostState.Ready => "Host_StateReady",
            HostState.Failed => "Host_StateFailed",
            HostState.Stopping => "Host_StateStopping",
            _ => "Host_StateStopped",
        });
        ShowStateText();
        ShowAddresses();
        if (State == HostState.Ready)
            _ = ShowPlayers();
    }

    void ShowStateText()
    {
        StateText = State switch
        {
            HostState.Starting => Loc.Get("Host_StartingText"),
            HostState.Ready => Loc.Get("Host_ReadyText"),
            HostState.Failed => Loc.Format("Host_FailedText", _server.ExitCode ?? 0),
            HostState.Stopping => Loc.Get("Host_StoppingText"),
            _ => Loc.Get("Host_StoppedText"),
        };
    }

    void ShowAddresses()
    {
        Addresses.Clear();
        if (!IsRunning || _server.Run is not { } run)
            return;
        foreach (string address in LocalServer.LanAddresses())
            Addresses.Add(new AddressRow($"{address}:{run.Port}", Copy));
        NoAddresses = Addresses.Count == 0;
        AddressHint = Loc.Format("Host_AddressHint", run.Port);
    }

    async Task ShowPlayers()
    {
        if (_server.Run is not { } run)
            return;
        try
        {
            ServerStatus status = await _hub.StatusOf($"127.0.0.1:{run.Port}");
            if (State == HostState.Ready)
                StateText = Loc.Get("Host_ReadyText") + " " + Loc.Format("Servers_PlayersOf", status.Players, status.MaxPlayers) + ".";
        }
        catch (LauncherException)
        {
            // keep what the line said
        }
    }

    /// <summary>Starts the game connected to the hosted server.</summary>
    [RelayCommand]
    void Play()
    {
        if (_server.Run is not { } run)
            return;
        try
        {
            _clients.Start(run.ClientKey, run.Client, ["--connect=127.0.0.1:" + run.Port.ToString(CultureInfo.InvariantCulture), "--name=" + run.Player]);
            Error = null;
        }
        catch (LauncherException e)
        {
            Error = Loc.Error(e.Code);
        }
    }

    [RelayCommand]
    Task Stop()
    {
        Notice = null;
        return _server.Stop();
    }

    static TopLevel? Window => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    async void Copy(string address)
    {
        if (Window?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(address);
            Notice = Loc.Format("Host_Copied", address);
        }
    }

    /// <summary>The run's whole log with the home folder hidden, as the Logs tab copies the game's.</summary>
    [RelayCommand]
    async Task CopyLog()
    {
        if (_server.LogPath is not { } path || Window?.Clipboard is not { } clipboard)
            return;
        try
        {
            await clipboard.SetTextAsync(GameLogs.Shareable(path, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
            Notice = Loc.Get("Logs_CopiedText");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notice = Loc.Get("Logs_ReadFailed");
        }
    }

    [RelayCommand]
    void OpenLogFolder()
    {
        Directory.CreateDirectory(_server.LogFolder);
        Process.Start(new ProcessStartInfo(_server.LogFolder) { UseShellExecute = true });
    }
}
