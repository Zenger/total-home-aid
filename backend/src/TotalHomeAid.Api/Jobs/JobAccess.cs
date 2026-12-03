using Microsoft.EntityFrameworkCore;
using TotalHomeAid.Api.Data;

namespace TotalHomeAid.Api.Jobs;

/// <summary>Who may see what. The address is only shared with the contractor whose quote was accepted.</summary>
public sealed class JobAccess(AppDbContext db)
{
    /// <summary>Jobs loaded with everything needed to render them.</summary>
    public IQueryable<Job> Jobs => db.Jobs
        .Include(j => j.Services)
        .Include(j => j.Media).ThenInclude(m => m.Media)
        .Include(j => j.Customer)
        .AsSplitQuery();

    /// <summary>Open jobs, plus any job the contractor has quoted on or talked about.</summary>
    public IQueryable<Job> VisibleToContractor(IQueryable<Job> jobs, Guid contractorId) => jobs.Where(j =>
        j.Status == JobStatus.Open
        || db.Quotes.Any(q => q.JobId == j.Id && q.ContractorId == contractorId)
        || db.Conversations.Any(c => c.JobId == j.Id && c.ContractorId == contractorId));

    public Task<bool> CanContractorViewAsync(Guid jobId, Guid contractorId, CancellationToken ct) =>
        VisibleToContractor(db.Jobs.Where(j => j.Id == jobId), contractorId).AnyAsync(ct);

    public Task<bool> IsAddressSharedWithAsync(Job job, Guid contractorId, CancellationToken ct) =>
        job.AcceptedQuoteId is { } quoteId
            ? db.Quotes.AnyAsync(q => q.Id == quoteId && q.ContractorId == contractorId, ct)
            : Task.FromResult(false);

    /// <summary>Whether the user may download a media file.</summary>
    public async Task<bool> CanViewMediaAsync(MediaFile media, Guid userId, bool isContractor, CancellationToken ct)
    {
        if (media.OwnerId == userId) return true;

        var jobId = await db.JobMedia.Where(m => m.MediaId == media.Id).Select(m => (Guid?)m.JobId).FirstOrDefaultAsync(ct);
        if (jobId is { } id)
        {
            if (await db.Jobs.AnyAsync(j => j.Id == id && j.CustomerId == userId, ct)) return true;
            return isContractor && await CanContractorViewAsync(id, userId, ct);
        }

        return await db.MessageAttachments.AnyAsync(a => a.MediaId == media.Id
            && db.Messages.Any(m => m.Id == a.MessageId
                && (m.Conversation.CustomerId == userId || m.Conversation.ContractorId == userId)), ct);
    }
}
