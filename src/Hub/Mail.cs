using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;

namespace Anomaly.Hub;

public interface IMailer
{
    /// <summary>Sends <paramref name="body"/> (plain text) and <paramref name="html"/> as the two forms of one mail.</summary>
    Task Send(string to, string subject, string body, string html);
}

/// <summary>Development only: writes mails to the log.</summary>
public sealed class LogMailer(ILogger<LogMailer> log) : IMailer
{
    public Task Send(string to, string subject, string body, string html)
    {
        log.LogWarning("mail to {To}: {Subject}\n{Body}", to, subject, body);
        return Task.CompletedTask;
    }
}

/// <summary>Sends through the SMTP relay configured in <c>Smtp:*</c>, always over STARTTLS.</summary>
// TODO: System.Net.Mail supports STARTTLS only (no implicit TLS or OAuth); switch to MailKit if a provider needs them.
public sealed class SmtpMailer(IConfiguration config) : IMailer
{
    public async Task Send(string to, string subject, string body, string html)
    {
        using var client = new SmtpClient(config["Smtp:Host"], config.GetValue("Smtp:Port", 587))
        {
            EnableSsl = true, // fails if the relay does not offer TLS
            Credentials = new NetworkCredential(config["Smtp:User"], config["Smtp:Password"]),
        };
        using var message = Compose(config["Smtp:From"] ?? config["Smtp:User"]!, to, subject, body, html);
        await client.SendMailAsync(message);
    }

    /// <summary>
    /// Builds a mail that passes spam filters: a sender name, a Message-ID on the sender's domain (System.Net.Mail adds none),
    /// and plain text beside HTML (multipart/alternative), both UTF-8 quoted-printable.
    /// </summary>
    public static MailMessage Compose(string from, string to, string subject, string body, string html)
    {
        var sender = new MailAddress(from);
        if (sender.DisplayName.Length == 0)
            sender = new MailAddress(sender.Address, "Anomaly Station");
        var message = new MailMessage(sender, new MailAddress(to))
        {
            Subject = subject,
            SubjectEncoding = Encoding.UTF8,
            Body = body,
            BodyEncoding = Encoding.UTF8,
            BodyTransferEncoding = TransferEncoding.QuotedPrintable,
        };
        message.Headers.Add("Message-ID", $"<{Guid.NewGuid():N}@{sender.Host}>");
        AlternateView view = AlternateView.CreateAlternateViewFromString(html, Encoding.UTF8, MediaTypeNames.Text.Html);
        view.TransferEncoding = TransferEncoding.QuotedPrintable;
        // Embedded logo (multipart/related), so it shows without loading remote images.
        view.LinkedResources.Add(new LinkedResource(typeof(SmtpMailer).Assembly.GetManifestResourceStream("mail-logo.png")!, "image/png")
        {
            ContentId = Texts.MailLogoId,
        });
        message.AlternateViews.Add(view);
        return message;
    }
}

public static class MailerExtensions
{
    /// <summary>Sends in the background so response time does not reveal whether an address has an account.</summary>
    public static void SendInBackground(this IMailer mailer, ILogger log, string to, (string Subject, string Body, string Html) mail) =>
        _ = Task.Run(async () =>
        {
            try
            {
                await mailer.Send(to, mail.Subject, mail.Body, mail.Html);
            }
            catch (Exception e)
            {
                log.LogError(e, "sending mail failed");
            }
        });
}
