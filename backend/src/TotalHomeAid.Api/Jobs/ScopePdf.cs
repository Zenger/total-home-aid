using System.Globalization;
using System.Text.Json;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using TotalHomeAid.Api.Catalog;
using TotalHomeAid.Api.Contracts;

namespace TotalHomeAid.Api.Jobs;

/// <summary>Renders the accepted scope as a PDF, in the same order as the review screen.</summary>
public static class ScopePdf
{
    public static byte[] Render(JobResponse job, JobAcceptanceResponse? acceptance)
    {
        var culture = CultureInfo.GetCultureInfo("en-US");
        return Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.Letter);
            page.Margin(40);
            page.DefaultTextStyle(t => t.FontSize(10));

            page.Header().Column(col =>
            {
                col.Item().Text("TotalHomeAid — Job scope").FontSize(9).FontColor(Colors.Grey.Darken1);
                col.Item().Text(job.Title).FontSize(18).Bold();
                col.Item().Text($"{job.PropertyType} · Overall confidence: {job.Confidence} · Status: {job.Status}");
            });

            page.Content().PaddingVertical(12).Column(col =>
            {
                col.Spacing(10);

                Section(col, "Job", c =>
                {
                    c.Item().Text(job.Address is { } a
                        ? $"Address: {a.Line1}{(a.Line2 is null ? "" : ", " + a.Line2)}, {a.City}, {a.Region} {a.PostalCode}"
                        : job.AddressHidden ? "Address: shared once the customer accepts your quote" : "Address: not provided");
                    c.Item().Text(job.PreferredStart is { } start
                        ? $"Preferred dates: {start.ToString("MMM d, yyyy", culture)} – {job.PreferredEnd!.Value.ToString("MMM d, yyyy", culture)}"
                        : "Dates: flexible");
                    c.Item().Text($"Submitted: {job.CreatedAt.ToString("MMM d, yyyy HH:mm 'UTC'", culture)}");
                });

                foreach (var s in job.Services)
                {
                    Section(col, $"{s.Label} — {s.Summary.Display}", c =>
                    {
                        c.Item().Text($"Measured with {(s.Method == Data.MeasurementMethod.Ar ? "AR" : "typed entry")} · Confidence: {s.Confidence} · Photos: {s.Photos.Count}");
                        foreach (var line in DetailLines(s.Measurement)) c.Item().Text("• " + line);
                        var questions = ServiceCatalog.Get(s.Service).Questions;
                        foreach (var (key, value) in s.Answers)
                        {
                            var label = questions.FirstOrDefault(q => q.Key == key)?.Label ?? key;
                            c.Item().Text($"{label}: {FormatAnswer(value)}");
                        }
                    });
                }

                Section(col, "Details", c =>
                {
                    c.Item().Text($"Notes: {job.Notes ?? "none"}");
                    c.Item().Text($"Extra photos and videos: {job.Media.Count}");
                });

                Section(col, "Assumptions", c =>
                {
                    foreach (var assumption in job.Assumptions) c.Item().Text("• " + assumption);
                });

                if (acceptance is not null)
                {
                    Section(col, "Customer acceptance", c =>
                    {
                        c.Item().Text($"Accepted: {acceptance.AcceptedAt.ToString("MMM d, yyyy HH:mm:ss 'UTC'", culture)} · Terms version {acceptance.TermsVersion} · App {acceptance.AppVersion}");
                    });
                }
            });

            page.Footer().Row(row =>
            {
                row.RelativeItem().Text($"Scope fingerprint: {job.ScopeHash}").FontSize(7).FontColor(Colors.Grey.Darken1);
                row.ConstantItem(60).AlignRight().Text(t =>
                {
                    t.DefaultTextStyle(x => x.FontSize(8));
                    t.CurrentPageNumber();
                    t.Span(" / ");
                    t.TotalPages();
                });
            });
        })).GeneratePdf();
    }

    private static void Section(ColumnDescriptor col, string title, Action<ColumnDescriptor> content) =>
        col.Item().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).PaddingBottom(8).Column(c =>
        {
            c.Spacing(3);
            c.Item().Text(title).FontSize(12).SemiBold();
            content(c);
        });

    private static IEnumerable<string> DetailLines(MeasurementData m)
    {
        static string F(decimal v) => Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture);
        static string L(string? label, int i, string fallback) => label ?? $"{fallback} {i + 1}";

        foreach (var (a, i) in (m.Areas ?? []).Select((a, i) => (a, i)))
            yield return a.LengthFt is { } l && a.WidthFt is { } w
                ? $"{L(a.Label, i, "Area")}: {F(l)} × {F(w)} ft = {F(a.AreaSqFt ?? 0)} sq ft"
                : $"{L(a.Label, i, "Area")}: {F(a.AreaSqFt ?? 0)} sq ft";
        foreach (var (w, i) in (m.Walls ?? []).Select((w, i) => (w, i)))
            yield return $"{L(w.Label, i, "Wall")}: {F(w.WidthFt)} × {F(w.HeightFt)} ft";
        foreach (var (r, i) in (m.Runs ?? []).Select((r, i) => (r, i)))
            yield return $"{L(r.Label, i, "Run")}: {F(r.LengthFt)} ft";
        foreach (var o in m.Openings ?? [])
            yield return $"{o.Quantity} × {o.Kind}: {F(o.WidthIn)} × {F(o.HeightIn)} in";
        if (m.Stairs is { } s)
            yield return $"{s.Steps} steps, total rise {F(s.TotalRiseIn)} in, tread {F(s.TreadDepthIn)} in"
                + (s.HandrailLengthFt is { } rail ? $", handrail {F(rail)} ft" : "");
    }

    private static string FormatAnswer(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => "Yes",
        JsonValueKind.False => "No",
        JsonValueKind.String => value.GetString()!,
        _ => value.GetRawText(),
    };
}
