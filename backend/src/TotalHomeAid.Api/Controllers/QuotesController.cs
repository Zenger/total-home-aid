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

[Authorize]
public sealed class QuotesController(
    UserManager<AppUser> userManager,
    AppDbContext db,
    JobAccess access,
    Notifier notifier,
    TimeProvider time) : ApiControllerBase(userManager)
{
    /// <summary>Sends or updates your quote. It can be changed until the customer decides.</summary>
    [Authorize(Roles = Roles.Contractor)]
    [HttpPut("jobs/{jobId:guid}/quote")]
    public async Task<ActionResult<QuoteResponse>> Submit(Guid jobId, SubmitQuoteRequest request, CancellationToken ct)
    {
        var me = User.GetUserId();
        var job = await access.VisibleToContractor(db.Jobs.Include(j => j.Services), me).SingleOrDefaultAsync(j => j.Id == jobId, ct);
        if (job is null) return JobNotFound();
        if (job.CustomerId == me) return ApiProblem(StatusCodes.Status409Conflict, "You can't quote on your own job");
        if (job.Status != JobStatus.Open) return ApiProblem(StatusCodes.Status409Conflict, "Job isn't taking quotes", $"The job is {job.Status}.");

        if (decimal.Round(request.Price, 2) != request.Price) ModelState.AddModelError("price", "Use at most 2 decimal places.");
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        if (request.Availability == QuoteAvailability.SuggestedDates)
        {
            if (job.PreferredStart is null)
            {
                ModelState.AddModelError("availability", "The customer's dates are flexible, so choose \"Their dates work\".");
            }
            else if (request.SuggestedStart is not { } start || request.SuggestedEnd is not { } end)
            {
                ModelState.AddModelError("suggestedStart", "Choose the dates you suggest.");
            }
            else if (start < today) ModelState.AddModelError("suggestedStart", "The start date can't be in the past.");
            else if (end < start) ModelState.AddModelError("suggestedEnd", "The end date must be on or after the start date.");
        }
        if (!ModelState.IsValid) return ValidationProblem();

        var now = time.GetUtcNow();
        var quote = await db.Quotes.Include(q => q.Contractor).SingleOrDefaultAsync(q => q.JobId == jobId && q.ContractorId == me, ct);
        var updated = quote is not null;
        if (quote is null)
        {
            quote = new Quote { Id = Guid.CreateVersion7(), JobId = jobId, ContractorId = me, Status = QuoteStatus.Pending, CreatedAt = now };
            db.Quotes.Add(quote);
        }
        else if (quote.Status != QuoteStatus.Pending)
        {
            return ApiProblem(StatusCodes.Status409Conflict, "Quote can't be changed", $"The customer already decided (quote {quote.Status}).");
        }

        quote.PriceCents = (long)(request.Price * 100);
        quote.Availability = request.Availability!.Value;
        var suggested = request.Availability == QuoteAvailability.SuggestedDates;
        quote.SuggestedStart = suggested ? request.SuggestedStart : null;
        quote.SuggestedEnd = suggested ? request.SuggestedEnd : null;
        quote.Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        quote.UpdatedAt = now;
        await db.SaveChangesAsync(ct);

        notifier.QuoteReceived(job, quote, updated);
        return await LoadAsync(quote.Id, ct);
    }

    /// <summary>Your quote on a job.</summary>
    [Authorize(Roles = Roles.Contractor)]
    [HttpGet("jobs/{jobId:guid}/quote")]
    public async Task<ActionResult<QuoteResponse>> GetMine(Guid jobId, CancellationToken ct)
    {
        var me = User.GetUserId();
        var id = await db.Quotes.Where(q => q.JobId == jobId && q.ContractorId == me).Select(q => (Guid?)q.Id).SingleOrDefaultAsync(ct);
        return id is null ? ApiProblem(StatusCodes.Status404NotFound, "No quote yet") : await LoadAsync(id.Value, ct);
    }

    /// <summary>All your quotes, most recently updated first, including accepted ones.</summary>
    [Authorize(Roles = Roles.Contractor)]
    [HttpGet("contractor/quotes")]
    public async Task<ActionResult<PagedResponse<QuoteResponse>>> ListMine([FromQuery] PageQuery query, CancellationToken ct)
    {
        var me = User.GetUserId();
        var quotes = Query().Where(q => q.ContractorId == me);
        var total = await quotes.CountAsync(ct);
        var page = await quotes.OrderByDescending(q => q.UpdatedAt)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(ct);
        return new PagedResponse<QuoteResponse>(page.Select(ToResponse).ToList(), query.Page, query.PageSize, total);
    }

    /// <summary>Quotes received for your job, lowest price first.</summary>
    [Authorize(Roles = Roles.Customer)]
    [HttpGet("jobs/{jobId:guid}/quotes")]
    public async Task<ActionResult<List<QuoteResponse>>> ListForJob(Guid jobId, CancellationToken ct)
    {
        var me = User.GetUserId();
        if (!await db.Jobs.AnyAsync(j => j.Id == jobId && j.CustomerId == me, ct)) return JobNotFound();
        var quotes = await Query().Where(q => q.JobId == jobId).OrderBy(q => q.PriceCents).ToListAsync(ct);
        return quotes.Select(ToResponse).ToList();
    }

    /// <summary>Accepts a quote: the contractor gets the address and the other quotes are closed.</summary>
    [Authorize(Roles = Roles.Customer)]
    [HttpPost("quotes/{id:guid}/accept")]
    public async Task<ActionResult<QuoteResponse>> Accept(Guid id, CancellationToken ct)
    {
        var quote = await FindForCustomerAsync(id, ct);
        if (quote is null) return QuoteNotFound();
        if (quote.Status != QuoteStatus.Pending) return ApiProblem(StatusCodes.Status409Conflict, "Quote already decided", $"This quote is {quote.Status}.");
        if (quote.Job.Status != JobStatus.Open) return ApiProblem(StatusCodes.Status409Conflict, "Job isn't taking quotes", $"The job is {quote.Job.Status}.");

        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Conditional updates so two accepts at once can't both win.
        var jobUpdated = await db.Jobs.Where(j => j.Id == quote.JobId && j.Status == JobStatus.Open)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, JobStatus.QuoteAccepted).SetProperty(j => j.AcceptedQuoteId, quote.Id), ct);
        var quoteUpdated = await db.Quotes.Where(q => q.Id == quote.Id && q.Status == QuoteStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(q => q.Status, QuoteStatus.Accepted).SetProperty(q => q.DecidedAt, now), ct);
        if (jobUpdated == 0 || quoteUpdated == 0)
        {
            await transaction.RollbackAsync(ct);
            return ApiProblem(StatusCodes.Status409Conflict, "Job changed", "Reload the job and try again.");
        }
        var closed = await db.Quotes.Where(q => q.JobId == quote.JobId && q.Id != quote.Id && q.Status == QuoteStatus.Pending)
            .Select(q => q.ContractorId).ToListAsync(ct);
        await db.Quotes.Where(q => q.JobId == quote.JobId && q.Id != quote.Id && q.Status == QuoteStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(q => q.Status, QuoteStatus.Closed).SetProperty(q => q.DecidedAt, now), ct);
        await transaction.CommitAsync(ct);

        await db.Entry(quote.Job).Collection(j => j.Services).LoadAsync(ct);
        notifier.QuoteAccepted(quote.Job, quote);
        notifier.QuotesClosed(quote.Job, closed, "the customer accepted another quote");
        return await LoadAsync(quote.Id, ct);
    }

    [Authorize(Roles = Roles.Customer)]
    [HttpPost("quotes/{id:guid}/decline")]
    public async Task<ActionResult<QuoteResponse>> Decline(Guid id, CancellationToken ct)
    {
        var quote = await FindForCustomerAsync(id, ct);
        if (quote is null) return QuoteNotFound();

        var declined = await db.Quotes.Where(q => q.Id == id && q.Status == QuoteStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(q => q.Status, QuoteStatus.Declined).SetProperty(q => q.DecidedAt, time.GetUtcNow()), ct);
        if (declined == 0) return ApiProblem(StatusCodes.Status409Conflict, "Quote already decided", $"This quote is {quote.Status}.");

        await db.Entry(quote.Job).Collection(j => j.Services).LoadAsync(ct);
        notifier.QuoteDeclined(quote.Job, quote);
        return await LoadAsync(id, ct);
    }

    private Task<Quote?> FindForCustomerAsync(Guid id, CancellationToken ct)
    {
        var me = User.GetUserId();
        return db.Quotes.Include(q => q.Job).SingleOrDefaultAsync(q => q.Id == id && q.Job.CustomerId == me, ct);
    }

    private IQueryable<Quote> Query() => db.Quotes.AsNoTracking()
        .Include(q => q.Contractor)
        .Include(q => q.Job).ThenInclude(j => j.Services);

    private async Task<ActionResult<QuoteResponse>> LoadAsync(Guid id, CancellationToken ct)
    {
        db.ChangeTracker.Clear(); // pick up the ExecuteUpdate changes
        return ToResponse(await Query().SingleAsync(q => q.Id == id, ct));
    }

    private static QuoteResponse ToResponse(Quote q) => new(
        q.Id, q.JobId, Notifications.JobTitles.For(q.Job), q.Job.Status, q.ContractorId, JobMapper.DisplayName(q.Contractor),
        q.PriceCents / 100m, q.Availability, q.SuggestedStart, q.SuggestedEnd, q.Notes, q.Status,
        q.CreatedAt, q.UpdatedAt, q.DecidedAt);

    private ObjectResult JobNotFound() => ApiProblem(StatusCodes.Status404NotFound, "Job not found");
    private ObjectResult QuoteNotFound() => ApiProblem(StatusCodes.Status404NotFound, "Quote not found");
}
