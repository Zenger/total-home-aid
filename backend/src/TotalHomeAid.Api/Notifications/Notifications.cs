using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using TotalHomeAid.Api.Data;

namespace TotalHomeAid.Api.Notifications;

public sealed record PushMessage(
    IReadOnlyCollection<Guid> UserIds,
    string Title,
    string Body,
    IReadOnlyDictionary<string, string> Data);

public interface IPushSender
{
    Task SendAsync(DeviceToken device, PushMessage message, CancellationToken ct);
}

/// <summary>No push provider yet (FCM/APNs): notifications are written to the log.</summary>
public sealed class LoggingPushSender(ILogger<LoggingPushSender> logger) : IPushSender
{
    public Task SendAsync(DeviceToken device, PushMessage message, CancellationToken ct)
    {
        logger.LogInformation("Push NOT sent (no provider configured). {Platform} device of {UserId}: {Title} — {Body} {@Data}",
            device.Platform, device.UserId, message.Title, message.Body, message.Data);
        return Task.CompletedTask;
    }
}

/// <summary>Pushes are queued so requests don't wait on the push provider.</summary>
public sealed class NotificationQueue
{
    private readonly Channel<PushMessage> _channel = Channel.CreateBounded<PushMessage>(
        new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.DropOldest });

    public void Enqueue(PushMessage message)
    {
        if (message.UserIds.Count > 0) _channel.Writer.TryWrite(message);
    }

    public IAsyncEnumerable<PushMessage> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

public sealed class NotificationDispatcher(
    NotificationQueue queue,
    IServiceScopeFactory scopes,
    IPushSender sender,
    TimeProvider time,
    ILogger<NotificationDispatcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var message in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var now = time.GetUtcNow();
                // Only devices whose sign-in is still active: signing out stops pushes.
                var devices = await db.DeviceTokens.AsNoTracking()
                    .Where(d => message.UserIds.Contains(d.UserId) && d.Session.RevokedAt == null && d.Session.ExpiresAt > now)
                    .ToListAsync(stoppingToken);
                foreach (var device in devices)
                {
                    await sender.SendAsync(device, message, stoppingToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Failed to send push '{Title}'", message.Title);
            }
        }
    }
}
