using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TotalHomeAid.Api.Catalog;
using TotalHomeAid.Api.Contracts;
using TotalHomeAid.Api.Data;
using TotalHomeAid.Api.Options;

namespace TotalHomeAid.Api.Jobs;

/// <summary>Validates a submitted job against the service catalog and builds it, with confidence and scope hash.</summary>
public sealed class JobScopeBuilder(AppDbContext db, IOptions<TermsOptions> terms, TimeProvider time)
{
    public const int MaxPhotosPerService = 10;
    public const int MaxExtraMedia = 20;
    private const int MaxSections = 50;

    /// <summary>Returns the job (not yet saved) and the media it uses, or null with errors in <paramref name="errors"/>.</summary>
    public async Task<(Job Job, List<MediaFile> Media)?> BuildAsync(
        CreateJobRequest request, Guid customerId, string? ipAddress, ModelStateDictionary errors, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);

        // ---- Acceptance ----
        var acceptance = request.Acceptance!;
        if (!acceptance.ScopeConfirmed) errors.AddModelError("acceptance.scopeConfirmed", "Confirm the scope accurately represents the work requested.");
        if (!acceptance.DepositAcknowledged) errors.AddModelError("acceptance.depositAcknowledged", "Acknowledge that contractors may ask for a deposit.");
        if (!acceptance.PaymentTermsAcknowledged) errors.AddModelError("acceptance.paymentTermsAcknowledged", "Acknowledge that payment terms are between you and the contractor.");
        if (!acceptance.NonPaymentAcknowledged) errors.AddModelError("acceptance.nonPaymentAcknowledged", "Acknowledge that not paying may limit future use.");
        if (acceptance.TermsVersion != terms.Value.CurrentVersion)
        {
            errors.AddModelError("acceptance.termsVersion", $"The terms have changed (current version {terms.Value.CurrentVersion}). Review and accept them again.");
        }

        // ---- Dates ----
        var start = request.PreferredStart;
        var end = request.PreferredEnd;
        if (start is null && end is not null) errors.AddModelError("preferredStart", "Choose a start date.");
        if (start is not null && start < today) errors.AddModelError("preferredStart", "The start date can't be in the past.");
        if (start is not null && end is not null && end < start) errors.AddModelError("preferredEnd", "The end date must be on or after the start date.");
        if (start is not null) end ??= start;

        // ---- Services ----
        var services = new List<JobService>();
        var seen = new HashSet<ServiceType>();
        var photoIdsByService = new List<IReadOnlyList<Guid>>();
        for (var i = 0; i < request.Services.Count; i++)
        {
            var item = request.Services[i];
            var prefix = $"services[{i}]";
            if (item?.Service is not { } type || item.Method is not { } method || item.Measurement is null) continue; // [Required] already reported
            if (!seen.Add(type)) { errors.AddModelError($"{prefix}.service", "Each service can only be added once."); continue; }

            var definition = ServiceCatalog.Get(type);
            var measurement = ValidateMeasurement(definition.MeasurementKind, item.Measurement, $"{prefix}.measurement", errors);
            var answers = ValidateAnswers(definition, item.Answers, $"{prefix}.answers", errors);
            var photoIds = (item.PhotoIds ?? []).Distinct().ToList();
            if (photoIds.Count > MaxPhotosPerService) errors.AddModelError($"{prefix}.photoIds", $"Attach at most {MaxPhotosPerService} photos per service.");
            photoIdsByService.Add(photoIds);

            services.Add(new JobService
            {
                Id = Guid.CreateVersion7(),
                ServiceType = type,
                Method = method,
                Measurement = measurement ?? item.Measurement,
                Answers = answers,
                Confidence = ConfidenceFor(method, photoIds.Count),
                SortOrder = services.Count,
            });
        }

        // ---- Media ----
        var extraIds = (request.MediaIds ?? []).Distinct().ToList();
        if (extraIds.Count > MaxExtraMedia) errors.AddModelError("mediaIds", $"Attach at most {MaxExtraMedia} photos and videos.");
        var allIds = photoIdsByService.SelectMany(x => x).Concat(extraIds).ToList();
        if (allIds.Count != allIds.Distinct().Count()) errors.AddModelError("mediaIds", "Each photo or video can only be used once.");

        var media = await db.MediaFiles
            .Where(m => allIds.Contains(m.Id) && m.OwnerId == customerId && m.AttachedAt == null)
            .ToListAsync(ct);
        var mediaById = media.ToDictionary(m => m.Id);
        if (allIds.Any(id => !mediaById.ContainsKey(id)))
        {
            errors.AddModelError("mediaIds", "Some photos or videos weren't found or are already used. Upload them again.");
        }
        for (var i = 0; i < photoIdsByService.Count; i++)
        {
            if (photoIdsByService[i].Any(id => mediaById.TryGetValue(id, out var m) && m.Kind != MediaKind.Photo))
            {
                errors.AddModelError($"services[{i}].photoIds", "Only photos can be attached to a measurement.");
            }
        }

        if (!errors.IsValid) return null;

        var job = new Job
        {
            Id = Guid.CreateVersion7(),
            CustomerId = customerId,
            Name = Clean(request.Name),
            PropertyType = request.PropertyType!.Value,
            Status = JobStatus.Open,
            Address = request.Address is { } a ? new JobAddress
            {
                Line1 = a.Line1.Trim(),
                Line2 = Clean(a.Line2),
                City = a.City.Trim(),
                Region = a.Region.Trim(),
                PostalCode = a.PostalCode.Trim().ToUpperInvariant(),
            } : null,
            Notes = Clean(request.Notes),
            BelongingsInWorkArea = request.BelongingsInWorkArea,
            PreferredStart = start,
            PreferredEnd = end,
            Confidence = services.Min(s => s.Confidence),
            Services = services,
            CreatedAt = now,
        };

        var sort = 0;
        for (var i = 0; i < services.Count; i++)
        {
            foreach (var id in photoIdsByService[i])
            {
                job.Media.Add(new JobMedia { JobId = job.Id, MediaId = id, JobServiceId = services[i].Id, SortOrder = sort++ });
            }
        }
        foreach (var id in extraIds)
        {
            job.Media.Add(new JobMedia { JobId = job.Id, MediaId = id, SortOrder = sort++ });
        }

        job.ScopeHash = ComputeScopeHash(job);
        job.Acceptance = new JobAcceptance
        {
            AcceptedAt = now,
            ClientAcceptedAt = acceptance.AcceptedAt,
            AppVersion = acceptance.AppVersion.Trim(),
            TermsVersion = acceptance.TermsVersion,
            ClientScopeHash = Clean(acceptance.ScopeHash),
            IpAddress = ipAddress,
        };
        return (job, media);
    }

    /// <summary>High = AR plus a photo; Medium = AR without a photo, or typed with a photo; Low = typed with no photo.</summary>
    public static Confidence ConfidenceFor(MeasurementMethod method, int photoCount) => (method, photoCount > 0) switch
    {
        (MeasurementMethod.Ar, true) => Confidence.High,
        (MeasurementMethod.Ar, false) or (MeasurementMethod.Manual, true) => Confidence.Medium,
        _ => Confidence.Low,
    };

    /// <summary>SHA-256 over a canonical JSON form of the scope the customer accepted.</summary>
    public static string ComputeScopeHash(Job job)
    {
        var canonical = new
        {
            job.Name,
            job.PropertyType,
            job.Address,
            job.Notes,
            job.BelongingsInWorkArea,
            job.PreferredStart,
            job.PreferredEnd,
            Services = job.Services.OrderBy(s => s.SortOrder).Select(s => new
            {
                s.ServiceType,
                s.Method,
                s.Measurement,
                Answers = s.Answers.OrderBy(a => a.Key, StringComparer.Ordinal).ToDictionary(),
                Photos = job.Media.Where(m => m.JobServiceId == s.Id).OrderBy(m => m.SortOrder).Select(m => m.MediaId),
            }),
            Media = job.Media.Where(m => m.JobServiceId == null).OrderBy(m => m.SortOrder).Select(m => m.MediaId),
        };
        var json = JsonSerializer.Serialize(canonical, JsonColumn.Options);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    private static MeasurementData? ValidateMeasurement(MeasurementKind kind, MeasurementData m, string prefix, ModelStateDictionary errors)
    {
        var errorCount = errors.ErrorCount;
        void Error(string field, string message) => errors.AddModelError($"{prefix}.{field}", message);
        void Range(string field, decimal value, decimal min, decimal max, string unit)
        {
            if (value <= min || value > max) Error(field, $"Must be more than {min} and at most {max} {unit}.");
        }
        bool CheckList<T>(IReadOnlyList<T>? list, string field)
        {
            if (list is null || list.Count == 0) { Error(field, "Add at least one measurement."); return false; }
            if (list.Count > MaxSections) { Error(field, $"At most {MaxSections} entries."); return false; }
            return true;
        }
        void Unexpected(object? value, string field)
        {
            if (value is not null) Error(field, $"Not used for {kind} measurements.");
        }

        Unexpected(kind == MeasurementKind.Area ? null : m.Areas, "areas");
        Unexpected(kind == MeasurementKind.Walls ? null : m.Walls, "walls");
        Unexpected(kind == MeasurementKind.Length ? null : m.Runs, "runs");
        Unexpected(kind == MeasurementKind.Openings ? null : m.Openings, "openings");
        Unexpected(kind == MeasurementKind.Stairs ? null : m.Stairs, "stairs");

        var result = m;
        switch (kind)
        {
            case MeasurementKind.Area when CheckList(m.Areas, "areas"):
                var areas = new List<AreaSection>();
                for (var i = 0; i < m.Areas!.Count; i++)
                {
                    var a = m.Areas[i];
                    if (a.LengthFt is { } l && a.WidthFt is { } w)
                    {
                        Range($"areas[{i}].lengthFt", l, 0, 10_000, "ft");
                        Range($"areas[{i}].widthFt", w, 0, 10_000, "ft");
                        a = a with { AreaSqFt = Math.Round(l * w, 2) };
                    }
                    else if (a.AreaSqFt is { } area)
                    {
                        Range($"areas[{i}].areaSqFt", area, 0, 10_000_000, "sq ft");
                    }
                    else
                    {
                        Error($"areas[{i}]", "Give length and width, or the area.");
                    }
                    areas.Add(a with { Label = Clean(a.Label) });
                }
                result = m with { Areas = areas };
                break;
            case MeasurementKind.Walls when CheckList(m.Walls, "walls"):
                for (var i = 0; i < m.Walls!.Count; i++)
                {
                    Range($"walls[{i}].widthFt", m.Walls[i].WidthFt, 0, 1_000, "ft");
                    Range($"walls[{i}].heightFt", m.Walls[i].HeightFt, 0, 100, "ft");
                }
                result = m with { Walls = m.Walls.Select(w => w with { Label = Clean(w.Label) }).ToList() };
                break;
            case MeasurementKind.Length when CheckList(m.Runs, "runs"):
                for (var i = 0; i < m.Runs!.Count; i++) Range($"runs[{i}].lengthFt", m.Runs[i].LengthFt, 0, 10_000, "ft");
                result = m with { Runs = m.Runs.Select(r => r with { Label = Clean(r.Label) }).ToList() };
                break;
            case MeasurementKind.Openings when CheckList(m.Openings, "openings"):
                for (var i = 0; i < m.Openings!.Count; i++)
                {
                    var o = m.Openings[i];
                    Range($"openings[{i}].widthIn", o.WidthIn, 0, 600, "in");
                    Range($"openings[{i}].heightIn", o.HeightIn, 0, 600, "in");
                    if (o.Quantity is < 1 or > 100) Error($"openings[{i}].quantity", "Must be between 1 and 100.");
                }
                break;
            case MeasurementKind.Stairs:
                if (m.Stairs is not { } s) { Error("stairs", "Add the stair measurements."); break; }
                Range("stairs.totalRiseIn", s.TotalRiseIn, 0, 1_200, "in");
                if (s.Steps is < 1 or > 200) Error("stairs.steps", "Must be between 1 and 200.");
                Range("stairs.treadDepthIn", s.TreadDepthIn, 0, 60, "in");
                if (s.HandrailLengthFt is { } rail) Range("stairs.handrailLengthFt", rail, 0, 1_000, "ft");
                break;
        }
        return errors.ErrorCount == errorCount ? result : null;
    }

    private static Dictionary<string, JsonElement> ValidateAnswers(
        ServiceDefinition definition, Dictionary<string, JsonElement>? answers, string prefix, ModelStateDictionary errors)
    {
        answers ??= [];
        var result = new Dictionary<string, JsonElement>();
        foreach (var key in answers.Keys.Where(k => definition.Questions.All(q => q.Key != k)))
        {
            errors.AddModelError($"{prefix}.{key}", $"{definition.Label} has no question '{key}'.");
        }

        foreach (var q in definition.Questions)
        {
            var field = $"{prefix}.{q.Key}";
            if (!answers.TryGetValue(q.Key, out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                || (value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString())))
            {
                if (q.Required) errors.AddModelError(field, $"Answer: {q.Label}");
                continue;
            }

            object? normalized = q.Type switch
            {
                QuestionType.Boolean when value.ValueKind is JsonValueKind.True or JsonValueKind.False => value.GetBoolean(),
                QuestionType.Integer when value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) && InRange(q, n) => n,
                QuestionType.Number when value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var d) && InRange(q, d) => d,
                QuestionType.Choice when value.ValueKind == JsonValueKind.String =>
                    q.Options!.FirstOrDefault(o => string.Equals(o, value.GetString()!.Trim(), StringComparison.OrdinalIgnoreCase)),
                QuestionType.Text when value.ValueKind == JsonValueKind.String && value.GetString()!.Trim().Length <= (q.MaxLength ?? 500) =>
                    value.GetString()!.Trim(),
                _ => null,
            };
            if (normalized is null)
            {
                errors.AddModelError(field, q.Type switch
                {
                    QuestionType.Boolean => "Must be true or false.",
                    QuestionType.Integer or QuestionType.Number => $"Must be a number between {q.Min} and {q.Max}.",
                    QuestionType.Choice => $"Must be one of: {string.Join(", ", q.Options!)}.",
                    _ => $"Must be text of at most {q.MaxLength ?? 500} characters.",
                });
                continue;
            }
            result[q.Key] = JsonSerializer.SerializeToElement(normalized, JsonColumn.Options);
        }
        return result;
    }

    private static bool InRange(ServiceQuestion q, decimal value) => (q.Min is null || value >= q.Min) && (q.Max is null || value <= q.Max);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
