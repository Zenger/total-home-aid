using Google.Apis.Auth;
using Microsoft.Extensions.Options;
using TotalHomeAid.Api.Options;

namespace TotalHomeAid.Api.Auth.External;

/// <summary>Verifies a Google ID token (from Google Sign-In on iOS/Android).</summary>
public sealed class GoogleAuthProvider(IOptions<ExternalAuthOptions> options, ILogger<GoogleAuthProvider> logger) : IExternalAuthProvider
{
    private string[] ClientIds => options.Value.Google.ClientIds.Where(id => !string.IsNullOrWhiteSpace(id)).ToArray();

    public string Name => "Google";
    public bool IsConfigured => ClientIds.Length > 0;

    public async Task<ExternalIdentity?> ValidateAsync(string token, CancellationToken ct)
    {
        try
        {
            var payload = await GoogleJsonWebSignature.ValidateAsync(token,
                new GoogleJsonWebSignature.ValidationSettings { Audience = ClientIds });
            return new ExternalIdentity(Name, payload.Subject, payload.Email, payload.EmailVerified,
                payload.GivenName, payload.FamilyName);
        }
        catch (InvalidJwtException ex)
        {
            logger.LogInformation("Rejected Google token: {Reason}", ex.Message);
            return null;
        }
    }
}
