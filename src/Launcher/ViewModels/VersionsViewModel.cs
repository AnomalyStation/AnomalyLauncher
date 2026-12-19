using System.Collections.ObjectModel;
using System.Globalization;
using Anomaly.Contracts;
using Anomaly.Launcher.Services;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Anomaly.Launcher.ViewModels;

/// <summary>A choice of the version list; the newest is marked.</summary>
public sealed class VersionRow(GameRelease release, bool latest)
{
    public GameRelease Release => release;
    public string Version => release.Version;
    public string Text => latest ? Loc.Format("Versions_Latest", release.Version) : release.Version;
    public string Date => release.Published == default ? "" : release.Published.LocalDateTime.ToString("d MMMM yyyy", CultureInfo.GetCultureInfo(Loc.Language));

    public override string ToString() => Text;
}

/// <summary>A line of a version's notes: a heading (<c>### Added</c>) or an entry (<c>- ...</c>).</summary>
public sealed record NoteLine(string Text, bool IsHeading)
{
    public bool IsEntry => !IsHeading;

    /// <summary>The changelog's markdown as lines to draw: headings, and entries with wrapped continuation lines joined.</summary>
    public static List<NoteLine> Parse(string notes)
    {
        var lines = new List<NoteLine>();
        foreach (string raw in notes.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0)
                continue;
            if (line.StartsWith('#'))
                lines.Add(new NoteLine(line.TrimStart('#').Trim(), true));
            else if (line.StartsWith("- ") || line.StartsWith("* ") || lines.Count == 0 || lines[^1].IsHeading)
                lines.Add(new NoteLine("•  " + line.TrimStart('-', '*').Trim(), false));
            else
                lines[^1] = lines[^1] with { Text = lines[^1].Text + " " + line };
        }
        return lines;
    }
}

/// <summary>
/// The Versions tab: the game's releases from GitHub, no hub or account needed. The selected release's client is installed in its own
/// folder (<c>clients/version-&lt;version&gt;</c>) and started at the game's menu; its server is downloaded next to the launcher's data.
/// Installing and starting go through the home page's dialog (<see cref="HomeViewModel"/>).
/// </summary>
public partial class VersionsViewModel(GameReleases releases, ClientInstaller clients, ClientInstaller servers) : ViewModelBase
{
    CancellationTokenSource? _loading;

    public ClientInstaller Clients => clients;
    public ClientInstaller Servers => servers;
    public ObservableCollection<VersionRow> Versions { get; } = [];

    [ObservableProperty]
    public partial VersionRow? Selected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Installed), nameof(CanPlay), nameof(StateText), nameof(StateBrush))]
    public partial ClientDownload? Client { get; set; }

    public ClientBuild? ClientBuild { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasServer), nameof(ServerInstalled))]
    public partial ClientDownload? Server { get; set; }

    public ClientBuild? ServerBuild { get; private set; }

    [ObservableProperty]
    public partial string Notes { get; set; } = "";

    public ObservableCollection<NoteLine> NoteLines { get; } = [];

    partial void OnNotesChanged(string value)
    {
        NoteLines.Clear();
        foreach (NoteLine line in NoteLine.Parse(value))
            NoteLines.Add(line);
    }

    /// <summary>The list or the selected version's files are being read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPlay))]
    public partial bool Loading { get; set; }

    [ObservableProperty]
    public partial string? Error { get; set; }

    public string ClientKey => "version-" + Selected?.Version;
    public string ServerKey => Selected?.Version ?? "";
    public bool Installed => Client != null && clients.IsInstalled(ClientKey, Client);
    public bool ServerInstalled => Server != null && servers.IsInstalled(ServerKey, Server);
    public bool HasServer => Server != null;
    public bool CanPlay => Client != null && !Loading;

    public string StateText =>
        Client == null ? "" : Installed ? Loc.Get("Versions_Installed")
        : Loc.Format("Versions_NotInstalled", Loc.Format("Logs_MB", (Client.Size / (double)(1 << 20)).ToString("0", CultureInfo.CurrentCulture)));

    public IBrush StateBrush => Installed ? InstalledBrush : NotInstalledBrush;

    static readonly IBrush InstalledBrush = Brush.Parse("#78D768"), NotInstalledBrush = Brush.Parse("#83909D");

    /// <summary>Reads the list once; <see cref="RefreshCommand"/> reads it again.</summary>
    public Task Load() => Versions.Count > 0 || Loading ? Task.CompletedTask : Refresh();

    [RelayCommand]
    async Task Refresh()
    {
        (Loading, Error) = (true, null);
        try
        {
            string? selected = Selected?.Version;
            List<GameRelease> list = await releases.List();
            Versions.Clear();
            foreach ((GameRelease release, int i) in list.Select((r, i) => (r, i)))
                Versions.Add(new VersionRow(release, i == 0));
            Selected = Versions.FirstOrDefault(v => v.Version == selected) ?? Versions.FirstOrDefault();
            if (Versions.Count == 0)
                Error = Loc.Get("Versions_None");
        }
        catch (LauncherException e)
        {
            Error = Loc.Error(e.Code);
        }
        finally
        {
            Loading = false;
        }
    }

    partial void OnSelectedChanged(VersionRow? value) => _ = ShowVersion(value);

    async Task ShowVersion(VersionRow? row)
    {
        _loading?.Cancel();
        var stop = _loading = new CancellationTokenSource();
        (Client, Server, ClientBuild, ServerBuild, Notes) = (null, null, null, null, "");
        if (row == null)
            return;
        Loading = true;
        try
        {
            Task<string> notes = releases.Notes(row.Release, stop.Token);
            ClientBuild? client = await releases.Manifest(row.Release.ClientManifest!, stop.Token);
            ClientBuild? server = row.Release.ServerManifest is { } url ? await releases.Manifest(url, stop.Token) : null;
            string text = await notes;
            if (stop.IsCancellationRequested)
                return;
            (ClientBuild, ServerBuild) = (client, server);
            Client = ClientInstaller.DownloadFor(client);
            Server = LauncherUpdater.Platform is { } platform ? server?.Downloads.GetValueOrDefault(platform) : null;
            Notes = text.Length > 0 ? text : Loc.Get("Versions_NoNotes");
            Error = client == null ? Loc.Error("releases_failed") : Client == null ? Loc.Error("no_client") : null;
        }
        finally
        {
            if (!stop.IsCancellationRequested)
                Loading = false;
        }
    }

    /// <summary>Refreshes the view after an install or removal.</summary>
    public void Changed()
    {
        OnPropertyChanged(nameof(Installed));
        OnPropertyChanged(nameof(ServerInstalled));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(StateBrush));
    }
}
