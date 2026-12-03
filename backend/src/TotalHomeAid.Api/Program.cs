using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using TotalHomeAid.Api.Auth;
using TotalHomeAid.Api.Auth.External;
using TotalHomeAid.Api.Data;
using TotalHomeAid.Api.Email;
using TotalHomeAid.Api.Infrastructure;
using TotalHomeAid.Api.Jobs;
using TotalHomeAid.Api.Media;
using TotalHomeAid.Api.Messaging;
using TotalHomeAid.Api.Notifications;
using Microsoft.AspNetCore.SignalR;
using TotalHomeAid.Api.Options;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

var connectionString = config.GetConnectionString("Default")
    ?? throw new InvalidOperationException("Connection string 'Default' is not configured.");

// ---- Options ----
builder.Services.AddOptions<JwtOptions>().Bind(config.GetSection(JwtOptions.Section))
    .Validate(o => o.SigningKey.Length >= 32, "Jwt:SigningKey must be at least 32 characters.")
    .ValidateOnStart();
builder.Services.Configure<DatabaseOptions>(config.GetSection(DatabaseOptions.Section));
builder.Services.Configure<RateLimitOptions>(config.GetSection(RateLimitOptions.Section));
builder.Services.Configure<EmailLinkOptions>(config.GetSection(EmailLinkOptions.Section));
builder.Services.Configure<ExternalAuthOptions>(config.GetSection(ExternalAuthOptions.Section));
builder.Services.Configure<StorageOptions>(config.GetSection(StorageOptions.Section));
builder.Services.Configure<EmailOptions>(config.GetSection(EmailOptions.Section));
builder.Services.Configure<TermsOptions>(config.GetSection(TermsOptions.Section));
var jwt = config.GetSection(JwtOptions.Section).Get<JwtOptions>() ?? new JwtOptions();

// ---- Data + Identity ----
builder.Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connectionString));
builder.Services.AddDataProtection().SetApplicationName("TotalHomeAid").PersistKeysToDbContext<AppDbContext>();

builder.Services.AddIdentityCore<AppUser>(o =>
    {
        o.User.RequireUniqueEmail = true;
        o.User.AllowedUserNameCharacters = ""; // usernames are emails; allow any character
        o.Password.RequiredLength = 8;
        o.Password.RequireNonAlphanumeric = false;
        o.Lockout.AllowedForNewUsers = true;
        o.Lockout.MaxFailedAccessAttempts = 5;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    })
    .AddRoles<IdentityRole<Guid>>()
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders();

// ---- Auth ----
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = TokenService.CreateSigningKey(jwt),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = JwtRegisteredClaimNames.Sub,
            RoleClaimType = TokenService.RoleClaim,
        };
        o.Events = new JwtBearerEvents
        {
            // Logout, "sign out everywhere" and disabling an account take effect immediately,
            // not when the 15-minute access token runs out.
            // Browsers and SignalR clients can't set headers on WebSocket requests, so the hub takes the token from the query.
            OnMessageReceived = ctx =>
            {
                var token = ctx.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(token) && ctx.HttpContext.Request.Path.StartsWithSegments(MessagingHub.Path))
                {
                    ctx.Token = token;
                }
                return Task.CompletedTask;
            },
            OnTokenValidated = async ctx =>
            {
                var principal = ctx.Principal!;
                var sessionId = principal.GetSessionId();
                var userId = principal.GetUserId();
                var db = ctx.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                var active = sessionId is not null && await db.UserSessions.AnyAsync(s =>
                    s.Id == sessionId && s.UserId == userId && s.RevokedAt == null
                    && s.User.DisabledAt == null && s.User.DeletedAt == null);
                if (!active) ctx.Fail("Session is no longer active.");
            },
        };
    });
builder.Services.AddAuthorization();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<TokenService>();
builder.Services.AddScoped<UserProfileFactory>();
builder.Services.AddScoped<AdminBootstrapper>();
builder.Services.AddScoped<AccountEmails>();
if (!string.IsNullOrWhiteSpace(config["Email:SendGrid:ApiKey"]))
{
    builder.Services.AddHttpClient<IEmailSender, SendGridEmailSender>(c => c.BaseAddress = new Uri(SendGridEmailSender.BaseAddress));
}
else
{
    builder.Services.AddSingleton<IEmailSender, LoggingEmailSender>();
}

// ---- Marketplace: jobs, quotes, media, messaging, notifications ----
builder.Services.AddScoped<JobAccess>();
builder.Services.AddScoped<JobScopeBuilder>();
builder.Services.AddScoped<Notifier>();
builder.Services.AddSingleton<IMediaStorage, S3MediaStorage>();
builder.Services.AddHostedService<MediaCleanupService>();
builder.Services.AddSingleton<NotificationQueue>();
builder.Services.AddSingleton<IPushSender, LoggingPushSender>();
builder.Services.AddHostedService<NotificationDispatcher>();
builder.Services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSingleton<IUserIdProvider, SubjectUserIdProvider>();
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

builder.Services.AddHttpClient(FacebookAuthProvider.HttpClientName,
    c => c.BaseAddress = new Uri("https://graph.facebook.com/v21.0/"));
builder.Services.AddSingleton<IExternalAuthProvider, GoogleAuthProvider>();
builder.Services.AddSingleton<IExternalAuthProvider, AppleAuthProvider>();
builder.Services.AddSingleton<IExternalAuthProvider, FacebookAuthProvider>();
builder.Services.AddSingleton<ExternalAuthProviders>();

// ---- Rate limiting: per client IP on /auth/* ----
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(RateLimitPolicies.Auth, ctx =>
    {
        var perMinute = ctx.RequestServices.GetRequiredService<IOptions<RateLimitOptions>>().Value.AuthPerMinute;
        return RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    });
    o.OnRejected = async (ctx, ct) =>
    {
        if (ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            ctx.HttpContext.Response.Headers.RetryAfter = ((int)retryAfter.TotalSeconds).ToString();
        }
        await ctx.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new()
        {
            HttpContext = ctx.HttpContext,
            ProblemDetails = { Status = 429, Title = "Too many requests", Detail = "Slow down and try again in a minute." },
        });
    };
});

// ---- MVC, errors, OpenAPI, health ----
builder.Services.AddControllers()
    .AddJsonOptions(o =>
    {
        o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        o.AllowInputFormatterExceptionMessages = false; // don't echo parser internals / .NET type names
    })
    .ConfigureApiBehaviorOptions(o => o.InvalidModelStateResponseFactory = ValidationResponses.Create);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi(o =>
{
    o.AddDocumentTransformer<BearerSecurityTransformer>();
    o.AddOperationTransformer<BearerSecurityTransformer>();
});
builder.Services.AddHealthChecks().AddNpgSql(connectionString, name: "postgres", tags: ["ready"]);

// Caddy terminates TLS and forwards the original scheme/client IP.
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear(); // the API is only reachable through the docker network
    o.KnownProxies.Clear();
});

var app = builder.Build();

// ---- Startup: migrate, create roles, grant configured admins ----
await using (var scope = app.Services.CreateAsyncScope())
{
    if (scope.ServiceProvider.GetRequiredService<IOptions<DatabaseOptions>>().Value.MigrateOnStartup)
    {
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
    }
    await scope.ServiceProvider.GetRequiredService<AdminBootstrapper>().SeedAsync();
    if (app.Configuration.GetValue<bool>("Storage:S3:CreateBucket"))
    {
        await app.Services.GetRequiredService<IMediaStorage>().EnsureBucketAsync(CancellationToken.None);
    }
}

app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

// Swagger is on in Development, and wherever OpenApi:Enabled is set (staging). Keep it off in production.
if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("OpenApi:Enabled"))
{
    app.MapOpenApi(); // GET /openapi/v1.json
    app.UseSwaggerUI(o =>
    {
        o.SwaggerEndpoint("/openapi/v1.json", "TotalHomeAid API v1");
        o.RoutePrefix = "swagger"; // http://localhost/swagger
        o.DocumentTitle = "TotalHomeAid API";
        o.EnablePersistAuthorization(); // keep the token across page reloads
        o.EnableTryItOutByDefault();
        o.DisplayRequestDuration();
    });
}

app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "TotalHomeAid.Api" }));
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready"),
    ResponseWriter = (ctx, report) => ctx.Response.WriteAsJsonAsync(new
    {
        status = report.Status.ToString(),
        checks = report.Entries.Select(e => new { name = e.Key, status = e.Value.Status.ToString(), durationMs = e.Value.Duration.TotalMilliseconds }),
    }),
});
app.MapControllers();
app.MapHub<MessagingHub>(MessagingHub.Path);

app.Run();
