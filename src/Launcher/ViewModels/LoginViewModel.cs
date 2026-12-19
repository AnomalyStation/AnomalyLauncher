using System.Diagnostics;
using Anomaly.Launcher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Anomaly.Launcher.ViewModels;

public enum LoginMode
{
    SignIn,
    Register,
    Forgot,
}

/// <summary>The login page: log in, register, ask for a password reset, or go on without an account.</summary>
/// <param name="offline">Shows the main page without an account: versions, news and logs work, joining a server does not.</param>
public partial class LoginViewModel(AppServices services, Action loggedIn, Action offline) : ViewModelBase
{
    [RelayCommand]
    void PlayOffline() => offline();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSignIn), nameof(IsRegister), nameof(IsForgot))]
    public partial LoginMode Mode { get; set; }

    public bool IsSignIn => Mode == LoginMode.SignIn;
    public bool IsRegister => Mode == LoginMode.Register;
    public bool IsForgot => Mode == LoginMode.Forgot;

    [ObservableProperty]
    public partial string Login { get; set; } = "";

    [ObservableProperty]
    public partial string Password { get; set; } = "";

    [ObservableProperty]
    public partial bool Remember { get; set; }

    [ObservableProperty]
    public partial string Username { get; set; } = "";

    [ObservableProperty]
    public partial string Email { get; set; } = "";

    [ObservableProperty]
    public partial string Password2 { get; set; } = "";

    [ObservableProperty]
    public partial string? Error { get; set; }

    [ObservableProperty]
    public partial string? Info { get; set; }

    /// <summary>The login failed because the address is not confirmed; offer to resend the link.</summary>
    [ObservableProperty]
    public partial bool CanResend { get; set; }

    public LanguagePicker Language { get; } = new(services.Settings);

    [RelayCommand]
    void Show(string mode)
    {
        Mode = Enum.Parse<LoginMode>(mode);
        (Error, Info, CanResend, Password, Password2) = (null, null, false, "", "");
    }

    [RelayCommand]
    Task SignIn() => Try(async () =>
    {
        try
        {
            await services.Session.Login(Login.Trim(), Password, Remember);
        }
        catch (LauncherException e) when (e.Code == "email_not_confirmed")
        {
            CanResend = Login.Contains('@'); // the link is sent to an address, so only an address can request it
            throw;
        }
        Password = "";
        loggedIn();
    });

    [RelayCommand]
    Task Resend() => Try(async () =>
    {
        await services.Hub.ResendConfirmation(Login.Trim());
        Info = Loc.Get("Resend_Done");
    });

    [RelayCommand]
    Task Register() => Try(async () =>
    {
        if (Password != Password2)
            throw new LauncherException("passwords_differ");
        await services.Hub.Register(Username.Trim(), Email.Trim(), Password);
        Show(nameof(LoginMode.SignIn));
        Login = Username.Trim();
        Info = Loc.Format("Register_Done", Email.Trim());
    });

    [RelayCommand]
    Task SendReset() => Try(async () =>
    {
        await services.Hub.ForgotPassword(Email.Trim());
        Show(nameof(LoginMode.SignIn));
        Info = Loc.Get("Forgot_Done");
    });

    [RelayCommand]
    static void OpenDiscord() => OpenLink(Config.DiscordUrl);

    [RelayCommand]
    static void OpenYouTube() => OpenLink(Config.YouTubeUrl);

    /// <summary>Opens a web address in the browser; anything else is ignored so the shell is never asked to run a program.</summary>
    internal static void OpenLink(string url)
    {
        if (url.StartsWith("https://", StringComparison.Ordinal))
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    async Task Try(Func<Task> action)
    {
        (Error, Info, CanResend) = (null, null, false);
        try
        {
            await action();
        }
        catch (LauncherException e)
        {
            Error = e.Code == "network" ? Loc.Get("Login_HubDown") : Loc.Error(e.Code);
        }
    }
}
