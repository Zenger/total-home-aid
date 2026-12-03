namespace TotalHomeAid.Api.Auth.External;

/// <summary>A user identity proven by a third-party sign-in token.</summary>
public sealed record ExternalIdentity(
    string Provider,
    string ProviderKey,
    string? Email,
    bool EmailVerified,
    string? FirstName,
    string? LastName);

public interface IExternalAuthProvider
{
    /// <summary>Canonical name, also stored as the Identity login provider (e.g. "Google").</summary>
    string Name { get; }
    bool IsConfigured { get; }
    /// <summary>Returns null when the token is invalid, expired or issued for another app.</summary>
    Task<ExternalIdentity?> ValidateAsync(string token, CancellationToken ct);
}

public sealed class ExternalAuthProviders(IEnumerable<IExternalAuthProvider> providers)
{
    /// <summary>Finds a configured provider by name, case-insensitively.</summary>
    public IExternalAuthProvider? Find(string name) =>
        providers.FirstOrDefault(p => p.IsConfigured && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
}
