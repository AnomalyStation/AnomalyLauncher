using System.ComponentModel;
using Anomaly.Launcher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Anomaly.Launcher.ViewModels;

/// <summary>The launcher's own update: download, then start the new launcher. Skipping it or a failure keeps this one running.</summary>
/// <param name="skip">Continues with this launcher, on the login page.</param>
/// <param name="restart">Starts the installed launcher (the path <see cref="LauncherUpdater.Apply"/> returns) and closes this one.</param>
public partial class UpdateViewModel(LauncherUpdater updater, LauncherUpdate update, Action skip, Action<string> restart) : ViewModelBase
{
    readonly CancellationTokenSource _stop = new();

    public string Title => Loc.Format("Update_Title", update.Version.ToString(3));

    [ObservableProperty]
    public partial string Status { get; set; } = Loc.Get("Update_Downloading");

    [ObservableProperty]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial bool ProgressUnknown { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWorking))]
    public partial string? Error { get; set; }

    public bool IsWorking => Error == null;

    public async Task Run()
    {
        string installed;
        try
        {
            installed = await updater.Apply(update, new Progress<double>(done =>
            {
                ProgressUnknown = done < 0;
                if (done < 0)
                    Status = Loc.Get("Update_Installing");
                else
                    Progress = done * 100;
            }), _stop.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (LauncherException)
        {
            Error = Loc.Get("Error_update_failed");
            return;
        }
        try
        {
            restart(installed);
        }
        catch (Exception e) when (e is Win32Exception or IOException)
        {
            Error = Loc.Get("Error_update_restart");
        }
    }

    [RelayCommand]
    void Skip()
    {
        _stop.Cancel();
        skip();
    }
}
