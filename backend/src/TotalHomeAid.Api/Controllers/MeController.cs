using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using TotalHomeAid.Api.Auth;
using TotalHomeAid.Api.Contracts;
using TotalHomeAid.Api.Data;
using TotalHomeAid.Api.Infrastructure;

namespace TotalHomeAid.Api.Controllers;

[Authorize]
[Route("users/me")]
public sealed class MeController(
    UserManager<AppUser> userManager,
    AppDbContext db,
    TokenService tokens,
    UserProfileFactory profiles,
    TimeProvider time) : ApiControllerBase(userManager)
{
    [HttpGet]
    [ProducesResponseType<UserProfileResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get()
    {
        var user = await CurrentUserAsync();
        return user is null ? Unauthorized() : Ok(await profiles.CreateAsync(user));
    }

    [HttpPatch]
    [ProducesResponseType<UserProfileResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(UpdateProfileRequest request)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();

        if (request.FirstName is not null && string.IsNullOrWhiteSpace(request.FirstName)) ModelState.AddModelError("firstName", "First name can't be empty.");
        if (request.LastName is not null && string.IsNullOrWhiteSpace(request.LastName)) ModelState.AddModelError("lastName", "Last name can't be empty.");
        if (!ModelState.IsValid) return ValidationProblem();

        if (request.FirstName is not null) user.FirstName = request.FirstName.Trim();
        if (request.LastName is not null) user.LastName = request.LastName.Trim();
        if (request.Phone is not null)
        {
            // An empty string clears the phone number.
            var phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim();
            if (phone != user.PhoneNumber)
            {
                user.PhoneNumber = phone;
                user.PhoneNumberConfirmed = false;
            }
        }

        var result = await Users.UpdateAsync(user);
        return result.Succeeded ? Ok(await profiles.CreateAsync(user)) : IdentityFailure(result);
    }

    [HttpPost("password")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken ct)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();

        IdentityResult result;
        if (await Users.HasPasswordAsync(user))
        {
            if (string.IsNullOrEmpty(request.CurrentPassword)) return FieldError("currentPassword", "Enter your current password.");
            result = await Users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        }
        else
        {
            result = await Users.AddPasswordAsync(user, request.NewPassword);
        }
        if (!result.Succeeded) return IdentityFailure(result, "newPassword");

        var sessionId = User.GetSessionId()!.Value;
        await tokens.RevokeAllSessionsAsync(user.Id, "Password changed", ct, exceptSessionId: sessionId);
        var response = await tokens.ReissueAsync(user, sessionId, ct);
        return response is null ? Unauthorized() : Ok(response);
    }

    [HttpPost("2fa/setup")]
    [ProducesResponseType<TwoFactorSetupResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SetupTwoFactor()
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        if (user.TwoFactorEnabled)
        {
            return ApiProblem(StatusCodes.Status409Conflict, "Two-factor authentication is already on", "Disable it first to set up a new authenticator.");
        }

        await Users.ResetAuthenticatorKeyAsync(user);
        var key = (await Users.GetAuthenticatorKeyAsync(user))!;
        var label = Uri.EscapeDataString($"{TwoFactor.Issuer}:{user.Email}");
        var uri = $"otpauth://totp/{label}?secret={key}&issuer={Uri.EscapeDataString(TwoFactor.Issuer)}&digits=6";
        return Ok(new TwoFactorSetupResponse(FormatKey(key), uri));
    }

    [HttpPost("2fa/enable")]
    [ProducesResponseType<RecoveryCodesResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> EnableTwoFactor(TwoFactorCodeRequest request)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        if (user.TwoFactorEnabled) return ApiProblem(StatusCodes.Status409Conflict, "Two-factor authentication is already on");
        if (await Users.GetAuthenticatorKeyAsync(user) is null)
        {
            return ApiProblem(StatusCodes.Status400BadRequest, "Set up an authenticator first", "Call /users/me/2fa/setup first.");
        }

        if (await VerifyCodeAsync(user, request.Code, null) is { } failure) return failure;

        await Users.SetTwoFactorEnabledAsync(user, true);
        var codes = await Users.GenerateNewTwoFactorRecoveryCodesAsync(user, TwoFactor.RecoveryCodeCount);
        return Ok(new RecoveryCodesResponse(codes!.ToList()));
    }

    [HttpPost("2fa/disable")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DisableTwoFactor(TwoFactorDisableRequest request)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        if (!user.TwoFactorEnabled) return ApiProblem(StatusCodes.Status409Conflict, "Two-factor authentication is already off");
        if (string.IsNullOrWhiteSpace(request.Code) && string.IsNullOrWhiteSpace(request.RecoveryCode))
        {
            return FieldError("code", "Enter a code from your authenticator app or a recovery code.");
        }

        if (await VerifyCodeAsync(user, request.Code, request.RecoveryCode) is { } failure) return failure;

        await Users.SetTwoFactorEnabledAsync(user, false);
        await Users.RemoveAuthenticationTokenAsync(user, "[AspNetUserStore]", "AuthenticatorKey");
        await Users.RemoveAuthenticationTokenAsync(user, "[AspNetUserStore]", "RecoveryCodes");
        return NoContent();
    }

    [HttpPost("2fa/recovery-codes")]
    [ProducesResponseType<RecoveryCodesResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> RegenerateRecoveryCodes(TwoFactorCodeRequest request)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        if (!user.TwoFactorEnabled) return ApiProblem(StatusCodes.Status409Conflict, "Two-factor authentication is off");

        if (await VerifyCodeAsync(user, request.Code, null) is { } failure) return failure;

        var codes = await Users.GenerateNewTwoFactorRecoveryCodesAsync(user, TwoFactor.RecoveryCodeCount);
        return Ok(new RecoveryCodesResponse(codes!.ToList()));
    }

    [HttpDelete("logins/{provider}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RemoveLogin(string provider)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();

        var logins = await Users.GetLoginsAsync(user);
        var login = logins.FirstOrDefault(l => string.Equals(l.LoginProvider, provider, StringComparison.OrdinalIgnoreCase));
        if (login is null) return ApiProblem(StatusCodes.Status404NotFound, "Login not linked", $"{provider} isn't linked to this account.");
        if (logins.Count == 1 && !await Users.HasPasswordAsync(user))
        {
            return ApiProblem(StatusCodes.Status409Conflict, "Can't remove your only sign-in method", "Set a password first.");
        }

        var result = await Users.RemoveLoginAsync(user, login.LoginProvider, login.ProviderKey);
        return result.Succeeded ? NoContent() : IdentityFailure(result);
    }

    [HttpGet("sessions")]
    [ProducesResponseType<List<SessionResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Sessions(CancellationToken ct)
    {
        var userId = User.GetUserId();
        var current = User.GetSessionId();
        var now = time.GetUtcNow();
        var sessions = await db.UserSessions.AsNoTracking()
            .Where(s => s.UserId == userId && s.RevokedAt == null && s.ExpiresAt > now)
            .OrderByDescending(s => s.LastUsedAt)
            .Select(s => new SessionResponse(s.Id, s.DeviceName, s.CreatedAt, s.LastUsedAt, s.Id == current))
            .ToListAsync(ct);
        return Ok(sessions);
    }

    [HttpDelete("sessions/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RevokeSession(Guid id, CancellationToken ct) =>
        await tokens.RevokeSessionAsync(User.GetUserId(), id, "Signed out from another device", ct)
            ? NoContent()
            : ApiProblem(StatusCodes.Status404NotFound, "Session not found");

    [HttpDelete]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] DeleteAccountRequest? request, CancellationToken ct)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();

        if (await Users.HasPasswordAsync(user)
            && (string.IsNullOrEmpty(request?.Password) || !await Users.CheckPasswordAsync(user, request.Password)))
        {
            return FieldError("password", "Enter your current password to delete your account.");
        }

        foreach (var login in await Users.GetLoginsAsync(user))
        {
            await Users.RemoveLoginAsync(user, login.LoginProvider, login.ProviderKey);
        }
        await Users.RemoveFromRolesAsync(user, await Users.GetRolesAsync(user));
        await db.UserTokens.Where(t => t.UserId == user.Id).ExecuteDeleteAsync(ct); // authenticator key + recovery codes

        // Wipe personal details but keep the row so related records stay intact.
        user.Email = $"deleted-{user.Id}@deleted.invalid";
        user.UserName = $"deleted-{user.Id}";
        user.EmailConfirmed = false;
        user.FirstName = "";
        user.LastName = "";
        user.PhoneNumber = null;
        user.PhoneNumberConfirmed = false;
        user.PasswordHash = null;
        user.TwoFactorEnabled = false;
        user.DeletedAt = time.GetUtcNow();
        await Users.UpdateAsync(user);
        await Users.UpdateSecurityStampAsync(user);
        await tokens.RevokeAllSessionsAsync(user.Id, "Account deleted", ct);
        return NoContent();
    }

    /// <summary>Checks a 2FA code; wrong codes count towards lockout. Returns null on success.</summary>
    private async Task<IActionResult?> VerifyCodeAsync(AppUser user, string? code, string? recoveryCode)
    {
        if (await Users.IsLockedOutAsync(user)) return LockedOut(user);
        if (await TwoFactor.VerifyAsync(Users, user, code, recoveryCode))
        {
            await Users.ResetAccessFailedCountAsync(user);
            return null;
        }

        await Users.AccessFailedAsync(user);
        if (await Users.IsLockedOutAsync(user)) return LockedOut(user);
        return FieldError(string.IsNullOrWhiteSpace(code) ? "recoveryCode" : "code", "That code isn't valid.");
    }

    private static string FormatKey(string key) =>
        string.Join(' ', key.ToLowerInvariant().Chunk(4).Select(c => new string(c)));
}
