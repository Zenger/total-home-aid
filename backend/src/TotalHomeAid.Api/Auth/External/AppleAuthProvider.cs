using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using TotalHomeAid.Api.Options;

namespace TotalHomeAid.Api.Auth.External;

/// <summary>
/// Verifies a Sign in with Apple identity token against Apple's published keys.
/// Apple only sends the user's name to the app on first sign-in, so the app passes it in the request.
/// </summary>
public sealed class AppleAuthProvider(IOptions<ExternalAuthOptions> options, ILogger<AppleAuthProvider> logger) : IExternalAuthProvider
{
    private const string AppleIssuer = "https://appleid.apple.com";

    private static readonly ConfigurationManager<OpenIdConnectConfiguration> AppleConfig = new(
        $"{AppleIssuer}/.well-known/openid-configuration",
        new OpenIdConnectConfigurationRetriever(),
        new HttpDocumentRetriever { RequireHttps = true });

    private string[] ClientIds => options.Value.Apple.ClientIds.Where(id => !string.IsNullOrWhiteSpace(id)).ToArray();

    public string Name => "Apple";
    public bool IsConfigured => ClientIds.Length > 0;

    public async Task<ExternalIdentity?> ValidateAsync(string token, CancellationToken ct)
    {
        var config = await AppleConfig.GetConfigurationAsync(ct);
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = AppleIssuer,
            ValidAudiences = ClientIds,
            IssuerSigningKeys = config.SigningKeys,
        });
        if (!result.IsValid)
        {
            logger.LogInformation("Rejected Apple token: {Reason}", result.Exception?.Message);
            return null;
        }

        var claims = result.Claims;
        var subject = claims.TryGetValue("sub", out var sub) ? sub?.ToString() : null;
        if (string.IsNullOrEmpty(subject)) return null;

        var email = claims.TryGetValue("email", out var e) ? e?.ToString() : null;
        // Apple sends email_verified as either a boolean or the string "true".
        var verified = claims.TryGetValue("email_verified", out var v)
            && string.Equals(v?.ToString(), "true", StringComparison.OrdinalIgnoreCase);
        return new ExternalIdentity(Name, subject, email, verified, null, null);
    }
}
