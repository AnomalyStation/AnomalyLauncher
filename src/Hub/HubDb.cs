using System.Buffers.Binary;
using System.Security.Cryptography;
using Anomaly.Contracts;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Anomaly.Hub;

public class AppUser : IdentityUser
{
    public DateTime CreatedAt { get; set; }
}

/// <summary>A listed game server; name and description are the last values it reported.</summary>
public class GameServer
{
    public int Id { get; set; }
    public required string Address { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public DateTime AddedAt { get; set; }

    /// <summary>File name in the data folder's <c>banners/</c> (<see cref="ServerBanner"/>), or null.</summary>
    public string? Banner { get; set; }
}

/// <summary>
/// A login on one computer. Each refresh advances the generation; a token from an older generation ends the login.
/// </summary>
public class LoginSession
{
    public required string Id { get; set; }
    public required string UserId { get; set; }
    public int Generation { get; set; }
    public DateTime ExpiresAt { get; set; }
}

public class HubDb(DbContextOptions<HubDb> options) : IdentityUserContext<AppUser>(options)
{
    public DbSet<GameServer> Servers => Set<GameServer>();
    public DbSet<LoginSession> Sessions => Set<LoginSession>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        // Identity checks for duplicate emails by query; the unique index covers concurrent registrations.
        builder.Entity<AppUser>().HasIndex(u => u.NormalizedEmail).HasDatabaseName("EmailIndex").IsUnique();
        builder.Entity<GameServer>().HasIndex(s => s.Address).IsUnique();
        builder.Entity<LoginSession>().HasIndex(s => s.UserId);
    }
}

/// <summary>Server list administration through the hub's command line.</summary>
public static class ServerAdmin
{
    const string Usage = "usage: Anomaly.Hub servers add HOST[:PORT] | remove HOST[:PORT] | list | banner HOST[:PORT] < PICTURE | banner HOST[:PORT] --remove";

    /// <param name="input">What was piped in (a banner), or null.</param>
    public static int Run(string[] args, string dataDir, Stream? input = null)
    {
        using var db = new HubDb(new DbContextOptionsBuilder<HubDb>().UseSqlite("Data Source=" + Path.Combine(dataDir, "hub.db")).Options);
        db.Database.Migrate();
        switch (args)
        {
            case ["banner", var raw, .. var rest] when ServerAddress.Normalize(raw) is { } address && rest is [] or ["--remove"]:
                if (db.Servers.FirstOrDefault(s => s.Address == address) is not { } server)
                {
                    Console.Error.WriteLine($"not listed: {address}");
                    return 1;
                }
                string folder = Path.Combine(dataDir, "banners");
                string? old = server.Banner;
                if (rest is ["--remove"])
                    server.Banner = null;
                else
                {
                    if (input == null)
                    {
                        Console.Error.WriteLine(Usage);
                        return 2;
                    }
                    byte[] data = ReadAtMost(input, ServerBanner.MaxBytes + 1);
                    if (BannerImage.Extension(data) is not { } extension)
                    {
                        Console.Error.WriteLine($"not a banner: a PNG or JPEG of at most {ServerBanner.MaxBytes >> 20} MB and {ServerBanner.MaxSide} pixels a side (1000x400 suits it)");
                        return 1;
                    }
                    Directory.CreateDirectory(folder);
                    server.Banner = ServerBanner.NameOf(data, extension);
                    File.WriteAllBytes(Path.Combine(folder, server.Banner), data);
                }
                db.SaveChanges();
                if (old != null && old != server.Banner && !db.Servers.Any(s => s.Banner == old))
                    File.Delete(Path.Combine(folder, old));
                Console.WriteLine($"{(server.Banner == null ? "banner removed" : "banner set")}: {address} (the hub shows it within half a minute)");
                return 0;
            case ["add", var raw] when ServerAddress.Normalize(raw) is { } address:
                if (!db.Servers.Any(s => s.Address == address))
                {
                    db.Servers.Add(new GameServer { Address = address, Name = address, AddedAt = DateTime.UtcNow });
                    db.SaveChanges();
                }
                Console.WriteLine($"listed: {address} (the hub shows it within half a minute)");
                return 0;
            case ["remove", var raw] when ServerAddress.Normalize(raw) is { } address:
                Console.WriteLine(db.Servers.Where(s => s.Address == address).ExecuteDelete() > 0 ? $"removed: {address}" : $"not listed: {address}");
                return 0;
            case ["list"]:
                foreach (GameServer row in db.Servers.OrderBy(s => s.Id))
                    Console.WriteLine($"{row.Address}\t{row.Name}{(row.Banner == null ? "" : "\t(banner)")}");
                return 0;
            default:
                Console.Error.WriteLine(Usage);
                return 2;
        }
    }

    static byte[] ReadAtMost(Stream input, int max)
    {
        var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while (buffer.Length < max && (read = input.Read(chunk, 0, (int)Math.Min(chunk.Length, max - buffer.Length))) > 0)
            buffer.Write(chunk, 0, read);
        return buffer.ToArray();
    }
}

/// <summary>Validates banner images by their header before they are stored.</summary>
public static class BannerImage
{
    /// <summary>".png" or ".jpg" for a PNG or JPEG within the <see cref="ServerBanner"/> limits; otherwise null.</summary>
    public static string? Extension(byte[] data)
    {
        if (data.Length > ServerBanner.MaxBytes)
            return null;
        (string Extension, int Width, int Height)? image = Png(data) ?? Jpeg(data);
        return image is { Width: > 0 and <= ServerBanner.MaxSide, Height: > 0 and <= ServerBanner.MaxSide } ? image.Value.Extension : null;
    }

    /// <summary>The PNG signature and the IHDR chunk's length and type.</summary>
    static ReadOnlySpan<byte> PngStart => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52];

    static (string, int, int)? Png(byte[] d) =>
        d.Length >= 24 && d.AsSpan(0, 16).SequenceEqual(PngStart)
            ? (".png", (int)Math.Min(int.MaxValue, BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(16))), (int)Math.Min(int.MaxValue, BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(20))))
            : null;

    /// <summary>Reads the size from the first frame header (SOF0-SOF15, excluding DHT, JPG and DAC).</summary>
    static (string, int, int)? Jpeg(byte[] d)
    {
        if (d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8)
            return null;
        for (int i = 2; i + 9 < d.Length;)
        {
            if (d[i] != 0xFF)
                return null;
            byte marker = d[i + 1];
            if (marker == 0xFF)
            {
                i++;
                continue;
            }
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                return (".jpg", BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(i + 7)), BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(i + 5)));
            if (marker is 0xD8 or 0xD9 or 0xDA)
                return null;
            i += 2 + BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(i + 2));
        }
        return null;
    }
}

/// <summary>The game token signing key; created on first start and stored in the data folder.</summary>
public sealed class GameTokenKey : IDisposable
{
    readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public GameTokenKey(string path)
    {
        if (File.Exists(path))
        {
            _key.ImportFromPem(File.ReadAllText(path));
            return;
        }
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var writer = new StreamWriter(new FileStream(path, options));
        writer.Write(_key.ExportPkcs8PrivateKeyPem());
    }

    public string PublicPem => _key.ExportSubjectPublicKeyInfoPem();

    public string Sign(GameIdentity who, string server)
    {
        lock (_key) // ECDsa is not documented as thread safe
            return GameToken.Create(_key, who, server, DateTimeOffset.UtcNow, TimeSpan.FromMinutes(2));
    }

    public void Dispose() => _key.Dispose();
}
