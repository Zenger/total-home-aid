using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using TotalHomeAid.Api.Data;
using TotalHomeAid.Api.Infrastructure;
using TotalHomeAid.Api.Options;

namespace TotalHomeAid.Api.Auth;

/// <summary>
/// Grants the Admin role to accounts whose email is listed in <c>Database:AdminEmails</c>.
/// Only confirmed emails qualify, so nobody can claim admin by registering an admin's address first.
/// </summary>
public sealed class AdminBootstrapper(
    UserManager<AppUser> users,
    RoleManager<IdentityRole<Guid>> roles,
    IOptions<DatabaseOptions> options,
    ILogger<AdminBootstrapper> logger)
{
    public async Task SeedAsync()
    {
        foreach (var role in Roles.All)
        {
            if (!await roles.RoleExistsAsync(role))
            {
                await roles.CreateAsync(new IdentityRole<Guid>(role) { Id = Guid.CreateVersion7() });
            }
        }

        foreach (var email in options.Value.AdminEmails.Where(e => !string.IsNullOrWhiteSpace(e)))
        {
            if (await users.FindByEmailAsync(email.Trim()) is { } user)
            {
                await EnsureAdminRoleAsync(user);
            }
        }
    }

    public async Task EnsureAdminRoleAsync(AppUser user)
    {
        if (!IsConfiguredAdmin(user) || await users.IsInRoleAsync(user, Roles.Admin)) return;

        await users.AddToRoleAsync(user, Roles.Admin);
        logger.LogInformation("Granted Admin role to configured admin {UserId}", user.Id);
    }

    private bool IsConfiguredAdmin(AppUser user) =>
        user is { EmailConfirmed: true, DeletedAt: null, Email: not null }
        && options.Value.AdminEmails.Any(e => string.Equals(e.Trim(), user.Email, StringComparison.OrdinalIgnoreCase));
}
