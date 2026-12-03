using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TotalHomeAid.Api.Contracts;
using TotalHomeAid.Api.Data;
using TotalHomeAid.Api.Infrastructure;
using TotalHomeAid.Api.Jobs;

namespace TotalHomeAid.Api.Controllers;

[Authorize(Roles = Roles.Contractor)]
[Route("contractor/jobs")]
public sealed class ContractorJobsController(
    UserManager<AppUser> userManager,
    AppDbContext db,
    JobAccess access,
    TimeProvider time) : ApiControllerBase(userManager)
{
    /// <summary>
    /// Open jobs. Sorted by soonest preferred start; flexible jobs last.
    /// Timing filters only include jobs whose preferred dates overlap the window.
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<PagedResponse<JobResponse>>> List([FromQuery] ContractorJobQuery query, CancellationToken ct)
    {
        var me = User.GetUserId();
        var myServices = await db.ContractorServices.Where(s => s.ContractorId == me).Select(s => s.ServiceType).ToListAsync(ct);
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);

        var jobs = db.Jobs.Where(j => j.Status == JobStatus.Open && j.CustomerId != me);
        if (query.Scope == JobScope.MyServices) jobs = jobs.Where(j => j.Services.Any(s => myServices.Contains(s.ServiceType)));
        if (query.PropertyType is { } propertyType) jobs = jobs.Where(j => j.PropertyType == propertyType);
        if (query.Timing != JobTiming.Any)
        {
            var until = today.AddDays(query.Timing == JobTiming.Next7Days ? 7 : 30);
            jobs = jobs.Where(j => j.PreferredStart != null && j.PreferredStart <= until && j.PreferredEnd >= today);
        }
        if (query.NeedsQuote) jobs = jobs.Where(j => !db.Quotes.Any(q => q.JobId == j.Id && q.ContractorId == me));

        var total = await jobs.CountAsync(ct);
        var ids = await jobs
            .OrderBy(j => j.PreferredStart == null).ThenBy(j => j.PreferredStart).ThenByDescending(j => j.CreatedAt)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize)
            .Select(j => j.Id).ToListAsync(ct);
        var page = await access.Jobs.AsNoTracking().Where(j => ids.Contains(j.Id)).ToListAsync(ct);
        var ordered = ids.Select(id => page.Single(j => j.Id == id)).ToList();
        return new PagedResponse<JobResponse>(await ToResponsesAsync(ordered, myServices, ct), query.Page, query.PageSize, total);
    }

    /// <summary>The full scope. The address is only included once your quote is accepted.</summary>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<JobResponse>> Get(Guid id, CancellationToken ct)
    {
        var me = User.GetUserId();
        var job = await access.VisibleToContractor(access.Jobs.AsNoTracking(), me).SingleOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return ApiProblem(StatusCodes.Status404NotFound, "Job not found");

        var myServices = await db.ContractorServices.Where(s => s.ContractorId == me).Select(s => s.ServiceType).ToListAsync(ct);
        return (await ToResponsesAsync([job], myServices, ct))[0];
    }

    private async Task<List<JobResponse>> ToResponsesAsync(IReadOnlyList<Job> jobs, List<Catalog.ServiceType> myServices, CancellationToken ct)
    {
        var me = User.GetUserId();
        var ids = jobs.Select(j => j.Id).ToList();
        var quotes = await db.Quotes.Where(q => ids.Contains(q.JobId) && q.ContractorId == me)
            .ToDictionaryAsync(q => q.JobId, ct);
        var conversations = await db.Conversations.Where(c => ids.Contains(c.JobId) && c.ContractorId == me)
            .ToDictionaryAsync(c => c.JobId, c => c.Id, ct);

        return jobs.Select(job =>
        {
            var quote = quotes.GetValueOrDefault(job.Id);
            var addressShared = quote is not null && job.AcceptedQuoteId == quote.Id;
            return JobMapper.ToResponse(job, addressShared, contractor: new ContractorJobInfo(
                job.Customer.DeletedAt is null ? job.Customer.FirstName : "Deleted user",
                job.Services.Any(s => myServices.Contains(s.ServiceType)),
                quote is null ? null : new MyQuoteSummary(quote.Id, quote.Status, quote.PriceCents / 100m),
                conversations.TryGetValue(job.Id, out var conversationId) ? conversationId : null));
        }).ToList();
    }
}
