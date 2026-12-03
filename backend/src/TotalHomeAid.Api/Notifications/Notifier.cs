using Microsoft.EntityFrameworkCore;
using TotalHomeAid.Api.Catalog;
using TotalHomeAid.Api.Data;

namespace TotalHomeAid.Api.Notifications;

/// <summary>The app's push notifications, in one place.</summary>
public sealed class Notifier(AppDbContext db, NotificationQueue queue)
{
    public async Task JobPostedAsync(Job job, CancellationToken ct)
    {
        var services = job.Services.Select(s => s.ServiceType).ToList();
        var contractorIds = await db.ContractorServices
            .Where(cs => services.Contains(cs.ServiceType))
            .Select(cs => cs.ContractorId).Distinct()
            .Where(id => db.Users.Any(u => u.Id == id && u.DisabledAt == null && u.DeletedAt == null))
            .ToListAsync(ct);
        var title = JobTitles.For(job);
        queue.Enqueue(new(contractorIds, "New job near you", $"{title} — {job.PropertyType}", Data("jobPosted", job.Id)));
    }

    public void QuoteReceived(Job job, Quote quote, bool updated) =>
        queue.Enqueue(new([job.CustomerId], updated ? "Quote updated" : "New quote",
            $"{JobTitles.For(job)}: {quote.PriceCents / 100m:C0}", Data("quoteReceived", job.Id, ("quoteId", quote.Id.ToString()))));

    public void QuoteAccepted(Job job, Quote quote) =>
        queue.Enqueue(new([quote.ContractorId], "Your quote was accepted",
            $"{JobTitles.For(job)} — the address is now available.", Data("quoteAccepted", job.Id, ("quoteId", quote.Id.ToString()))));

    public void QuoteDeclined(Job job, Quote quote) =>
        queue.Enqueue(new([quote.ContractorId], "Quote declined", JobTitles.For(job), Data("quoteDeclined", job.Id, ("quoteId", quote.Id.ToString()))));

    public void QuotesClosed(Job job, IReadOnlyCollection<Guid> contractorIds, string reason) =>
        queue.Enqueue(new(contractorIds, "Job no longer available", $"{JobTitles.For(job)}: {reason}", Data("jobClosed", job.Id)));

    public void MessageReceived(Guid recipientId, string senderName, Guid conversationId, Guid jobId, string preview) =>
        queue.Enqueue(new([recipientId], senderName, preview,
            Data("message", jobId, ("conversationId", conversationId.ToString()))));

    private static Dictionary<string, string> Data(string type, Guid jobId, params (string Key, string Value)[] extra)
    {
        var data = new Dictionary<string, string> { ["type"] = type, ["jobId"] = jobId.ToString() };
        foreach (var (key, value) in extra) data[key] = value;
        return data;
    }
}

public static class JobTitles
{
    /// <summary>The job name, or its services joined with " + ".</summary>
    public static string For(Job job) => For(job.Name, job.Services.OrderBy(s => s.SortOrder).Select(s => s.ServiceType));

    public static string For(string? name, IEnumerable<ServiceType> services) =>
        !string.IsNullOrWhiteSpace(name) ? name : string.Join(" + ", services.Select(s => ServiceCatalog.Get(s).Label));
}
