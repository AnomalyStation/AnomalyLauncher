using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Anomaly.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Anomaly.Hub;

/// <summary>
/// Address policy for status requests. Servers listed by host name are polled only at public addresses; servers listed by IP
/// or as localhost are polled as given.
/// </summary>
public static class StatusConnection
{
    public static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken stop)
    {
        string host = context.DnsEndPoint.Host;
        bool chosen = IPAddress.TryParse(host, out IPAddress? literal) || host.Equals("localhost", StringComparison.OrdinalIgnoreCase);
        IPAddress[] addresses = literal != null ? [literal] : await Dns.GetHostAddressesAsync(host, stop);
        IPAddress[] allowed = addresses.Where(a => chosen || !IsPrivate(a)).ToArray();
        if (allowed.Length == 0)
            throw new HttpRequestException($"{host} leads to a private address");
        // Try every address in turn: localhost resolves to ::1 first, and a server may listen on IPv4 only.
        for (int i = 0; ; i++)
        {
            var socket = new Socket(allowed[i].AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(allowed[i], context.DnsEndPoint.Port, stop);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) when (i < allowed.Length - 1)
            {
                socket.Dispose();
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    }

    /// <summary>Loopback, private, link-local, carrier-grade NAT and unspecified addresses (IPv4 and IPv6).</summary>
    public static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
            return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal;
        byte[] b = address.GetAddressBytes();
        return b[0] is 0 or 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168 || b[0] == 169 && b[1] == 254
            || b[0] == 100 && b[1] is >= 64 and <= 127;
    }
}

/// <summary>Polls every listed server twice a minute and caches the answers for <c>GET /servers</c>.</summary>
public sealed class ServerPoller(IServiceScopeFactory scopes, IHttpClientFactory clients, ILogger<ServerPoller> log) : BackgroundService
{
    static readonly TimeSpan Every = TimeSpan.FromSeconds(30), OnlineFor = TimeSpan.FromSeconds(75);

    readonly ConcurrentDictionary<string, (ServerStatus Status, DateTimeOffset Seen)> _live = new();
    volatile GameServer[] _listed = [];

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(Every);
        do
        {
            try
            {
                await PollOnce(stop);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogError(e, "the server poll failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stop));
    }

    public async Task PollOnce(CancellationToken stop = default)
    {
        using IServiceScope scope = scopes.CreateScope();
        HubDb db = scope.ServiceProvider.GetRequiredService<HubDb>();
        List<GameServer> servers = await db.Servers.ToListAsync(stop);
        HttpClient http = clients.CreateClient("status");
        await Task.WhenAll(servers.Select(async server =>
        {
            try
            {
                byte[] body = await http.GetByteArrayAsync($"http://{server.Address}/status", stop);
                if (JsonSerializer.Deserialize<ServerStatus>(body, JsonSerializerOptions.Web)?.Sanitized() is not { } status)
                    return;
                _live[server.Address] = (status, DateTimeOffset.UtcNow);
                server.Name = status.Name.Length > 0 ? status.Name : server.Address;
                server.Description = status.Description;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
            {
                // Offline, slow or invalid: the row goes offline once its last answer is old.
            }
        }));
        await db.SaveChangesAsync(stop);
        _listed = servers.ToArray();
    }

    public List<ServerEntry> Snapshot()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return _listed.Select(server =>
            _live.TryGetValue(server.Address, out var live) && now - live.Seen < OnlineFor
                ? new ServerEntry(server.Address, true, live.Status with { RoundSeconds = live.Status.RoundSeconds + (int)(now - live.Seen).TotalSeconds }, server.Banner)
                : new ServerEntry(server.Address, false, new ServerStatus(server.Name, server.Description, 0, 0, null, null), server.Banner)).ToList();
    }
}
