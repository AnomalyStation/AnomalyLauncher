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

public sealed class HubTests : IDisposable
{
    readonly HubFixture _hub = new();
    readonly HttpClient _http;

    public HubTests() => _http = _hub.CreateClient();

    public void Dispose() => _hub.Dispose();

    async Task<string> Code(HttpResponseMessage response) => (await response.Content.ReadFromJsonAsync<ApiError>())!.Code;

    Task<HttpResponseMessage> Login(string login, string password) => _http.PostAsJsonAsync("/auth/login", new LoginRequest(login, password));

    async Task RegisterConfirmed(string name, string email, string password)
    {
        Assert.Equal(HttpStatusCode.OK, (await _http.PostAsJsonAsync("/auth/register", new RegisterRequest(name, email, password))).StatusCode);
        string page = await HubFixture.Confirm(_http, HubFixture.LinkIn((await _hub.NextMail()).Body));
        Assert.Contains("Email confirmed", page);
    }

    [Fact]
    public async Task RegisterConfirmLogInRefreshAndGetAGameToken()
    {
        Assert.Equal(HttpStatusCode.OK, (await _http.PostAsJsonAsync("/auth/register", new RegisterRequest("alice", "alice@example.org", "correct horse", "ru"))).StatusCode);
        Assert.True(File.Exists(Path.Combine(_hub.DataDir, "hub.db")), "the test hub must keep its data in its own folder");

        // Login fails before confirmation, and that is revealed only with the right password.
        Assert.Equal("email_not_confirmed", await Code(await Login("alice", "correct horse")));
        Assert.Equal("invalid_credentials", await Code(await Login("alice", "wrong horse")));
        Assert.Equal("invalid_credentials", await Code(await Login("nobody", "correct horse")));

        (string to, string subject, string body) = await _hub.NextMail();
        Assert.Equal("alice@example.org", to);
        Assert.Contains("Подтвердите", subject);
        Assert.Contains("недействительна", await HubFixture.Confirm(_http, HubFixture.LinkIn(body).Replace("code=", "code=x")));
        Assert.Equal("email_not_confirmed", await Code(await Login("alice", "correct horse"))); // a GET alone (a mail scanner) does not confirm
        Assert.Contains("Почта подтверждена", await HubFixture.Confirm(_http, HubFixture.LinkIn(body)));

        // Login by name or email, case-insensitive.
        TokenResponse byName = (await (await Login("Alice", "correct horse")).Content.ReadFromJsonAsync<TokenResponse>())!;
        HttpResponseMessage byEmail = await Login("ALICE@example.org", "correct horse");
        Assert.Equal(HttpStatusCode.OK, byEmail.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync("/auth/me")).StatusCode);
        var me = new HttpRequestMessage(HttpMethod.Get, "/auth/me") { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", byName.AccessToken) } };
        Assert.Equal(new AccountInfo("alice", "alice@example.org"), await (await _http.SendAsync(me)).Content.ReadFromJsonAsync<AccountInfo>());

        TokenResponse refreshed = (await (await _http.PostAsJsonAsync("/auth/refresh", new RefreshRequest(byName.RefreshToken))).Content.ReadFromJsonAsync<TokenResponse>())!;
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAsJsonAsync("/auth/refresh", new RefreshRequest("not a token"))).StatusCode);

        // The game token names the account and one server, and verifies against the hub's public key.
        var ask = new HttpRequestMessage(HttpMethod.Post, "/auth/game-token")
        {
            Headers = { Authorization = new AuthenticationHeaderValue("Bearer", refreshed.AccessToken) },
            Content = JsonContent.Create(new GameTokenRequest("Play.Example.org")),
        };
        string token = (await (await _http.SendAsync(ask)).Content.ReadFromJsonAsync<GameTokenResponse>())!.Token;
        using ECDsa key = ECDsa.Create();
        key.ImportFromPem(await _http.GetStringAsync("/auth/game-token-key"));
        Assert.Equal("alice", GameToken.Verify(key, token, "play.example.org:7777", DateTimeOffset.UtcNow)?.Username);
        Assert.Null(GameToken.Verify(key, token, "other.example.org:7777", DateTimeOffset.UtcNow));
        Assert.Null(GameToken.Verify(key, token, "play.example.org:7777", DateTimeOffset.UtcNow.AddMinutes(3)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAsJsonAsync("/auth/game-token", new GameTokenRequest("play.example.org"))).StatusCode);
    }

    [Fact]
    public async Task RegisteringDoesNotTellWhoHasAnAccountAndNamesAreUnique()
    {
        await RegisterConfirmed("bob", "bob@example.org", "bob's password");

        // Registering an existing address looks like a new registration, creates no account and notifies the owner.
        Assert.Equal(HttpStatusCode.OK, (await _http.PostAsJsonAsync("/auth/register", new RegisterRequest("bobby", "BOB@example.org", "another password"))).StatusCode);
        (string to, _, string body) = await _hub.NextMail();
        Assert.Equal("bob@example.org", to);
        Assert.Contains("already has an account: bob", body);
        Assert.Equal("invalid_credentials", await Code(await Login("bobby", "another password")));

        Assert.Equal("username_taken", await Code(await _http.PostAsJsonAsync("/auth/register", new RegisterRequest("BOB", "other@example.org", "another password"))));
        Assert.Equal("invalid_username", await Code(await _http.PostAsJsonAsync("/auth/register", new RegisterRequest("b@b", "other@example.org", "another password"))));
        // "b_ob" and "bob" would map to the same game key.
        Assert.Equal("invalid_username", await Code(await _http.PostAsJsonAsync("/auth/register", new RegisterRequest("b_ob", "other@example.org", "another password"))));
        Assert.Equal("invalid_username", await Code(await _http.PostAsJsonAsync("/auth/register", new RegisterRequest("b-ob", "other@example.org", "another password"))));
        Assert.Equal("invalid_email", await Code(await _http.PostAsJsonAsync("/auth/register", new RegisterRequest("carol", "not an address", "another password"))));
        Assert.Equal("weak_password", await Code(await _http.PostAsJsonAsync("/auth/register", new RegisterRequest("carol", "carol@example.org", "short"))));
    }

    [Fact]
    public async Task AnUnconfirmedAccountDoesNotHoldItsAddress()
    {
        // A later registration of the same address replaces an unconfirmed one.
        await _http.PostAsJsonAsync("/auth/register", new RegisterRequest("squatter", "dave@example.org", "squatter's password"));
        string squattersLink = HubFixture.LinkIn((await _hub.NextMail()).Body);
        await _http.PostAsJsonAsync("/auth/register", new RegisterRequest("dave", "dave@example.org", "dave's password"));
        string davesLink = HubFixture.LinkIn((await _hub.NextMail()).Body);

        Assert.Contains("not valid", await HubFixture.Confirm(_http, squattersLink));
        Assert.Contains("Email confirmed", await HubFixture.Confirm(_http, davesLink));
        Assert.Equal(HttpStatusCode.OK, (await Login("dave", "dave's password")).StatusCode);
        Assert.Equal("invalid_credentials", await Code(await Login("squatter", "squatter's password")));
    }

    [Fact]
    public async Task AForgottenPasswordIsResetByMailAndTheOldSessionsEnd()
    {
        await RegisterConfirmed("erin", "erin@example.org", "old password");
        TokenResponse old = (await (await Login("erin", "old password")).Content.ReadFromJsonAsync<TokenResponse>())!;

        // An unknown address gets the same answer and no mail.
        Assert.Equal(HttpStatusCode.OK, (await _http.PostAsJsonAsync("/auth/forgot-password", new EmailRequest("nobody@example.org"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.PostAsJsonAsync("/auth/forgot-password", new EmailRequest("erin@example.org"))).StatusCode);
        (string to, _, string body) = await _hub.NextMail();
        Assert.Equal("erin@example.org", to);

        string link = HubFixture.LinkIn(body);
        Assert.Contains("name=\"password2\"", await _http.GetStringAsync(link));
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri("http://localhost" + link).Query);
        Dictionary<string, string> Form(string password, string repeat) => new()
        {
            ["userId"] = query["userId"]!, ["code"] = query["code"]!, ["lang"] = "en", ["password"] = password, ["password2"] = repeat,
        };
        async Task<string> Post(Dictionary<string, string> form) => await (await _http.PostAsync("/auth/reset-password", new FormUrlEncodedContent(form))).Content.ReadAsStringAsync();
        Assert.Contains("do not match", await Post(Form("new password", "new pasword")));
        Assert.Contains("8 to 128", await Post(Form("short", "short")));
        Assert.Contains("Password changed", await Post(Form("new password", "new password")));
        Assert.Contains("not valid", await Post(Form("third password", "third password"))); // the code works once

        Assert.Equal("invalid_credentials", await Code(await Login("erin", "old password")));
        Assert.Equal(HttpStatusCode.OK, (await Login("erin", "new password")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAsJsonAsync("/auth/refresh", new RefreshRequest(old.RefreshToken))).StatusCode);
    }

    [Theory]
    [InlineData("127.0.0.1", true), InlineData("10.1.2.3", true), InlineData("172.20.0.1", true), InlineData("192.168.1.10", true),
     InlineData("169.254.169.254", true), InlineData("100.64.0.1", true), InlineData("0.0.0.0", true), InlineData("::1", true),
     InlineData("fe80::1", true), InlineData("fd12:3456::1", true), InlineData("::ffff:10.0.0.1", true),
     InlineData("8.8.8.8", false), InlineData("172.32.0.1", false), InlineData("2a01:4f8::1", false)]
    public void TheStatusPollKeepsNamesOutOfPrivateAddresses(string address, bool isPrivate) =>
        Assert.Equal(isPrivate, StatusConnection.IsPrivate(System.Net.IPAddress.Parse(address)));

    [Fact]
    public async Task TheStatusPollReachesAServerOnIPv4OnlyThroughLocalhost()
    {
        // localhost names ::1 first; a game server listening on 0.0.0.0 is reached on the next address
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Task serve = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            _ = await stream.ReadAsync(new byte[4096]); // one read is enough
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"u8.ToArray());
        });
        using var http = new HttpClient(new SocketsHttpHandler { ConnectCallback = StatusConnection.Connect });
        Assert.Equal("ok", await http.GetStringAsync($"http://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}/status"));
        await serve;
        listener.Stop();
    }

    [Fact]
    public async Task FiveWrongPasswordsLockTheAccount()
    {
        await RegisterConfirmed("frank", "frank@example.org", "right password");
        for (int i = 0; i < 5; i++)
            Assert.Equal("invalid_credentials", await Code(await Login("frank", "guess " + i)));
        // While locked, a wrong password gets the same error, so the lockout does not reveal the account.
        Assert.Equal("invalid_credentials", await Code(await Login("frank", "guess 5")));
        Assert.Equal("locked_out", await Code(await Login("frank", "right password")));
    }

    [Fact]
    public async Task AnAddressGetsAtMostThreeMailsAnHour()
    {
        await RegisterConfirmed("grace", "grace@example.org", "grace's password");
        for (int i = 0; i < 4; i++)
            Assert.Equal(HttpStatusCode.OK, (await _http.PostAsJsonAsync("/auth/forgot-password", new EmailRequest("grace@example.org"))).StatusCode);
        for (int i = 0; i < 2; i++) // the confirmation mail used the first of three
            await _hub.NextMail();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _hub.Mails.Reader.ReadAsync(new CancellationTokenSource(TimeSpan.FromSeconds(1)).Token).AsTask());
    }

    [Fact]
    public async Task EachComputersLoginEndsOnItsOwnAndACopiedTokenEndsIt()
    {
        await RegisterConfirmed("heidi", "heidi@example.org", "heidi's password");
        async Task<TokenResponse> Tokens(HttpResponseMessage response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
        }
        Task<HttpResponseMessage> Refresh(TokenResponse t) => _http.PostAsJsonAsync("/auth/refresh", new RefreshRequest(t.RefreshToken));
        async Task<HttpStatusCode> GameTokenWith(TokenResponse t)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/auth/game-token") { Content = JsonContent.Create(new GameTokenRequest("play.example.org:7777")) };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", t.AccessToken);
            return (await _http.SendAsync(request)).StatusCode;
        }

        TokenResponse desktop = await Tokens(await Login("heidi", "heidi's password"));
        TokenResponse laptop = await Tokens(await Login("heidi", "heidi's password"));

        // Logging out on one computer ends its login at once, access token included; the other computer's login stays valid.
        Assert.Equal(HttpStatusCode.OK, (await _http.PostAsJsonAsync("/auth/logout", new RefreshRequest(desktop.RefreshToken))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(desktop)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await GameTokenWith(desktop));
        TokenResponse laptop2 = await Tokens(await Refresh(laptop));
        Assert.Equal(HttpStatusCode.OK, await GameTokenWith(laptop2));

        // Reusing an already replaced refresh token ends that login for every holder.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(laptop)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(laptop2)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await GameTokenWith(laptop2));

        Assert.Equal(HttpStatusCode.OK, (await _http.PostAsJsonAsync("/auth/logout", new RefreshRequest("not a token"))).StatusCode);
    }

    [Fact]
    public async Task TheLimiterStopsAFloodOfLoginAttempts()
    {
        HttpStatusCode last = HttpStatusCode.OK;
        for (int i = 0; i < 21; i++)
            last = (await Login("nobody", "guess")).StatusCode;
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
    }

    [Fact]
    public async Task TheServerListShowsListedServersOnlineOrOffline()
    {
        _ = _hub.Server; // start the hub so the database exists
        string data = _hub.DataDir;
        Assert.Equal(0, ServerAdmin.Run(["add", "Play.Example.org"], data));
        Assert.Equal(0, ServerAdmin.Run(["add", "play.example.org:7777"], data)); // duplicate
        Assert.Equal(0, ServerAdmin.Run(["add", "10.0.0.5:7800"], data));
        Assert.Equal(2, ServerAdmin.Run(["add", "not a host/"], data));
        _hub.StatusByAddress["play.example.org:7777"] = """
            {"name":"Main\nStation","description":"The first server.","players":12,"maxPlayers":64,"roundSeconds":600,
             "build":{"version":"0.31.0","downloads":{
               "win-x64":{"url":"https://cdn.example.org/win.zip","sha256":"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef","size":1000,"executable":"win-x64/Ss3d.Client.exe"},
               "evil":{"url":"file:///etc/passwd","sha256":"00","size":1,"executable":"../../x"}}}}
            """;
        ServerPoller poller = _hub.Services.GetRequiredService<ServerPoller>();
        await poller.PollOnce();

        List<ServerEntry> list = (await _http.GetFromJsonAsync<List<ServerEntry>>("/servers"))!;
        Assert.Equal(["play.example.org:7777", "10.0.0.5:7800"], list.Select(s => s.Address));
        ServerEntry main = list[0], other = list[1];
        Assert.True(main.Online);
        Assert.Equal(("Main Station", 12, 64), (main.Status.Name, main.Status.Players, main.Status.MaxPlayers));
        Assert.InRange(main.Status.RoundSeconds!.Value, 600, 660);
        Assert.Equal(["win-x64"], main.Status.Build!.Downloads.Keys); // malformed downloads are dropped
        Assert.False(other.Online);
        Assert.Equal("10.0.0.5:7800", other.Status.Name);

        Assert.Equal(0, ServerAdmin.Run(["remove", "10.0.0.5:7800"], data));
        await poller.PollOnce();
        Assert.Single((await _http.GetFromJsonAsync<List<ServerEntry>>("/servers"))!);
        Assert.Equal("[]", await _http.GetStringAsync("/news"));
    }

    [Fact]
    public async Task ABannerIsAPictureTheOwnerSetsOnTheHubsHost()
    {
        _ = _hub.Server;
        string data = _hub.DataDir;
        Assert.Equal(0, ServerAdmin.Run(["add", "play.example.org"], data));
        byte[] png = Png(1000, 400);

        Assert.Equal(1, ServerAdmin.Run(["banner", "other.example.org"], data, new MemoryStream(png))); // unknown server
        Assert.Equal(2, ServerAdmin.Run(["banner", "play.example.org"], data)); // no input
        Assert.Equal(1, ServerAdmin.Run(["banner", "play.example.org"], data, new MemoryStream("<svg/>"u8.ToArray())));
        Assert.Equal(1, ServerAdmin.Run(["banner", "play.example.org"], data, new MemoryStream(Png(5000, 400))));
        Assert.Equal(1, ServerAdmin.Run(["banner", "play.example.org"], data, new MemoryStream([.. png, .. new byte[ServerBanner.MaxBytes]])));
        Assert.Equal(0, ServerAdmin.Run(["banner", "play.example.org"], data, new MemoryStream(png)));
        ServerPoller poller = _hub.Services.GetRequiredService<ServerPoller>();
        await poller.PollOnce();

        string name = (await _http.GetFromJsonAsync<List<ServerEntry>>("/servers"))![0].Banner!;
        Assert.Equal(ServerBanner.NameOf(png, ".png"), name);
        using HttpResponseMessage banner = await _http.GetAsync("/banners/" + name);
        Assert.Equal("image/png", banner.Content.Headers.ContentType!.MediaType);
        Assert.Equal(png, await banner.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/banners/..%2Fhub.db")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/banners/" + new string('0', 64) + ".png")).StatusCode);

        // A JPEG is handled the same way; the replaced picture is deleted.
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 0, 0, 0xFF, 0xC0, 0, 17, 8, 0x01, 0x90, 0x03, 0xE8, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xD9];
        Assert.Equal(".jpg", BannerImage.Extension(jpeg));
        Assert.Equal(0, ServerAdmin.Run(["banner", "play.example.org"], data, new MemoryStream(jpeg)));
        Assert.False(File.Exists(Path.Combine(data, "banners", name)));
        Assert.Equal(0, ServerAdmin.Run(["banner", "play.example.org", "--remove"], data));
        await poller.PollOnce();
        Assert.Null((await _http.GetFromJsonAsync<List<ServerEntry>>("/servers"))![0].Banner);
        Assert.Empty(Directory.GetFiles(Path.Combine(data, "banners")));
    }

    /// <summary>A PNG header of the given size, which is all the hub reads.</summary>
    static byte[] Png(uint width, uint height)
    {
        byte[] d = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 0, 0, 0, 0, 0, 8, 6, 0, 0, 0];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(16), width);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(20), height);
        return d;
    }
}
