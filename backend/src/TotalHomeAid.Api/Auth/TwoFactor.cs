using Microsoft.AspNetCore.Identity;
using TotalHomeAid.Api.Data;

namespace TotalHomeAid.Api.Auth;

public static class TwoFactor
{
    public const int RecoveryCodeCount = 10;
    public const string Issuer = "TotalHomeAid";

    /// <summary>Checks an authenticator code, or redeems a one-time recovery code.</summary>
    public static async Task<bool> VerifyAsync(UserManager<AppUser> users, AppUser user, string? code, string? recoveryCode)
    {
        if (!string.IsNullOrWhiteSpace(code))
        {
            var cleaned = code.Replace(" ", "").Replace("-", "");
            return await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, cleaned);
        }
        if (!string.IsNullOrWhiteSpace(recoveryCode))
        {
            return (await users.RedeemTwoFactorRecoveryCodeAsync(user, recoveryCode.Trim())).Succeeded;
        }
        return false;
    }
}
