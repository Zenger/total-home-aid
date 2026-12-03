namespace TotalHomeAid.Api.Data;

/// <summary>One signed-in device. Refresh tokens rotate within a session; reusing an old one revokes the session.</summary>
public sealed class UserSession
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public AppUser User { get; set; } = null!;
    public string? DeviceName { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastUsedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public string? RevokedReason { get; set; }
    public List<RefreshToken> RefreshTokens { get; set; } = [];
}

public sealed class RefreshToken
{
    public Guid Id { get; set; }
    public Guid SessionId { get; set; }
    public UserSession Session { get; set; } = null!;

    /// <summary>SHA-256 of the token, hex encoded. The raw token is never stored.</summary>
    public string TokenHash { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Set when the token was swapped for a new one. Presenting it again is treated as theft.</summary>
    public DateTimeOffset? UsedAt { get; set; }

    /// <summary>Set when the token was invalidated without being used (e.g. password change re-issued tokens).</summary>
    public DateTimeOffset? RevokedAt { get; set; }
}
