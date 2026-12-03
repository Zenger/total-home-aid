using System.Globalization;
using System.Text.Json.Serialization;

namespace TotalHomeAid.Api.Catalog;

/// <summary>
/// One measurement per service. Only the list matching the service's <see cref="MeasurementKind"/> is set.
/// Lengths are in feet; door/window sizes and stair rise/tread in inches.
/// </summary>
public sealed record MeasurementData(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<AreaSection>? Areas,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WallSection>? Walls,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<LengthRun>? Runs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<OpeningSection>? Openings,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StairsMeasurement? Stairs);

/// <summary>An AR shape gives the area directly; a typed entry gives length × width.</summary>
public sealed record AreaSection(string? Label, decimal? LengthFt, decimal? WidthFt, decimal? AreaSqFt);

public sealed record WallSection(string? Label, decimal WidthFt, decimal HeightFt);

public sealed record LengthRun(string? Label, decimal LengthFt);

public enum OpeningKind { Door, Window }

public sealed record OpeningSection(OpeningKind Kind, decimal WidthIn, decimal HeightIn, int Quantity = 1);

public sealed record StairsMeasurement(decimal TotalRiseIn, int Steps, decimal TreadDepthIn, decimal? HandrailLengthFt);

/// <summary>A one-line description of a measurement for cards, e.g. "320 sq ft".</summary>
public sealed record MeasurementSummary(decimal Quantity, string Unit, string Display);

public static class MeasurementMath
{
    public static MeasurementSummary Summarize(MeasurementKind kind, MeasurementData m)
    {
        switch (kind)
        {
            case MeasurementKind.Area:
                var area = m.Areas!.Sum(a => a.AreaSqFt ?? 0);
                return new(area, "sq ft", $"{Fmt(area)} sq ft");
            case MeasurementKind.Walls:
                var wallArea = m.Walls!.Sum(w => w.WidthFt * w.HeightFt);
                var walls = m.Walls!.Count;
                return new(wallArea, "sq ft", $"{walls} wall{(walls == 1 ? "" : "s")} · {Fmt(wallArea)} sq ft");
            case MeasurementKind.Length:
                var length = m.Runs!.Sum(r => r.LengthFt);
                return new(length, "ft", $"{Fmt(length)} linear ft");
            case MeasurementKind.Openings:
                var doors = m.Openings!.Where(o => o.Kind == OpeningKind.Door).Sum(o => o.Quantity);
                var windows = m.Openings!.Where(o => o.Kind == OpeningKind.Window).Sum(o => o.Quantity);
                var parts = new List<string>();
                if (doors > 0) parts.Add($"{doors} door{(doors == 1 ? "" : "s")}");
                if (windows > 0) parts.Add($"{windows} window{(windows == 1 ? "" : "s")}");
                return new(doors + windows, "openings", string.Join(", ", parts));
            case MeasurementKind.Stairs:
                var s = m.Stairs!;
                var display = $"{s.Steps} steps, {Fmt(s.TotalRiseIn)} in rise";
                if (s.HandrailLengthFt is { } rail) display += $", {Fmt(rail)} ft handrail";
                return new(s.Steps, "steps", display);
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    private static string Fmt(decimal value) => Math.Round(value, 1).ToString("0.#", CultureInfo.InvariantCulture);
}
