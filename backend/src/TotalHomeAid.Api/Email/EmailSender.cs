using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using System.Text;
using TotalHomeAid.Api.Data;
using TotalHomeAid.Api.Options;

namespace TotalHomeAid.Api.Email;

public interface IEmailSender
{
    Task SendAsync(string to, string subject, string body, CancellationToken ct = default);
}

/// <summary>No email provider yet: messages are written to the log instead.</summary>
public sealed class LoggingEmailSender(ILogger<LoggingEmailSender> logger) : IEmailSender
{
    public Task SendAsync(string to, string subject, string body, CancellationToken ct = default)
    {
        logger.LogInformation("Email NOT sent (no provider configured). To: {To}, Subject: {Subject}\n{Body}", to, subject, body);
        return Task.CompletedTask;
    }
}

public sealed class AccountEmails(IEmailSender sender, IOptions<EmailLinkOptions> options)
{
    public Task SendConfirmationAsync(AppUser user, string token, CancellationToken ct) =>
        sender.SendAsync(user.Email!, "Confirm your email",
            $"Hi {user.FirstName}, confirm your email: {Link("confirm-email", user, token)}", ct);

    public Task SendPasswordResetAsync(AppUser user, string token, CancellationToken ct) =>
        sender.SendAsync(user.Email!, "Reset your password",
            $"Hi {user.FirstName}, reset your password: {Link("reset-password", user, token)}", ct);

    private string Link(string path, AppUser user, string token) =>
        $"{options.Value.EmailLinkBaseUrl.TrimEnd('/')}/{path}?userId={user.Id}&token={EncodeToken(token)}";

    public static string EncodeToken(string token) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));

    public static string? DecodeToken(string encoded)
    {
        try { return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(encoded)); }
        catch (FormatException) { return null; }
    }
}
