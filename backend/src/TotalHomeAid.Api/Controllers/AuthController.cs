using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using TotalHomeAid.Api.Auth;
using TotalHomeAid.Api.Auth.External;
using TotalHomeAid.Api.Contracts;
using TotalHomeAid.Api.Data;
using TotalHomeAid.Api.Email;
using TotalHomeAid.Api.Infrastructure;

namespace TotalHomeAid.Api.Controllers;

[Route("auth")]
[EnableRateLimiting(RateLimitPolicies.Auth)]
public sealed class AuthController(
    UserManager<AppUser> userManager,
    TokenService tokens,
    AccountEmails emails,
    ExternalAuthProviders externalProviders,
    TimeProvider time,
    ILogger<AuthController> logger) : ApiControllerBase(userManager)
{
    // Hashing a dummy password when the email is unknown keeps response times the same,
    // so timing can't reveal which emails have accounts.
    private static string? _dummyHash;

    [HttpPost("register")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Register(RegisterRequest request, CancellationToken ct)
    {
        if (await Users.FindByEmailAsync(request.Email) is not null)
        {
            return ApiProblem(StatusCodes.Status409Conflict, "Email already in use", "An account with this email already exists.");
        }

        var now = time.GetUtcNow();
        var user = new AppUser
        {
            Id = Guid.CreateVersion7(),
            UserName = request.Email.Trim(),
            Email = request.Email.Trim(),
            FirstName = request.FirstName.Trim(),
            LastName = request.LastName.Trim(),
            PhoneNumber = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim(),
            AccountType = request.AccountType!.Value,
            CreatedAt = now,
            TermsAcceptedAt = now,
        };

        var result = await Users.CreateAsync(user, request.Password);
        if (!result.Succeeded) return IdentityFailure(result);

        await Users.AddToRoleAsync(user, user.AccountType.ToString());
        await emails.SendConfirmationAsync(user, await Users.GenerateEmailConfirmationTokenAsync(user), ct);

        var response = await tokens.StartSessionAsync(user, DeviceName(request.DeviceName), ct);
        return Created("/users/me", response);
    }

    [HttpPost("login")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<TwoFactorRequiredResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken ct)
    {
        var user = await Users.FindByEmailAsync(request.Email);
        if (user is null || user.DeletedAt is not null)
        {
            _dummyHash ??= Users.PasswordHasher.HashPassword(new AppUser(), Guid.NewGuid().ToString());
            Users.PasswordHasher.VerifyHashedPassword(new AppUser(), _dummyHash, request.Password);
            return InvalidCredentials();
        }

        if (await Users.IsLockedOutAsync(user)) return LockedOut(user);
        if (!await Users.CheckPasswordAsync(user, request.Password)) return await FailedAttemptAsync(user, InvalidCredentials());
        if (user.DisabledAt is not null) return AccountDisabled();

        if (await CheckTwoFactorAsync(user, request.TwoFactorCode, request.RecoveryCode) is { } twoFactorResult)
        {
            return twoFactorResult;
        }

        await Users.ResetAccessFailedCountAsync(user);
        return Ok(await tokens.StartSessionAsync(user, DeviceName(request.DeviceName), ct));
    }

    [HttpPost("external/{provider}")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> External(string provider, ExternalLoginRequest request, CancellationToken ct)
    {
        var externalProvider = externalProviders.Find(provider);
        if (externalProvider is null)
        {
            return ApiProblem(StatusCodes.Status404NotFound, "Sign-in provider not available", $"'{provider}' sign-in isn't configured.");
        }

        var identity = await externalProvider.ValidateAsync(request.Token, ct);
        if (identity is null)
        {
            return ApiProblem(StatusCodes.Status401Unauthorized, "Invalid sign-in token", $"The {externalProvider.Name} token could not be verified.");
        }

        var created = false;
        var user = await Users.FindByLoginAsync(identity.Provider, identity.ProviderKey);
        if (user is null)
        {
            var existing = identity.Email is null ? null : await Users.FindByEmailAsync(identity.Email);
            if (existing is not null)
            {
                if (!identity.EmailVerified)
                {
                    return ApiProblem(StatusCodes.Status409Conflict, "Account already exists",
                        "An account with this email already exists. Sign in with your password instead.");
                }

                var linkResult = await LinkToExistingAccountAsync(existing, identity, ct);
                if (linkResult is not null) return linkResult;
                user = existing;
            }
            else
            {
                if (identity.Email is null) ModelState.AddModelError("token", $"{externalProvider.Name} didn't share an email address.");
                if (request.AccountType is null) ModelState.AddModelError("accountType", "Choose Customer or Contractor.");
                if (request.TermsAccepted != true) ModelState.AddModelError("termsAccepted", "You must accept the terms.");
                if (!ModelState.IsValid) return ValidationProblem();

                var now = time.GetUtcNow();
                user = new AppUser
                {
                    Id = Guid.CreateVersion7(),
                    UserName = identity.Email,
                    Email = identity.Email,
                    EmailConfirmed = identity.EmailVerified,
                    FirstName = (request.FirstName ?? identity.FirstName ?? "").Trim(),
                    LastName = (request.LastName ?? identity.LastName ?? "").Trim(),
                    AccountType = request.AccountType!.Value,
                    CreatedAt = now,
                    TermsAcceptedAt = now,
                };
                var createResult = await Users.CreateAsync(user);
                if (!createResult.Succeeded) return IdentityFailure(createResult);
                await Users.AddLoginAsync(user, new UserLoginInfo(identity.Provider, identity.ProviderKey, identity.Provider));
                await Users.AddToRoleAsync(user, user.AccountType.ToString());
                if (!user.EmailConfirmed)
                {
                    await emails.SendConfirmationAsync(user, await Users.GenerateEmailConfirmationTokenAsync(user), ct);
                }
                created = true;
            }
        }

        if (user.DeletedAt is not null) return InvalidCredentials();
        if (user.DisabledAt is not null) return AccountDisabled();
        if (await Users.IsLockedOutAsync(user)) return LockedOut(user);
        if (await CheckTwoFactorAsync(user, request.TwoFactorCode, request.RecoveryCode) is { } twoFactorResult)
        {
            return twoFactorResult;
        }

        await Users.ResetAccessFailedCountAsync(user);
        var response = await tokens.StartSessionAsync(user, DeviceName(request.DeviceName), ct);
        return created ? Created("/users/me", response) : Ok(response);
    }

    [HttpPost("refresh")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Refresh(RefreshRequest request, CancellationToken ct)
    {
        var (outcome, response) = await tokens.RefreshAsync(request.RefreshToken, ct);
        return outcome switch
        {
            RefreshOutcome.Success => Ok(response),
            RefreshOutcome.Disabled => AccountDisabled(),
            _ => ApiProblem(StatusCodes.Status401Unauthorized, "Invalid refresh token", "Sign in again."),
        };
    }

    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(LogoutRequest request, CancellationToken ct)
    {
        await tokens.RevokeByRefreshTokenAsync(request.RefreshToken, ct);
        return NoContent();
    }

    [HttpPost("confirm-email")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ConfirmEmail(ConfirmEmailRequest request)
    {
        var user = await Users.FindByIdAsync(request.UserId.ToString());
        if (user is null || user.DeletedAt is not null) return InvalidLink();
        if (user.EmailConfirmed) return NoContent();

        var token = AccountEmails.DecodeToken(request.Token);
        if (token is null || !(await Users.ConfirmEmailAsync(user, token)).Succeeded) return InvalidLink();
        return NoContent();
    }

    [Authorize]
    [HttpPost("resend-confirmation")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> ResendConfirmation(CancellationToken ct)
    {
        var user = await CurrentUserAsync();
        if (user is null) return Unauthorized();
        if (user.EmailConfirmed) return ApiProblem(StatusCodes.Status409Conflict, "Email already confirmed");

        await emails.SendConfirmationAsync(user, await Users.GenerateEmailConfirmationTokenAsync(user), ct);
        return Accepted();
    }

    [HttpPost("forgot-password")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordRequest request, CancellationToken ct)
    {
        var user = await Users.FindByEmailAsync(request.Email);
        if (user is { DeletedAt: null })
        {
            await emails.SendPasswordResetAsync(user, await Users.GeneratePasswordResetTokenAsync(user), ct);
        }
        else
        {
            logger.LogInformation("Password reset requested for an unknown email");
        }
        return Accepted();
    }

    [HttpPost("reset-password")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request, CancellationToken ct)
    {
        var user = await Users.FindByIdAsync(request.UserId.ToString());
        var token = AccountEmails.DecodeToken(request.Token);
        if (user is null || user.DeletedAt is not null || token is null) return InvalidLink();

        var result = await Users.ResetPasswordAsync(user, token, request.NewPassword);
        if (!result.Succeeded)
        {
            return result.Errors.Any(e => e.Code == "InvalidToken") ? InvalidLink() : IdentityFailure(result, "newPassword");
        }

        // The link was delivered to the inbox, which proves ownership of the email.
        if (!user.EmailConfirmed)
        {
            user.EmailConfirmed = true;
            await Users.UpdateAsync(user);
        }
        await Users.SetLockoutEndDateAsync(user, null);
        await Users.ResetAccessFailedCountAsync(user);
        await tokens.RevokeAllSessionsAsync(user.Id, "Password reset", ct);
        return NoContent();
    }

    /// <summary>
    /// Links a provider whose verified email matches an existing account. If that account never
    /// confirmed its email, its password is removed: whoever set it never proved they own the address.
    /// </summary>
    private async Task<IActionResult?> LinkToExistingAccountAsync(AppUser user, ExternalIdentity identity, CancellationToken ct)
    {
        if (!user.EmailConfirmed)
        {
            if (user.PasswordHash is not null) await Users.RemovePasswordAsync(user);
            user.EmailConfirmed = true;
            await Users.UpdateAsync(user);
            await tokens.RevokeAllSessionsAsync(user.Id, "Unverified account claimed by email owner", ct);
            logger.LogWarning("Removed password from unconfirmed account {UserId} on {Provider} link", user.Id, identity.Provider);
        }

        var result = await Users.AddLoginAsync(user, new UserLoginInfo(identity.Provider, identity.ProviderKey, identity.Provider));
        return result.Succeeded ? null : IdentityFailure(result);
    }

    /// <summary>Returns null when sign-in may continue, otherwise the response to send.</summary>
    private async Task<IActionResult?> CheckTwoFactorAsync(AppUser user, string? code, string? recoveryCode)
    {
        if (!user.TwoFactorEnabled) return null;
        if (string.IsNullOrWhiteSpace(code) && string.IsNullOrWhiteSpace(recoveryCode))
        {
            return Ok(new TwoFactorRequiredResponse());
        }
        if (await TwoFactor.VerifyAsync(Users, user, code, recoveryCode)) return null;

        return await FailedAttemptAsync(user,
            ApiProblem(StatusCodes.Status401Unauthorized, "Invalid two-factor code"));
    }

    private async Task<IActionResult> FailedAttemptAsync(AppUser user, IActionResult failure)
    {
        await Users.AccessFailedAsync(user);
        return await Users.IsLockedOutAsync(user) ? LockedOut(user) : failure;
    }

    private string? DeviceName(string? fromRequest)
    {
        var name = string.IsNullOrWhiteSpace(fromRequest) ? Request.Headers.UserAgent.ToString() : fromRequest.Trim();
        return string.IsNullOrWhiteSpace(name) ? null : name[..Math.Min(name.Length, 100)];
    }

    private ObjectResult InvalidCredentials() =>
        ApiProblem(StatusCodes.Status401Unauthorized, "Invalid email or password");

    private ObjectResult InvalidLink() =>
        ApiProblem(StatusCodes.Status400BadRequest, "Invalid or expired link", "Request a new link and try again.");
}
