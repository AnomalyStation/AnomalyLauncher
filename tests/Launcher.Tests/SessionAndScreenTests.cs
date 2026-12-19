using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Anomaly.Contracts;
using Anomaly.Hub.Tests;
using Anomaly.Launcher.Services;
using Anomaly.Launcher.ViewModels;
using Anomaly.Launcher.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Anomaly.Launcher.Tests;

/// <summary>The launcher's client code against the real hub on a test server.</summary>
public sealed class SessionTests : IDisposable
{
    readonly HubFixture _hubServer = new();
    readonly string _dir = Directory.CreateTempSubdirectory("anomaly-launcher-test-").FullName;

    public void Dispose()
    {
        _hubServer.Dispose();
        Directory.Delete(_dir, true);
    }

    [Fact]
    public async Task ARememberedLoginSurvivesARestartWithoutKeepingThePassword()
    {
        var hub = new HubClient("http://localhost/", _hubServer.Server.CreateHandler());
        string file = Path.Combine(_dir, "session.dat");

        await hub.Register("alice", "alice@example.org", "correct horse");
        Assert.Equal("username_taken", (await Assert.ThrowsAsync<LauncherException>(() => hub.Register("alice", "other@example.org", "correct horse"))).Code);
        var session = new Session(hub, file);
        Assert.Equal("email_not_confirmed", (await Assert.ThrowsAsync<LauncherException>(() => session.Login("alice", "correct horse", true))).Code);
        await HubFixture.Confirm(_hubServer.CreateClient(), HubFixture.LinkIn((await _hubServer.NextMail()).Body));
        Assert.Equal("invalid_credentials", (await Assert.ThrowsAsync<LauncherException>(() => session.Login("alice", "wrong", true))).Code);

        // Not remembered: nothing on disk, and the next start asks to log in.
        await session.Login("alice@example.org", "correct horse", remember: false);
        Assert.Equal("alice", session.Username);
        Assert.False(File.Exists(file));
        Assert.False(await new Session(hub, file).Restore());

        // Remembered: the refresh token is stored, never the password, and not as readable text on Windows.
        await session.Login("alice", "correct horse", remember: true);
        string kept = Encoding.Latin1.GetString(File.ReadAllBytes(file));
        Assert.DoesNotContain("correct horse", kept);
        if (OperatingSystem.IsWindows())
            Assert.DoesNotContain(SecretFile.Read(file)!, kept);

        var restarted = new Session(hub, file);
        Assert.True(await restarted.Restore());
        Assert.Equal("alice", restarted.Username);

        // The game token is valid for the requested server only.
        string token = await restarted.GameToken("play.example.org:7777");
        using ECDsa key = ECDsa.Create();
        key.ImportFromPem(await _hubServer.CreateClient().GetStringAsync("/auth/game-token-key"));
        Assert.Equal("alice", GameToken.Verify(key, token, "play.example.org:7777", DateTimeOffset.UtcNow)?.Username);

        // A hub outage (502) is not a refusal: the stored login is kept, also when logging out without being logged in.
        string refresh = SecretFile.Read(file)!;
        var down = new Session(new HubClient("http://localhost/", new Answer(HttpStatusCode.BadGateway)), file);
        Assert.False(await down.Restore());
        await down.Logout();
        Assert.Equal(refresh, SecretFile.Read(file));
        // Logging in during an outage reports the hub as down.
        var downHub = new HubClient("http://localhost/", new Answer(HttpStatusCode.BadGateway));
        var loginDown = new LoginViewModel(new AppServices(downHub, down, Settings.Load(Path.Combine(_dir, "down-settings.json")),
            new ClientInstaller(new HttpClient(), Path.Combine(_dir, "down-clients"), null)), () => { }, () => { }) { Login = "alice", Password = "secret" };
        await loginDown.SignInCommand.ExecuteAsync(null);
        Assert.Equal(Loc.Get("Login_HubDown"), loginDown.Error);

        // Logging out removes the stored token and ends the login on the hub.
        await restarted.Logout();
        Assert.False(File.Exists(file));
        Assert.Equal("unauthorized", (await Assert.ThrowsAsync<LauncherException>(() => restarted.GameToken("play.example.org:7777"))).Code);
        Assert.Equal("invalid_credentials", (await Assert.ThrowsAsync<LauncherException>(() => hub.Refresh(refresh))).Code);

        // A stored token the hub refuses is discarded.
        SecretFile.Write(file, "not a token");
        Assert.False(await new Session(hub, file).Restore());
        Assert.False(File.Exists(file));
    }

    sealed class Answer(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("<html>502 Bad Gateway</html>") });
    }

    [Fact]
    public void TheHubIsReachedOverHttpsOnly()
    {
        Assert.Throws<ArgumentException>(() => new HubClient("http://hub.example.org"));
        _ = new HubClient("https://hub.example.org");
        _ = new HubClient("http://localhost:5080");
    }
}

/// <summary>Builds and renders every screen off screen; ANOMALY_SCREENSHOTS=folder also saves the images.</summary>
public sealed class ScreenTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("anomaly-launcher-test-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont();

    /// <summary>The main server's banner image.</summary>
    static readonly byte[] Banner = File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "src", "Launcher", "Assets", "station.jpg"));

    static readonly List<ServerEntry> Servers =
    [
        new("play.anomaly.example:7777", true, new ServerStatus("Anomaly Station: Main", "The main server.\n\n" + string.Concat(Enumerable.Repeat("Medium roleplay, rounds of about an hour and a half. New players are welcome. ", 12)), 23, 64, 4380,
            new ClientBuild("0.31.0", new() { [ClientInstaller.Platform ?? "win-x64"] = new("https://cdn.example.org/c.zip", new string('a', 64), 1000, "win-x64/Ss3d.Client.exe") }),
            "Medium roleplay", "MetaStation"), ServerBanner.NameOf(Banner, ".jpg")),
        new("test.anomaly.example:7777", true, new ServerStatus("Test server", "", 2, 32, null, null)),
        new("eu.anomaly.example:7777", false, new ServerStatus("Anomaly Station: EU", "", 0, 0, null, null)),
    ];

    static readonly List<NewsItem> News =
    [
        new("2026-11-16", new() { ["en"] = "The launcher is here", ["ru"] = "Лаунчер готов" },
            new() { ["en"] = "Log in, pick a server and play: the launcher keeps each server's game client up to date.", ["ru"] = "Войдите, выберите сервер и играйте: лаунчер сам обновляет игровой клиент каждого сервера." }),
    ];

    [Fact]
    public async Task EveryScreenBuildsAndDrawsInBothLanguages()
    {
        var hub = new HubClient("http://localhost/", new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/servers" => Json(Servers),
            "/news" => Json(News),
            "/auth/login" => Json(new TokenResponse("access", "refresh", 3600)),
            "/auth/me" => Json(new AccountInfo("alice", "alice@example.org")),
            var path when path == "/banners/" + Servers[0].Banner => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Banner) },
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        }));
        string logs = Directory.CreateDirectory(Path.Combine(_dir, "logs")).FullName;
        foreach ((string name, int hoursAgo) in new[] { ("godot.log", 0), ("godot2026-12-11T09.58.55.log", 2), ("godot2026-12-11T09.54.45.log", 30) })
        {
            File.WriteAllText(Path.Combine(logs, name), string.Concat(Enumerable.Range(0, 60).Select(i =>
                $"[{i:000}] {(i % 7 == 3 ? "ERROR: res://scripts/Play/HudChrome.cs:42 - Object reference not set to an instance of an object. at Anomaly.Client.Play.HudChrome.Refresh(Anomaly.Client.Play.HudState state, System.Boolean force) in HudChrome.cs:line 42" : "Anomaly Station client: loaded MetaStation chunk " + i)}\n")));
            File.SetLastWriteTime(Path.Combine(logs, name), DateTime.Now.AddHours(-hoursAgo));
        }
        var services = new AppServices(hub, new Session(hub, Path.Combine(_dir, "session.dat")), Settings.Load(Path.Combine(_dir, "settings.json")),
            new ClientInstaller(new HttpClient(), Path.Combine(_dir, "clients"), null), LogsFolder: logs,
            Releases: new GameReleases(GameReleasesTests.FakeGitHub(ClientInstaller.Platform ?? "win-x64"), "owner/game"),
            ServerInstaller: new ClientInstaller(new HttpClient(), Path.Combine(_dir, "servers"), null), Host: new LocalServer(Path.Combine(_dir, "host")));

        using HeadlessUnitTestSession avalonia = HeadlessUnitTestSession.StartNew(typeof(ScreenTests));
        await avalonia.Dispatch(async () =>
        {
            Loc.Set("en");
            // The launcher's own update, refused here: the player is told and can continue with the current launcher.
            var updater = new LauncherUpdater(new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))),
                "https://hub.example.org/download/launcher-build.json", null, new Version(0, 2, 0), Path.Combine(_dir, "AnomalyLauncher.exe"));
            File.WriteAllText(Path.Combine(_dir, "AnomalyLauncher.exe"), "");
            var newer = new LauncherUpdate(new Version(0, 3, 0),
                new ClientDownload("https://hub.example.org/download/AnomalyLauncher.exe", new string('a', 64), 1000, "AnomalyLauncher.exe"));
            bool skipped = false;
            var update = new UpdateViewModel(updater, newer, () => skipped = true, _ => Assert.Fail("nothing was installed to start"));
            Shot<UpdateView>("0-update-en", update);
            Loc.Set("ru");
            await update.Run();
            Assert.Equal(Loc.Get("Error_update_failed"), update.Error);
            Shot<UpdateView>("0-update-failed-ru", update);
            update.SkipCommand.Execute(null);
            Assert.True(skipped);
            Loc.Set("en");

            var login = new LoginViewModel(services, () => { }, () => { }) { Login = "alice", Password = "secret" };
            Shot<LoginView>("1-login-en", login);
            // The whole window: the title row shows the launcher name and version (headless windows have no title bar).
            var main = new MainWindow { DataContext = new MainViewModel(services) };
            main.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(main.GetVisualDescendants().OfType<TextBlock>(), t => t.Name == "VersionText" && t.Text is { Length: > 0 });
            main.Close();
            login.ShowCommand.Execute("Register");
            Shot<LoginView>("2-register-en", login);
            Loc.Set("ru");
            login.ShowCommand.Execute("Forgot");
            Shot<LoginView>("3-forgot-ru", login);
            login.ShowCommand.Execute("SignIn");
            login.Login = "";
            Shot<LoginView>("1-login-ru-1440", login, 1440, 900);
            login.Login = "alice";
            await login.SignInCommand.ExecuteAsync(null);
            Assert.Equal("alice", services.Session.Username);

            var home = new HomeViewModel(services, () => { });
            await Until(() => home.Servers.Count == 3 && home.News.Count == 1);
            Assert.Equal(["Anomaly Station: Main", "Test server", "Anomaly Station: EU"], home.Servers.Select(row => row.Name));
            Assert.Equal(("1 ч 13 мин", "Лобби", "—"), (home.Servers[0].RoundText, home.Servers[1].RoundText, home.Servers[2].RoundText));
            Assert.Equal(("23 / 64", "Онлайн", "Офлайн"), (home.Servers[0].PlayersText, home.Servers[0].StateText, home.Servers[2].StateText));
            home.Selected = home.Servers[0];
            Assert.Equal(("Medium roleplay", "MetaStation", "0.31.0"), (home.Selected.Mode, home.Selected.Map, home.Selected.Version));
            await Until(() => home.SelectedBanner != null); // fetched from the hub and verified against its hash name
            Shot<HomeView>("4-servers-ru", home);
            Shot<HomeView>("4-servers-ru-1440", home, 1440, 900);
            Shot<HomeView>("4-servers-ru-1920", home, 1920, 1080);
            home.SelectedTab = HomeViewModel.VersionsTab;
            Shot<HomeView>("5-versions-ru-1920", home, 1920, 1080);
            home.SelectedTab = HomeViewModel.ServersTab;
            HeaderSpansAWideWindow(home);

            // Starring a server moves it to the top and is persisted; it does not select the server.
            home.Servers[1].ToggleFavorite.Execute(null);
            Assert.Equal(["Test server", "Anomaly Station: Main", "Anomaly Station: EU"], home.Servers.Select(row => row.Name));
            Assert.True(home.Servers[0].IsFavorite);
            Assert.Equal(["test.anomaly.example:7777"], Settings.Load(Path.Combine(_dir, "settings.json")).Favorites);
            Assert.Equal("Anomaly Station: Main", home.Selected?.Name);
            Shot<HomeView>("4-servers-favorite-ru", home);
            home.Servers[0].ToggleFavorite.Execute(null);
            Assert.Empty(services.Settings.Favorites);
            home.Selected = home.Servers[2];
            Shot<HomeView>("4-servers-offline-ru", home);

            home.Search = "test";
            Assert.Equal(["Test server"], home.Servers.Select(row => row.Name));
            home.Search = "";
            Assert.False(home.ConnectSelectedCommand.CanExecute(null), "nothing is selected after the search");
            home.Selected = home.Servers[2];
            Assert.False(home.ConnectSelectedCommand.CanExecute(null), "an offline server cannot be joined");

            Loc.Set("en");
            home.Selected = home.Servers[0];
            Task connecting = home.ConnectSelectedCommand.ExecuteAsync(null);
            await Until(() => home.AskingUnofficial);
            Shot<HomeView>("5-unofficial-en", home); // unsigned build: nothing is downloaded before the player agrees
            home.AnswerUnofficialCommand.Execute("cancel");
            await connecting;
            Assert.False(home.ConnectOpen);
            Assert.Empty(services.Settings.AcceptedBuilds);

            home.DirectAddress = "not an address/";
            await home.ConnectDirectCommand.ExecuteAsync(null);
            Assert.Equal(Loc.Get("Error_invalid_server"), home.ConnectError);
            Shot<HomeView>("6-error-en", home);
            home.CloseConnectCommand.Execute(null);

            home.SelectedTab = HomeViewModel.VersionsTab;
            await Until(() => home.Versions.Notes.Length > 0);
            Assert.Equal(["1.24.0-pre-alpha (latest)", "1.23.0-pre-alpha"], home.Versions.Versions.Select(v => v.Text));
            Assert.Equal((false, true, true), (home.Versions.Installed, home.Versions.HasServer, home.Versions.CanPlay));
            Shot<HomeView>("6-versions-en", home);
            home.Versions.Selected = home.Versions.Versions[1];
            await Until(() => home.Versions.Notes == Loc.Get("Versions_NoNotes"));
            Assert.False(home.Versions.HasServer); // release predates server manifests
            Shot<HomeView>("6-versions-older-en", home);

            // Hosting: settings, then a fake server starting and becoming ready, with its log.
            home.SelectedTab = HomeViewModel.HostTab;
            Assert.Equal(("alice", "7777"), (home.Host.Player, home.Host.Port));
            Shot<HomeView>("6-host-en", home);
            home.Host.Port = "80";
            await home.HostStartCommand.ExecuteAsync(null);
            Assert.Equal(Loc.Get("Host_BadPort"), home.Host.Error);
            Assert.False(home.ConnectOpen);
            home.Host.Port = "7777";
            // Starting: a fake server that never reports ready, stopped after the screenshot.
            home.Host.Server.Start(LocalServerTests.FakeServer(ready: false, code: 0), new HostRun("1.24.0-pre-alpha", 7777, "metastation_tall",
                "alice", "version-1.24.0-pre-alpha", home.Versions.Client!, JoinWhenReady: false));
            await Until(() => home.Host.IsStarting && home.Host.HasLog);
            Shot<HomeView>("6-host-starting-en", home);
            Loc.Set("ru");
            Shot<HomeView>("6-host-starting-ru", home);
            Loc.Set("en");
            await home.Host.StopCommand.ExecuteAsync(null);
            await Until(() => home.Host.State == HostState.Stopped);
            home.Host.Server.Start(LocalServerTests.FakeServer(ready: true, code: 0), new HostRun("1.24.0-pre-alpha", 7777, "metastation_tall",
                "alice", "version-1.24.0-pre-alpha", home.Versions.Client!, JoinWhenReady: false));
            await Until(() => home.Host.IsReady);
            Assert.True(home.Host.HasLog);
            Shot<HomeView>("6-host-ready-en", home);
            Loc.Set("ru");
            Shot<HomeView>("6-host-ready-ru", home);
            Loc.Set("en");
            // The log follows the newest line; long lines wrap.
            var logWindow = new Window { Width = 1280, Height = 800, Content = home };
            logWindow.Show();
            Dispatcher.UIThread.RunJobs();
            home.Host.LogText = string.Join('\n', Enumerable.Range(0, 120).Select(i => $"[{i}] " + string.Concat(Enumerable.Repeat("a long server line ", 12))));
            for (int i = 0; i < 5; i++)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
            var logScroll = logWindow.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "HostLog").GetVisualDescendants().OfType<ScrollViewer>().First();
            Assert.True(logScroll.Offset.Y >= logScroll.Extent.Height - logScroll.Viewport.Height - 1,
                $"the log stops at {logScroll.Offset.Y} of {logScroll.Extent.Height - logScroll.Viewport.Height}");
            logWindow.Close();
            await home.Host.StopCommand.ExecuteAsync(null);
            await Until(() => home.Host.State == HostState.Stopped);

            home.SelectedTab = HomeViewModel.NewsTab;
            Shot<HomeView>("7-news-en", home);
            home.SelectedTab = HomeViewModel.LogsTab;
            Assert.Equal(3, home.Logs.Logs.Count);
            Assert.True(home.Logs.Logs[0].IsLast);
            Assert.StartsWith("[000]", home.Logs.Text); // newest run first
            Shot<HomeView>("7-logs-en", home);
            home.Logs.SelectedDay = home.Logs.Days[^1]; // previous day: one run
            Assert.Single(home.Logs.Logs);
            Loc.Set("ru");
            home.Logs.Refresh();
            Shot<HomeView>("7-logs-day-ru", home);
            Loc.Set("en");
            home.SelectedTab = HomeViewModel.SettingsTab;
            Assert.Contains("SIL Open Font License", HomeViewModel.Licenses); // font and icon license notices are bundled
            Shot<HomeView>("8-settings-en", home);
            home.LogoutCommand.Execute(null);

            // Without an account: the versions page comes first and servers cannot be joined.
            await services.Session.Logout(); // as the window does when returning to the login page
            Loc.Set("ru");
            var offline = new HomeViewModel(services, () => { });
            Assert.False(offline.IsLoggedIn);
            Assert.Equal(HomeViewModel.HostTab, offline.SelectedTab);
            await Until(() => offline.Versions.Notes.Length > 0);
            offline.SelectedTab = HomeViewModel.VersionsTab;
            Shot<HomeView>("9-versions-offline-ru", offline);
            await offline.RefreshCommand.ExecuteAsync(null);
            Assert.Empty(offline.Servers); // joining needs an account
            offline.SelectedTab = HomeViewModel.ServersTab;
            Shot<HomeView>("9-servers-offline-ru", offline);
            offline.SelectedTab = HomeViewModel.HostTab;
            Assert.Equal("", offline.Host.Player); // no account: no player name
            Shot<HomeView>("9-host-offline-ru", offline);
            offline.DirectAddress = "play.example.org";
            await offline.ConnectDirectCommand.ExecuteAsync(null);
            Assert.Equal(Loc.Get("Error_login_required"), offline.ConnectError);
            // Detach pages from language changes; the next test switches the language on its own UI thread.
            home.Host.Detach();
            offline.Host.Detach();
            Loc.Set("en");
            return 0;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task TheHeaderAndTheHeadingsFitTheSmallestWindowWithTheLongestName()
    {
        var hub = new HubClient("http://localhost/", new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/servers" => Json(Servers),
            "/auth/login" => Json(new TokenResponse("access", "refresh", 3600)),
            "/auth/me" => Json(new AccountInfo(new string('W', 24), "w@example.org")), // the longest allowed name in the widest letter
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        }));
        var services = new AppServices(hub, new Session(hub, Path.Combine(_dir, "session.dat")), Settings.Load(Path.Combine(_dir, "settings.json")),
            new ClientInstaller(new HttpClient(), Path.Combine(_dir, "clients"), null), LogsFolder: _dir,
            Releases: new GameReleases(GameReleasesTests.FakeGitHub(ClientInstaller.Platform ?? "win-x64"), "owner/game"),
            ServerInstaller: new ClientInstaller(new HttpClient(), Path.Combine(_dir, "servers"), null), Host: new LocalServer(Path.Combine(_dir, "host")));

        using HeadlessUnitTestSession avalonia = HeadlessUnitTestSession.StartNew(typeof(ScreenTests));
        await avalonia.Dispatch(async () =>
        {
            foreach (bool loggedIn in new[] { true, false })
                foreach (string language in new[] { "en", "ru" })
                {
                    Loc.Set(language);
                    if (loggedIn)
                        await new LoginViewModel(services, () => { }, () => { }) { Login = "w", Password = "secret" }.SignInCommand.ExecuteAsync(null);
                    else
                        await services.Session.Logout();
                    var home = new HomeViewModel(services, () => { });
                    for (int tab = 0; tab <= HomeViewModel.SettingsTab; tab++)
                    {
                        home.SelectedTab = tab;
                        var window = new Window { Width = 1280, Height = 800, Content = home }; // smallest window, in page units (MainWindow.Scale)
                        window.Show();
                        Dispatcher.UIThread.RunJobs();
                        string where = $"{language}, logged in {loggedIn}, tab {tab}";
                        // Nothing in the header passes the right edge; the language list is the last control.
                        foreach (Control control in window.GetVisualDescendants().OfType<Control>().Where(c => c is Button or ComboBox && c.IsEffectivelyVisible))
                            if (control.TranslatePoint(new Point(control.Bounds.Width, 0), window) is { } right)
                                Assert.True(right.X <= window.Width + 0.5, $"{where}: a {control.GetType().Name} ends at {right.X}");
                        // A heading is not clipped.
                        foreach (TextBlock heading in window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("h2") && t.IsEffectivelyVisible))
                        {
                            heading.Measure(Size.Infinity);
                            Assert.True(heading.DesiredSize.Width <= heading.Bounds.Width + 0.5, $"{where}: \"{heading.Text}\" is cut");
                        }
                        window.Close();
                    }
                    home.Host.Detach();
                }
            Loc.Set("en");
            return 0;
        }, CancellationToken.None);
    }

    static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 500 && !done(); i++)
            await Task.Delay(10);
        Assert.True(done(), "the screen did not get there in time");
    }

    static string ThisFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    /// <summary>In a wide window the logo stays at the left edge and the language list at the right.</summary>
    static void HeaderSpansAWideWindow(ViewModelBase page)
    {
        var window = new Window { Width = 2400, Height = 1000, Content = page };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var logo = window.GetVisualDescendants().OfType<Image>().First();
        var language = window.GetVisualDescendants().OfType<ComboBox>().First(c => c.Classes.Contains("quiet"));
        double left = logo.TranslatePoint(new Point(0, 0), window)!.Value.X;
        double right = language.TranslatePoint(new Point(language.Bounds.Width, 0), window)!.Value.X;
        Assert.True(left < 60, $"the logo starts at {left}");
        Assert.True(right > window.Width - 60, $"the language list ends at {right}");
        window.Close();
    }

    static void Shot<TView>(string name, ViewModelBase page, int width = 1280, int height = 800) where TView : Control
    {
        var window = new Window { Width = width, Height = height, Content = page };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(window.GetVisualDescendants(), visual => visual is TView);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("ANOMALY_SCREENSHOTS") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            frame.Save(Path.Combine(folder, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        window.Close();
    }
}
