using System.Net.Mail;

namespace Anomaly.Hub.Tests;

public sealed class MailTests
{
    [Fact]
    public void TheHtmlFormHasAButtonToTheLinkAndEncodesWhatItShows()
    {
        (string subject, string body, string html) = Texts.Mail("ru", "Confirm", "<b>eve</b>", "https://hub.example.org/auth/confirm-email?userId=1&code=x");

        Assert.Equal("Подтвердите аккаунт Anomaly Station", subject);
        Assert.Contains("https://hub.example.org/auth/confirm-email?userId=1&code=x", body); // plain text keeps the bare link
        Assert.Contains("href=\"https://hub.example.org/auth/confirm-email?userId=1&amp;code=x\"", html);
        Assert.Contains("Подтвердить почту", html);
        Assert.Contains("src=\"cid:logo\"", html);
        Assert.Contains("&lt;b&gt;eve&lt;/b&gt;", html);
        Assert.DoesNotContain("<b>eve", html);

        Assert.DoesNotContain("<a ", Texts.Mail("en", "Exists", "eve").Html); // no link, no button
    }

    [Fact]
    public void ASentMailHasTheSendersNameAMessageIdAndBothForms()
    {
        string dir = Directory.CreateTempSubdirectory("anomaly-mail-test-").FullName;
        try
        {
            using (var client = new SmtpClient { DeliveryMethod = SmtpDeliveryMethod.SpecifiedPickupDirectory, PickupDirectoryLocation = dir })
            using (MailMessage message = SmtpMailer.Compose("noreply@hub.example.org", "eve@example.org", "Тема", "text", "<p>html</p>"))
                client.Send(message);

            string eml = File.ReadAllText(Directory.GetFiles(dir).Single());
            Assert.Contains("From: \"Anomaly Station\" <noreply@hub.example.org>", eml);
            Assert.Matches(@"Message-ID: <[0-9a-f]{32}@hub\.example\.org>", eml);
            Assert.Contains("multipart/alternative", eml);
            Assert.Contains("text/plain; charset=utf-8", eml);
            Assert.Contains("text/html; charset=utf-8", eml);
            Assert.Contains("multipart/related", eml);
            Assert.Contains("Content-ID: <logo>", eml);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
