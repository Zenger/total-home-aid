using System.Text.Json.Serialization;

namespace TotalHomeAid.Api.Catalog;

public enum ServiceType
{
    Cleaning,
    Painting,
    Drywall,
    Flooring,
    Tile,
    Trim,
    DoorsWindows,
    Fence,
    SnowPlowing,
    LawnMowing,
    BrushRemoval,
    Stairs,
    TrashRemoval,
}

/// <summary>How a service is measured, which decides the shape of its measurement.</summary>
public enum MeasurementKind { Area, Walls, Length, Openings, Stairs }

public enum QuestionType { Boolean, Integer, Number, Choice, Text }

public sealed record ServiceQuestion(
    string Key,
    string Label,
    QuestionType Type,
    bool Required,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Options = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Min = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Max = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MaxLength = null);

public sealed record ServiceDefinition(
    ServiceType Type,
    string Label,
    MeasurementKind MeasurementKind,
    bool Outdoor,
    IReadOnlyList<ServiceQuestion> Questions);

/// <summary>The 13 services from the MVP spec. Lengths are in feet; door/window and stair sizes in inches.</summary>
public static class ServiceCatalog
{
    private static readonly ServiceQuestion CeilingIncluded = new("ceilingIncluded", "Is the ceiling included?", QuestionType.Boolean, Required: true);
    private static readonly ServiceQuestion AccessNotes = new("accessNotes", "Access notes", QuestionType.Text, Required: false, MaxLength: 500);
    private static readonly ServiceQuestion Slope = new("slope", "Is the ground flat or sloped?", QuestionType.Choice, Required: true, Options: ["Flat", "Sloped"]);

    public static readonly IReadOnlyList<ServiceDefinition> All =
    [
        new(ServiceType.Cleaning, "Cleaning", MeasurementKind.Area, false, []),
        new(ServiceType.Painting, "Painting", MeasurementKind.Walls, false,
            [CeilingIncluded, new("coats", "Number of coats", QuestionType.Integer, Required: true, Min: 1, Max: 4)]),
        new(ServiceType.Drywall, "Drywall", MeasurementKind.Walls, false, [CeilingIncluded]),
        new(ServiceType.Flooring, "Flooring / carpet", MeasurementKind.Area, false, []),
        new(ServiceType.Tile, "Tile", MeasurementKind.Area, false,
            [new("material", "Tile material", QuestionType.Text, Required: true, MaxLength: 100)]),
        new(ServiceType.Trim, "Trim", MeasurementKind.Length, false,
            [new("profile", "Trim profile", QuestionType.Text, Required: true, MaxLength: 100)]),
        new(ServiceType.DoorsWindows, "Doors & windows", MeasurementKind.Openings, false, []),
        new(ServiceType.Fence, "Fence", MeasurementKind.Length, true,
            [new("heightFt", "Fence height (ft)", QuestionType.Number, Required: true, Min: 1, Max: 20), AccessNotes]),
        new(ServiceType.SnowPlowing, "Snow plowing", MeasurementKind.Area, true, [Slope, AccessNotes]),
        new(ServiceType.LawnMowing, "Lawn mowing", MeasurementKind.Area, true, [Slope, AccessNotes]),
        new(ServiceType.BrushRemoval, "Brush / tree removal", MeasurementKind.Area, true, [AccessNotes]),
        new(ServiceType.Stairs, "Stairs", MeasurementKind.Stairs, false, []),
        new(ServiceType.TrashRemoval, "Trash removal", MeasurementKind.Area, false, []),
    ];

    private static readonly Dictionary<ServiceType, ServiceDefinition> ByType = All.ToDictionary(s => s.Type);

    public static ServiceDefinition Get(ServiceType type) => ByType[type];
}
