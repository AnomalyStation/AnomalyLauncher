using Anomaly.Launcher.Services;
using Anomaly.Launcher.ViewModels;
using Anomaly.Launcher.Views;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Anomaly.Launcher;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            string data = Config.DataDir;
            Settings settings = Settings.Load(Path.Combine(data, "settings.json"));
            Loc.Set(settings.Language);
            var hub = new HubClient(Config.HubUrl);
            var installer = new ClientInstaller(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, Path.Combine(data, "clients"), Config.OfficialKeyPem);
            LauncherUpdater? updater = Config.UpdateUrl is { } updateUrl && Environment.ProcessPath is { } program
                ? new LauncherUpdater(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, updateUrl, Config.OfficialKeyPem,
                    typeof(App).Assembly.GetName().Version ?? new Version(0, 0), program)
                : null;
            var host = new LocalServer(Path.Combine(data, "host"));
            desktop.Exit += (_, _) => host.Dispose(); // stop a hosted server together with the launcher
            var services = new AppServices(hub, new Session(hub, Path.Combine(data, "session.dat")), settings, installer, updater, Host: host);
            desktop.MainWindow = new MainWindow { DataContext = new MainViewModel(services) };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
