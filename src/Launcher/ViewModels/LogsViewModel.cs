using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using Anomaly.Launcher.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Anomaly.Launcher.ViewModels;

public sealed class LogRow(LogFile log, bool last)
{
    public LogFile Log => log;
    public bool IsLast => last;
    public string Time => log.Ended.ToString("HH:mm", CultureInfo.InvariantCulture);
    public string Day => LogsViewModel.DayText(DateOnly.FromDateTime(log.Ended));
    public string SizeText => log.Size < 1 << 20 ? Loc.Format("Logs_KB", Math.Max(1, log.Size >> 10)) : Loc.Format("Logs_MB", (log.Size / (double)(1 << 20)).ToString("0.0", CultureInfo.CurrentCulture));
    public string Title => $"{Day}, {Time}";
}

/// <summary>A day filter choice; <paramref name="Day"/> null means every day.</summary>
public sealed record LogDay(DateOnly? Day, string Text)
{
    public override string ToString() => Text;
}

/// <summary>The Logs tab: the game client's runs by day; one is shown and can be copied to send to a developer.</summary>
public partial class LogsViewModel(string folder) : ViewModelBase
{
    const int ShownBytes = 256 << 10;

    List<LogRow> _all = [];

    public string Folder => folder;
    public ObservableCollection<LogDay> Days { get; } = [];
    public ObservableCollection<LogRow> Logs { get; } = [];

    [ObservableProperty]
    public partial LogDay? SelectedDay { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelected))]
    [NotifyCanExecuteChangedFor(nameof(CopyFileCommand), nameof(CopyTextCommand))]
    public partial LogRow? Selected { get; set; }

    public bool HasSelected => Selected != null;

    [ObservableProperty]
    public partial string Text { get; set; } = "";

    /// <summary>Only the end of a long log is shown; copies contain all of it.</summary>
    [ObservableProperty]
    public partial bool Cut { get; set; }

    /// <summary>Result of the last copy, or why it failed.</summary>
    [ObservableProperty]
    public partial string? Notice { get; set; }

    public static string DayText(DateOnly day)
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        return day == today ? Loc.Get("Logs_Today")
            : day == today.AddDays(-1) ? Loc.Get("Logs_Yesterday")
            : day.ToString("d MMMM yyyy", CultureInfo.GetCultureInfo(Loc.Language));
    }

    [RelayCommand]
    public void Refresh()
    {
        List<LogFile> files = GameLogs.List(folder);
        _all = files.Select((log, i) => new LogRow(log, i == 0)).ToList();
        DateOnly? day = SelectedDay?.Day;
        Days.Clear();
        Days.Add(new LogDay(null, Loc.Get("Logs_AllDays")));
        foreach (DateOnly each in files.Select(log => DateOnly.FromDateTime(log.Ended)).Distinct())
            Days.Add(new LogDay(each, DayText(each)));
        SelectedDay = Days.FirstOrDefault(d => d.Day == day) ?? Days[0];
        ShowLogs();
    }

    partial void OnSelectedDayChanged(LogDay? value) => ShowLogs();

    void ShowLogs()
    {
        string? selected = Selected?.Log.Path;
        Logs.Clear();
        foreach (LogRow row in _all.Where(row => SelectedDay?.Day is not { } day || DateOnly.FromDateTime(row.Log.Ended) == day))
            Logs.Add(row);
        Selected = Logs.FirstOrDefault(row => row.Log.Path == selected) ?? Logs.FirstOrDefault();
    }

    partial void OnSelectedChanged(LogRow? value)
    {
        Notice = null;
        (Text, Cut) = ("", false);
        if (value == null)
            return;
        try
        {
            (Text, Cut) = GameLogs.Tail(value.Log.Path, ShownBytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notice = Loc.Get("Logs_ReadFailed");
        }
    }

    static TopLevel? Window => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    /// <summary>The log with the home folder hidden, as a file with a descriptive name: pasted into a chat it arrives as an attachment.</summary>
    [RelayCommand(CanExecute = nameof(HasSelected))]
    async Task CopyFile()
    {
        LogFile log = Selected!.Log;
        try
        {
            string dir = Path.Combine(Config.DataDir, "log-copies"); // the player's own folder: a shared temp folder would let other users swap the file
            Directory.CreateDirectory(dir);
            string copy = Path.Combine(dir, GameLogs.ShareName(log));
            await File.WriteAllTextAsync(copy, GameLogs.Shareable(log.Path, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
            if (Window is { Clipboard: { } clipboard, StorageProvider: { } storage } && await storage.TryGetFileFromPathAsync(copy) is { } file)
            {
                await clipboard.SetFileAsync(file);
                Notice = Loc.Format("Logs_CopiedFile", GameLogs.ShareName(log));
            }
            else
                await CopyText(); // the clipboard takes no file from us: copy the text instead
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notice = Loc.Get("Logs_ReadFailed");
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelected))]
    async Task CopyText()
    {
        try
        {
            if (Window?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(GameLogs.Shareable(Selected!.Log.Path, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
                Notice = Loc.Get("Logs_CopiedText");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notice = Loc.Get("Logs_ReadFailed");
        }
    }

    [RelayCommand]
    void OpenFolder()
    {
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    }
}
