using System.Net.Http.Headers;
using Microsoft.Extensions.Options;
using TotalHomeAid.Api.Options;

namespace TotalHomeAid.Api.Email;

/// <summary>Sends email through SendGrid's v3 Mail Send API.</summary>
public sealed class SendGridEmailSender(HttpClient http, IOptions<EmailOptions> options, ILogger<SendGridEmailSender> logger) : IEmailSender
{
    public const string BaseAddress = "https://api.sendgrid.com/";

    public async Task SendAsync(string to, string subject, string body, CancellationToken ct = default)
    {
        var email = options.Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, "v3/mail/send")
        {
            Content = JsonContent.Create(new
            {
                personalizations = new[] { new { to = new[] { new { email = to } } } },
                from = new { email = email.FromAddress, name = email.FromName },
                subject,
                content = new[] { new { type = "text/plain", value = body } },
            }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", email.SendGrid.ApiKey);

        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(ct);
            logger.LogError("SendGrid rejected email '{Subject}': {Status} {Detail}", subject, (int)response.StatusCode, detail);
            throw new InvalidOperationException($"SendGrid returned {(int)response.StatusCode}.");
        }
    }
}
