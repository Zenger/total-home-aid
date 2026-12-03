using System.Text.Json;
using Microsoft.Extensions.Options;
using TotalHomeAid.Api.Options;

namespace TotalHomeAid.Api.Auth.External;

/// <summary>
/// Verifies a Facebook user access token with the Graph API's debug_token endpoint.
/// Facebook doesn't say whether the email is verified, so it is treated as unverified:
/// it never links to an existing account by email.
/// </summary>
public sealed class FacebookAuthProvider(
    IHttpClientFactory httpFactory,
    IOptions<ExternalAuthOptions> options,
    ILogger<FacebookAuthProvider> logger) : IExternalAuthProvider
{
    public const string HttpClientName = "facebook";
    private FacebookAuthOptions Fb => options.Value.Facebook;

    public string Name => "Facebook";
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Fb.AppId) && !string.IsNullOrWhiteSpace(Fb.AppSecret);

    public async Task<ExternalIdentity?> ValidateAsync(string token, CancellationToken ct)
    {
        var http = httpFactory.CreateClient(HttpClientName);
        try
        {
            var appToken = Uri.EscapeDataString($"{Fb.AppId}|{Fb.AppSecret}");
            var debug = await http.GetFromJsonAsync<JsonElement>(
                $"debug_token?input_token={Uri.EscapeDataString(token)}&access_token={appToken}", ct);
            var data = debug.GetProperty("data");
            if (!data.TryGetProperty("is_valid", out var valid) || !valid.GetBoolean()
                || data.GetProperty("app_id").GetString() != Fb.AppId)
            {
                return null;
            }

            var me = await http.GetFromJsonAsync<JsonElement>(
                $"me?fields=id,email,first_name,last_name&access_token={Uri.EscapeDataString(token)}", ct);
            return new ExternalIdentity(Name,
                me.GetProperty("id").GetString()!,
                Get(me, "email"), EmailVerified: false,
                Get(me, "first_name"), Get(me, "last_name"));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            logger.LogInformation("Rejected Facebook token: {Reason}", ex.Message);
            return null;
        }
    }

    private static string? Get(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.GetString() : null;
}
