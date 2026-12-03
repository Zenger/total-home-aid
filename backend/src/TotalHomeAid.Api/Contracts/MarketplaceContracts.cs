using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using TotalHomeAid.Api.Catalog;
using TotalHomeAid.Api.Data;

namespace TotalHomeAid.Api.Contracts;

// ---- Catalog ----
public sealed record TermsResponse(string CurrentVersion, IReadOnlyList<string> PaymentAcknowledgements);

// ---- Contractor profile ----
public sealed record ContractorServicesRequest([Required, MinLength(1)] IReadOnlyList<ServiceType> Services);
public sealed record ContractorServicesResponse(IReadOnlyList<ServiceType> Services);

// ---- Media ----
public sealed record MediaResponse(Guid Id, MediaKind Kind, string ContentType, long SizeBytes, string Url, string ThumbnailUrl, DateTimeOffset CreatedAt);
public sealed record MediaRef(Guid Id, MediaKind Kind, string Url, string ThumbnailUrl);

// ---- Jobs ----
public sealed record AddressRequest(
    [Required, MaxLength(200)] string Line1,
    [MaxLength(200)] string? Line2,
    [Required, MaxLength(100)] string City,
    [Required, MaxLength(100)] string Region,
    [Required, MaxLength(20)] string PostalCode);

public sealed record JobServiceRequest(
    [Required] ServiceType? Service,
    [Required] MeasurementMethod? Method,
    [Required] MeasurementData? Measurement,
    Dictionary<string, JsonElement>? Answers,
    IReadOnlyList<Guid>? PhotoIds);

public sealed record JobAcceptanceRequest(
    bool ScopeConfirmed,
    bool DepositAcknowledged,
    bool PaymentTermsAcknowledged,
    bool NonPaymentAcknowledged,
    [Required, MaxLength(50)] string TermsVersion,
    [Required, MaxLength(50)] string AppVersion,
    [MaxLength(128)] string? ScopeHash,
    DateTimeOffset? AcceptedAt);

public sealed record CreateJobRequest(
    [MaxLength(120)] string? Name,
    [Required] PropertyType? PropertyType,
    AddressRequest? Address,
    [Required, MinLength(1), MaxLength(13)] IReadOnlyList<JobServiceRequest> Services,
    IReadOnlyList<Guid>? MediaIds,
    [MaxLength(4000)] string? Notes,
    bool BelongingsInWorkArea,
    DateOnly? PreferredStart,
    DateOnly? PreferredEnd,
    [Required] JobAcceptanceRequest? Acceptance);

public sealed record AddressResponse(string Line1, string? Line2, string City, string Region, string PostalCode);

public sealed record JobServiceResponse(
    Guid Id,
    ServiceType Service,
    string Label,
    MeasurementKind MeasurementKind,
    MeasurementMethod Method,
    MeasurementData Measurement,
    MeasurementSummary Summary,
    IReadOnlyDictionary<string, JsonElement> Answers,
    Confidence Confidence,
    IReadOnlyList<MediaRef> Photos);

public sealed record JobAcceptanceResponse(DateTimeOffset AcceptedAt, DateTimeOffset? ClientAcceptedAt, string AppVersion, string TermsVersion, string? ClientScopeHash);

/// <summary>Extra fields only the job's customer sees.</summary>
public sealed record CustomerJobInfo(JobAcceptanceResponse Acceptance, int QuoteCount, int ContractorsMessaged, int UnreadMessages, Guid? AcceptedQuoteId);

public sealed record MyQuoteSummary(Guid Id, QuoteStatus Status, decimal Price);

/// <summary>Extra fields only contractors see.</summary>
public sealed record ContractorJobInfo(string CustomerFirstName, bool InMyServices, MyQuoteSummary? MyQuote, Guid? ConversationId);

public sealed record JobResponse(
    Guid Id,
    string Title,
    string? Name,
    PropertyType PropertyType,
    JobStatus Status,
    Confidence Confidence,
    AddressResponse? Address,
    bool HasAddress,
    bool AddressHidden,
    IReadOnlyList<JobServiceResponse> Services,
    IReadOnlyList<MediaRef> Media,
    string? Notes,
    bool BelongingsInWorkArea,
    DateOnly? PreferredStart,
    DateOnly? PreferredEnd,
    IReadOnlyList<string> Assumptions,
    string ScopeHash,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CancelledAt,
    DateTimeOffset? CompletedAt,
    CustomerJobInfo? Customer,
    ContractorJobInfo? Contractor);

public sealed class PageQuery
{
    [Range(1, int.MaxValue)] public int Page { get; init; } = 1;
    [Range(1, 100)] public int PageSize { get; init; } = 20;
}

public enum JobScope { MyServices, All }
public enum JobTiming { Any, Next7Days, Next30Days }

public sealed class ContractorJobQuery
{
    public JobScope Scope { get; init; } = JobScope.MyServices;
    public PropertyType? PropertyType { get; init; }
    public JobTiming Timing { get; init; } = JobTiming.Any;
    /// <summary>Hide jobs you've already quoted.</summary>
    public bool NeedsQuote { get; init; }
    [Range(1, int.MaxValue)] public int Page { get; init; } = 1;
    [Range(1, 100)] public int PageSize { get; init; } = 20;
}

// ---- Quotes ----
public sealed record SubmitQuoteRequest(
    [Range(typeof(decimal), "1", "10000000")] decimal Price,
    [Required] QuoteAvailability? Availability,
    DateOnly? SuggestedStart,
    DateOnly? SuggestedEnd,
    [MaxLength(2000)] string? Notes);

public sealed record QuoteResponse(
    Guid Id,
    Guid JobId,
    string JobTitle,
    JobStatus JobStatus,
    Guid ContractorId,
    string ContractorName,
    decimal Price,
    QuoteAvailability Availability,
    DateOnly? SuggestedStart,
    DateOnly? SuggestedEnd,
    string? Notes,
    QuoteStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DecidedAt);

// ---- Messaging ----
public sealed record ParticipantResponse(Guid Id, string Name, AccountType AccountType);

public sealed record MessagePreview(Guid Id, Guid SenderId, string? Body, int AttachmentCount, DateTimeOffset CreatedAt);

public sealed record ConversationResponse(
    Guid Id,
    Guid JobId,
    string JobTitle,
    ParticipantResponse OtherParty,
    MessagePreview? LastMessage,
    int UnreadCount,
    bool AddressShared,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastMessageAt);

public sealed record MessageResponse(Guid Id, Guid ConversationId, Guid SenderId, string? Body, IReadOnlyList<MediaRef> Attachments, DateTimeOffset CreatedAt);

public sealed record MessagePage(IReadOnlyList<MessageResponse> Items, bool HasMore);

public sealed record SendMessageRequest(
    [MaxLength(4000)] string? Body,
    [MaxLength(10)] IReadOnlyList<Guid>? MediaIds,
    bool ConfirmAddressShare);

public sealed record UnreadCountResponse(int Unread);

// ---- Devices ----
public sealed record RegisterDeviceRequest([Required, MaxLength(512)] string Token, [Required] DevicePlatform? Platform);
public sealed record DeviceResponse(Guid Id, DevicePlatform Platform, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt, bool CurrentSession);
