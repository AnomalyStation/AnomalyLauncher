using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using Anomaly.Contracts;
using Anomaly.Hub;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

// The hub: accounts, the server list and news for the launcher.
// "Anomaly.Hub servers add|remove|list|banner" edits the server list instead of starting the service.
bool admin = args is ["servers", ..];
WebApplicationBuilder builder = WebApplication.CreateBuilder(admin ? [] : args);
IConfiguration config = builder.Configuration;
string dataDir = Path.GetFullPath(config["DataDir"] ?? "data");
Directory.CreateDirectory(dataDir);
string connection = "Data Source=" + Path.Combine(dataDir, "hub.db");
if (admin)
    return ServerAdmin.Run(args[1..], dataDir, Console.IsInputRedirected ? Console.OpenStandardInput() : null);

string publicUrl = (config["PublicUrl"] ?? "http://localhost:5080").TrimEnd('/');
if (!builder.Environment.IsDevelopment())
{
    if (!publicUrl.StartsWith("https://", StringComparison.Ordinal))
        throw new InvalidOperationException("PublicUrl must be an https:// address outside Development: the links sent by mail carry secrets.");
    if (string.IsNullOrEmpty(config["Smtp:Host"]))
        throw new InvalidOperationException("Smtp:Host is not set: outside Development the hub does not write confirmation links to its log.");
}

builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = 64 * 1024);
builder.Services.AddDbContext<HubDb>(o => o.UseSqlite(connection));
// Persisted so login tokens survive a restart.
builder.Services.AddDataProtection().SetApplicationName("AnomalyHub").PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys")));
builder.Services.AddIdentityApiEndpoints<AppUser>(o =>
{
    o.User.RequireUniqueEmail = true;
    // Letters and digits only: the game normalizes names (ckey), so "john_doe" and "johndoe" would collide. No '@': it marks an email login.
    o.User.AllowedUserNameCharacters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
    o.SignIn.RequireConfirmedEmail = true;
    o.Password.RequiredLength = 8;
    o.Password.RequireDigit = o.Password.RequireLowercase = o.Password.RequireUppercase = o.Password.RequireNonAlphanumeric = false;
    // Account-wide lockout; per-address limiting is passwordFailures below.
    o.Lockout.MaxFailedAccessAttempts = 50;
    o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
}).AddEntityFrameworkStores<HubDb>();
builder.Services.Configure<BearerTokenOptions>(IdentityConstants.BearerScheme, o => o.RefreshTokenExpiration = TimeSpan.FromDays(30)); // same as rememberFor
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context => RateLimitPartition.GetFixedWindowLimiter(Ip(context),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 240, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("auth", context => RateLimitPartition.GetFixedWindowLimiter(Ip(context),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));
});
builder.Services.AddSingleton<IMailer>(services => string.IsNullOrEmpty(config["Smtp:Host"])
    ? new LogMailer(services.GetRequiredService<ILogger<LogMailer>>())
    : new SmtpMailer(config));
builder.Services.AddSingleton(new GameTokenKey(Path.Combine(dataDir, "game-token-key.pem")));
builder.Services.AddHttpClient("status", client =>
{
    client.Timeout = TimeSpan.FromSeconds(5);
    client.MaxResponseContentBufferSize = 64 * 1024;
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    AllowAutoRedirect = false,
    ConnectCallback = StatusConnection.Connect,
});
builder.Services.AddSingleton<ServerPoller>();
builder.Services.AddHostedService(services => services.GetRequiredService<ServerPoller>());

WebApplication app = builder.Build();
using (IServiceScope scope = app.Services.CreateScope())
    scope.ServiceProvider.GetRequiredService<HubDb>().Database.Migrate();

// Runs behind a TLS proxy on the same host; the rate limiter needs the forwarded client address.
app.UseForwardedHeaders(new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto });
app.Use((context, next) =>
{
    IHeaderDictionary headers = context.Response.Headers;
    headers.XContentTypeOptions = "nosniff";
    headers.XFrameOptions = "DENY";
    headers["Referrer-Policy"] = "no-referrer"; // page URLs contain one-time codes
    headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:; form-action 'self'; frame-ancestors 'none'";
    headers.CacheControl = "no-store";
    return next(context);
});
app.UseRateLimiter();

TimeSpan rememberFor = TimeSpan.FromDays(30);
TimeSpan unconfirmedLifetime = TimeSpan.FromDays(1); // matches the mailed code's lifetime
// At most three mails an hour per address.
PartitionedRateLimiter<string> mailLimiter = PartitionedRateLimiter.Create<string, string>(address => RateLimitPartition.GetFixedWindowLimiter(address,
    _ => new FixedWindowRateLimiterOptions { PermitLimit = 3, Window = TimeSpan.FromHours(1) }));
// Five wrong passwords from one address block that address for five minutes.
PartitionedRateLimiter<string> passwordFailures = PartitionedRateLimiter.Create<string, string>(key => RateLimitPartition.GetFixedWindowLimiter(key,
    _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(5) }));
string dummyHash = new PasswordHasher<AppUser>().HashPassword(new AppUser(), Guid.NewGuid().ToString());

RouteGroupBuilder auth = app.MapGroup("/auth").RequireRateLimiting("auth");

auth.MapPost("/register", async (RegisterRequest r, UserManager<AppUser> users, IMailer mailer, ILogger<Program> log) =>
{
    if (r.Username is not { Length: >= 3 and <= 24 })
        return Error("invalid_username");
    if (r.Email is not { Length: <= 254 })
        return Error("invalid_email");
    if (r.Password is not { Length: <= 128 })
        return Error("weak_password");

    // An unconfirmed account holds its name only for the code's lifetime and never holds its address: the newest registration wins.
    DateTime createdAt = DateTime.UtcNow;
    if (await users.FindByNameAsync(r.Username) is { } named)
    {
        if (named.EmailConfirmed || DateTime.UtcNow - named.CreatedAt < unconfirmedLifetime && !SameEmail(users, named, r.Email))
            return Error("username_taken");
        if (SameEmail(users, named, r.Email) && DateTime.UtcNow - named.CreatedAt < unconfirmedLifetime)
            createdAt = named.CreatedAt; // re-registering does not extend the hold
        await users.DeleteAsync(named);
    }
    if (await users.FindByEmailAsync(r.Email) is { } owner)
    {
        if (owner.EmailConfirmed)
        {
            // Respond like a new registration (same answer and timing); the owner is notified by mail.
            users.PasswordHasher.HashPassword(owner, r.Password);
            SendMail(mailer, log, owner.Email!, Texts.Mail(r.Language, "Exists", owner.UserName));
            return Results.Ok();
        }
        await users.DeleteAsync(owner);
    }

    var user = new AppUser { UserName = r.Username, Email = r.Email, CreatedAt = createdAt };
    IdentityResult created = await users.CreateAsync(user, r.Password);
    if (!created.Succeeded)
        return Error(created.Errors.First().Code switch
        {
            "DuplicateUserName" => "username_taken",
            "InvalidUserName" => "invalid_username",
            "InvalidEmail" => "invalid_email",
            _ => "weak_password",
        });
    await SendConfirmation(users, mailer, log, user, r.Language);
    return Results.Ok();
});

auth.MapPost("/resend-confirmation", async (EmailRequest r, UserManager<AppUser> users, IMailer mailer, ILogger<Program> log) =>
{
    if (r.Email is { Length: <= 254 } && await users.FindByEmailAsync(r.Email) is { EmailConfirmed: false } user)
        await SendConfirmation(users, mailer, log, user, r.Language);
    return Results.Ok();
});

// The link opens a page and only its button confirms, so mail scanners that open links do not confirm accounts.
auth.MapGet("/confirm-email", (string userId, string code, string? lang) => Texts.ConfirmForm(lang, userId, code));

auth.MapPost("/confirm-email", async (HttpRequest request, UserManager<AppUser> users) =>
{
    if (!request.HasFormContentType)
        return Results.BadRequest();
    IFormCollection form = await request.ReadFormAsync();
    string lang = form["lang"].ToString();
    return await users.FindByIdAsync(form["userId"].ToString()) is { } user && Decode(form["code"].ToString()) is { } token
        && (await users.ConfirmEmailAsync(user, token)).Succeeded
        ? Texts.Message(lang, "ConfirmDone")
        : Texts.Message(lang, "LinkInvalid");
});

auth.MapPost("/login", async (LoginRequest r, UserManager<AppUser> users, SignInManager<AppUser> signIn, HubDb db, HttpContext context) =>
{
    if (r.Login is not { Length: <= 254 } || r.Password is not { Length: <= 128 })
        return Error("invalid_credentials", StatusCodes.Status401Unauthorized);
    AppUser? user = r.Login.Contains('@') ? await users.FindByEmailAsync(r.Login) : await users.FindByNameAsync(r.Login);
    if (user == null)
    {
        users.PasswordHasher.VerifyHashedPassword(new AppUser(), dummyHash, r.Password); // keeps timing equal to a wrong password
        return Error("invalid_credentials", StatusCodes.Status401Unauthorized);
    }
    // Report a lockout only after a correct password, so it does not reveal whether the login exists. Attempts while locked do not count.
    string failuresKey = user.Id + " " + Ip(context);
    if (passwordFailures.GetStatistics(failuresKey)?.CurrentAvailablePermits == 0 || await users.IsLockedOutAsync(user))
        return Error(await users.CheckPasswordAsync(user, r.Password) ? "locked_out" : "invalid_credentials", StatusCodes.Status401Unauthorized);
    if (!await users.CheckPasswordAsync(user, r.Password))
    {
        passwordFailures.AttemptAcquire(failuresKey);
        await users.AccessFailedAsync(user);
        return Error("invalid_credentials", StatusCodes.Status401Unauthorized);
    }
    await users.ResetAccessFailedCountAsync(user);
    if (!user.EmailConfirmed) // reported only after a correct password
        return Error("email_not_confirmed", StatusCodes.Status401Unauthorized);
    await db.Sessions.Where(s => s.UserId == user.Id && s.ExpiresAt < DateTime.UtcNow).ExecuteDeleteAsync();
    var session = new LoginSession { Id = Guid.NewGuid().ToString("N"), UserId = user.Id, ExpiresAt = DateTime.UtcNow + rememberFor };
    db.Sessions.Add(session);
    await db.SaveChangesAsync();
    return await SignIn(signIn, user, session);
});

auth.MapPost("/refresh", async (RefreshRequest r, SignInManager<AppUser> signIn, IOptionsMonitor<BearerTokenOptions> bearer, HubDb db) =>
{
    if (await Remembered(r.RefreshToken, signIn, bearer) is not var (user, ticket)
        || await db.Sessions.FindAsync(ticket.FindFirstValue(SessionClaim)) is not { } session || session.UserId != user.Id
        || session.ExpiresAt < DateTime.UtcNow)
        return Error("invalid_credentials", StatusCodes.Status401Unauthorized);
    if (ticket.FindFirstValue(GenerationClaim) != session.Generation.ToString(CultureInfo.InvariantCulture))
    {
        // A stale generation means the token was copied; end the login.
        db.Sessions.Remove(session);
        await db.SaveChangesAsync();
        return Error("invalid_credentials", StatusCodes.Status401Unauthorized);
    }
    session.Generation++;
    session.ExpiresAt = DateTime.UtcNow + rememberFor;
    await db.SaveChangesAsync();
    return await SignIn(signIn, user, session);
});

// Ends this computer's login only.
auth.MapPost("/logout", async (RefreshRequest r, IOptionsMonitor<BearerTokenOptions> bearer, HubDb db) =>
{
    if (bearer.Get(IdentityConstants.BearerScheme).RefreshTokenProtector.Unprotect(r.RefreshToken)?.Principal.FindFirstValue(SessionClaim) is { } id)
        await db.Sessions.Where(s => s.Id == id).ExecuteDeleteAsync();
    return Results.Ok();
});

auth.MapGet("/me", async (ClaimsPrincipal who, UserManager<AppUser> users, HubDb db) =>
    await Live(who, db) && await users.GetUserAsync(who) is { } user ? Results.Ok(new AccountInfo(user.UserName!, user.Email!)) : Results.Unauthorized())
    .RequireAuthorization();

auth.MapPost("/forgot-password", async (EmailRequest r, UserManager<AppUser> users, IMailer mailer, ILogger<Program> log) =>
{
    if (r.Email is { Length: <= 254 } && await users.FindByEmailAsync(r.Email) is { EmailConfirmed: true } user)
    {
        string link = Link("reset-password", user.Id, await users.GeneratePasswordResetTokenAsync(user), r.Language);
        SendMail(mailer, log, user.Email!, Texts.Mail(r.Language, "Reset", user.UserName, link));
    }
    return Results.Ok(); // same answer whether or not the address has an account
});

auth.MapGet("/reset-password", (string userId, string code, string? lang) => Texts.ResetForm(lang, userId, code));

auth.MapPost("/reset-password", async (HttpRequest request, UserManager<AppUser> users, HubDb db) =>
{
    if (!request.HasFormContentType)
        return Results.BadRequest();
    IFormCollection form = await request.ReadFormAsync();
    string lang = form["lang"].ToString(), userId = form["userId"].ToString(), code = form["code"].ToString(), password = form["password"].ToString();
    if (password != form["password2"].ToString())
        return Texts.ResetForm(lang, userId, code, "PasswordsDiffer");
    if (password.Length > 128)
        return Texts.ResetForm(lang, userId, code, "PasswordWeak");
    if (await users.FindByIdAsync(userId) is not { } user || Decode(code) is not { } token)
        return Texts.Message(lang, "LinkInvalid");
    IdentityResult reset = await users.ResetPasswordAsync(user, token, password);
    if (!reset.Succeeded)
        return reset.Errors.Any(e => e.Code == "InvalidToken") ? Texts.Message(lang, "LinkInvalid") : Texts.ResetForm(lang, userId, code, "PasswordWeak");
    await users.SetLockoutEndDateAsync(user, null);
    await db.Sessions.Where(s => s.UserId == user.Id).ExecuteDeleteAsync(); // the new security stamp ends all logins anyway
    return Texts.Message(lang, "ResetDone");
});

auth.MapPost("/game-token", async (GameTokenRequest r, ClaimsPrincipal who, GameTokenKey key, HubDb db) =>
    !await Live(who, db) ? Results.Unauthorized()
    : ServerAddress.Normalize(r.Server) is { } server
        ? Results.Ok(new GameTokenResponse(key.Sign(new GameIdentity(who.FindFirstValue(ClaimTypes.NameIdentifier)!, who.Identity!.Name!), server)))
        : Error("invalid_server")).RequireAuthorization();

// Public key for game servers to verify game tokens.
app.MapGet("/auth/game-token-key", (GameTokenKey key) => Results.Text(key.PublicPem));

app.MapGet("/servers", (ServerPoller poller) => poller.Snapshot());

// Banners are named by content hash, so they can be cached indefinitely.
app.MapGet("/banners/{name}", (string name, HttpContext context) =>
{
    string path = Path.Combine(dataDir, "banners", name);
    if (!ServerBanner.IsName(name) || !File.Exists(path))
        return Results.NotFound();
    context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
    return Results.File(path, name.EndsWith(".png", StringComparison.Ordinal) ? "image/png" : "image/jpeg");
});

// News come from data/news.json, a list of NewsItem.
app.MapGet("/news", () => File.Exists(Path.Combine(dataDir, "news.json"))
    ? Results.File(Path.Combine(dataDir, "news.json"), "application/json")
    : Results.Json(Array.Empty<NewsItem>()));

app.Run();
return 0;

// The caller's address for rate limits. IPv6 clients are keyed by /64.
static string Ip(HttpContext context) => context.Connection.RemoteIpAddress is { } ip
    ? ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4().ToString()
    : ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? Convert.ToHexString(ip.GetAddressBytes(), 0, 8) + "::/64" : ip.ToString()
    : "";

static IResult Error(string code, int status = StatusCodes.Status400BadRequest) => Results.Json(new ApiError(code), statusCode: status);

static bool SameEmail(UserManager<AppUser> users, AppUser user, string email) => user.NormalizedEmail == users.NormalizeEmail(email);

static string? Decode(string code)
{
    try
    {
        return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(code));
    }
    catch (FormatException)
    {
        return null;
    }
}

// Like Identity's own /refresh: the ticket must be unexpired and the security stamp unchanged.
static async Task<(AppUser User, ClaimsPrincipal Ticket)?> Remembered(string? refreshToken, SignInManager<AppUser> signIn,
    IOptionsMonitor<BearerTokenOptions> bearer) =>
    bearer.Get(IdentityConstants.BearerScheme).RefreshTokenProtector.Unprotect(refreshToken) is { Properties.ExpiresUtc: { } expires } ticket
    && DateTimeOffset.UtcNow < expires && await signIn.ValidateSecurityStampAsync(ticket.Principal) is { } user
        ? (user, ticket.Principal)
        : null;

// Checks that the access token's login still exists, so logout takes effect immediately.
static async Task<bool> Live(ClaimsPrincipal who, HubDb db) =>
    who.FindFirstValue(SessionClaim) is { } id && await db.Sessions.AnyAsync(s => s.Id == id && s.ExpiresAt > DateTime.UtcNow);

// Tokens carry the LoginSession id and its generation.
static async Task<IResult> SignIn(SignInManager<AppUser> signIn, AppUser user, LoginSession session)
{
    ClaimsPrincipal principal = await signIn.CreateUserPrincipalAsync(user);
    ((ClaimsIdentity)principal.Identity!).AddClaims([new(SessionClaim, session.Id), new(GenerationClaim, session.Generation.ToString(CultureInfo.InvariantCulture))]);
    return Results.SignIn(principal, authenticationScheme: IdentityConstants.BearerScheme);
}

void SendMail(IMailer mailer, ILogger log, string to, (string Subject, string Body, string Html) message)
{
    if (mailLimiter.AttemptAcquire(to.ToUpperInvariant()).IsAcquired)
        mailer.SendInBackground(log, to, message);
    else
        log.LogWarning("A mail was not sent: three went to that address within the hour");
}

string Link(string page, string userId, string token, string? language) =>
    $"{publicUrl}/auth/{page}?userId={Uri.EscapeDataString(userId)}&code={WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token))}&lang={Texts.Lang(language)}";

async Task SendConfirmation(UserManager<AppUser> users, IMailer mailer, ILogger log, AppUser user, string? language)
{
    string link = Link("confirm-email", user.Id, await users.GenerateEmailConfirmationTokenAsync(user), language);
    SendMail(mailer, log, user.Email!, Texts.Mail(language, "Confirm", user.UserName, link));
}

public partial class Program
{
    const string SessionClaim = "anomaly:session", GenerationClaim = "anomaly:generation";
}
