using Remnant2Overlay.Sync;

namespace Remnant2Overlay.Companion.Services;

/// <summary>
/// The phone's copy of the sync file: cached in the browser, merged with Drive on every sync. The phone only
/// changes manual marks and the adventure pick; the save snapshot always comes from the overlay.
/// </summary>
public sealed class SyncService
{
    private const string DocKey = "r2c.doc";

    private readonly LocalCache _cache;
    private readonly GoogleAuth _auth;
    private readonly DriveAppDataStore _store;
    private bool _syncing;
    private bool _pending = true; // changes Drive may not have yet, from this visit or an earlier one
    private string? _seen;        // the Drive file's modified time when it was last downloaded
    private int _session;         // goes up on sign-out, so a sync under way doesn't bring the data back

    public SyncService(LocalCache cache, GoogleAuth auth, HttpClient http)
    {
        _cache = cache;
        _auth = auth;
        _store = new DriveAppDataStore(http, auth.GetTokenAsync);
    }

    public SyncDocument Doc { get; private set; } = new();
    public DateTimeOffset? LastSynced { get; private set; }
    public string Status { get; private set; } = "";
    public bool Syncing => _syncing;

    /// <summary>Raised whenever Doc or Status changes.</summary>
    public event Action? Changed;

    public async Task LoadCachedAsync()
    {
        if (await _cache.GetAsync(DocKey) is { } json)
        {
            try { Doc = SyncDocument.Parse(json); }
            catch (Exception e) { Console.WriteLine($"Ignoring unreadable cached data: {e.Message}"); }
        }
        Changed?.Invoke();
    }

    /// <summary>Pulls the overlay's latest data and pushes the phone's changes. Needs a signed-in token.</summary>
    /// <param name="background">A check the user didn't ask for: downloads only when the file has changed, and doesn't
    /// show "Syncing…".</param>
    public async Task SyncAsync(bool background = false)
    {
        if (_syncing) return;
        _syncing = true;
        int session = _session;
        if (!background) ShowStatus("Syncing…");
        try
        {
            // Read before downloading, so a change that lands in between is picked up next time.
            string? modified = await _store.ModifiedTimeAsync();
            if (!background || _pending || modified is null || modified != _seen)
            {
                do
                {
                    _pending = false;
                    var remote = await _store.DownloadAsync();
                    if (session != _session) return;
                    var merged = SyncMerge.Merge(Doc, remote);
                    if (SyncMerge.DiffersFrom(merged, remote))
                    {
                        merged.UpdatedAt = DateTimeOffset.UtcNow;
                        merged.UpdatedBy = "phone";
                        await _store.UploadAsync(merged);
                        if (session != _session) return;
                    }
                    // Merged again because items can be marked while the upload is on its way; those get their own pass.
                    Doc = SyncMerge.Merge(Doc, merged);
                    await _cache.SetAsync(DocKey, Doc.ToJson());
                } while (_pending);
                _seen = modified;
            }
            LastSynced = DateTimeOffset.Now;
            ShowStatus(Doc.Save is null
                ? "Signed in. Nothing from the overlay yet: turn on Phone sync in the overlay on your PC."
                : $"Synced at {LastSynced:t}");
        }
        catch (SignInRequiredException e)
        {
            _pending = true;
            ShowStatus(e.Message);
        }
        catch (DriveSyncException e) when (e.NeedsSignIn)
        {
            _pending = true;
            await _auth.ForgetTokenAsync();
            ShowStatus("Google sign-in expired. Tap Sign in.");
        }
        catch (Exception e)
        {
            _pending = true;
            ShowStatus($"Sync failed: {e.Message}");
        }
        finally
        {
            _syncing = false;
            Changed?.Invoke();
        }
    }

    /// <summary>Marks an item owned (true), missing (false), or back to following the save (null).</summary>
    public async Task SetMarkAsync(int character, string asset, bool? owned)
    {
        if (!Doc.ManualOverrides.TryGetValue(character, out var marks))
            Doc.ManualOverrides[character] = marks = [];
        marks[asset] = new OverrideMark(owned, DateTimeOffset.UtcNow);
        await SaveAndPushAsync();
    }

    public async Task SetAdventureWorldAsync(string? world)
    {
        if (Doc.AdventureWorld?.Value == world) return;
        Doc.AdventureWorld = new Stamped<string?>(world, DateTimeOffset.UtcNow);
        await SaveAndPushAsync();
    }

    public async Task ForgetAsync()
    {
        _session++;
        _seen = null;
        Doc = new SyncDocument();
        LastSynced = null;
        await _cache.RemoveAsync(DocKey);
        ShowStatus("Signed out.");
    }

    private async Task SaveAndPushAsync()
    {
        _pending = true;
        await _cache.SetAsync(DocKey, Doc.ToJson());
        Changed?.Invoke();
        // Without a token the change waits in the cache and goes up with the next sync.
        if (_auth.HasToken) await SyncAsync();
        else ShowStatus("Change saved on this phone. Tap Sign in to send it to the overlay.");
    }

    public void ShowStatus(string status)
    {
        Status = status;
        Changed?.Invoke();
    }
}
