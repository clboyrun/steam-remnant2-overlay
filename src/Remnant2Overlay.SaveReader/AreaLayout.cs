using System.Globalization;
using System.Text.RegularExpressions;

namespace Remnant2Overlay.SaveReader;

/// <summary>An area to place: its name, the names its doors lead to, and how high its box is.</summary>
public sealed record AreaNode(string Name, IReadOnlyList<string> Connections, double Height);

public sealed record AreaBox(double X, double Y, double Width, double Height);

/// <param name="Path">The line between two boxes, in the path notation that both WPF and SVG read.</param>
public sealed record AreaLink(int From, int To, string Path);

/// <summary>
/// Places the areas of a world by how they connect: the first area on top, below it the areas its doors lead to, and so
/// on. It shows which areas are next to each other, not where they are in the game's space.
/// </summary>
public sealed partial record AreaLayout(IReadOnlyList<AreaBox> Boxes, IReadOnlyList<AreaLink> Links, double Width, double Height)
{
    public static AreaLayout Of(IReadOnlyList<AreaNode> areas, double boxWidth = 220, double gapX = 24, double gapY = 48)
    {
        var index = IndexOf(areas.Select(a => a.Name));
        var next = areas.Select(_ => new SortedSet<int>()).ToList();
        for (int i = 0; i < areas.Count; i++)
            foreach (string name in areas[i].Connections)
                if (Find(index, name) is { } to && to != i)
                {
                    next[i].Add(to);
                    next[to].Add(i);
                }

        // Rows by the fewest doors from the first area. Areas nothing leads to start again at the top.
        int[] row = Enumerable.Repeat(-1, areas.Count).ToArray();
        var parent = new int?[areas.Count];
        var rows = new List<List<int>>();
        for (int start = 0; start < areas.Count; start++)
        {
            if (row[start] >= 0) continue;
            row[start] = 0;
            var queue = new Queue<int>([start]);
            while (queue.TryDequeue(out int at))
            {
                if (rows.Count == row[at]) rows.Add([]);
                rows[row[at]].Add(at);
                foreach (int to in next[at].Where(n => row[n] < 0))
                {
                    row[to] = row[at] + 1;
                    parent[to] = at;
                    queue.Enqueue(to);
                }
            }
        }

        // Each area goes under the one it was reached from, with its siblings to the sides, and moves right when it's taken.
        var x = new double[areas.Count];
        var y = new double[areas.Count];
        double step = boxWidth + gapX, top = 0;
        foreach (var inRow in rows)
        {
            double Wanted(int i)
            {
                if (parent[i] is not { } p) return double.NegativeInfinity;
                var siblings = inRow.Where(o => parent[o] == p).ToList();
                return x[p] + (siblings.IndexOf(i) - (siblings.Count - 1) / 2.0) * step;
            }

            double? free = null;
            foreach (int i in inRow.OrderBy(i => parent[i] is null).ThenBy(Wanted).ToList())
            {
                x[i] = Math.Max(parent[i] is null ? 0 : Wanted(i), free ?? double.NegativeInfinity);
                y[i] = top;
                free = x[i] + step;
            }
            top += inRow.Max(i => areas[i].Height) + gapY;
        }

        double left = areas.Count == 0 ? 0 : x.Min();
        var boxes = areas.Select((a, i) => new AreaBox(x[i] - left, y[i], boxWidth, a.Height)).ToList();
        var links = new List<AreaLink>();
        for (int i = 0; i < areas.Count; i++)
            foreach (int to in next[i].Where(n => row[n] > row[i] || (row[n] == row[i] && n > i)))
                links.Add(new AreaLink(i, to, row[to] == row[i] ? Beside(boxes[i], boxes[to]) : Below(boxes[i], boxes[to])));
        return new AreaLayout(boxes, links, boxes.Count == 0 ? 0 : boxes.Max(b => b.X + b.Width), boxes.Count == 0 ? 0 : boxes.Max(b => b.Y + b.Height));
    }

    /// <summary>The connections that lead to none of these areas, such as another world.</summary>
    public static IReadOnlyList<string> LeadsOut(IReadOnlyList<string>? connections, IEnumerable<string> areas)
    {
        var index = IndexOf(areas);
        return (connections ?? []).Where(c => !string.IsNullOrEmpty(c) && Find(index, c) is null).ToList();
    }

    private static Dictionary<string, int> IndexOf(IEnumerable<string> names) =>
        names.Select((name, i) => (name, i)).DistinctBy(n => n.name).ToDictionary(n => n.name, n => n.i, StringComparer.Ordinal);

    // A name can carry how many doors lead there: "Ravager's Lair x2".
    private static int? Find(Dictionary<string, int> index, string? name) =>
        name is not null && (index.TryGetValue(name, out int i) || index.TryGetValue(DoorCountRegex().Replace(name, ""), out i)) ? i : null;

    private static string Below(AreaBox from, AreaBox to)
    {
        double x1 = from.X + from.Width / 2, y1 = from.Y + from.Height, x2 = to.X + to.Width / 2, y2 = to.Y, bend = Math.Max(20, (y2 - y1) / 2);
        return Curve(x1, y1, x1, y1 + bend, x2, y2 - bend, x2, y2);
    }

    // Two areas in the same row: a line that dips below both.
    private static string Beside(AreaBox a, AreaBox b)
    {
        double x1 = a.X + a.Width / 2, x2 = b.X + b.Width / 2, dip = Math.Max(a.Y + a.Height, b.Y + b.Height) + 36;
        return Curve(x1, a.Y + a.Height, x1, dip, x2, dip, x2, b.Y + b.Height);
    }

    private static string Curve(double x1, double y1, double cx1, double cy1, double cx2, double cy2, double x2, double y2) =>
        string.Create(CultureInfo.InvariantCulture, $"M {x1:0.#},{y1:0.#} C {cx1:0.#},{cy1:0.#} {cx2:0.#},{cy2:0.#} {x2:0.#},{y2:0.#}");

    [GeneratedRegex(@" x\d+$")]
    private static partial Regex DoorCountRegex();
}
