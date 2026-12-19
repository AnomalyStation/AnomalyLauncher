using System.Net;

namespace Anomaly.Hub;

/// <summary>Mail and page texts, in English and Russian.</summary>
public static class Texts
{
    public static string Lang(string? language) => language == "ru" ? "ru" : "en";

    static readonly Dictionary<string, (string En, string Ru)> Strings = new()
    {
        ["ConfirmSubject"] = ("Confirm your Anomaly Station account", "Подтвердите аккаунт Anomaly Station"),
        ["ConfirmBody"] = ("Hello, {0}!\n\nTo finish the registration, open this link:\n{1}\n\nIf you did not register, ignore this message.",
            "Здравствуйте, {0}!\n\nЧтобы завершить регистрацию, откройте ссылку:\n{1}\n\nЕсли вы не регистрировались, просто проигнорируйте это письмо."),
        ["ResetSubject"] = ("Anomaly Station password reset", "Сброс пароля Anomaly Station"),
        ["ResetBody"] = ("Hello, {0}!\n\nTo set a new password, open this link:\n{1}\n\nIf you did not ask for it, ignore this message: the password stays as it is.",
            "Здравствуйте, {0}!\n\nЧтобы задать новый пароль, откройте ссылку:\n{1}\n\nЕсли вы этого не запрашивали, проигнорируйте письмо: пароль останется прежним."),
        ["ExistsSubject"] = ("Your Anomaly Station account", "Ваш аккаунт Anomaly Station"),
        ["ExistsBody"] = ("Someone tried to register with this address, but it already has an account: {0}.\n\nIf you forgot the password, use \"Forgot password\" in the launcher. If it was not you, ignore this message.",
            "Кто-то попытался зарегистрироваться с этим адресом, но у него уже есть аккаунт: {0}.\n\nЕсли вы забыли пароль, нажмите «Забыли пароль» в лаунчере. Если это были не вы, проигнорируйте письмо."),
        // HTML mail parts: heading, intro, optional button, note.
        ["ConfirmHeading"] = ("Confirm your email", "Подтвердите почту"),
        ["ConfirmIntro"] = ("Hello, {0}! One step left: press the button to confirm this address and finish the registration of your Anomaly Station account.",
            "Здравствуйте, {0}! Остался один шаг: нажмите кнопку, чтобы подтвердить этот адрес и завершить регистрацию аккаунта Anomaly Station."),
        ["ConfirmButton"] = ("Confirm email", "Подтвердить почту"),
        ["ConfirmNote"] = ("The link works for 24 hours. If you did not register, ignore this message: the account will not be created.",
            "Ссылка действует 24 часа. Если вы не регистрировались, просто проигнорируйте письмо: аккаунт не будет создан."),
        ["ResetHeading"] = ("Reset your password", "Сброс пароля"),
        ["ResetIntro"] = ("Hello, {0}! Press the button to set a new password for your Anomaly Station account.",
            "Здравствуйте, {0}! Нажмите кнопку, чтобы задать новый пароль для аккаунта Anomaly Station."),
        ["ResetButton"] = ("Set a new password", "Задать новый пароль"),
        ["ResetNote"] = ("The link works for 24 hours. If you did not ask for it, ignore this message: the password stays as it is.",
            "Ссылка действует 24 часа. Если вы этого не запрашивали, проигнорируйте письмо: пароль останется прежним."),
        ["ExistsHeading"] = ("You already have an account", "У вас уже есть аккаунт"),
        ["ExistsIntro"] = ("Someone tried to register with this address, but it already has an account: {0}.",
            "Кто-то попытался зарегистрироваться с этим адресом, но у него уже есть аккаунт: {0}."),
        ["ExistsNote"] = ("If you forgot the password, use \"Forgot password\" in the launcher. If it was not you, ignore this message.",
            "Если вы забыли пароль, нажмите «Забыли пароль» в лаунчере. Если это были не вы, проигнорируйте письмо."),
        ["MailLinkHint"] = ("If the button does not work, copy this link into your browser:", "Если кнопка не работает, скопируйте эту ссылку в браузер:"),
        ["MailFooter"] = ("An automatic message from Anomaly Station: no need to reply. We never ask for your password by mail.",
            "Автоматическое письмо от Anomaly Station, отвечать на него не нужно. Мы никогда не просим пароль в письмах."),
        ["ConfirmDone"] =("Email confirmed. You can now log in from the launcher.", "Почта подтверждена. Теперь можно войти через лаунчер."),
        ["LinkInvalid"] = ("This link is not valid or has expired.", "Ссылка недействительна или устарела."),
        ["ResetTitle"] = ("New password", "Новый пароль"),
        ["ResetRepeat"] = ("Repeat the password", "Повторите пароль"),
        ["ResetSave"] = ("Save", "Сохранить"),
        ["ResetDone"] = ("Password changed. You can now log in from the launcher.", "Пароль изменён. Теперь можно войти через лаунчер."),
        ["PasswordsDiffer"] = ("The passwords do not match.", "Пароли не совпадают."),
        ["PasswordWeak"] = ("The password must be 8 to 128 characters long.", "Пароль должен быть от 8 до 128 символов."),
    };

    public static string Get(string? language, string key, params object?[] args)
    {
        (string en, string ru) = Strings[key];
        return string.Format(Lang(language) == "ru" ? ru : en, args);
    }

    /// <summary>Builds a mail of the given kind as plain text and HTML.</summary>
    public static (string Subject, string Body, string Html) Mail(string? language, string kind, string? userName, string? link = null) =>
        (Get(language, kind + "Subject"), Get(language, kind + "Body", userName, link), MailHtml(language, kind, userName, link));

    // Colors follow the launcher (App.axaml). Mail HTML uses tables and inline styles and no web fonts, which render alike in
    // mail clients. The logo is embedded in the mail (SmtpMailer, content id "logo").
    public const string MailLogoId = "logo";

    static string MailHtml(string? language, string kind, string? userName, string? link)
    {
        string E(string text) => WebUtility.HtmlEncode(text);
        const string Font = "font-family:Inter,'Segoe UI',Roboto,Helvetica,Arial,sans-serif;";
        string intro = E(Get(language, kind + "Intro", userName));
        string button = link == null ? "" : $"""
            <tr><td style="padding:28px 32px 4px;"><table role="presentation" cellpadding="0" cellspacing="0" border="0"><tr>
            <td bgcolor="#F2162B" style="border-radius:4px;background:#F2162B;"><a href="{E(link)}" target="_blank" style="display:inline-block;padding:14px 34px;{Font}font-size:16px;font-weight:700;color:#FFFFFF;text-decoration:none;border-radius:4px;">{E(Get(language, kind + "Button"))}</a></td>
            </tr></table></td></tr>
            <tr><td style="padding:20px 32px 0;{Font}font-size:13px;line-height:1.5;color:#8D9BAA;">{E(Get(language, "MailLinkHint"))}<br>
            <a href="{E(link)}" target="_blank" style="color:#FFD044;word-break:break-all;">{E(link)}</a></td></tr>
            """;
        return $"""
            <!doctype html>
            <html lang="{Lang(language)}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="color-scheme" content="dark"><meta name="supported-color-schemes" content="dark"><title>{E(Get(language, kind + "Subject"))}</title></head>
            <body style="margin:0;padding:0;background:#111E29;">
            <div style="display:none;max-height:0;overflow:hidden;">{intro}</div>
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" bgcolor="#111E29" style="background:#111E29;"><tr><td align="center" style="padding:32px 12px;">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" bgcolor="#21313F" style="max-width:520px;background:#21313F;border:1px solid #465C70;border-top:4px solid #F2162B;border-radius:6px;">
            <tr><td align="center" style="padding:28px 32px 0;"><img src="cid:{MailLogoId}" width="240" height="120" alt="ANOMALY STATION" style="display:block;border:0;outline:none;width:240px;max-width:100%;height:auto;{Font}font-size:22px;font-weight:800;letter-spacing:3px;color:#F4F5F7;"></td></tr>
            <tr><td style="padding:24px 32px 0;{Font}font-size:24px;font-weight:700;line-height:1.3;color:#F4F5F7;">{E(Get(language, kind + "Heading"))}</td></tr>
            <tr><td style="padding:12px 32px 0;{Font}font-size:15px;line-height:1.6;color:#BAC3CD;">{intro}</td></tr>
            {button}
            <tr><td style="padding:24px 32px 0;{Font}font-size:14px;line-height:1.5;color:#BAC3CD;">{E(Get(language, kind + "Note"))}</td></tr>
            <tr><td style="padding:24px 32px 28px;"><div style="border-top:1px solid #3C4D5B;padding-top:16px;{Font}font-size:12px;line-height:1.5;color:#8D9BAA;">{E(Get(language, "MailFooter"))}</div></td></tr>
            </table></td></tr></table></body></html>
            """;
    }

    // The same logo for the pages (the CSP allows data: images only).
    static readonly string LogoData = "data:image/png;base64," + Convert.ToBase64String(ReadLogo());

    static byte[] ReadLogo()
    {
        using Stream stream = typeof(Texts).Assembly.GetManifestResourceStream("mail-logo.png")!;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>A page opened from a mailed link. <paramref name="bodyHtml"/> is raw markup; everything else is encoded.</summary>
    public static IResult Page(string? language, string bodyHtml) => Results.Content($$"""
        <!doctype html>
        <html lang="{{Lang(language)}}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>Anomaly Station</title>
        <style>
        :root{color-scheme:dark}
        body{margin:0;min-height:100vh;display:grid;place-items:center;background:#111E29;color:#F4F5F7;font-family:Inter,'Segoe UI',Roboto,Helvetica,Arial,sans-serif}
        main{box-sizing:border-box;width:min(26rem,calc(100% - 2rem));margin:2rem 0;padding:2rem;background:#21313F;border:1px solid #465C70;border-top:4px solid #F2162B;border-radius:8px;box-shadow:0 8px 24px #0000001f;text-align:center}
        .logo{display:block;width:240px;max-width:100%;height:auto;margin:0 auto 1.75rem}
        .status{width:3.5rem;height:3.5rem;margin:0 auto 1.1rem;border-radius:50%;display:grid;place-items:center;font-size:1.7rem;font-weight:700;border:2px solid}
        .ok{color:#78D768;background:#78D7681f}.bad{color:#FF7B86;background:#FF7B861f}
        h1{margin:0 0 1.25rem;font-size:1.4rem}
        p{margin:0;color:#BAC3CD;font-size:1.05rem;line-height:1.6}
        form{text-align:left}
        label{display:block;margin:0 0 1rem;color:#BAC3CD;font-size:.9rem}
        input{display:block;width:100%;box-sizing:border-box;margin-top:.4rem;padding:.7rem .8rem;font:inherit;color:#F4F5F7;background:#1C2B37;border:1px solid #748493;border-radius:4px;outline:none}
        input:focus{border-color:#FFD044}
        button{display:block;width:100%;margin-top:1.5rem;padding:.85rem;font:inherit;font-weight:700;color:#FFFFFF;background:#F2162B;border:0;border-radius:4px;cursor:pointer}
        button:hover{background:#FF3548}button:active{background:#CF1024}
        p.error{margin-bottom:1rem;color:#FF7B86;font-size:.95rem}
        </style>
        </head><body><main><img class="logo" src="{{LogoData}}" alt="Anomaly Station">{{bodyHtml}}</main></body></html>
        """, "text/html; charset=utf-8");

    /// <summary>A page showing the text for <paramref name="key"/> with a success or failure icon.</summary>
    public static IResult Message(string? language, string key) => Page(language,
        (key == "LinkInvalid" ? "<div class=\"status bad\">&#10005;</div>" : "<div class=\"status ok\">&#10003;</div>")
        + $"<p>{WebUtility.HtmlEncode(Get(language, key))}</p>");

    /// <summary>The confirmation page with a single confirm button.</summary>
    public static IResult ConfirmForm(string? language, string userId, string code)
    {
        string E(string text) => WebUtility.HtmlEncode(text);
        return Page(language, $"""
            <h1>{E(Get(language, "ConfirmHeading"))}</h1>
            <form method="post" action="/auth/confirm-email">
            <input type="hidden" name="lang" value="{E(Lang(language))}"><input type="hidden" name="userId" value="{E(userId)}"><input type="hidden" name="code" value="{E(code)}">
            <button>{E(Get(language, "ConfirmButton"))}</button></form>
            """);
    }

    public static IResult ResetForm(string? language, string userId, string code, string? errorKey = null)
    {
        string E(string text) => WebUtility.HtmlEncode(text);
        string error = errorKey == null ? "" : $"<p class=\"error\">{E(Get(language, errorKey))}</p>";
        return Page(language, $"""
            <h1>{E(Get(language, "ResetHeading"))}</h1>
            <form method="post" action="/auth/reset-password">{error}
            <input type="hidden" name="lang" value="{E(Lang(language))}"><input type="hidden" name="userId" value="{E(userId)}"><input type="hidden" name="code" value="{E(code)}">
            <label>{E(Get(language, "ResetTitle"))}<input type="password" name="password" minlength="8" maxlength="128" required autofocus autocomplete="new-password"></label>
            <label>{E(Get(language, "ResetRepeat"))}<input type="password" name="password2" minlength="8" maxlength="128" required autocomplete="new-password"></label>
            <button>{E(Get(language, "ResetSave"))}</button></form>
            """);
    }
}
