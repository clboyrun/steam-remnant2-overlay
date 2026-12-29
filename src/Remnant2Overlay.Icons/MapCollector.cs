using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Component;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Textures;
using Newtonsoft.Json;
using Remnant2Overlay.SaveReader;

namespace Remnant2Overlay.Icons;

/// <summary>
/// Collects what's needed to work out area maps from the user's own game and saves into one zip: names of the game's
/// files, where things stand in the levels, the levels' outlines, quest and level data, and map-like pictures. Levels
/// the saves mention come first, and each part stops at its size and time limit, so the zip stays small enough to attach.
/// </summary>
public sealed partial class MapCollector(IconExtractorOptions options, IReadOnlyList<string> saves, Action<string> log) : IDisposable
{
    // Size of the zip at which each part stops, and how long it may take.
    private const long ActorsLimit = 10_000_000, ShapesLimit = 14_000_000, DataLimit = 20_000_000, PicturesLimit = 26_000_000;
    private static readonly TimeSpan LevelsTime = TimeSpan.FromMinutes(12), PartTime = TimeSpan.FromMinutes(4);

    private const double CellSize = 100; // cm

    private readonly DefaultFileProvider _provider = IconExtractor.OpenPaks(options);
    private readonly Dictionary<string, FBoxSphereBounds?> _meshBounds = new(StringComparer.OrdinalIgnoreCase);
    private readonly StringBuilder _errors = new();
    private int _errorCount, _placed;

    /// <summary>True when the game's data can't be read because the mappings file (.usmap) is missing or doesn't fit.</summary>
    public bool NeedsMappings { get; private set; }

    /// <summary>Writes the zip. Returns false, without a usable zip, when <see cref="NeedsMappings"/>.</summary>
    public bool Collect(string zipPath)
    {
        using var file = File.Create(zipPath);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create);

        log($"{_provider.Files.Count:N0} game files found.");
        WriteText(zip, "files.txt", _provider.Files.Values
            .Where(f => IsPackage(f, "uasset") || IsPackage(f, "umap"))
            .Select(f => f.Path).Order(StringComparer.OrdinalIgnoreCase));

        foreach (string save in saves) zip.CreateEntryFromFile(save, "saves/" + Path.GetFileName(save));

        CollectLevels(zip, file);
        if (NeedsMappings) return false;
        CollectData(zip, file);
        CollectPictures(zip, file);

        WriteText(zip, "errors.txt", [$"{_errorCount} errors", _errors.ToString()]);
        return true;
    }

    private void CollectLevels(ZipArchive zip, FileStream file)
    {
        var inSaves = LevelsInSaves();
        var levels = _provider.Files.Values.Where(f => IsPackage(f, "umap"))
            .OrderByDescending(f => IsInSaves(f, inSaves)).ThenByDescending(f => f.Path.Contains("/World_", StringComparison.OrdinalIgnoreCase))
            .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
        log($"Reading {levels.Count:N0} levels, {levels.Count(l => IsInSaves(l, inSaves)):N0} of them named in your saves first (up to {LevelsTime.TotalMinutes:0} minutes)…");

        var shapes = new List<(string Level, byte[] Data)>();
        var clock = Stopwatch.StartNew();
        int done = 0, failed = 0;
        using (var actors = new StreamWriter(zip.CreateEntry("actors.tsv", CompressionLevel.Optimal).Open()))
        {
            actors.WriteLine("level\tclass\tname\tx\ty\tz\tyaw\tscale\tdata");
            foreach (var level in levels)
            {
                if (clock.Elapsed > LevelsTime || file.Position > ActorsLimit) break;
                try
                {
                    if (ReadLevel(level, actors) is { } shape) shapes.Add((level.PathWithoutExtension, shape));
                }
                catch (Exception e)
                {
                    failed++;
                    Error(level.Path, e);
                    if (NeedsMappings) return;
                }
                if (++done % 100 == 0) log($"  {done:N0} levels, {clock.Elapsed:mm\\:ss}");
            }
        }
        log($"Read {done - failed:N0} of {levels.Count:N0} levels, {shapes.Count:N0} with an outline and {_placed:N0} things with a position.");

        int written = 0;
        foreach (var (level, data) in shapes)
        {
            if (file.Position > ShapesLimit) break;
            using var entry = zip.CreateEntry($"shapes/{level}.bin", CompressionLevel.Optimal).Open();
            entry.Write(data);
            written++;
        }
        if (written < shapes.Count) log($"Kept {written:N0} outlines to stay under the size limit.");
    }

    /// <summary>Writes a line for each thing placed in the level that isn't plain scenery, and returns the outline of the
    /// scenery (see <see cref="Shape"/>).</summary>
    private byte[]? ReadLevel(GameFile file, TextWriter output)
    {
        var package = _provider.LoadPackage(file);
        _ = package.CanDeserialize; // throws when a mappings file is needed
        var exports = Enumerable.Range(0, package.ExportMapLength)
            .Select(i => (Index: i, Object: package.ResolvePackageIndex(new FPackageIndex(package, i + 1))))
            .Where(e => e.Object is not null)
            .Select(e => (e.Index, Class: e.Object!.Class?.Name.Text ?? "", Name: e.Object.Name.Text, Outer: e.Object.Outer))
            .ToList();
        var parts = exports.Where(e => e.Outer is { ExportIndex: >= 0 }).ToLookup(e => e.Outer!.ExportIndex);
        var shape = new Shape();

        foreach (var export in exports)
        {
            try
            {
                if (export.Class.EndsWith("StaticMeshComponent", StringComparison.Ordinal))
                {
                    if (package.GetExport(export.Index) is UStaticMeshComponent mesh) AddMesh(shape, mesh);
                    continue;
                }

                bool streaming = export.Class.StartsWith("LevelStreaming", StringComparison.Ordinal);
                bool actor = export.Outer?.Name.Text == "PersistentLevel" && !SceneryRegex().IsMatch(export.Class);
                bool part = !actor && !streaming && PartRegex().IsMatch(export.Class) && export.Outer?.Name.Text != "PersistentLevel";
                if (!actor && !streaming && !part) continue;

                var placed = package.GetExport(export.Index)!;
                var scene = placed as USceneComponent
                            ?? (placed.TryGetValue(out FPackageIndex root, "RootComponent") ? Load(root) as USceneComponent : null)
                            ?? parts[export.Index].Select(p => package.GetExport(p.Index)).OfType<USceneComponent>()
                                .FirstOrDefault(c => c.TryGetValue(out FVector _, "RelativeLocation"));
                var at = scene?.GetAbsoluteTransform();
                if (at is not null) _placed++;
                string name = part ? $"{export.Outer?.Name.Text}.{export.Name}" : export.Name;
                string data = streaming || part || InterestingRegex().IsMatch(export.Class) ? Json(placed, 3000) : "";
                output.WriteLine(string.Join('\t', file.PathWithoutExtension, export.Class, name,
                    Number(at?.Translation.X), Number(at?.Translation.Y), Number(at?.Translation.Z),
                    Number(at?.Rotator().Yaw), Number(at?.Scale3D.X), data));
            }
            catch (Exception e)
            {
                Error($"{file.Path} {export.Name}", e);
            }
        }
        return shape.ToBytes();
    }

    private void AddMesh(Shape shape, UStaticMeshComponent component)
    {
        var index = component.GetStaticMesh();
        if (index.IsNull || index.ResolvedObject?.GetPathName() is not { } path) return;
        if (!_meshBounds.TryGetValue(path, out var bounds))
        {
            try { bounds = index.Load<UStaticMesh>()?.RenderData?.Bounds; }
            catch (Exception e) { Error(path, e); }
            _meshBounds[path] = bounds;
        }
        if (bounds is null) return;

        var at = component.GetAbsoluteTransform();
        if (component is UInstancedStaticMeshComponent instanced)
            foreach (var instance in instanced.GetInstances()) shape.Add(bounds, instance.TransformData * at);
        else shape.Add(bounds, at);
    }

    private void CollectData(ZipArchive zip, FileStream file)
    {
        var assets = _provider.Files.Values.Where(f => IsPackage(f, "uasset") && DataRegex().IsMatch(f.PathWithoutExtension))
            .OrderByDescending(f => f.NameWithoutExtension.StartsWith("Quest_", StringComparison.OrdinalIgnoreCase) && !f.NameWithoutExtension.StartsWith("Quest_Item", StringComparison.OrdinalIgnoreCase))
            .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
        log($"Reading {assets.Count:N0} quest and level data files…");

        var clock = Stopwatch.StartNew();
        int done = 0;
        using var output = new StreamWriter(zip.CreateEntry("data.jsonl", CompressionLevel.Optimal).Open());
        foreach (var asset in assets)
        {
            if (clock.Elapsed > PartTime || file.Position > DataLimit) break;
            try
            {
                var package = _provider.LoadPackage(asset);
                output.WriteLine(asset.PathWithoutExtension);
                foreach (var export in package.GetExports())
                    if (!NoDataRegex().IsMatch(export.ExportType)) output.WriteLine("\t" + Json(export, 20_000));
                done++;
            }
            catch (Exception e)
            {
                Error(asset.Path, e);
            }
        }
        log($"Read {done:N0} of {assets.Count:N0} quest and level data files.");
    }

    private void CollectPictures(ZipArchive zip, FileStream file)
    {
        var textures = _provider.Files.Values
            .Where(f => IsPackage(f, "uasset") && f.Path.Contains("map", StringComparison.OrdinalIgnoreCase) && !RenderMapRegex().IsMatch(f.Path)
                        && (f.NameWithoutExtension.StartsWith("T_", StringComparison.OrdinalIgnoreCase) || MapPictureRegex().IsMatch(f.NameWithoutExtension)))
            .OrderByDescending(f => MapPictureRegex().IsMatch(f.Path)).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
        log($"Reading {textures.Count:N0} files that could be map pictures…");

        var clock = Stopwatch.StartNew();
        int saved = 0;
        foreach (var texture in textures)
        {
            if (clock.Elapsed > PartTime || file.Position > PicturesLimit) break;
            try
            {
                if (_provider.LoadPackageObject($"{texture.PathWithoutExtension}.{texture.NameWithoutExtension}") is not UTexture2D picture
                    || picture.Decode(512, ETexturePlatform.DesktopMobile) is not { } bitmap) continue;
                byte[] png = TextureEncoder.Encode(bitmap, ETextureFormat.Png, false, out _, 100);
                using var entry = zip.CreateEntry($"pictures/{texture.PathWithoutExtension}.png", CompressionLevel.NoCompression).Open();
                entry.Write(png);
                saved++;
            }
            catch (Exception e)
            {
                Error(texture.Path, e);
            }
        }
        log($"Saved {saved:N0} pictures.");
    }

    /// <summary>Every /Game/… path in the saves: the levels rolled in the runs are among them.</summary>
    private HashSet<string> LevelsInSaves()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string save in saves)
        {
            try
            {
                foreach (Match m in GamePathRegex().Matches(Encoding.Latin1.GetString(SaveFile.Decompress(save)))) paths.Add(m.Value);
            }
            catch (Exception e)
            {
                Error(save, e);
            }
        }
        return paths;
    }

    private static bool IsInSaves(GameFile file, HashSet<string> inSaves) =>
        IconExtractor.ToGamePath(file.PathWithoutExtension) is { } path && inSaves.Contains(path);

    private static bool IsPackage(GameFile file, string extension) => file.Extension.Equals(extension, StringComparison.OrdinalIgnoreCase);

    private static UObject? Load(FPackageIndex index) => index.TryLoad(out UObject? loaded) ? loaded : null;

    private static string Number(double? value) => value?.ToString("0.#", CultureInfo.InvariantCulture) ?? "";

    private static string Json(UObject value, int limit)
    {
        string json = JsonConvert.SerializeObject(value, Formatting.None).ReplaceLineEndings(" ").Replace('\t', ' ');
        return json.Length <= limit ? json : json[..limit] + "…";
    }

    private static void WriteText(ZipArchive zip, string name, IEnumerable<string> lines)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open());
        foreach (string line in lines) writer.WriteLine(line);
    }

    private void Error(string what, Exception e)
    {
        if (e.GetBaseException().GetType().Name == "MappingException") NeedsMappings = true;
        if (_errorCount++ < 2000) _errors.AppendLine($"{what}: {e.GetType().Name}: {e.Message.ReplaceLineEndings(" ")}");
    }

    public void Dispose() => _provider.Dispose();

    /// <summary>
    /// A level's scenery seen from above on a grid of 1 m cells: how many flat pieces (floors) and tall ones (walls,
    /// rocks) cover each. Bytes: smallest x and y in m, width, height and cell size in m as 32-bit integers, then the
    /// floors and then the walls, row by row.
    /// </summary>
    private sealed class Shape
    {
        private const double MaxPiece = 20_000; // cm; anything larger is sky or backdrop
        private readonly Dictionary<(int X, int Y), (byte Floors, byte Walls)> _cells = [];

        public void Add(FBoxSphereBounds bounds, FTransform at)
        {
            FVector Corner(double x, double y, double z) => at.TransformPosition(new FVector(
                (float)(bounds.Origin.X + x * bounds.BoxExtent.X), (float)(bounds.Origin.Y + y * bounds.BoxExtent.Y), (float)(bounds.Origin.Z + z * bounds.BoxExtent.Z)));
            var corners = (from x in new[] { -1, 1 } from y in new[] { -1, 1 } from z in new[] { -1, 1 } select Corner(x, y, z)).ToList();
            double minX = corners.Min(c => c.X), maxX = corners.Max(c => c.X), minY = corners.Min(c => c.Y), maxY = corners.Max(c => c.Y);
            double height = corners.Max(c => c.Z) - corners.Min(c => c.Z);
            if (!(maxX - minX < MaxPiece && maxY - minY < MaxPiece)) return;

            bool floor = height < 150;
            var center = Corner(0, 0, 0);
            var (ax, ay) = (Corner(1, 0, 0) - center, Corner(0, 1, 0) - center);
            double det = ax.X * ay.Y - ax.Y * ay.X;
            for (int x = (int)Math.Floor(minX / CellSize); x <= maxX / CellSize; x++)
            for (int y = (int)Math.Floor(minY / CellSize); y <= maxY / CellSize; y++)
            {
                // Inside the turned rectangle, for pieces that aren't tilted onto their side.
                double dx = (x + 0.5) * CellSize - center.X, dy = (y + 0.5) * CellSize - center.Y;
                if (Math.Abs(det) > 1 && (maxX - minX > 2 * CellSize || maxY - minY > 2 * CellSize)
                    && (Math.Abs((dx * ay.Y - dy * ay.X) / det) > 1 || Math.Abs((dy * ax.X - dx * ax.Y) / det) > 1)) continue;
                var cell = _cells.GetValueOrDefault((x, y));
                _cells[(x, y)] = floor
                    ? cell with { Floors = (byte)Math.Min(255, cell.Floors + 1) }
                    : cell with { Walls = (byte)Math.Min(255, cell.Walls + 1) };
            }
        }

        public byte[]? ToBytes()
        {
            if (_cells.Count == 0) return null;
            int minX = _cells.Keys.Min(c => c.X), minY = _cells.Keys.Min(c => c.Y);
            int width = _cells.Keys.Max(c => c.X) - minX + 1, height = _cells.Keys.Max(c => c.Y) - minY + 1;
            // Coarser cells for a level with pieces very far apart.
            int step = 1;
            while ((long)(width / step + 1) * (height / step + 1) > 4_000_000) step *= 2;
            int columns = (width - 1) / step + 1, rows = (height - 1) / step + 1;
            var bytes = new byte[20 + 2 * columns * rows];
            foreach (var (value, i) in new[] { minX, minY, columns, rows, step }.Select((v, i) => (v, i))) BitConverter.TryWriteBytes(bytes.AsSpan(i * 4), value);
            foreach (var ((x, y), (floors, walls)) in _cells)
            {
                int i = 20 + (y - minY) / step * columns + (x - minX) / step;
                bytes[i] = Math.Max(bytes[i], floors);
                bytes[i + columns * rows] = Math.Max(bytes[i + columns * rows], walls);
            }
            return bytes;
        }
    }

    [GeneratedRegex(@"/Game/[\w/\-]+")]
    private static partial Regex GamePathRegex();

    // Placed things that don't matter for a map.
    [GeneratedRegex("(?i)(StaticMeshActor|SkeletalMeshActor|Light|Decal|Fog|Sky|Foliage|Landscape|PostProcess|Emitter|Niagara|Sound|Audio|Reflection|NavMesh|NavModifier|RecastNav|Brush$|Model$|WorldSettings|Atmosphere|Cloud|Wind|Lightmass|Hism|InstancedMesh|LODActor|GroupActor|AbstractNavData|WorldPartition|WorldDataLayers|Billboard)")]
    private static partial Regex SceneryRegex();

    [GeneratedRegex("(?i)(item|loot|pick|quest|key|spawn|link|door|gate|waypoint|checkpoint|portal|zone|tile|map|event|interact|vendor|npc|boss|chest|contain|lever|switch|corpse|drop|elevator|ladder|exit|entr|teleport|worldstone|level|volume|trigger|marker|persist)")]
    private static partial Regex InterestingRegex();

    // Parts of a placed thing that can carry links, zones or spawns of their own.
    [GeneratedRegex("(?i)(link|zone|spawn|loot|waypoint|checkpoint|minimap|quest|tile)")]
    private static partial Regex PartRegex();

    [GeneratedRegex(@"(?i)/Quest_(?!Item)|(template|tileset|mapgen|worldgen|zonedef|zoneset|zoneinfo|minimap|mapdata|spawntable|spawnlist|tiledata|tileinfo|campaign|worldsetup)[^/]*$|/(Templates|Zones|WorldGen|MapGen|SpawnTables)/")]
    private static partial Regex DataRegex();

    [GeneratedRegex("(?i)^(Function|EdGraph|BodySetup|.*(Mesh|Texture|Material|Anim|Sound|Niagara|Particle).*)$")]
    private static partial Regex NoDataRegex();

    // Textures that have "map" in the name but are for rendering.
    [GeneratedRegex("(?i)(normal|light|shadow|height|cube|flow|rough|noise|bit|gradient|detail|mask|displacement|reflection)_?maps?|remap")]
    private static partial Regex RenderMapRegex();

    // What a map picture is likely called.
    [GeneratedRegex("(?i)(mini|world|zone|area|ui|hud|level|tile)_?map|map_?(ui|tile|icon|image|texture|fog)")]
    private static partial Regex MapPictureRegex();
}
