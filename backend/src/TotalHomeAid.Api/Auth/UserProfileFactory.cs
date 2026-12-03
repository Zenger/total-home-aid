using Microsoft.AspNetCore.Identity;
using TotalHomeAid.Api.Contracts;
using TotalHomeAid.Api.Data;

namespace TotalHomeAid.Api.Auth;

public sealed class UserProfileFactory(UserManager<AppUser> users)
{
    public async Task<UserProfileResponse> CreateAsync(AppUser user)
    {
        var roles = await users.GetRolesAsync(user);
        var logins = await users.GetLoginsAsync(user);
        return new UserProfileResponse(
            user.Id, user.Email, user.EmailConfirmed, user.FirstName, user.LastName,
            user.PhoneNumber, user.PhoneNumberConfirmed, user.AccountType,
            roles.Order().ToList(), user.TwoFactorEnabled, user.PasswordHash is not null,
            logins.Select(l => l.LoginProvider).Order().ToList(), user.CreatedAt);
    }
}
