using Remnant2Overlay.SaveReader;

namespace Remnant2Overlay.App;

/// <summary>An item or quest item listed on an area of the map.</summary>
public sealed record MapRow(string Text, RunItemStatus Status, string? ItemId, string Tooltip)
{
    /// <summary>It's in this run and still to get.</summary>
    public bool Spawned => Status is RunItemStatus.Available or RunItemStatus.NeedsPrerequisite;
}

/// <summary>An area of the map, with what's there.</summary>
public sealed class MapBox(AreaBox at, RunLocation location, bool isHere, IReadOnlyList<MapRow> rows, string? leadsOut, string? footer)
{
    private const double RowHeight = 18, Padding = 16, TitleHeight = 20;

    public double X => at.X;
    public double Y => at.Y;
    public double Width => at.Width;
    public double Height => at.Height;
    public string Name => location.Name;
    public bool IsHere => isHere;
    public string? Stones => StonesOf(location);
    public IReadOnlyList<MapRow> Rows => rows;
    /// <summary>Doors to areas that aren't in this world's map.</summary>
    public string? LeadsOut => leadsOut;
    /// <summary>The area with its floor plan, when there is one to show.</summary>
    public RunLocation Location => location;
    public bool HasPlan => location.Plan is not null;
    public string? Footer => footer;

    public static double HeightFor(RunLocation location, bool isHere, int rows, string? leadsOut, string? footer) =>
        Padding + TitleHeight + (rows + (isHere ? 1 : 0) + (StonesOf(location) is null ? 0 : 1) + (leadsOut is null ? 0 : 1) + (footer is null ? 0 : 1) + (location.Plan is null ? 0 : 1)) * RowHeight;

    private static string? StonesOf(RunLocation location) =>
        location.WorldStones.Count == 0 ? null : "World stone: " + string.Join(", ", location.WorldStones);
}

/// <summary>One world of the run: its areas and how they connect.</summary>
public sealed record MapZone(string Title, string Detail, double Width, double Height, IReadOnlyList<MapBox> Boxes, IReadOnlyList<string> Links,
    IReadOnlyList<MapRow> NotRolled)
{
    public string NotRolledTitle => $"Didn't spawn in this run ({NotRolled.Count})";
    public bool HasNotRolled => NotRolled.Count > 0;
}
