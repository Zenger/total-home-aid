using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using TotalHomeAid.Api.Contracts;
using TotalHomeAid.Api.Data;
using TotalHomeAid.Api.Infrastructure;
using TotalHomeAid.Api.Jobs;
using TotalHomeAid.Api.Messaging;
using TotalHomeAid.Api.Notifications;

namespace TotalHomeAid.Api.Controllers;

[Authorize]
public sealed class ConversationsController(
    UserManager<AppUser> userManager,
    AppDbContext db,
    JobAccess access,
    Notifier notifier,
    IHubContext<MessagingHub> hub,
    TimeProvider time) : ApiControllerBase(userManager)
{
    private const int MaxPageSize = 100;

    /// <summary>Your conversations with at least one message, most recent activity first.</summary>
    [HttpGet("conversations")]
    public async Task<ActionResult<PagedResponse<ConversationResponse>>> Inbox([FromQuery] PageQuery query, CancellationToken ct)
    {
        var me = User.GetUserId();
        var conversations = db.Conversations.Where(c => (c.CustomerId == me || c.ContractorId == me) && c.LastMessageAt != null);
        var total = await conversations.CountAsync(ct);
        var rows = await Project(conversations.OrderByDescending(c => c.LastMessageAt)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize), me).ToListAsync(ct);
        return new PagedResponse<ConversationResponse>(rows.Select(ToResponse).ToList(), query.Page, query.PageSize, total);
    }

    /// <summary>Total unread messages, for the inbox badge.</summary>
    [HttpGet("conversations/unread-count")]
    public async Task<ActionResult<UnreadCountResponse>> UnreadCount(CancellationToken ct)
    {
        var me = User.GetUserId();
        var unread = await db.Messages.CountAsync(m => m.SenderId != me
            && ((m.Conversation.CustomerId == me && (m.Conversation.CustomerLastReadAt == null || m.CreatedAt > m.Conversation.CustomerLastReadAt))
                || (m.Conversation.ContractorId == me && (m.Conversation.ContractorLastReadAt == null || m.CreatedAt > m.Conversation.ContractorLastReadAt))), ct);
        return new UnreadCountResponse(unread);
    }

    /// <summary>The contractors who have messaged about one of your jobs.</summary>
    [Authorize(Roles = Roles.Customer)]
    [HttpGet("jobs/{jobId:guid}/conversations")]
    public async Task<ActionResult<List<ConversationResponse>>> ForJob(Guid jobId, CancellationToken ct)
    {
        var me = User.GetUserId();
        if (!await db.Jobs.AnyAsync(j => j.Id == jobId && j.CustomerId == me, ct)) return ApiProblem(StatusCodes.Status404NotFound, "Job not found");
        var rows = await Project(db.Conversations.Where(c => c.JobId == jobId && c.LastMessageAt != null)
            .OrderByDescending(c => c.LastMessageAt), me).ToListAsync(ct);
        return rows.Select(ToResponse).ToList();
    }

    /// <summary>Opens (or creates) your conversation with the job's customer.</summary>
    [Authorize(Roles = Roles.Contractor)]
    [HttpPost("jobs/{jobId:guid}/conversations")]
    [ProducesResponseType<ConversationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ConversationResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Start(Guid jobId, CancellationToken ct)
    {
        var me = User.GetUserId();
        var job = await access.VisibleToContractor(db.Jobs, me).SingleOrDefaultAsync(j => j.Id == jobId, ct);
        if (job is null) return ApiProblem(StatusCodes.Status404NotFound, "Job not found");
        if (job.CustomerId == me) return ApiProblem(StatusCodes.Status409Conflict, "You can't message yourself");

        var existing = await db.Conversations.Where(c => c.JobId == jobId && c.ContractorId == me).Select(c => (Guid?)c.Id).SingleOrDefaultAsync(ct);
        if (existing is { } existingId) return Ok(await LoadAsync(existingId, me, ct));

        if (job.Status != JobStatus.Open) return ApiProblem(StatusCodes.Status409Conflict, "Job isn't open", $"The job is {job.Status}.");
        var conversation = new Conversation
        {
            Id = Guid.CreateVersion7(),
            JobId = jobId,
            CustomerId = job.CustomerId,
            ContractorId = me,
            CreatedAt = time.GetUtcNow(),
        };
        db.Conversations.Add(conversation);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Created at the same moment by another request.
            db.ChangeTracker.Clear();
            var id = await db.Conversations.Where(c => c.JobId == jobId && c.ContractorId == me).Select(c => c.Id).SingleAsync(ct);
            return Ok(await LoadAsync(id, me, ct));
        }
        return Created($"/conversations/{conversation.Id}", await LoadAsync(conversation.Id, me, ct));
    }

    [HttpGet("conversations/{id:guid}")]
    public async Task<ActionResult<ConversationResponse>> Get(Guid id, CancellationToken ct)
    {
        var me = User.GetUserId();
        var row = await Project(Mine(me).Where(c => c.Id == id), me).SingleOrDefaultAsync(ct);
        return row is null ? ConversationNotFound() : ToResponse(row);
    }

    /// <summary>Messages, newest first. Pass <c>before</c> (a message id) to page back through history.</summary>
    [HttpGet("conversations/{id:guid}/messages")]
    public async Task<ActionResult<MessagePage>> Messages(Guid id, Guid? before, int limit = 50, CancellationToken ct = default)
    {
        var me = User.GetUserId();
        if (!await Mine(me).AnyAsync(c => c.Id == id, ct)) return ConversationNotFound();
        limit = Math.Clamp(limit, 1, MaxPageSize);

        var messages = db.Messages.AsNoTracking().Include(m => m.Attachments).ThenInclude(a => a.Media).Where(m => m.ConversationId == id);
        if (before is { } beforeId)
        {
            var cursor = await db.Messages.Where(m => m.Id == beforeId && m.ConversationId == id).Select(m => (DateTimeOffset?)m.CreatedAt).SingleOrDefaultAsync(ct);
            if (cursor is null) return FieldError("before", "Unknown message.");
            messages = messages.Where(m => m.CreatedAt < cursor || (m.CreatedAt == cursor && m.Id.CompareTo(beforeId) < 0));
        }

        var page = await messages.OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).Take(limit + 1).ToListAsync(ct);
        return new MessagePage(page.Take(limit).Select(ToResponse).ToList(), page.Count > limit);
    }

    /// <summary>
    /// Sends a message with text and/or uploaded media. If a customer includes the job's address before
    /// accepting this contractor's quote, the API answers 409 (code "addressDetected") until resent with
    /// <c>confirmAddressShare: true</c>.
    /// </summary>
    [HttpPost("conversations/{id:guid}/messages")]
    [ProducesResponseType<MessageResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Send(Guid id, SendMessageRequest request, CancellationToken ct)
    {
        var me = User.GetUserId();
        var conversation = await Mine(me).Include(c => c.Job).Include(c => c.Customer).Include(c => c.Contractor)
            .SingleOrDefaultAsync(c => c.Id == id, ct);
        if (conversation is null) return ConversationNotFound();

        var body = string.IsNullOrWhiteSpace(request.Body) ? null : request.Body.Trim();
        var mediaIds = (request.MediaIds ?? []).Distinct().ToList();
        if (body is null && mediaIds.Count == 0) return FieldError("body", "Write a message or attach a photo or video.");

        var isCustomer = conversation.CustomerId == me;
        var recipient = isCustomer ? conversation.Contractor : conversation.Customer;
        if (recipient.DeletedAt is not null) return ApiProblem(StatusCodes.Status409Conflict, "This person has deleted their account");

        if (isCustomer && !request.ConfirmAddressShare && AddressDetector.Contains(body, conversation.Job.Address)
            && !await access.IsAddressSharedWithAsync(conversation.Job, conversation.ContractorId, ct))
        {
            var problem = ApiProblem(StatusCodes.Status409Conflict, "Your address is in this message",
                "Your address is only shared once you accept a quote. Send it anyway?");
            ((ProblemDetails)problem.Value!).Extensions["code"] = "addressDetected";
            return problem;
        }

        var media = await db.MediaFiles.Where(m => mediaIds.Contains(m.Id) && m.OwnerId == me && m.AttachedAt == null).ToListAsync(ct);
        if (media.Count != mediaIds.Count) return FieldError("mediaIds", "Some photos or videos weren't found or are already used. Upload them again.");

        var now = time.GetUtcNow();
        var message = new Message { Id = Guid.CreateVersion7(), ConversationId = id, SenderId = me, Body = body, CreatedAt = now };
        for (var i = 0; i < mediaIds.Count; i++)
        {
            var file = media.Single(m => m.Id == mediaIds[i]);
            file.AttachedAt = now;
            message.Attachments.Add(new MessageAttachment { MediaId = file.Id, Media = file, SortOrder = i });
        }
        db.Messages.Add(message);
        conversation.LastMessageAt = now;
        if (isCustomer) conversation.CustomerLastReadAt = now; else conversation.ContractorLastReadAt = now;
        await db.SaveChangesAsync(ct);

        var response = ToResponse(message);
        await hub.Clients.Users(conversation.CustomerId.ToString(), conversation.ContractorId.ToString())
            .SendAsync(MessagingHub.MessageCreated, response, ct);
        var sender = isCustomer ? conversation.Customer : conversation.Contractor;
        notifier.MessageReceived(recipient.Id, JobMapper.DisplayName(sender), id, conversation.JobId,
            body is null ? $"Sent {mediaIds.Count} attachment{(mediaIds.Count == 1 ? "" : "s")}" : body.Length > 120 ? body[..117] + "…" : body);
        return Created($"/conversations/{id}/messages/{message.Id}", response);
    }

    /// <summary>Marks the conversation read up to now.</summary>
    [HttpPost("conversations/{id:guid}/read")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> MarkRead(Guid id, CancellationToken ct)
    {
        var me = User.GetUserId();
        var conversation = await Mine(me).SingleOrDefaultAsync(c => c.Id == id, ct);
        if (conversation is null) return ConversationNotFound();

        var now = time.GetUtcNow();
        if (conversation.CustomerId == me) conversation.CustomerLastReadAt = now; else conversation.ContractorLastReadAt = now;
        await db.SaveChangesAsync(ct);
        await hub.Clients.Users(conversation.CustomerId.ToString(), conversation.ContractorId.ToString())
            .SendAsync(MessagingHub.ConversationRead, new { conversationId = id, readerId = me, readAt = now }, ct);
        return NoContent();
    }

    private IQueryable<Conversation> Mine(Guid me) => db.Conversations.Where(c => c.CustomerId == me || c.ContractorId == me);

    private async Task<ConversationResponse> LoadAsync(Guid id, Guid me, CancellationToken ct) =>
        ToResponse(await Project(db.Conversations.Where(c => c.Id == id), me).SingleAsync(ct));

    private sealed record Row(
        Guid Id, Guid JobId, string? JobName, List<Catalog.ServiceType> Services,
        Guid OtherId, string OtherFirst, string OtherLast, bool OtherDeleted, AccountType OtherType,
        MessagePreview? LastMessage, int Unread, bool AddressShared, DateTimeOffset CreatedAt, DateTimeOffset? LastMessageAt);

    private IQueryable<Row> Project(IQueryable<Conversation> conversations, Guid me) => conversations.Select(c => new Row(
        c.Id, c.JobId, c.Job.Name,
        c.Job.Services.OrderBy(s => s.SortOrder).Select(s => s.ServiceType).ToList(),
        c.CustomerId == me ? c.ContractorId : c.CustomerId,
        c.CustomerId == me ? c.Contractor.FirstName : c.Customer.FirstName,
        c.CustomerId == me ? c.Contractor.LastName : c.Customer.LastName,
        c.CustomerId == me ? c.Contractor.DeletedAt != null : c.Customer.DeletedAt != null,
        c.CustomerId == me ? AccountType.Contractor : AccountType.Customer,
        c.Messages.OrderByDescending(m => m.CreatedAt)
            .Select(m => new MessagePreview(m.Id, m.SenderId, m.Body, m.Attachments.Count, m.CreatedAt)).FirstOrDefault(),
        c.Messages.Count(m => m.SenderId != me && (c.CustomerId == me
            ? c.CustomerLastReadAt == null || m.CreatedAt > c.CustomerLastReadAt
            : c.ContractorLastReadAt == null || m.CreatedAt > c.ContractorLastReadAt)),
        db.Quotes.Any(q => q.Id == c.Job.AcceptedQuoteId && q.ContractorId == c.ContractorId),
        c.CreatedAt, c.LastMessageAt));

    private static ConversationResponse ToResponse(Row r)
    {
        // A contractor sees the customer's first name only; a customer sees "First L." for contractors.
        var name = r.OtherDeleted ? "Deleted user"
            : r.OtherType == AccountType.Customer || r.OtherLast.Length == 0 ? r.OtherFirst
            : $"{r.OtherFirst} {r.OtherLast[0]}.";
        return new ConversationResponse(r.Id, r.JobId, JobTitles.For(r.JobName, r.Services),
            new ParticipantResponse(r.OtherId, name, r.OtherType), r.LastMessage, r.Unread, r.AddressShared, r.CreatedAt, r.LastMessageAt);
    }

    private static MessageResponse ToResponse(Message m) => new(
        m.Id, m.ConversationId, m.SenderId, m.Body,
        m.Attachments.OrderBy(a => a.SortOrder).Select(a => JobMapper.ToRef(a.Media)).ToList(), m.CreatedAt);

    private ObjectResult ConversationNotFound() => ApiProblem(StatusCodes.Status404NotFound, "Conversation not found");
}
