using System.ComponentModel.DataAnnotations;
using TotalHomeAid.Api.Data;

namespace TotalHomeAid.Api.Contracts;

public sealed record RegisterRequest(
    [Required, EmailAddress, MaxLength(256)] string Email,
    [Required] string Password,
    [Required, MaxLength(100)] string FirstName,
    [Required, MaxLength(100)] string LastName,
    [Phone, MaxLength(32)] string? Phone,
    [Required] AccountType? AccountType,
    [Range(typeof(bool), "true", "true", ErrorMessage = "You must accept the terms.")] bool TermsAccepted,
    [MaxLength(100)] string? DeviceName);

public sealed record LoginRequest(
    [Required, EmailAddress] string Email,
    [Required] string Password,
    [MaxLength(100)] string? DeviceName,
    string? TwoFactorCode,
    string? RecoveryCode);

public sealed record ExternalLoginRequest(
    [Required] string Token,
    AccountType? AccountType,
    bool? TermsAccepted,
    [MaxLength(100)] string? FirstName,
    [MaxLength(100)] string? LastName,
    [MaxLength(100)] string? DeviceName,
    string? TwoFactorCode,
    string? RecoveryCode);

public sealed record RefreshRequest([Required] string RefreshToken);

public sealed record LogoutRequest([Required] string RefreshToken);

public sealed record ConfirmEmailRequest([Required] Guid UserId, [Required] string Token);

public sealed record ForgotPasswordRequest([Required, EmailAddress] string Email);

public sealed record ResetPasswordRequest(
    [Required] Guid UserId,
    [Required] string Token,
    [Required] string NewPassword);

public sealed record AuthResponse(
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt,
    UserProfileResponse User);

public sealed record TwoFactorRequiredResponse(bool RequiresTwoFactor = true);
