using System.ComponentModel.DataAnnotations;
using TotalHomeAid.Api.Data;

namespace TotalHomeAid.Api.Contracts;

public sealed class AdminUserQuery
{
    [Range(1, int.MaxValue)] public int Page { get; init; } = 1;
    [Range(1, 100)] public int PageSize { get; init; } = 20;
    [MaxLength(200)] public string? Search { get; init; }
    public string? Role { get; init; }
    public bool? Disabled { get; init; }
    public bool IncludeDeleted { get; init; }
}

public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

public sealed record AdminUserSummary(
    Guid Id,
    string? Email,
    bool EmailConfirmed,
    string FirstName,
    string LastName,
    string? Phone,
    AccountType AccountType,
    IReadOnlyList<string> Roles,
    bool LockedOut,
    DateTimeOffset? DisabledAt,
    DateTimeOffset? DeletedAt,
    DateTimeOffset CreatedAt);

public sealed record AdminUserResponse(
    UserProfileResponse Profile,
    DateTimeOffset? TermsAcceptedAt,
    DateTimeOffset? LastLoginAt,
    DateTimeOffset? LockoutEnd,
    int AccessFailedCount,
    DateTimeOffset? DisabledAt,
    string? DisabledReason,
    Guid? DisabledById,
    DateTimeOffset? DeletedAt,
    int ActiveSessions);

public sealed record DisableUserRequest([Required, MaxLength(500)] string Reason);

public sealed record UpdateRolesRequest([Required, MinLength(1)] IReadOnlyList<string> Roles);
