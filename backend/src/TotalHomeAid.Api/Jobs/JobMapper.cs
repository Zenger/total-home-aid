using TotalHomeAid.Api.Catalog;
using TotalHomeAid.Api.Contracts;
using TotalHomeAid.Api.Data;
using TotalHomeAid.Api.Notifications;

namespace TotalHomeAid.Api.Jobs;

public static class JobMapper
{
    public static MediaRef ToRef(MediaFile media) =>
        new(media.Id, media.Kind, $"/media/{media.Id}", $"/media/{media.Id}/thumbnail");

    public static JobResponse ToResponse(Job job, bool showAddress, CustomerJobInfo? customer = null, ContractorJobInfo? contractor = null)
    {
        var services = job.Services.OrderBy(s => s.SortOrder).Select(s =>
        {
            var definition = ServiceCatalog.Get(s.ServiceType);
            var photos = job.Media.Where(m => m.JobServiceId == s.Id).OrderBy(m => m.SortOrder).Select(m => ToRef(m.Media)).ToList();
            return new JobServiceResponse(s.Id, s.ServiceType, definition.Label, definition.MeasurementKind, s.Method, s.Measurement,
                MeasurementMath.Summarize(definition.MeasurementKind, s.Measurement), s.Answers, s.Confidence, photos);
        }).ToList();

        var address = showAddress && job.Address is { } a
            ? new AddressResponse(a.Line1, a.Line2, a.City, a.Region, a.PostalCode)
            : null;

        return new JobResponse(
            job.Id, JobTitles.For(job), job.Name, job.PropertyType, job.Status, job.Confidence,
            address, job.Address is not null, AddressHidden: job.Address is not null && address is null,
            services,
            job.Media.Where(m => m.JobServiceId == null).OrderBy(m => m.SortOrder).Select(m => ToRef(m.Media)).ToList(),
            job.Notes, job.BelongingsInWorkArea, job.PreferredStart, job.PreferredEnd,
            Assumptions(job), job.ScopeHash, job.CreatedAt, job.CancelledAt, job.CompletedAt,
            customer, contractor);
    }

    public static JobAcceptanceResponse ToResponse(JobAcceptance a) =>
        new(a.AcceptedAt, a.ClientAcceptedAt, a.AppVersion, a.TermsVersion, a.ClientScopeHash);

    /// <summary>The assumptions shown on the scope review and the PDF.</summary>
    public static IReadOnlyList<string> Assumptions(Job job)
    {
        var list = new List<string> { "Measurements are estimates; the contractor may confirm them on site." };
        foreach (var s in job.Services.OrderBy(s => s.SortOrder))
        {
            var label = ServiceCatalog.Get(s.ServiceType).Label;
            if (s.Confidence == Confidence.Low) list.Add($"{label}: measurements were typed in without photos.");
            if (s.Answers.TryGetValue("ceilingIncluded", out var ceiling) && ceiling.ValueKind == System.Text.Json.JsonValueKind.False)
            {
                list.Add($"{label}: the ceiling is not included.");
            }
        }
        list.Add(job.BelongingsInWorkArea
            ? "Furniture or belongings are in the work area."
            : "The work area will be clear of furniture and belongings.");
        list.Add(job.PreferredStart is null ? "Dates are flexible." : "Work is requested within the preferred dates.");
        return list;
    }

    public static string DisplayName(AppUser user, bool fullLastName = false) =>
        user.DeletedAt is not null ? "Deleted user"
        : fullLastName || user.LastName.Length == 0 ? $"{user.FirstName} {user.LastName}".Trim()
        : $"{user.FirstName} {user.LastName[0]}.";
}
