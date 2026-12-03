using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TotalHomeAid.Api.Data;
using TotalHomeAid.Api.Options;

namespace TotalHomeAid.Api.Media;

/// <summary>Hourly: deletes uploads that were never attached to a job or message (e.g. an abandoned wizard).</summary>
public sealed class MediaCleanupService(
    IServiceScopeFactory scopes,
    IMediaStorage storage,
    IOptions<StorageOptions> options,
    TimeProvider time,
    ILogger<MediaCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), time);
        do
        {
            try { await CleanupAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Media cleanup failed"); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task CleanupAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var cutoff = time.GetUtcNow().AddHours(-options.Value.UnattachedRetentionHours);
        var stale = await db.MediaFiles.Where(m => m.AttachedAt == null && m.CreatedAt < cutoff).OrderBy(m => m.CreatedAt).Take(500).ToListAsync(ct);
        foreach (var media in stale)
        {
            await storage.DeleteAsync(media.StorageKey, ct);
            if (media.ThumbnailKey is not null) await storage.DeleteAsync(media.ThumbnailKey, ct);
            db.MediaFiles.Remove(media);
        }
        await db.SaveChangesAsync(ct);
        if (stale.Count > 0) logger.LogInformation("Deleted {Count} unattached uploads", stale.Count);
    }
}
