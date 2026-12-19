namespace Anomaly.Contracts;

// JSON bodies of the hub API (camelCase).

public record RegisterRequest(string Username, string Email, string Password, string? Language = null);

/// <summary><paramref name="Login"/> is a username or an email address.</summary>
public record LoginRequest(string Login, string Password);

public record RefreshRequest(string RefreshToken);

/// <summary>Requests a password reset or a confirmation mail.</summary>
public record EmailRequest(string Email, string? Language = null);

public record TokenResponse(string AccessToken, string RefreshToken, long ExpiresIn);

public record AccountInfo(string Username, string Email);

/// <summary><paramref name="Server"/> is the address the token is issued for.</summary>
public record GameTokenRequest(string Server);

public record GameTokenResponse(string Token);

/// <summary>An error code the launcher translates (<c>invalid_credentials</c>, <c>username_taken</c>, ...).</summary>
public record ApiError(string Code);

/// <summary>A news entry; title and body are plain text keyed by language.</summary>
public record NewsItem(string Date, Dictionary<string, string> Title, Dictionary<string, string> Body);
