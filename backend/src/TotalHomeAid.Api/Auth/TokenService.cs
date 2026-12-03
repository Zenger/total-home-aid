using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using TotalHomeAid.Api.Contracts;
using TotalHomeAid.Api.Data;
using TotalHomeAid.Api.Options;

namespace TotalHomeAid.Api.Auth;

public enum RefreshOutcome { Success, Invalid, Disabled }

public sealed class TokenService(
    AppDbContext db,
    UserManager<AppUser> users,
    AdminBootstrapper admins,
    UserProfileFactory profiles,
    IOptions<JwtOptions> jwtOptions,
    TimeProvider time,
    ILogger<TokenService> logger)
{
    public const string RoleClaim = "role";
    private readonly JwtOptions _jwt = jwtOptions.Value;

    public static SymmetricSecurityKey CreateSigningKey(JwtOptions options) =>
        new(Encoding.UTF8.GetBytes(options.SigningKey));

    /// <summary>Signs the user in on a new device.</summary>
    public async Task<AuthResponse> StartSessionAsync(AppUser user, string? deviceName, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var session = new UserSession
        {
            Id = Guid.CreateVersion7(),
            UserId = user.Id,
            DeviceName = deviceName,
            CreatedAt = now,
            LastUsedAt = now,
        };
        db.UserSessions.Add(session);
        user.LastLoginAt = now;
        return await IssueAsync(user, session, now, ct);
    }

    /// <summary>Issues fresh tokens for an existing session, invalidating its outstanding refresh tokens.</summary>
    public async Task<AuthResponse?> ReissueAsync(AppUser user, Guid sessionId, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var session = await db.UserSessions.SingleOrDefaultAsync(
            s => s.Id == sessionId && s.UserId == user.Id && s.RevokedAt == null, ct);
        if (session is null) return null;

        await db.RefreshTokens
            .Where(t => t.SessionId == sessionId && t.UsedAt == null && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
        return await IssueAsync(user, session, now, ct);
    }

    public async Task<(RefreshOutcome Outcome, AuthResponse? Response)> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var hash = Hash(refreshToken);
        var token = await db.RefreshTokens.Include(t => t.Session)
            .SingleOrDefaultAsync(t => t.TokenHash == hash, ct);

        if (token is null || token.RevokedAt is not null || token.Session.RevokedAt is not null)
        {
            return (RefreshOutcome.Invalid, null);
        }

        // Claim the token atomically so two concurrent refreshes can't both succeed.
        var claimed = await db.RefreshTokens
            .Where(t => t.Id == token.Id && t.UsedAt == null && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), ct);
        if (claimed == 0)
        {
            logger.LogWarning("Refresh token reuse detected for session {SessionId}; revoking session", token.SessionId);
            await RevokeSessionAsync(token.Session, "Refresh token reuse", ct);
            return (RefreshOutcome.Invalid, null);
        }

        if (token.ExpiresAt <= now) return (RefreshOutcome.Invalid, null);

        var user = await users.FindByIdAsync(token.Session.UserId.ToString());
        if (user is null || user.DeletedAt is not null)
        {
            await RevokeSessionAsync(token.Session, "Account deleted", ct);
            return (RefreshOutcome.Invalid, null);
        }
        if (user.DisabledAt is not null)
        {
            await RevokeSessionAsync(token.Session, "Account disabled", ct);
            return (RefreshOutcome.Disabled, null);
        }

        return (RefreshOutcome.Success, await IssueAsync(user, token.Session, now, ct));
    }

    /// <summary>Revokes the session the refresh token belongs to. Unknown tokens are ignored.</summary>
    public async Task RevokeByRefreshTokenAsync(string refreshToken, CancellationToken ct)
    {
        var hash = Hash(refreshToken);
        var token = await db.RefreshTokens.Include(t => t.Session).SingleOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (token is not null && token.Session.RevokedAt is null)
        {
            await RevokeSessionAsync(token.Session, "Logged out", ct);
        }
    }

    public async Task<bool> RevokeSessionAsync(Guid userId, Guid sessionId, string reason, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var count = await db.UserSessions
            .Where(s => s.Id == sessionId && s.UserId == userId && s.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now).SetProperty(x => x.RevokedReason, reason), ct);
        return count > 0;
    }

    public Task RevokeAllSessionsAsync(Guid userId, string reason, CancellationToken ct, Guid? exceptSessionId = null)
    {
        var now = time.GetUtcNow();
        return db.UserSessions
            .Where(s => s.UserId == userId && s.RevokedAt == null && (exceptSessionId == null || s.Id != exceptSessionId))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now).SetProperty(x => x.RevokedReason, reason), ct);
    }

    private async Task RevokeSessionAsync(UserSession session, string reason, CancellationToken ct)
    {
        session.RevokedAt = time.GetUtcNow();
        session.RevokedReason = reason;
        await db.SaveChangesAsync(ct);
    }

    private async Task<AuthResponse> IssueAsync(AppUser user, UserSession session, DateTimeOffset now, CancellationToken ct)
    {
        await admins.EnsureAdminRoleAsync(user);
        var roles = await users.GetRolesAsync(user);

        var refreshToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var refreshExpires = now.AddDays(_jwt.RefreshTokenDays);
        db.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.CreateVersion7(),
            SessionId = session.Id,
            TokenHash = Hash(refreshToken),
            CreatedAt = now,
            ExpiresAt = refreshExpires,
        });
        session.LastUsedAt = now;
        session.ExpiresAt = refreshExpires;
        await db.SaveChangesAsync(ct);

        var accessExpires = now.AddMinutes(_jwt.AccessTokenMinutes);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Sid, session.Id.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
        };
        if (user.Email is not null) claims.Add(new(JwtRegisteredClaimNames.Email, user.Email));
        claims.AddRange(roles.Select(r => new Claim(RoleClaim, r)));

        var accessToken = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = _jwt.Issuer,
            Audience = _jwt.Audience,
            Subject = new ClaimsIdentity(claims),
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = accessExpires.UtcDateTime,
            SigningCredentials = new SigningCredentials(CreateSigningKey(_jwt), SecurityAlgorithms.HmacSha256),
        });

        return new AuthResponse(accessToken, accessExpires, refreshToken, refreshExpires, await profiles.CreateAsync(user));
    }

    private static string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
