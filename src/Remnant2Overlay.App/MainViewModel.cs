using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using lib.remnant2.analyzer.Enums;
using Remnant2Overlay.Icons;
using Remnant2Overlay.SaveReader;
using Remnant2Overlay.Sync;

namespace Remnant2Overlay.App;

public sealed record CategoryFilter(string Label, ItemCategory[] Categories);
public sealed record WorldFilter(string Label, string? World);
public sealed record RunChoice(string Label, WorldSlot Slot);

/// <summary>A row in the run tree: world, location, drop source, or item.</summary>
public sealed class RunNode
{
    public required string Title { get; init; }
    public string? Detail { get; init; }
    public RunItemStatus? Status { get; init; }
    /// <summary>Item id for item rows, so selecting one opens its details.</summary>
    public string? ItemId { get; init; }
    public bool IsExpanded { get; set; }
    public List<RunNode> Children { get; init; } = [];
}

public sealed class MainViewModel : INotifyPropertyChanged
{
    private static readonly RunItemStatus[] Collectable = [RunItemStatus.Available, RunItemStatus.NeedsPrerequisite, RunItemStatus.MissedThisRun];

    private readonly Settings _settings;
    private readonly ItemDatabase _db = ItemDatabase.LoadEmbedded();
    private readonly IconCache _iconCache = new(Settings.IconDir);
    private CancellationTokenSource? _iconSync;
    private IReadOnlyList<CharacterRuns> _characters = [];
    private IReadOnlyList<CharacterInventory> _fallbackInventories = [];

    private CategoryFilter _category;
    private WorldFilter _world;
    private string _show = "Missing";
    private string _search = "";
    private bool _manualMode;
    private int _characterIndex;
    private RunChoice? _run;
    private bool _userPickedRun;
    private string _status = "";
    private string _iconStatus = "";
    private string _runSummary = "";
    private string _questStatus = "";
    private bool _nothingLeft;
    private bool _showRunView;
    private bool _showAreaView;
    private bool _showMapView;
    private PlanView? _currentPlan, _shownPlan;
    private string _areaTitle = "";
    private string _areaNote = "";
    private ItemDetails? _details;
    private DateTimeOffset _saveReadAt;

    // The save files' newest write time at the last load, and whether that load should be tried again.
    private DateTimeOffset? _loadedSave;
    private bool _loadIncomplete;
    private int _retries;
    private string _syncStatus = "";

    public MainViewModel(Settings settings)
    {
        _settings = settings;
        Tiles = new ObservableCollection<ItemTileViewModel>(_db.Items
            .OrderBy(i => i.Category).ThenBy(i => i.DisplayName)
            .Select(i => new ItemTileViewModel(i, _iconCache.PathFor(i.AssetName))));
        // Set the filter state before attaching the filter: the view evaluates it immediately.
        _category = Categories[0];
        _world = Worlds.FirstOrDefault(w => w.World == settings.AdventureWorld) ?? Worlds[0];
        _characterIndex = settings.CharacterIndex;

        View = CollectionViewSource.GetDefaultView(Tiles);
        View.Filter = o => Matches((ItemTileViewModel)o);
    }

    public ObservableCollection<ItemTileViewModel> Tiles { get; }
    public ICollectionView View { get; }
    public ObservableCollection<RunNode> RunTree { get; } = [];
    public ObservableCollection<RunNode> AreaTree { get; } = [];
    public ObservableCollection<MapZone> AreaMap { get; } = [];

    /// <summary>Floor plan of the area with the last checkpoint.</summary>
    public PlanView? CurrentPlan { get => _currentPlan; private set => Set(ref _currentPlan, value); }

    /// <summary>Floor plan shown over the area map: the one picked there, or the current area's.</summary>
    public PlanView? ShownPlan { get => _shownPlan; private set => Set(ref _shownPlan, value); }

    public void ShowPlan(RunLocation location) => ShownPlan = PlanOf(location) ?? ShownPlan;

    private PlanView? PlanOf(RunLocation location) => location.Plan is not { } plan ? null
        : new PlanView(location.Name, CurrentRun?.Area?.Location == location.Name, plan, item =>
        {
            var tile = item.Id is null ? null : Tiles.FirstOrDefault(t => t.Item.Id == item.Id);
            if (tile is not null) return (!tile.Owned, tile.Owned ? "You already have it" : tile.Item.HowToGet ?? "");
            var opens = item.Id is null ? [] : _db.Chains.OpensUp(item.Id, Has);
            // A quest item is worth getting unless everything it's for is there already.
            return (item.Id is not null && (opens.Count == 0 || opens.Any(s => s.Met != true)),
                string.Join(Environment.NewLine, opens.Select(s => $"{new string(' ', s.Depth * 4)}opens up {s.Name}")));
        });
    public ObservableCollection<RunChoice> Runs { get; } = [];

    public IReadOnlyList<CategoryFilter> Categories { get; } =
    [
        new("All", Enum.GetValues<ItemCategory>()),
        new("Weapons", [ItemCategory.Weapon]),
        new("Mods", [ItemCategory.WeaponMod]),
        new("Armor", [ItemCategory.Head, ItemCategory.Body, ItemCategory.Gloves, ItemCategory.Legs]),
        new("Rings", [ItemCategory.Ring]),
        new("Amulets", [ItemCategory.Amulet]),
        new("Mutators", [ItemCategory.Mutator]),
        new("Relics", [ItemCategory.Relic]),
        new("Traits", [ItemCategory.Trait]),
        new("Fragments", [ItemCategory.RelicFragment]),
        new("Archetypes", [ItemCategory.Archetype]),
    ];

    public IReadOnlyList<WorldFilter> Worlds { get; } =
    [
        new("All worlds", null),
        new("Ward 13 / any", "World_Base"),
        new("Losomn", "World_Fae"),
        new("Yaesha", "World_Jungle"),
        new("N'Erud", "World_Nerud"),
        new("Root Earth", "World_Root"),
        new("Labyrinth", "World_Labyrinth"),
        new("The Awakened King", "World_DLC1"),
        new("The Forgotten Kingdom", "World_DLC2"),
        new("The Dark Horizon", "World_DLC3"),
    ];

    public IReadOnlyList<string> ShowOptions { get; } = ["Missing", "Available this run", "Needs quest", "Owned", "All"];

    public IReadOnlyList<string> CharacterNames =>
        _characters.Count > 0
            ? _characters.Select(c => $"{c.Index + 1}: {c.Description}").ToList()
            : _fallbackInventories.Select(c => $"Character {c.Index + 1}").ToList();

    public CategoryFilter Category { get => _category; set { if (Set(ref _category, value)) Refresh(); } }

    /// <summary>World filter; in manual mode this doubles as "the adventure I rolled".</summary>
    public WorldFilter World
    {
        get => _world;
        set
        {
            if (!Set(ref _world, value)) return;
            if (_settings.AdventureWorld != value.World)
            {
                _settings.AdventureWorld = value.World;
                _settings.AdventureWorldChangedAt = DateTimeOffset.UtcNow;
                SyncNeeded?.Invoke();
            }
            Refresh();
        }
    }

    public string Show
    {
        get => _show;
        set
        {
            if (!Set(ref _show, value)) return;
            Refresh();
            BuildRunTree(); // the run map follows the filter too
        }
    }
    public string Search { get => _search; set { if (Set(ref _search, value)) Refresh(); } }
    public bool ManualMode { get => _manualMode; set => Set(ref _manualMode, value); }
    // One of these at a time; the item tiles show when none is on.
    public bool ShowRunView { get => _showRunView; set { if (Set(ref _showRunView, value)) ViewChanged(value, nameof(ShowRunView)); } }
    public bool ShowAreaView { get => _showAreaView; set { if (Set(ref _showAreaView, value)) ViewChanged(value, nameof(ShowAreaView)); } }
    public bool ShowMapView { get => _showMapView; set { if (Set(ref _showMapView, value)) ViewChanged(value, nameof(ShowMapView)); } }
    public bool ShowTiles => !_showRunView && !_showAreaView && !_showMapView;

    private void ViewChanged(bool on, string view)
    {
        if (on)
        {
            if (view != nameof(ShowRunView)) ShowRunView = false;
            if (view != nameof(ShowAreaView)) ShowAreaView = false;
            if (view != nameof(ShowMapView)) ShowMapView = false;
        }
        Changed(nameof(ShowTiles));
    }

    public string AreaTitle { get => _areaTitle; private set => Set(ref _areaTitle, value); }
    public string AreaNote { get => _areaNote; private set => Set(ref _areaNote, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string IconStatus { get => _iconStatus; private set => Set(ref _iconStatus, value); }
    public string SyncStatus { get => _syncStatus; set => Set(ref _syncStatus, value); }

    /// <summary>Raised after every refresh and manual change, so the phone sync can upload it.</summary>
    public event Action? SyncNeeded;
    public string RunSummary { get => _runSummary; private set => Set(ref _runSummary, value); }
    public string QuestStatus { get => _questStatus; private set => Set(ref _questStatus, value); }
    public bool NothingLeft { get => _nothingLeft; private set => Set(ref _nothingLeft, value); }

    /// <summary>The item opened in the details panel, or null when it's closed.</summary>
    public ItemDetails? Details { get => _details; private set { if (Set(ref _details, value)) Changed(nameof(HasDetails)); } }
    public bool HasDetails => _details is not null;

    public void ShowDetails(ItemTileViewModel tile) => Details = new ItemDetails(tile, CurrentCharacter, CurrentRun, _db.Chains, Has);

    /// <summary>Whether the character has something an item needs, after the manual marks. Null when it can't be told.</summary>
    private bool? Has(string id) =>
        Tiles.FirstOrDefault(t => t.Item.Id == id) is { } tile ? tile.Owned : RunAnalysis.CheckPrerequisites(id, CurrentCharacter, CurrentRun).FirstOrDefault()?.Met;

    private List<RunNode> OpensUp(string id, string none)
    {
        // Steps are in reading order, so each goes under the last one that is a level higher.
        var top = new List<RunNode>();
        var path = new List<List<RunNode>> { top };
        foreach (var step in _db.Chains.OpensUp(id, Has))
        {
            var node = new RunNode { Title = $"{(step.Met == true ? "✓ " : "")}{step.Name}", Detail = step.Source, ItemId = step.Id, IsExpanded = true };
            path.RemoveRange(step.Depth + 1, path.Count - step.Depth - 1);
            path[step.Depth].Add(node);
            path.Add(node.Children);
        }
        if (top.Count == 0) top.Add(new RunNode { Title = none });
        return top;
    }

    public void ShowDetails(string itemId)
    {
        if (Tiles.FirstOrDefault(t => t.Item.Id == itemId) is { } tile) ShowDetails(tile);
    }

    public void CloseDetails() => Details = null;

    /// <summary>Writes what the in-game UI shows. Cheap enough to do on every change.</summary>
    private void ExportInGameState()
    {
        try
        {
            var character = CurrentCharacter;
            var run = CurrentRun;
            new InGameState(
                1,
                DateTime.Now,
                character?.Description ?? (CharacterNames.Count > _characterIndex ? CharacterNames[_characterIndex] : ""),
                _run?.Label ?? "",
                RunSummary,
                NothingLeft,
                QuestStatus.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries),
                Tiles.Select(t => InGameItem.From(new ItemDetails(t, character, run))).ToList()).Save();
        }
        catch (Exception e)
        {
            // The in-game UI is optional; never let it break the overlay.
            Status = $"Couldn't write in-game state: {e.Message}";
        }
    }

    // Statuses change with the save, run or manual marks; keep the open panel current.
    private void RefreshDetails()
    {
        if (_details is { } d) ShowDetails(d.Tile);
    }

    public RunChoice? Run
    {
        get => _run;
        set
        {
            if (value is null || !Set(ref _run, value)) return;
            _userPickedRun = true;
            ApplyCharacter();
        }
    }

    public int CharacterIndex
    {
        get => _characterIndex;
        set
        {
            if (value < 0 || !Set(ref _characterIndex, value)) return;
            _settings.CharacterIndex = value;
            _userPickedRun = false;
            ApplyCharacter();
        }
    }

    public string Summary
    {
        get
        {
            var inCategory = Tiles.Where(t => _category.Categories.Contains(t.Item.Category!.Value)
                                              && (_world.World is null || t.Item.IsFrom(_world.World))).ToList();
            return $"{inCategory.Count(t => t.Owned)} / {inCategory.Count} owned";
        }
    }

    /// <summary>
    /// Loads the save again if its files changed since the last load, for when Windows didn't report the change. A load
    /// that couldn't read everything (the game was still writing) is tried a few more times.
    /// </summary>
    public void ReloadIfOutdated()
    {
        if (_settings.ProfilePath is not { } path || !File.Exists(path)) return;
        if (NewestWrite(path) != _loadedSave) LoadSave(path);
        else if (_loadIncomplete && _retries < 3)
        {
            _retries++;
            LoadSave(path);
        }
    }

    private static DateTimeOffset NewestWrite(string path) =>
        Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(path))!, "*.sav")
            .Select(f => new DateTimeOffset(File.GetLastWriteTimeUtc(f)))
            .DefaultIfEmpty(DateTimeOffset.UtcNow).Max();

    public void LoadSave(string? path)
    {
        path ??= _settings.ProfilePath ?? FindDefaultProfile();
        if (path is null || !File.Exists(path))
        {
            _characters = [];
            _fallbackInventories = [];
            Status = "No save found. Use Open save… or Manual mode.";
            ApplyCharacter();
            return;
        }

        // The newest save file's write time, so an overlay restart doesn't count as a newer save for the phone. Taken
        // before reading: if the game writes during the read, the next load has a later time and replaces this one.
        var written = NewestWrite(path);
        if (written != _loadedSave) _retries = 0;
        _loadedSave = written;
        _loadIncomplete = true;

        try
        {
            // Full analysis: inventory plus rolled campaign/adventure worlds.
            _characters = RunAnalysis.Analyze(Path.GetDirectoryName(Path.GetFullPath(path))!);
            _fallbackInventories = [];
            _settings.ProfilePath = path;
            _saveReadAt = written;
            _loadIncomplete = false;
            Status = $"Loaded {Path.GetFileName(path)} at {DateTime.Now:t}";
        }
        catch (Exception analysisError)
        {
            // The game may be mid-write, or a game patch may have changed the world save.
            // Fall back to the simple inventory reader so owned/missing still works.
            try
            {
                _fallbackInventories = ProfileReader.ReadFile(path);
                _characters = [];
                _settings.ProfilePath = path;
                _saveReadAt = written;
                Status = $"Run info unavailable ({analysisError.Message}); showing inventory only.";
            }
            catch (Exception e)
            {
                Status = $"Could not read save: {e.Message}";
            }
        }

        Changed(nameof(CharacterNames));
        if (_characterIndex >= Math.Max(_characters.Count, _fallbackInventories.Count)) _characterIndex = 0;
        Changed(nameof(CharacterIndex));
        ApplyCharacter();
    }

    /// <summary>
    /// Extracts any icons missing from the local cache, in the background, and fills tiles in as they land.
    /// Items known to have no icon are skipped until the game files change, so this is cheap after the first run.
    /// </summary>
    public async Task SyncIconsAsync(bool force = false)
    {
        _iconSync?.Cancel();
        var cts = _iconSync = new CancellationTokenSource();

        // Everything goes to a log next to the cache, for diagnosing misses. Opened first so even
        // "game not found" and start-up failures are recorded.
        Directory.CreateDirectory(Settings.IconDir);
        string logPath = Path.Combine(Settings.IconDir, "extract.log");
        using var log = new StreamWriter(logPath, append: false) { AutoFlush = true };
        void Log(string message) { lock (log) log.WriteLine(message); }
        Log($"{DateTime.Now:u} icon sync (force={force}), cache={Settings.IconDir}");

        try
        {
            string? paks = _settings.GamePaksPath is { } custom
                ? GameLocator.NormalizePaksFolder(custom, Log)
                : GameLocator.FindPaksFolder(Log);
            if (paks is null)
            {
                Log("Remnant 2 not found.");
                IconStatus = "Icons: Remnant 2 not found. Use Game folder… to point at it.";
                return;
            }

            string? usmap = _settings.UsmapPath ?? GameLocator.FindMappingsFile(paks, Settings.DataDir);
            var options = new IconExtractorOptions(paks, _settings.UnrealVersion, usmap);
            Log($"paks={options.PaksDir} version={options.UnrealVersion ?? "default"} usmap={options.UsmapPath ?? "none"}");
            var tilesByAsset = Tiles.ToDictionary(t => t.Item.AssetName);

            // Created on the UI thread, so reports arrive on the UI thread.
            var progress = new Progress<IconSyncProgress>(p =>
            {
                if (cts.IsCancellationRequested) return;
                if (p.IconPath is not null && tilesByAsset.TryGetValue(p.AssetName, out var tile)) tile.ReloadIcon(p.IconPath);
                IconStatus = $"Extracting icons {p.Done}/{p.Total}…";
            });
            var stage = new Progress<string>(message =>
            {
                if (!cts.IsCancellationRequested) IconStatus = "Icons: " + message;
            });

            IconStatus = "Checking icons…";
            var result = await Task.Run(() =>
            {
                if (force) _iconCache.Clear();
                return IconSync.Run(_iconCache, _db.Items, options, progress, Log, cts.Token, stage);
            }, cts.Token);
            Log($"Done: {result.Extracted} extracted, {result.NotFound} not found");

            if (force)
                foreach (var t in Tiles) t.ReloadIcon(_iconCache.PathFor(t.Item.AssetName));

            int have = Tiles.Count(t => t.HasIcon);
            if (result.NeedsMappings)
            {
                IconStatus = $"Icons need a mappings file (.usmap). Put one in {Settings.DataDir} and click Re-extract icons. See README.";
                return;
            }
            IconStatus = result.Extracted + result.NotFound == 0
                ? $"Icons: {have}/{Tiles.Count} cached"
                : $"Icons: {have}/{Tiles.Count} cached ({result.Extracted} new, {result.NotFound} not found in game files)";
        }
        catch (OperationCanceledException)
        {
            Log("Cancelled.");
        }
        catch (Exception e)
        {
            Log(e.ToString());
            IconStatus = $"Icon extraction failed: {e.Message} (details in {logPath})";
        }
    }

    public void CancelIconSync() => _iconSync?.Cancel();


    public void SetGameFolder(string folder)
    {
        _settings.GamePaksPath = folder;
        _ = SyncIconsAsync();
    }

    public void Toggle(ItemTileViewModel tile)
    {
        if (!_manualMode) return;
        var overrides = OverridesForCharacter();
        bool ownedInSave = tile.Status == RunItemStatus.Owned;

        // Cycle: follow save -> opposite of save -> follow save.
        if (tile.ManualOverride is null)
        {
            tile.ManualOverride = !ownedInSave;
            overrides[tile.Item.AssetName] = tile.ManualOverride.Value;
        }
        else
        {
            tile.ManualOverride = null;
            overrides.Remove(tile.Item.AssetName);
        }
        OverrideTimesForCharacter()[tile.Item.AssetName] = DateTimeOffset.UtcNow;

        Refresh();
        BuildRunTree();
        RefreshDetails();

        ExportInGameState();
        SyncNeeded?.Invoke();
    }

    public void ClearManual()
    {
        var overrides = OverridesForCharacter();
        var times = OverrideTimesForCharacter();
        var now = DateTimeOffset.UtcNow;
        foreach (string asset in overrides.Keys) times[asset] = now;
        overrides.Clear();
        foreach (var t in Tiles) t.ManualOverride = null;
        Refresh();
        BuildRunTree();
        RefreshDetails();
        
        ExportInGameState();
        SyncNeeded?.Invoke();
    }

    /// <summary>This overlay's side of the phone sync file: the save as read, plus manual marks with their times.</summary>
    public SyncDocument BuildSyncDocument()
    {
        SaveSnapshot? save = _characters.Count > 0 ? SyncSnapshot.FromRuns(_db, _characters, _saveReadAt, Status)
            : _fallbackInventories.Count > 0 ? SyncSnapshot.FromInventories(_db, _fallbackInventories, _saveReadAt, Status)
            : null;

        var marks = new Dictionary<int, Dictionary<string, OverrideMark>>();
        foreach (int character in _settings.ManualOverrides.Keys.Union(_settings.ManualOverrideTimes.Keys))
        {
            var overrides = _settings.ManualOverrides.GetValueOrDefault(character) ?? [];
            var times = _settings.ManualOverrideTimes.GetValueOrDefault(character) ?? [];
            var forCharacter = overrides.Keys.Union(times.Keys).ToDictionary(
                asset => asset,
                // Marks made before sync existed have no time, so any change from the phone wins over them.
                asset => new OverrideMark(overrides.TryGetValue(asset, out bool owned) ? owned : null, times.GetValueOrDefault(asset)));
            if (forCharacter.Count > 0) marks[character] = forCharacter;
        }

        return new SyncDocument
        {
            Save = save,
            ManualOverrides = marks,
            AdventureWorld = _settings.AdventureWorld is null && _settings.AdventureWorldChangedAt is null
                ? null
                : new Stamped<string?>(_settings.AdventureWorld, _settings.AdventureWorldChangedAt ?? default),
        };
    }

    /// <summary>Takes the manual marks and adventure pick from a merged sync file (changes made on the phone).</summary>
    public void ApplySynced(SyncDocument merged)
    {
        _settings.ManualOverrides = merged.ManualOverrides.ToDictionary(kv => kv.Key, kv => SyncMerge.ActiveOverrides(merged, kv.Key));
        _settings.ManualOverrideTimes = merged.ManualOverrides.ToDictionary(
            kv => kv.Key, kv => kv.Value.ToDictionary(m => m.Key, m => m.Value.UpdatedAt));

        if (merged.AdventureWorld is { } adventure && adventure.Value != _settings.AdventureWorld)
        {
            _settings.AdventureWorld = adventure.Value;
            _settings.AdventureWorldChangedAt = adventure.UpdatedAt;
            _world = Worlds.FirstOrDefault(w => w.World == adventure.Value) ?? Worlds[0];
            Changed(nameof(World));
        }

        var overrides = OverridesForCharacter();
        foreach (var t in Tiles)
            t.ManualOverride = overrides.TryGetValue(t.Item.AssetName, out bool o) ? o : null;
        Refresh();
        BuildRunTree();
        RefreshDetails();
    }

    private CharacterRuns? CurrentCharacter => _characterIndex < _characters.Count ? _characters[_characterIndex] : null;

    private RunInfo? CurrentRun => _run is null ? null : CurrentCharacter?.Get(_run.Slot);

    private void ApplyCharacter()
    {
        var character = CurrentCharacter;
        UpdateRunChoices(character);
        var run = CurrentRun;

        if (character is not null && run is not null)
        {
            var byId = RunAnalysis.Evaluate(_db, character, run).ToDictionary(s => s.Item.AssetName);
            foreach (var t in Tiles)
            {
                var s = byId[t.Item.AssetName];
                t.SetStatus(s.Status, s.Reason, s.Where);
            }
        }
        else
        {
            // Inventory-only (fallback reader) or no save at all.
            var inventory = _characterIndex < _fallbackInventories.Count ? _fallbackInventories[_characterIndex] : null;
            var owned = inventory?.Items.Select(i => i.AssetName).ToHashSet() ?? [];
            foreach (var t in Tiles)
            {
                bool has = owned.Contains(t.Item.AssetName);
                t.SetStatus(has ? RunItemStatus.Owned : RunItemStatus.Unknown, has ? "Owned" : "Run info unavailable", null);
            }
        }

        var overrides = OverridesForCharacter();
        foreach (var t in Tiles)
            t.ManualOverride = overrides.TryGetValue(t.Item.AssetName, out bool o) ? o : null;

        Refresh();
        BuildRunTree();
        RefreshDetails();
        // Every refresh (save reload, character or run switch) updates the in-game view and the phone together.
        ExportInGameState();
        SyncNeeded?.Invoke();
    }

    private void UpdateRunChoices(CharacterRuns? character)
    {
        var choices = new List<RunChoice>();
        if (character is not null)
        {
            foreach (var run in new[] { character.Campaign, character.Adventure })
            {
                if (run is null) continue;
                string worlds = string.Join(", ", run.Zones.Where(z => z.World != "Ward 13").Select(z => z.World));
                string active = run.Slot == character.ActiveSlot ? " (playing)" : "";
                choices.Add(new RunChoice($"{run.Slot}{active}: {worlds}", run.Slot));
            }
        }

        // Keep the user's pick when the save reloads; otherwise follow the run being played.
        var wanted = _userPickedRun && _run is not null ? _run.Slot : character?.ActiveSlot;
        Runs.Clear();
        foreach (var c in choices) Runs.Add(c);
        _run = choices.FirstOrDefault(c => c.Slot == wanted) ?? choices.FirstOrDefault();
        Changed(nameof(Run));
    }

    /// <summary>The area of the last checkpoint: what's left to get there, what that needs, and where its doors lead.</summary>
    private void BuildAreaTree()
    {
        AreaTree.Clear();
        AreaTitle = "Area unknown";
        AreaNote = "The save doesn't show an area for this run yet. It updates when the game saves, at a world stone or checkpoint.";
        if (CurrentCharacter is not { } character || CurrentRun is not { Area: { } area } run) return;

        var world = run.Zones.First(z => z.World == area.World);
        var location = world.Locations.First(l => l.Name == area.Location);
        AreaTitle = $"{area.Location}  ·  {area.World}";
        AreaNote = $"Your last checkpoint: {area.Checkpoint}, from the save written {_saveReadAt.ToLocalTime():t}. "
                   + "The save doesn't show where you're standing, so this can be one area behind.";

        var tilesById = Tiles.ToDictionary(t => t.Item.Id);
        var guide = AreaGuide.For(_db, character, run, location);

        var items = guide.Items.Where(i => !tilesById[i.Item.Id].Owned).OrderBy(i => tilesById[i.Item.Id].Status).Select(i =>
        {
            var tile = tilesById[i.Item.Id];
            return new RunNode
            {
                Title = tile.Name,
                Detail = tile.Status switch
                {
                    RunItemStatus.MissedThisRun => "already taken or skipped this run",
                    _ when i.Item.IsRandomStock => "Cass may have it",
                    _ => i.Source == location.Name ? "around the area" : i.Source,
                },
                Status = tile.Status,
                ItemId = i.Item.Id,
                IsExpanded = i.Needs.Any(n => n.Met == false),
                Children = i.Needs.Select(n => new RunNode
                {
                    Title = $"{(n.Met switch { true => "✓", false => "✗", null => "?" })} {n.Name}",
                    Detail = n.Met == true ? "you have it" : n.Where is { } where ? $"get it at {where}" : null,
                }).ToList(),
            };
        }).ToList();
        AddSection("Items you don't have", items, "nothing new here");

        AddSection("Quest items and materials here", guide.KeyItems.Select(k => new RunNode
        {
            Title = $"{(k.Taken ? "✓" : "✗")} {k.Name}",
            Detail = k.Taken ? "taken" : k.Source == location.Name ? "around the area" : k.Source,
            IsExpanded = true,
            Children = k.For.Count == 0 ? [] : [new RunNode { Title = "Opens up", IsExpanded = true, Children = OpensUp(k.Id, "nothing else") }],
        }).ToList(), "none known");

        AddSection("Leads to", (location.Connections ?? []).Select(name => new RunNode { Title = name }).ToList(), "none");

        void AddSection(string title, List<RunNode> children, string none) => AreaTree.Add(new RunNode
        {
            Title = title,
            Detail = children.Count == 0 ? none : $"{children.Count}",
            IsExpanded = true,
            Children = children,
        });
    }

    /// <summary>The run's worlds as maps of connected areas, with the items and quest items in each.</summary>
    private void BuildAreaMap()
    {
        AreaMap.Clear();
        string? shown = ShownPlan?.Title;
        CurrentPlan = ShownPlan = null;
        if (CurrentCharacter is not { } character || CurrentRun is not { } run) return;
        var withPlan = run.Zones.SelectMany(z => z.Locations).Where(l => l.Plan is not null).ToList();
        if (withPlan.FirstOrDefault(l => l.Name == run.Area?.Location) is { } current) CurrentPlan = PlanOf(current);
        ShownPlan = withPlan.FirstOrDefault(l => l.Name == shown) is { } same ? PlanOf(same) : CurrentPlan ?? (withPlan.Count > 0 ? PlanOf(withPlan[0]) : null);
        var tilesById = Tiles.ToDictionary(t => t.Item.Id);

        foreach (var zone in run.Zones)
        {
            var areas = zone.Locations.Select(location =>
            {
                var guide = AreaGuide.For(_db, character, run, location);
                string Place(string source) => source == location.Name ? "Somewhere in this area" : $"{source}, somewhere in this area";
                var rows = guide.Items.Select(i => (Found: i, Tile: tilesById[i.Item.Id])).Where(i => !i.Tile.Owned)
                    .Select(i => new MapRow(i.Tile.Name, i.Tile.Status, i.Found.Item.Id,
                        string.Join(Environment.NewLine, new[] { Place(i.Found.Source), i.Tile.Reason, i.Found.Item.HowToGet }.Where(t => !string.IsNullOrEmpty(t)))))
                    .Concat(guide.KeyItems.Where(k => !k.Taken).Select(k => new MapRow($"🔑 {k.Name}", RunItemStatus.Available, null,
                        string.Join(Environment.NewLine, new[] { "Quest item or material", Place(k.Source) }
                            .Concat(_db.Chains.OpensUp(k.Id, Has).Select(s => $"{new string(' ', s.Depth * 4)}opens up {s.Name}"))))))
                    .OrderBy(r => r.Spawned ? 0 : 1).ThenBy(r => r.Status).ToList();
                int owned = guide.Items.Count(i => tilesById[i.Item.Id].Owned);
                bool isHere = run.Area is { } here && here.World == zone.World && here.Location == location.Name;
                var leadsOut = AreaLayout.LeadsOut(location.Connections, zone.Locations.Select(l => l.Name));
                return (Location: location, Rows: rows, LeadsOut: leadsOut.Count == 0 ? null : "→ " + string.Join(", ", leadsOut), Footer: owned == 0 ? null : $"✓ {owned} you already have", IsHere: isHere);
            }).ToList();

            var layout = AreaLayout.Of(areas.Select(a => new AreaNode(a.Location.Name, a.Location.Connections ?? [],
                MapBox.HeightFor(a.Location, a.IsHere, a.Rows.Count, a.LeadsOut, a.Footer))).ToList());
            int left = areas.Sum(a => a.Rows.Count(r => r.Spawned && r.ItemId is not null));
            var notRolled = Tiles.Where(t => !t.Owned && t.Status == RunItemStatus.NotRolled && RunAnalysis.IsFoundIn(t.Item, zone.World))
                .Select(t => new MapRow(t.Name, t.Status, t.Item.Id, string.Join(Environment.NewLine, new[] { t.Reason, t.Item.HowToGet }.Where(x => x is not null)))).ToList();
            AreaMap.Add(new MapZone(zone.World,
                (zone.World == "Ward 13" ? "" : $"{zone.Story}: {(zone.StoryFinished ? "story done" : "story in progress")}  ·  ") + (left == 0 ? "nothing new" : $"{left} to collect"),
                layout.Width, layout.Height,
                areas.Select((a, i) => new MapBox(layout.Boxes[i], a.Location, a.IsHere, a.Rows, a.LeadsOut, a.Footer)).ToList(),
                layout.Links.Select(l => l.Path).ToList(), notRolled));
        }
    }

    private void BuildRunTree()
    {
        BuildAreaTree();
        BuildAreaMap();
        RunTree.Clear();
        var run = CurrentRun;
        if (run is null)
        {
            RunSummary = _manualMode || _characters.Count == 0
                ? "No run detected. Pick the world you rolled in the world filter."
                : "";
            QuestStatus = "";
            NothingLeft = false;
            return;
        }

        // Missing tracked items by db Id, after manual overrides.
        var tilesById = Tiles.ToDictionary(t => t.Item.Id);
        // "Available this run" leaves out drops already taken or skipped in this run.
        bool hideMissed = _show == "Available this run";
        bool Wanted(RunItem item) => tilesById.TryGetValue(item.Id, out var t) && !t.Owned && Collectable.Contains(item.Status)
                                     && !(hideMissed && item.Status == RunItemStatus.MissedThisRun);
        // Evaluate also flags "available" drops whose quest item or unlock isn't in the save.
        RunItem Effective(RunItem item) =>
            item.Status == RunItemStatus.Available && tilesById[item.Id].Status == RunItemStatus.NeedsPrerequisite
                ? item with
                {
                    Status = RunItemStatus.NeedsPrerequisite,
                    Prerequisite = string.Join(", ", RunAnalysis.MissingRequirements(tilesById[item.Id].Item.Prerequisite, CurrentCharacter, run)),
                }
                : item;

        // What Cass sells some of the time is counted apart: the save doesn't say whether she has it.
        int available = 0, gated = 0, atCass = 0;
        bool MaybeAtCass(RunItem i) => i.Status == RunItemStatus.Available && tilesById[i.Id].Item.IsRandomStock;
        foreach (var zone in run.Zones)
        {
            var locationNodes = new List<RunNode>();
            foreach (var location in zone.Locations)
            {
                var sourceNodes = new List<RunNode>();
                foreach (var source in location.Sources)
                {
                    var items = source.Items.Where(Wanted).Select(Effective).ToList();
                    if (items.Count == 0) continue;
                    available += items.Count(i => i.Status == RunItemStatus.Available && !MaybeAtCass(i));
                    atCass += items.Count(MaybeAtCass);
                    gated += items.Count(i => i.Status == RunItemStatus.NeedsPrerequisite);
                    sourceNodes.Add(new RunNode
                    {
                        Title = source.Name == location.Name ? "Around the area" : source.Name,
                        Detail = source.Name == location.Name ? null : source.Kind,
                        IsExpanded = true,
                        Children = items.Select(i => new RunNode
                        {
                            Title = i.Name,
                            Detail = i.Status switch
                            {
                                RunItemStatus.NeedsPrerequisite => $"needs {i.Prerequisite ?? "a quest step"}",
                                RunItemStatus.MissedThisRun => "already taken or skipped this run",
                                _ when MaybeAtCass(i) => "may be in stock",
                                _ => i.HasRequiredMaterial ? "ready to craft" : null,
                            },
                            Status = i.Status,
                            ItemId = i.Id,
                        }).ToList(),
                    });
                }

                int count = sourceNodes.Sum(s => s.Children.Count(c => c.Status != RunItemStatus.MissedThisRun));
                string stones = location.WorldStones.Count > 0 ? $"  ·  stones: {string.Join(", ", location.WorldStones)}" : "";
                locationNodes.Add(new RunNode
                {
                    Title = location.Name,
                    Detail = (count == 0 ? "nothing new" : $"{count} to collect") + stones,
                    IsExpanded = count > 0,
                    Children = sourceNodes,
                });
            }

            int zoneCount = locationNodes.Sum(l => l.Children.Sum(s => s.Children.Count(c => c.Status != RunItemStatus.MissedThisRun)));
            string story = zone.World == "Ward 13" ? "" : $"{zone.Story}: {(zone.StoryFinished ? "story done" : "story in progress")}  ·  ";
            RunTree.Add(new RunNode
            {
                Title = zone.World,
                Detail = story + (zoneCount == 0 ? "nothing new" : $"{zoneCount} to collect"),
                IsExpanded = zoneCount > 0 && zone.World != "Ward 13",
                Children = locationNodes,
            });
        }

        NothingLeft = available == 0 && gated == 0;
        RunSummary = NothingLeft
            ? $"Nothing new to collect in this {run.Slot.ToString().ToLowerInvariant()}. Time to reroll."
            : $"{run.Slot} ({run.Difficulty}): {available} available now, {gated} need a quest or unlock first.";
        if (atCass > 0) RunSummary += $" Cass may have {atCass} more.";

        var questLines = run.Zones.Where(z => z.World != "Ward 13")
            .Select(z => $"{z.World}: {z.Story} ({(z.StoryFinished ? "done" : "in progress")})").ToList();
        if (run.QuestItems.Count > 0) questLines.Add($"Quest items held: {string.Join(", ", run.QuestItems)}");
        if (run.RespawnPoint is not null) questLines.Add($"Last checkpoint: {run.RespawnPoint}");
        QuestStatus = string.Join(Environment.NewLine, questLines);
    }

    private Dictionary<string, bool> OverridesForCharacter()
    {
        if (!_settings.ManualOverrides.TryGetValue(_characterIndex, out var overrides))
            _settings.ManualOverrides[_characterIndex] = overrides = [];
        return overrides;
    }

    private Dictionary<string, DateTimeOffset> OverrideTimesForCharacter()
    {
        if (!_settings.ManualOverrideTimes.TryGetValue(_characterIndex, out var times))
            _settings.ManualOverrideTimes[_characterIndex] = times = [];
        return times;
    }

    private bool Matches(ItemTileViewModel t)
    {
        if (_category == null) return true;
        if (!_category.Categories.Contains(t.Item.Category!.Value)) return false;
        if (_world.World is not null && !t.Item.IsFrom(_world.World)) return false;
        bool show = _show switch
        {
            "Missing" => !t.Owned,
            "Available this run" => !t.Owned && t.Status == RunItemStatus.Available,
            "Needs quest" => !t.Owned && t.Status == RunItemStatus.NeedsPrerequisite,
            "Owned" => t.Owned,
            _ => true,
        };
        if (!show) return false;
        return _search.Length == 0
               || t.Name.Contains(_search, StringComparison.OrdinalIgnoreCase)
               || (t.Item.DropReference?.Contains(_search, StringComparison.OrdinalIgnoreCase) ?? false)
               || (t.Where?.Contains(_search, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private void Refresh()
    {
        View.Refresh();
        Changed(nameof(Summary));
    }

    private static string? FindDefaultProfile()
    {
        string root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Saved Games", "Remnant2", "Steam");
        return Directory.Exists(root)
            ? Directory.EnumerateFiles(root, "profile.sav", SearchOption.AllDirectories).FirstOrDefault()
            : null;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Changed(name!);
        return true;
    }
}
