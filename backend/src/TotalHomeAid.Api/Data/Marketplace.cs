using System.Text.Json;
using TotalHomeAid.Api.Catalog;

namespace TotalHomeAid.Api.Data;

public enum PropertyType { Residential, Commercial }

public enum JobStatus { Open, QuoteAccepted, Completed, Cancelled }

/// <summary>Ordered low → high so the overall job confidence is the minimum of its services.</summary>
public enum Confidence { Low, Medium, High }

public enum MeasurementMethod { Ar, Manual }

public enum MediaKind { Photo, Video }

public enum QuoteStatus
{
    Pending,
    Accepted,
    Declined,
    /// <summary>Another quote was accepted, or the job was cancelled.</summary>
    Closed,
}

public enum QuoteAvailability { CustomerDates, SuggestedDates }

public enum DevicePlatform { Android, Ios }

public sealed class Job
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public AppUser Customer { get; set; } = null!;
    public string? Name { get; set; }
    public PropertyType PropertyType { get; set; }
    public JobStatus Status { get; set; }
    public JobAddress? Address { get; set; }
    public string? Notes { get; set; }
    public bool BelongingsInWorkArea { get; set; }
    public DateOnly? PreferredStart { get; set; }
    public DateOnly? PreferredEnd { get; set; }
    public Confidence Confidence { get; set; }

    /// <summary>SHA-256 of the canonical scope as stored on the server.</summary>
    public string ScopeHash { get; set; } = "";
    public JobAcceptance Acceptance { get; set; } = new();

    public Guid? AcceptedQuoteId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    public List<JobService> Services { get; set; } = [];
    public List<JobMedia> Media { get; set; } = [];
    public List<Quote> Quotes { get; set; } = [];
}

public sealed class JobAddress
{
    public string Line1 { get; set; } = "";
    public string? Line2 { get; set; }
    public string City { get; set; } = "";
    public string Region { get; set; } = "";
    public string PostalCode { get; set; } = "";
}

/// <summary>The customer's acceptance of the scope and payment terms when submitting.</summary>
public sealed class JobAcceptance
{
    public DateTimeOffset AcceptedAt { get; set; }
    public DateTimeOffset? ClientAcceptedAt { get; set; }
    public string AppVersion { get; set; } = "";
    public string TermsVersion { get; set; } = "";
    /// <summary>The fingerprint the app computed, kept as submitted.</summary>
    public string? ClientScopeHash { get; set; }
    public string? IpAddress { get; set; }
}

public sealed class JobService
{
    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public ServiceType ServiceType { get; set; }
    public MeasurementMethod Method { get; set; }
    public MeasurementData Measurement { get; set; } = new(null, null, null, null, null);
    public Dictionary<string, JsonElement> Answers { get; set; } = [];
    public Confidence Confidence { get; set; }
    public int SortOrder { get; set; }
}

/// <summary>Links media to a job; <see cref="JobServiceId"/> is set for measurement photos.</summary>
public sealed class JobMedia
{
    public Guid JobId { get; set; }
    public Guid MediaId { get; set; }
    public MediaFile Media { get; set; } = null!;
    public Guid? JobServiceId { get; set; }
    public int SortOrder { get; set; }
}

public sealed class MediaFile
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public MediaKind Kind { get; set; }
    public string ContentType { get; set; } = "";
    public long SizeBytes { get; set; }
    public string StorageKey { get; set; } = "";
    public string? ThumbnailKey { get; set; }
    public string? ThumbnailContentType { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Set once used by a job or message. Unattached uploads are cleaned up after a day.</summary>
    public DateTimeOffset? AttachedAt { get; set; }
}

public sealed class Quote
{
    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public Job Job { get; set; } = null!;
    public Guid ContractorId { get; set; }
    public AppUser Contractor { get; set; } = null!;
    public long PriceCents { get; set; }
    public QuoteAvailability Availability { get; set; }
    public DateOnly? SuggestedStart { get; set; }
    public DateOnly? SuggestedEnd { get; set; }
    public string? Notes { get; set; }
    public QuoteStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
}

/// <summary>A chat between a job's customer and one contractor.</summary>
public sealed class Conversation
{
    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public Job Job { get; set; } = null!;
    public Guid CustomerId { get; set; }
    public AppUser Customer { get; set; } = null!;
    public Guid ContractorId { get; set; }
    public AppUser Contractor { get; set; } = null!;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastMessageAt { get; set; }
    public DateTimeOffset? CustomerLastReadAt { get; set; }
    public DateTimeOffset? ContractorLastReadAt { get; set; }
    public List<Message> Messages { get; set; } = [];
}

public sealed class Message
{
    public Guid Id { get; set; }
    public Guid ConversationId { get; set; }
    public Conversation Conversation { get; set; } = null!;
    public Guid SenderId { get; set; }
    public string? Body { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public List<MessageAttachment> Attachments { get; set; } = [];
}

public sealed class MessageAttachment
{
    public Guid MessageId { get; set; }
    public Guid MediaId { get; set; }
    public MediaFile Media { get; set; } = null!;
    public int SortOrder { get; set; }
}

public sealed class ContractorService
{
    public Guid ContractorId { get; set; }
    public ServiceType ServiceType { get; set; }
}

/// <summary>A push token, tied to the sign-in it was registered from so signing out stops pushes.</summary>
public sealed class DeviceToken
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid SessionId { get; set; }
    public UserSession Session { get; set; } = null!;
    public string Token { get; set; } = "";
    public DevicePlatform Platform { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
}
