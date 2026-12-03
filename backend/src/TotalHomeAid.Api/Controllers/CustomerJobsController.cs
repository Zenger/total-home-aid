using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TotalHomeAid.Api.Contracts;
using TotalHomeAid.Api.Data;
using TotalHomeAid.Api.Infrastructure;
using TotalHomeAid.Api.Jobs;
using TotalHomeAid.Api.Notifications;

namespace TotalHomeAid.Api.Controllers;

[Authorize(Roles = Roles.Customer)]
[Route("jobs")]
public sealed class CustomerJobsController(
    UserManager<AppUser> userManager,
    AppDbContext db,
    JobAccess access,
    JobScopeBuilder builder,
    Notifier notifier,
    TimeProvider time) : ApiControllerBase(userManager)
{
    /// <summary>Submits a job for quotes, with the customer's acceptance record.</summary>
    [HttpPost]
    [ProducesResponseType<JobResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(CreateJobRequest request, CancellationToken ct)
    {
        var me = User.GetUserId();
        var built = await builder.BuildAsync(request, me, HttpContext.Connection.RemoteIpAddress?.ToString(), ModelState, ct);
        if (built is not { } result) return ValidationProblem();

        var (job, media) = result;
        foreach (var m in media) m.AttachedAt = job.CreatedAt;
        db.Jobs.Add(job);
        await db.SaveChangesAsync(ct);
        await notifier.JobPostedAsync(job, ct);

        var created = await access.Jobs.AsNoTracking().SingleAsync(j => j.Id == job.Id, ct);
        return CreatedAtAction(nameof(Get), new { id = job.Id }, (await ToResponsesAsync([created], ct))[0]);
    }

    /// <summary>Your jobs, newest first.</summary>
    [HttpGet]
    public async Task<ActionResult<PagedResponse<JobResponse>>> List([FromQuery] PageQuery query, CancellationToken ct)
    {
        var me = User.GetUserId();
        var mine = db.Jobs.Where(j => j.CustomerId == me);
        var total = await mine.CountAsync(ct);
        var ids = await mine.OrderByDescending(j => j.CreatedAt)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize)
            .Select(j => j.Id).ToListAsync(ct);
        var jobs = await access.Jobs.AsNoTracking().Where(j => ids.Contains(j.Id)).ToListAsync(ct);
        var ordered = jobs.OrderByDescending(j => j.CreatedAt).ToList();
        return new PagedResponse<JobResponse>(await ToResponsesAsync(ordered, ct), query.Page, query.PageSize, total);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<JobResponse>> Get(Guid id, CancellationToken ct)
    {
        var job = await access.Jobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == id && j.CustomerId == User.GetUserId(), ct);
        return job is null ? JobNotFound() : (await ToResponsesAsync([job], ct))[0];
    }

    /// <summary>Cancels the job. Pending quotes are closed and contractors who quoted are told.</summary>
    [HttpPost("{id:guid}/cancel")]
    public async Task<ActionResult<JobResponse>> Cancel(Guid id, CancellationToken ct)
    {
        var job = await access.Jobs.SingleOrDefaultAsync(j => j.Id == id && j.CustomerId == User.GetUserId(), ct);
        if (job is null) return JobNotFound();
        if (job.Status is not (JobStatus.Open or JobStatus.QuoteAccepted))
        {
            return ApiProblem(StatusCodes.Status409Conflict, "Job can't be cancelled", $"The job is already {job.Status}.");
        }

        var now = time.GetUtcNow();
        job.Status = JobStatus.Cancelled;
        job.CancelledAt = now;
        await db.SaveChangesAsync(ct);

        var notify = await db.Quotes.Where(q => q.JobId == id && (q.Status == QuoteStatus.Pending || q.Status == QuoteStatus.Accepted))
            .Select(q => q.ContractorId).ToListAsync(ct);
        await db.Quotes.Where(q => q.JobId == id && q.Status == QuoteStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(q => q.Status, QuoteStatus.Closed).SetProperty(q => q.DecidedAt, now), ct);
        notifier.QuotesClosed(job, notify, "the customer cancelled it");
        return (await ToResponsesAsync([job], ct))[0];
    }

    /// <summary>Marks the work as done (after a quote was accepted).</summary>
    [HttpPost("{id:guid}/complete")]
    public async Task<ActionResult<JobResponse>> Complete(Guid id, CancellationToken ct)
    {
        var job = await access.Jobs.SingleOrDefaultAsync(j => j.Id == id && j.CustomerId == User.GetUserId(), ct);
        if (job is null) return JobNotFound();
        if (job.Status != JobStatus.QuoteAccepted)
        {
            return ApiProblem(StatusCodes.Status409Conflict, "Job can't be completed", "Only a job with an accepted quote can be completed.");
        }

        job.Status = JobStatus.Completed;
        job.CompletedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return (await ToResponsesAsync([job], ct))[0];
    }

    private async Task<List<JobResponse>> ToResponsesAsync(IReadOnlyList<Job> jobs, CancellationToken ct)
    {
        var me = User.GetUserId();
        var ids = jobs.Select(j => j.Id).ToList();
        var quoteCounts = await db.Quotes.Where(q => ids.Contains(q.JobId) && q.Status != QuoteStatus.Declined)
            .GroupBy(q => q.JobId).Select(g => new { JobId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.JobId, x => x.Count, ct);
        var conversations = await db.Conversations.Where(c => ids.Contains(c.JobId))
            .Select(c => new
            {
                c.JobId,
                Messaged = c.Messages.Any(m => m.SenderId == c.ContractorId),
                Unread = c.Messages.Count(m => m.SenderId != me && (c.CustomerLastReadAt == null || m.CreatedAt > c.CustomerLastReadAt)),
            }).ToListAsync(ct);

        return jobs.Select(job => JobMapper.ToResponse(job, showAddress: true, customer: new CustomerJobInfo(
            JobMapper.ToResponse(job.Acceptance),
            quoteCounts.GetValueOrDefault(job.Id),
            conversations.Count(c => c.JobId == job.Id && c.Messaged),
            conversations.Where(c => c.JobId == job.Id).Sum(c => c.Unread),
            job.AcceptedQuoteId))).ToList();
    }

    private ObjectResult JobNotFound() => ApiProblem(StatusCodes.Status404NotFound, "Job not found");
}
