using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Anomaly.Contracts;
using Anomaly.Hub;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Anomaly.Hub.Tests;

/// <summary>The hub on a test server with its own data folder, captured mail and scripted game server status answers.</summary>
public sealed class HubFixture : WebApplicationFactory<Program>
{
    public string DataDir { get; } = Directory.CreateTempSubdirectory("anomaly-hub-test-").FullName;
    public Channel<(string To, string Subject, string Body)> Mails { get; } = Channel.CreateUnbounded<(string, string, string)>();
    public ConcurrentDictionary<string, string> StatusByAddress { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("DataDir", DataDir);
        builder.ConfigureServices(services =>
        {
            services.AddSingleton<IMailer>(new ChannelMailer(Mails.Writer));
            services.AddHttpClient("status").ConfigurePrimaryHttpMessageHandler(() => new StatusStub(StatusByAddress));
        });
    }

    public async Task<(string To, string Subject, string Body)> NextMail() =>
        await Mails.Reader.ReadAsync(new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token);

    /// <summary>The path and query of the link in a mail body.</summary>
    public static string LinkIn(string body) => Regex.Match(body, @"http://localhost:5080(/auth/\S+)").Groups[1].Value;

    /// <summary>Opens a confirmation link and submits its form; returns the resulting page text.</summary>
    public static async Task<string> Confirm(HttpClient http, string link)
    {
        Assert.Contains("action=\"/auth/confirm-email\"", await http.GetStringAsync(link)); // a GET alone must not confirm
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(new Uri("http://localhost"), link).Query);
        var form = new FormUrlEncodedContent(query.AllKeys.ToDictionary(key => key!, key => query[key]!));
        return await (await http.PostAsync("/auth/confirm-email", form)).Content.ReadAsStringAsync();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(DataDir, true);
        }
        catch (IOException)
        {
        }
    }

    sealed class ChannelMailer(ChannelWriter<(string, string, string)> mails) : IMailer
    {
        public Task Send(string to, string subject, string body, string html) => mails.WriteAsync((to, subject, body)).AsTask();
    }

    sealed class StatusStub(ConcurrentDictionary<string, string> answers) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop) =>
            request.RequestUri!.AbsolutePath == "/status" && answers.TryGetValue(request.RequestUri.Authority, out string? json)
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) })
                : throw new HttpRequestException("no such server");
    }
}
