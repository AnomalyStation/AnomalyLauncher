using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Anomaly.Contracts;

namespace Anomaly.Launcher.Services;

/// <summary>A failed call or install; <see cref="Code"/> is translated by the screens (<c>Error_code</c> strings).</summary>
public sealed class LauncherException(string code) : Exception(code)
{
    public string Code => Message;
}

/// <summary>The hub's API, plus a game server's own status for connections by address.</summary>
public sealed class HubClient
{
    readonly HttpClient _hub, _direct;

    public HubClient(string hubUrl, HttpMessageHandler? handler = null)
    {
        var address = new Uri(hubUrl.TrimEnd('/') + "/");
        if (address.Scheme != Uri.UriSchemeHttps && !address.IsLoopback)
            throw new ArgumentException("The hub is reached over https only: passwords travel to it.", nameof(hubUrl));
        // No redirects: neither the hub nor a game server may redirect the launcher's requests.
        handler ??= new SocketsHttpHandler { AllowAutoRedirect = false };
        _hub = new HttpClient(handler, false) { BaseAddress = address, Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1 << 20 };
        _direct = new HttpClient(handler, false) { Timeout = TimeSpan.FromSeconds(5), MaxResponseContentBufferSize = 64 * 1024 };
    }

    public Task Register(string username, string email, string password) => Call(HttpMethod.Post, "auth/register", new RegisterRequest(username, email, password, Loc.Language));

    public Task ResendConfirmation(string email) => Call(HttpMethod.Post, "auth/resend-confirmation", new EmailRequest(email, Loc.Language));

    public Task ForgotPassword(string email) => Call(HttpMethod.Post, "auth/forgot-password", new EmailRequest(email, Loc.Language));

    public Task<TokenResponse> Login(string login, string password) => Call<TokenResponse>(HttpMethod.Post, "auth/login", new LoginRequest(login, password));

    public Task<TokenResponse> Refresh(string refreshToken) => Call<TokenResponse>(HttpMethod.Post, "auth/refresh", new RefreshRequest(refreshToken));

    /// <summary>Ends this computer's remembered login on the hub.</summary>
    public Task Logout(string refreshToken) => Call(HttpMethod.Post, "auth/logout", new RefreshRequest(refreshToken));

    public Task<AccountInfo> Me(string accessToken) => Call<AccountInfo>(HttpMethod.Get, "auth/me", bearer: accessToken);

    public async Task<string> GameToken(string accessToken, string server) =>
        (await Call<GameTokenResponse>(HttpMethod.Post, "auth/game-token", new GameTokenRequest(server), accessToken)).Token;

    /// <summary>The hub's list, validated again here: rows without a valid address are dropped and texts are clamped.</summary>
    public async Task<List<ServerEntry>> Servers() =>
        (await Call<List<ServerEntry>>(HttpMethod.Get, "servers"))
        .Where(entry => entry?.Status != null && ServerAddress.Normalize(entry.Address) != null)
        .Select(entry => entry with
        {
            Address = ServerAddress.Normalize(entry.Address)!,
            Status = entry.Status.Sanitized(),
            Banner = ServerBanner.IsName(entry.Banner) ? entry.Banner : null,
        }).ToList();

    /// <summary>A server's picture (<see cref="ServerEntry.Banner"/>), verified against its name, which is its hash.</summary>
    public async Task<byte[]> Banner(string name)
    {
        if (!ServerBanner.IsName(name))
            throw new LauncherException("server_error");
        using HttpResponseMessage response = await Send(HttpMethod.Get, "banners/" + name, null, null);
        byte[] data = await response.Content.ReadAsByteArrayAsync();
        return ServerBanner.NameOf(data, Path.GetExtension(name)) == name ? data : throw new LauncherException("server_error");
    }

    public Task<List<NewsItem>> News() => Call<List<NewsItem>>(HttpMethod.Get, "news");

    /// <summary>What the game server at <paramref name="address"/> (normalized) reports about itself.</summary>
    public async Task<ServerStatus> StatusOf(string address)
    {
        try
        {
            byte[] body = await _direct.GetByteArrayAsync($"http://{address}/status");
            return JsonSerializer.Deserialize<ServerStatus>(body, JsonSerializerOptions.Web)?.Sanitized() ?? throw new LauncherException("server_offline");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            throw new LauncherException("server_offline");
        }
    }

    async Task<T> Call<T>(HttpMethod method, string path, object? body = null, string? bearer = null)
    {
        using HttpResponseMessage response = await Send(method, path, body, bearer);
        try
        {
            return await response.Content.ReadFromJsonAsync<T>() ?? throw new LauncherException("server_error");
        }
        catch (Exception e) when (e is JsonException or HttpRequestException or TaskCanceledException)
        {
            throw new LauncherException("server_error");
        }
    }

    async Task Call(HttpMethod method, string path, object? body = null) => (await Send(method, path, body, null)).Dispose();

    async Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body, string? bearer)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body != null)
            request.Content = JsonContent.Create(body, body.GetType());
        if (bearer != null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        HttpResponseMessage response;
        try
        {
            response = await _hub.SendAsync(request);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            throw new LauncherException("network");
        }
        if (response.IsSuccessStatusCode)
            return response;
        using (response)
            throw new LauncherException(await ErrorCode(response));
    }

    static async Task<string> ErrorCode(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            return "rate_limited";
        if (response.StatusCode is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
            return "network"; // a proxy in front of the hub answered, not the hub
        try
        {
            if ((await response.Content.ReadFromJsonAsync<ApiError>())?.Code is { Length: > 0 } code)
                return code;
        }
        catch (Exception e) when (e is JsonException or HttpRequestException or TaskCanceledException)
        {
        }
        return response.StatusCode == HttpStatusCode.Unauthorized ? "unauthorized" : "server_error";
    }
}
