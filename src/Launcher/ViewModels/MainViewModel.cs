using Anomaly.Launcher.Services;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anomaly.Launcher.ViewModels;

/// <param name="Updater">The launcher's own updater; null in a development build.</param>
/// <param name="LogsFolder">Where the game client writes its logs; null: its own folder (<see cref="GameLogs.Folder"/>).</param>
/// <param name="Releases">The game's releases; null: GitHub's (<see cref="Config.GameRepo"/>).</param>
/// <param name="ServerInstaller">Where game servers are downloaded; null: the data folder's <c>servers/</c>.</param>
/// <param name="Host">The server the player hosts, the launcher's for as long as it runs; null: one per home page.</param>
public sealed record AppServices(HubClient Hub, Session Session, Settings Settings, ClientInstaller Installer, LauncherUpdater? Updater = null,
    string? LogsFolder = null, GameReleases? Releases = null, ClientInstaller? ServerInstaller = null, LocalServer? Host = null);

/// <summary>The window: the launcher's own update when there is one, then the login page until someone is logged in, then the home page.</summary>
public partial class MainViewModel : ViewModelBase
{
    readonly AppServices _services;

    [ObservableProperty]
    public partial ViewModelBase? Current { get; set; }

    public MainViewModel(AppServices services)
    {
        _services = services;
        Loc.Changed += () =>
        {
            // Views read their texts when built, so show the same page again in the new language.
            ViewModelBase? shown = Current;
            Current = null;
            Current = shown;
        };
        _ = Start();
    }

    async Task Start()
    {
        if (_services.Updater is { } updater)
        {
            _ = updater.CleanUp();
            if (await updater.Check(LauncherUpdater.Platform) is { } update)
            {
                var page = new UpdateViewModel(updater, update, () => _ = Continue(), Restart);
                Current = page;
                await page.Run();
                return;
            }
        }
        await Continue();
    }

    /// <summary>Starts the launcher an update installed and closes this one.</summary>
    static void Restart(string installed)
    {
        LauncherUpdater.Start(installed);
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
    }

    async Task Continue()
    {
        if (await _services.Session.Restore())
            ShowHome();
        else
            ShowLogin();
    }

    void ShowLogin() => Current = new LoginViewModel(_services, ShowHome, ShowHome);

    void ShowHome() => Current = new HomeViewModel(_services, () =>
    {
        _ = _services.Session.Logout();
        ShowLogin();
    });
}

/// <summary>The language choice, on the login page and in the settings.</summary>
public sealed class LanguagePicker(Settings settings)
{
    public IReadOnlyList<Language> All => Loc.Languages;

    public Language? Selected
    {
        get => Loc.Languages.First(l => l.Code == Loc.Language);
        set
        {
            if (value == null || value.Code == Loc.Language)
                return;
            settings.Language = value.Code;
            settings.Save();
            Dispatcher.UIThread.Post(() => Loc.Set(value.Code)); // after the list finishes its own change, since the page is rebuilt
        }
    }
}
