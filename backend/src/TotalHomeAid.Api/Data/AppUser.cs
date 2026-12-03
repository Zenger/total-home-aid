using Microsoft.AspNetCore.Identity;

namespace TotalHomeAid.Api.Data;

public enum AccountType
{
    Customer,
    Contractor,
}

public sealed class AppUser : IdentityUser<Guid>
{
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public AccountType AccountType { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? TermsAcceptedAt { get; set; }
    public DateTimeOffset? LastLoginAt { get; set; }

    public DateTimeOffset? DisabledAt { get; set; }
    public string? DisabledReason { get; set; }
    public Guid? DisabledById { get; set; }

    /// <summary>Set when the user deletes their account. Personal details are wiped at the same time.</summary>
    public DateTimeOffset? DeletedAt { get; set; }

    public bool IsActive => DisabledAt is null && DeletedAt is null;
}
