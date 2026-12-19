using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
using Anomaly.Contracts;
using Anomaly.Launcher.Services;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Anomaly.Launcher.ViewModels;

/// <summary>A server list row; <paramref name="toggleFavorite"/> stars or unstars it.</summary>
public sealed class ServerRow(ServerEntry entry, bool favorite, Action<ServerRow> toggleFavorite)
{
    static readonly IBrush OnlineBrush = Brush.Parse("#78D768"), OfflineBrush = Brush.Parse("#83909D");

    public ServerEntry Entry => entry;
    public string Address => entry.Address;
    public bool Online => entry.Online;
    public bool IsFavorite => favorite;
    public IRelayCommand ToggleFavorite => new RelayCommand(() => toggleFavorite(this));
    public string Name => entry.Status.Name.Length > 0 ? entry.Status.Name : entry.Address;
    public string StateText => Loc.Get(entry.Online ? "Servers_Online" : "Servers_Offline");
    public IBrush StateBrush => entry.Online ? OnlineBrush : OfflineBrush;
    public string PlayersText => entry.Online ? $"{entry.Status.Players} / {entry.Status.MaxPlayers}" : "—";
    public string PlayersLine => Loc.Format("Servers_PlayersOf", entry.Status.Players, entry.Status.MaxPlayers);
    public string Description => entry.Status.Description.Length > 0 ? entry.Status.Description : Loc.Get("Servers_NoDescription");
    public string Mode => entry.Status.Mode;
    public string Map => entry.Status.Map;
    public string Version => entry.Status.Build?.Version ?? "";

    /// <summary>"Lobby" before the round starts, then the round's running time.</summary>
    public string RoundText =>
        !entry.Online ? "—"
        : entry.Status.RoundSeconds is not { } seconds ? Loc.Get("Servers_Lobby")
        : seconds < 3600 ? Loc.Format("Servers_RoundMinutes", seconds / 60)
        : Loc.Format("Servers_RoundHours", seconds / 3600, seconds / 60 % 60);
}

public sealed class NewsRow(NewsItem item)
{
    public string Date => item.Date;
    public string Title => Pick(item.Title);
    public string Body => Pick(item.Body);

    static string Pick(Dictionary<string, string>? texts) =>
        texts == null ? "" : texts.GetValueOrDefault(Loc.Language) ?? texts.GetValueOrDefault("en") ?? texts.Values.FirstOrDefault() ?? "";
}

/// <summary>
/// The main page: the server list with connection by address, game versions, news, game logs, settings and the profile button.
/// Without an account (the login page's "play without an account") everything except joining a server works.
/// </summary>
public partial class HomeViewModel : ViewModelBase
{
    public const int ServersTab = 0, HostTab = 1, VersionsTab = 2, NewsTab = 3, LogsTab = 4, SettingsTab = 5;

    readonly AppServices _services;
    readonly Action _logout;
    readonly DispatcherTimer _timer;
    List<ServerEntry> _all = [];
    CancellationTokenSource? _connectStop;
    TaskCompletionSource<bool>? _unofficialAnswer;

    public HomeViewModel(AppServices services, Action logout)
    {
        _services = services;
        _logout = logout;
        Language = new LanguagePicker(services.Settings);
        Logs = new LogsViewModel(services.LogsFolder ?? GameLogs.Folder);
        Versions = new VersionsViewModel(services.Releases ?? new GameReleases(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, Config.GameRepo),
            services.Installer, services.ServerInstaller ?? new ClientInstaller(new HttpClient { Timeout = TimeSpan.FromSeconds(30) },
                Path.Combine(Config.DataDir, "servers"), Config.OfficialKeyPem));
        Host = new HostViewModel(services.Host ?? new LocalServer(Path.Combine(Config.DataDir, "host")), services.Hub, services.Settings, Versions.Clients,
            services.Session.Username);
        if (!IsLoggedIn)
            SelectedTab = HostTab; // joining needs an account; hosting does not
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(30), DispatcherPriority.Background, (_, _) => RefreshCommand.Execute(null));
        _timer.Start();
        RefreshCommand.Execute(null);
        _ = LoadNews();
    }

    public string Username => _services.Session.Username ?? "";
    public bool IsLoggedIn => _services.Session.Username != null;
    public LanguagePicker Language { get; }
    public LogsViewModel Logs { get; }
    public VersionsViewModel Versions { get; }
    public HostViewModel Host { get; }
    public string ClientsFolder => _services.Installer.ClientsDir;
    public string Version => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "";

    /// <summary>Notices that the font and icon licenses require shipping with the program (THIRD-PARTY-NOTICES.txt).</summary>
    public static string Licenses
    {
        get
        {
            using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("THIRD-PARTY-NOTICES.txt");
            return stream == null ? "" : new StreamReader(stream).ReadToEnd();
        }
    }

    [ObservableProperty]
    public partial int SelectedTab { get; set; }

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectSelectedCommand))]
    public partial ServerRow? Selected { get; set; }

    [ObservableProperty]
    public partial string DirectAddress { get; set; } = "";

    [ObservableProperty]
    public partial string? ListError { get; set; }

    /// <summary>False until the hub's list has loaded (or failed) once.</summary>
    [ObservableProperty]
    public partial bool Loaded { get; set; }

    /// <summary>The selected server's banner; null when none or not loaded yet, and the station picture is shown.</summary>
    [ObservableProperty]
    public partial Bitmap? SelectedBanner { get; set; }

    // TODO: every banner seen is cached for the session; evict old ones if the list grows to hundreds of servers.
    readonly Dictionary<string, Bitmap?> _banners = [];

    public ObservableCollection<ServerRow> Servers { get; } = [];
    public ObservableCollection<NewsRow> News { get; } = [];

    // Dialog over the page while connecting: progress, the unofficial-client question, or a failure.
    [ObservableProperty]
    public partial bool ConnectOpen { get; set; }

    [ObservableProperty]
    public partial string ConnectTitle { get; set; } = "";

    [ObservableProperty]
    public partial string ConnectStatus { get; set; } = "";

    [ObservableProperty]
    public partial double ConnectProgress { get; set; }

    [ObservableProperty]
    public partial bool ProgressUnknown { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWorking))]
    public partial bool AskingUnofficial { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWorking))]
    public partial string? ConnectError { get; set; }

    public bool IsWorking => !AskingUnofficial && ConnectError == null;

    partial void OnSearchChanged(string value) => ShowServers();

    // The game writes new logs while the launcher is open, so reload the list whenever the tab is shown.
    partial void OnSelectedTabChanged(int value)
    {
        if (value == LogsTab)
            Logs.Refresh();
        else if (value is VersionsTab or HostTab)
            _ = Versions.Load(); // ask GitHub only when a tab that needs the versions is first shown
    }

    [RelayCommand]
    async Task Refresh()
    {
        if (!IsLoggedIn) // the list is for joining, which needs an account: leave it empty and ask to log in
        {
            Loaded = true;
            return;
        }
        try
        {
            _all = await _services.Hub.Servers();
            ListError = null;
        }
        catch (LauncherException e)
        {
            ListError = Loc.Error(e.Code);
        }
        Loaded = true;
        ShowServers();
    }

    /// <summary>The list as filtered by the search: starred servers first, then online ones, fullest first.</summary>
    void ShowServers()
    {
        string search = Search.Trim();
        string? selected = Selected?.Address;
        HashSet<string> favorites = _services.Settings.Favorites;
        Servers.Clear();
        foreach (ServerEntry entry in _all
            .Where(e => e.Status.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || e.Address.Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(e => favorites.Contains(e.Address)).ThenByDescending(e => e.Online).ThenByDescending(e => e.Status.Players))
            Servers.Add(new ServerRow(entry, favorites.Contains(entry.Address), ToggleFavorite));
        Selected = Servers.FirstOrDefault(row => row.Address == selected);
    }

    void ToggleFavorite(ServerRow row)
    {
        if (!_services.Settings.Favorites.Remove(row.Address))
            _services.Settings.Favorites.Add(row.Address);
        _services.Settings.Save();
        ShowServers();
    }

    partial void OnSelectedChanged(ServerRow? value) => _ = ShowBanner(value?.Entry.Banner);

    async Task ShowBanner(string? name)
    {
        if (name != null && !_banners.ContainsKey(name))
        {
            Bitmap? bitmap = null;
            try
            {
                using var stream = new MemoryStream(await _services.Hub.Banner(name));
                bitmap = Bitmap.DecodeToWidth(stream, 1200);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // unreachable or not a decodable image: the station picture stands in
            }
            _banners[name] = bitmap;
        }
        if (Selected?.Entry.Banner == name) // still selected
            SelectedBanner = name == null ? null : _banners[name];
    }

    async Task LoadNews()
    {
        try
        {
            foreach (NewsItem item in (await _services.Hub.News()).Take(50))
                News.Add(new NewsRow(item));
        }
        catch (LauncherException)
        {
            // leave the tab empty
        }
    }

    bool CanConnectSelected => Selected is { Online: true };

    [RelayCommand(CanExecute = nameof(CanConnectSelected))]
    Task ConnectSelected() => Connect(Selected!.Address, Selected.Entry.Status);

    [RelayCommand]
    Task ConnectDirect() => Connect(ServerAddress.Normalize(DirectAddress), null);

    /// <summary>Installs or updates the server's client if needed and starts it; <paramref name="status"/> is null for an address typed by hand.</summary>
    async Task Connect(string? address, ServerStatus? status)
    {
        OpenDialog(status?.Name ?? address ?? DirectAddress);
        try
        {
            if (!IsLoggedIn)
                throw new LauncherException("login_required");
            if (address == null)
                throw new LauncherException("invalid_server");
            status ??= await _services.Hub.StatusOf(address);
            if (status.Name.Length > 0)
                ConnectTitle = status.Name;
            ClientDownload download = ClientInstaller.DownloadFor(status.Build) ?? throw new LauncherException("no_client");

            if (!await Install(_services.Installer, address, download, _services.Installer.IsOfficial(status.Build!, download), "Connect_Downloading"))
                return;

            (ProgressUnknown, ConnectStatus) = (true, Loc.Get("Connect_Starting"));
            string token = await _services.Session.GameToken(address);
            _services.Installer.Launch(address, download, Username, token);
            ConnectOpen = false;
        }
        catch (LauncherException e) when (e.Code is "unauthorized" or "invalid_credentials")
        {
            Logout(); // the hub no longer accepts this login
        }
        catch (LauncherException e)
        {
            ConnectError = Loc.Error(e.Code);
        }
        catch (OperationCanceledException)
        {
            ConnectOpen = false;
        }
    }

    void OpenDialog(string title)
    {
        _connectStop = new CancellationTokenSource();
        (ConnectOpen, ConnectTitle, ConnectError, AskingUnofficial) = (true, title, null, false);
        (ProgressUnknown, ConnectStatus) = (true, Loc.Get("Connect_Checking"));
    }

    /// <summary>Asks about a build the project did not sign (once per build), then installs it under <paramref name="key"/> unless already there; false if the player declined.</summary>
    async Task<bool> Install(ClientInstaller installer, string key, ClientDownload download, bool official, string downloading)
    {
        if (!official && !_services.Settings.AcceptedBuilds.Contains(download.Sha256))
        {
            _unofficialAnswer = new TaskCompletionSource<bool>();
            AskingUnofficial = true;
            bool run = await _unofficialAnswer.Task;
            AskingUnofficial = false;
            if (!run)
            {
                ConnectOpen = false;
                return false;
            }
            _services.Settings.AcceptedBuilds.Add(download.Sha256); // ask once per build, not per start
            _services.Settings.Save();
        }
        if (!installer.IsInstalled(key, download))
        {
            ConnectStatus = Loc.Get(downloading);
            var progress = new Progress<double>(done =>
            {
                ProgressUnknown = done < 0;
                ConnectProgress = done * 100;
                if (done < 0)
                    ConnectStatus = Loc.Get("Connect_Unpacking");
            });
            await installer.Install(key, download, progress, _connectStop!.Token);
        }
        return true;
    }

    /// <summary>Installs the selected version's client if needed and starts it at the game's address form.</summary>
    [RelayCommand]
    Task PlayVersion() => RunVersion(editor: false);

    /// <summary>Installs the selected version's client if needed and starts the map editor that comes with it.</summary>
    [RelayCommand]
    Task OpenEditor() => RunVersion(editor: true);

    async Task RunVersion(bool editor)
    {
        if (Versions is not { Selected: { } row, Client: { } download, ClientBuild: { } build })
            return;
        OpenDialog(Loc.Format("Versions_Title", row.Version));
        try
        {
            if (!await Install(Versions.Clients, Versions.ClientKey, download, Versions.Clients.IsOfficial(build, download), "Connect_Downloading"))
                return;
            (ProgressUnknown, ConnectStatus) = (true, Loc.Get("Connect_Starting"));
            if (editor)
                Versions.Clients.StartEditor(Versions.ClientKey, download);
            else
                Versions.Clients.Start(Versions.ClientKey, download);
            ConnectOpen = false;
        }
        catch (LauncherException e)
        {
            ConnectError = Loc.Error(e.Code);
        }
        catch (OperationCanceledException)
        {
            ConnectOpen = false;
        }
        Versions.Changed();
    }

    /// <summary>Downloads the selected version's server for this system and opens its folder, where run-server starts it.</summary>
    [RelayCommand]
    async Task DownloadServer()
    {
        if (Versions is not { Selected: { } row, Server: { } download, ServerBuild: { } build })
            return;
        OpenDialog(Loc.Format("Versions_ServerTitle", row.Version));
        try
        {
            bool official = BuildSignature.IsOfficial(Config.OfficialKeyPem, build.Version, LauncherUpdater.Platform ?? "", download, BuildSignature.Server);
            if (!await Install(Versions.Servers, Versions.ServerKey, download, official, "Versions_DownloadingServer"))
                return;
            ConnectOpen = false;
            OpenFolder(Path.GetDirectoryName(Path.Combine(Versions.Servers.FolderOf(Versions.ServerKey), "current", download.Executable))!);
        }
        catch (LauncherException e)
        {
            ConnectError = Loc.Error(e.Code);
        }
        catch (OperationCanceledException)
        {
            ConnectOpen = false;
        }
        Versions.Changed();
    }

    /// <summary>
    /// Hosts a game: installs the version's server and client if needed (same dialog as joining), then starts the server. The Host tab
    /// shows it starting and launches the game once it accepts players.
    /// </summary>
    [RelayCommand]
    async Task HostStart()
    {
        if (Host.Check(out int port) is { } problem)
        {
            Host.Error = problem;
            return;
        }
        if (Versions is not { Selected: { } row, Client: { } client, ClientBuild: { } clientBuild, Server: { } server, ServerBuild: { } serverBuild })
        {
            Host.Error = Loc.Get(Versions.Loading || Versions.Selected == null ? "Host_VersionLoading" : "Versions_NoServer");
            return;
        }
        if (!LocalServer.PortFree(port))
        {
            Host.Error = Loc.Format("Host_PortBusy", port);
            return;
        }
        Host.Error = null;
        OpenDialog(Loc.Format("Host_DialogTitle", row.Version));
        try
        {
            bool official = BuildSignature.IsOfficial(Config.OfficialKeyPem, serverBuild.Version, LauncherUpdater.Platform ?? "", server, BuildSignature.Server);
            if (!await Install(Versions.Servers, Versions.ServerKey, server, official, "Versions_DownloadingServer"))
                return;
            if (!await Install(Versions.Clients, Versions.ClientKey, client, Versions.Clients.IsOfficial(clientBuild, client), "Connect_Downloading"))
                return;
            Host.Begin(row.Version, Versions.Servers.FolderOf(Versions.ServerKey), server, clientBuild, Versions.ClientKey, client, port);
            ConnectOpen = false;
        }
        catch (LauncherException e)
        {
            ConnectError = Loc.Error(e.Code);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ConnectError = Loc.Error("host_failed");
        }
        catch (OperationCanceledException)
        {
            ConnectOpen = false;
        }
        Versions.Changed();
    }

    [RelayCommand]
    void OpenVersionFolder() => OpenFolder(Versions.Clients.FolderOf(Versions.ClientKey));

    [RelayCommand]
    void DeleteVersion()
    {
        try
        {
            Versions.Clients.Delete(Versions.ClientKey);
            Versions.Servers.Delete(Versions.ServerKey);
            Versions.Error = null;
        }
        catch (LauncherException e)
        {
            Versions.Error = Loc.Error(e.Code);
        }
        Versions.Changed();
    }

    static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    }

    [RelayCommand]
    void AnswerUnofficial(string answer) => _unofficialAnswer?.TrySetResult(answer == "run");

    /// <summary>Cancel while working, Close after a failure.</summary>
    [RelayCommand]
    void CloseConnect()
    {
        _connectStop?.Cancel();
        if (ConnectError != null)
            ConnectOpen = false;
    }

    [RelayCommand]
    static void OpenDiscord() => LoginViewModel.OpenLink(Config.DiscordUrl);

    [RelayCommand]
    static void OpenYouTube() => LoginViewModel.OpenLink(Config.YouTubeUrl);

    [RelayCommand]
    void OpenClientsFolder() => OpenFolder(ClientsFolder);

    [RelayCommand]
    void Logout()
    {
        _timer.Stop();
        _connectStop?.Cancel();
        Host.Detach(); // the server keeps running; the next page shows it
        _logout();
    }
}
