using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TotalHomeAid.Api.Auth;
using TotalHomeAid.Api.Contracts;
using TotalHomeAid.Api.Data;
using TotalHomeAid.Api.Infrastructure;

namespace TotalHomeAid.Api.Controllers;

[Authorize(Roles = Roles.Admin)]
[Route("admin/users")]
public sealed class AdminUsersController(
    UserManager<AppUser> userManager,
    AppDbContext db,
    TokenService tokens,
    UserProfileFactory profiles,
    TimeProvider time) : ApiControllerBase(userManager)
{
    [HttpGet]
    [ProducesResponseType<PagedResponse<AdminUserSummary>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] AdminUserQuery query, CancellationToken ct)
    {
        var users = db.Users.AsNoTracking();
        if (!query.IncludeDeleted) users = users.Where(u => u.DeletedAt == null);
        if (query.Disabled is { } disabled) users = users.Where(u => (u.DisabledAt != null) == disabled);
        if (!string.IsNullOrWhiteSpace(query.Role))
        {
            var role = query.Role.Trim().ToUpperInvariant();
            users = users.Where(u => db.UserRoles.Any(ur => ur.UserId == u.Id
                && db.Roles.Any(r => r.Id == ur.RoleId && r.NormalizedName == role)));
        }
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = "%" + query.Search.Trim().Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";
            users = users.Where(u =>
                EF.Functions.ILike(u.FirstName + " " + u.LastName, pattern)
                || EF.Functions.ILike(u.Email!, pattern)
                || (u.PhoneNumber != null && EF.Functions.ILike(u.PhoneNumber, pattern)));
        }

        var total = await users.CountAsync(ct);
        var page = await users
            .OrderByDescending(u => u.CreatedAt).ThenBy(u => u.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize)
            .ToListAsync(ct);

        var ids = page.Select(u => u.Id).ToList();
        var roleRows = await (
            from ur in db.UserRoles
            join r in db.Roles on ur.RoleId equals r.Id
            where ids.Contains(ur.UserId)
            select new { ur.UserId, r.Name }).ToListAsync(ct);
        var rolesByUser = roleRows.ToLookup(x => x.UserId, x => x.Name!);

        var now = time.GetUtcNow();
        var items = page.Select(u => new AdminUserSummary(
            u.Id, u.Email, u.EmailConfirmed, u.FirstName, u.LastName, u.PhoneNumber, u.AccountType,
            rolesByUser[u.Id].Order().ToList(), u.LockoutEnd > now, u.DisabledAt, u.DeletedAt, u.CreatedAt)).ToList();

        return Ok(new PagedResponse<AdminUserSummary>(items, query.Page, query.PageSize, total));
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType<AdminUserResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var user = await Users.FindByIdAsync(id.ToString());
        return user is null ? UserNotFound() : Ok(await ToResponseAsync(user, ct));
    }

    [HttpPost("{id:guid}/disable")]
    [ProducesResponseType<AdminUserResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Disable(Guid id, DisableUserRequest request, CancellationToken ct)
    {
        if (id == User.GetUserId()) return ApiProblem(StatusCodes.Status409Conflict, "You can't disable your own account");

        var user = await Users.FindByIdAsync(id.ToString());
        if (user is null) return UserNotFound();
        if (user.DeletedAt is not null) return ApiProblem(StatusCodes.Status409Conflict, "Account is deleted");

        user.DisabledAt = time.GetUtcNow();
        user.DisabledReason = request.Reason.Trim();
        user.DisabledById = User.GetUserId();
        await Users.UpdateAsync(user);
        await Users.UpdateSecurityStampAsync(user);
        await tokens.RevokeAllSessionsAsync(user.Id, "Disabled by admin", ct);
        return Ok(await ToResponseAsync(user, ct));
    }

    [HttpPost("{id:guid}/enable")]
    [ProducesResponseType<AdminUserResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Enable(Guid id, CancellationToken ct)
    {
        var user = await Users.FindByIdAsync(id.ToString());
        if (user is null) return UserNotFound();
        if (user.DeletedAt is not null) return ApiProblem(StatusCodes.Status409Conflict, "Account is deleted");

        user.DisabledAt = null;
        user.DisabledReason = null;
        user.DisabledById = null;
        await Users.UpdateAsync(user);
        return Ok(await ToResponseAsync(user, ct));
    }

    [HttpPost("{id:guid}/unlock")]
    [ProducesResponseType<AdminUserResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Unlock(Guid id, CancellationToken ct)
    {
        var user = await Users.FindByIdAsync(id.ToString());
        if (user is null) return UserNotFound();

        await Users.SetLockoutEndDateAsync(user, null);
        await Users.ResetAccessFailedCountAsync(user);
        return Ok(await ToResponseAsync(user, ct));
    }

    [HttpPut("{id:guid}/roles")]
    [ProducesResponseType<AdminUserResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SetRoles(Guid id, UpdateRolesRequest request, CancellationToken ct)
    {
        var requested = new List<string>();
        foreach (var name in request.Roles)
        {
            var role = Roles.All.FirstOrDefault(r => string.Equals(r, name?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (role is null) return FieldError("roles", $"'{name}' isn't a role. Use {string.Join(", ", Roles.All)}.");
            if (!requested.Contains(role)) requested.Add(role);
        }
        if (id == User.GetUserId() && !requested.Contains(Roles.Admin))
        {
            return ApiProblem(StatusCodes.Status409Conflict, "You can't remove your own Admin role");
        }

        var user = await Users.FindByIdAsync(id.ToString());
        if (user is null) return UserNotFound();
        if (user.DeletedAt is not null) return ApiProblem(StatusCodes.Status409Conflict, "Account is deleted");

        var current = await Users.GetRolesAsync(user);
        var removed = await Users.RemoveFromRolesAsync(user, current.Except(requested));
        if (!removed.Succeeded) return IdentityFailure(removed);
        var added = await Users.AddToRolesAsync(user, requested.Except(current));
        if (!added.Succeeded) return IdentityFailure(added);
        return Ok(await ToResponseAsync(user, ct));
    }

    private async Task<AdminUserResponse> ToResponseAsync(AppUser user, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var activeSessions = await db.UserSessions.CountAsync(
            s => s.UserId == user.Id && s.RevokedAt == null && s.ExpiresAt > now, ct);
        return new AdminUserResponse(
            await profiles.CreateAsync(user), user.TermsAcceptedAt, user.LastLoginAt, user.LockoutEnd,
            user.AccessFailedCount, user.DisabledAt, user.DisabledReason, user.DisabledById, user.DeletedAt, activeSessions);
    }

    private ObjectResult UserNotFound() => ApiProblem(StatusCodes.Status404NotFound, "User not found");
}
