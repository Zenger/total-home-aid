using System.ComponentModel.DataAnnotations;
using TotalHomeAid.Api.Data;

namespace TotalHomeAid.Api.Contracts;

public sealed record UserProfileResponse(
    Guid Id,
    string? Email,
    bool EmailConfirmed,
    string FirstName,
    string LastName,
    string? Phone,
    bool PhoneConfirmed,
    AccountType AccountType,
    IReadOnlyList<string> Roles,
    bool TwoFactorEnabled,
    bool HasPassword,
    IReadOnlyList<string> Logins,
    DateTimeOffset CreatedAt);

public sealed record UpdateProfileRequest(
    [MaxLength(100)] string? FirstName,
    [MaxLength(100)] string? LastName,
    [Phone, MaxLength(32)] string? Phone);

public sealed record ChangePasswordRequest(string? CurrentPassword, [Required] string NewPassword);

public sealed record TwoFactorSetupResponse(string SharedKey, string AuthenticatorUri);

public sealed record TwoFactorCodeRequest([Required] string Code);

public sealed record TwoFactorDisableRequest(string? Code, string? RecoveryCode);

public sealed record RecoveryCodesResponse(IReadOnlyList<string> RecoveryCodes);

public sealed record SessionResponse(Guid Id, string? DeviceName, DateTimeOffset CreatedAt, DateTimeOffset LastUsedAt, bool Current);

public sealed record DeleteAccountRequest(string? Password);
