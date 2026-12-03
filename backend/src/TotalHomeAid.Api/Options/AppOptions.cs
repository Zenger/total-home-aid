namespace TotalHomeAid.Api.Options;

public sealed class JwtOptions
{
    public const string Section = "Jwt";
    public string Issuer { get; set; } = "TotalHomeAid";
    public string Audience { get; set; } = "TotalHomeAid.App";
    /// <summary>HMAC-SHA256 key, at least 32 bytes.</summary>
    public string SigningKey { get; set; } = "";
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 30;
}

public sealed class DatabaseOptions
{
    public const string Section = "Database";
    public bool MigrateOnStartup { get; set; } = true;
    /// <summary>Confirmed accounts with these emails get the Admin role.</summary>
    public List<string> AdminEmails { get; set; } = [];
}

public sealed class RateLimitOptions
{
    public const string Section = "RateLimits";
    public int AuthPerMinute { get; set; } = 20;
}

public sealed class EmailLinkOptions
{
    public const string Section = "App";
    /// <summary>Base URL for links in emails, e.g. the app's universal-link domain.</summary>
    public string EmailLinkBaseUrl { get; set; } = "http://localhost";
}

public sealed class ExternalAuthOptions
{
    public const string Section = "ExternalAuth";
    public GoogleAuthOptions Google { get; set; } = new();
    public AppleAuthOptions Apple { get; set; } = new();
    public FacebookAuthOptions Facebook { get; set; } = new();
}

public sealed class GoogleAuthOptions
{
    /// <summary>OAuth client IDs (iOS, Android, web) accepted as the ID token audience.</summary>
    public List<string> ClientIds { get; set; } = [];
}

public sealed class AppleAuthOptions
{
    /// <summary>App bundle IDs / Services IDs accepted as the identity token audience.</summary>
    public List<string> ClientIds { get; set; } = [];
}

public sealed class FacebookAuthOptions
{
    public string AppId { get; set; } = "";
    public string AppSecret { get; set; } = "";
}

public sealed class StorageOptions
{
    public const string Section = "Storage";
    public S3StorageOptions S3 { get; set; } = new();
    public int DownloadUrlMinutes { get; set; } = 15;
    public long MaxPhotoBytes { get; set; } = 20 * 1024 * 1024;
    public long MaxVideoBytes { get; set; } = 250 * 1024 * 1024;
    public long MaxThumbnailBytes { get; set; } = 2 * 1024 * 1024;
    /// <summary>Uploads not attached to a job or message within this time are deleted.</summary>
    public int UnattachedRetentionHours { get; set; } = 24;
}

public sealed class S3StorageOptions
{
    /// <summary>Endpoint the API talks to. Empty means real AWS S3 in <see cref="Region"/>.</summary>
    public string? ServiceUrl { get; set; }
    /// <summary>Endpoint used in download links handed to apps, if different (e.g. a local S3 server's public port).</summary>
    public string? PublicServiceUrl { get; set; }
    public string Region { get; set; } = "us-east-1";
    public string Bucket { get; set; } = "totalhomeaid-media";
    public string? AccessKey { get; set; }
    public string? SecretKey { get; set; }
    public bool ForcePathStyle { get; set; }
    /// <summary>Create the bucket at startup if it doesn't exist (local development).</summary>
    public bool CreateBucket { get; set; }
}

public sealed class EmailOptions
{
    public const string Section = "Email";
    public string FromAddress { get; set; } = "no-reply@totalhomeaid.com";
    public string FromName { get; set; } = "TotalHomeAid";
    public SendGridOptions SendGrid { get; set; } = new();
}

public sealed class SendGridOptions
{
    /// <summary>When set, emails are sent through SendGrid; otherwise they're only logged.</summary>
    public string? ApiKey { get; set; }
}

public sealed class TermsOptions
{
    public const string Section = "Terms";
    /// <summary>Version the app must show and the customer must accept when submitting a job.</summary>
    public string CurrentVersion { get; set; } = "2026-01";
}
