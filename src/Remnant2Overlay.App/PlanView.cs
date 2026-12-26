using System.Windows.Media;
using Remnant2Overlay.SaveReader;

namespace Remnant2Overlay.App;

/// <param name="Letter">Marks a room with a world stone or door; what's there is in the list below the plan.</param>
public sealed record PlanRoomView(double X, double Y, double Size, string? Letter, string? Places);

/// <summary>A numbered item on a floor plan. X and Y are the top left of its dot.</summary>
public sealed record PlanItemView(int Number, string Name, double X, double Y, bool IsNew, string? ItemId, string Tooltip);

/// <summary>An area's floor plan, scaled to fit the window.</summary>
public sealed class PlanView
{
    private const double MaxWidth = 620, MaxHeight = 440, Dot = 20;

    public PlanView(string area, bool isHere, AreaPlan plan, Func<PlanItem, (bool IsNew, string Tooltip)> describe)
    {
        double scale = Math.Min(MaxWidth / plan.Width, MaxHeight / plan.Height);
        Title = area;
        Detail = isHere ? "your last checkpoint is here" : null;
        (Width, Height) = (plan.Width * scale, plan.Height * scale);
        Zoom = new ScaleTransform(scale, scale);
        Zoom.Freeze();
        Trail = plan.Trail;
        int letter = 0;
        Rooms = plan.Rooms.Select(r => new PlanRoomView(r.X * scale, r.Y * scale, r.Size * scale,
            r.Labels.Count == 0 ? null : ((char)('A' + letter++)).ToString(), r.Labels.Count == 0 ? null : string.Join(", ", r.Labels))).ToList();
        Items = plan.Items.Select(i => (Item: i, Info: describe(i))).OrderByDescending(i => i.Info.IsNew)
            .Select((i, n) => new PlanItemView(n + 1, i.Item.Name, i.Item.X * scale - Dot / 2, i.Item.Y * scale - Dot / 2, i.Info.IsNew, i.Item.Id, i.Info.Tooltip))
            .ToList();
        (LatestX, LatestY) = ((plan.LatestX ?? 0) * scale - 6, (plan.LatestY ?? 0) * scale - 6);
        HasLatest = plan.LatestX is not null;
    }

    public string Title { get; }
    public string? Detail { get; }
    public double Width { get; }
    public double Height { get; }
    public ScaleTransform Zoom { get; }
    public string Trail { get; }
    public IReadOnlyList<PlanRoomView> Rooms { get; }
    public IReadOnlyList<PlanRoomView> Places => Rooms.Where(r => r.Letter is not null).ToList();
    public IReadOnlyList<PlanItemView> Items { get; }
    public double LatestX { get; }
    public double LatestY { get; }
    public bool HasLatest { get; }
    public string? NoItems => Items.Count == 0 ? "No items with a known spot are left here." : null;
}
