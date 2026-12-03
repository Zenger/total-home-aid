namespace TotalHomeAid.Api.Infrastructure;

public static class Roles
{
    public const string Customer = "Customer";
    public const string Contractor = "Contractor";
    public const string Admin = "Admin";

    public static readonly string[] All = [Customer, Contractor, Admin];
}

public static class RateLimitPolicies
{
    public const string Auth = "auth";
}
