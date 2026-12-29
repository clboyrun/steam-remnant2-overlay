# Remnant 2 Overlay

A Windows companion window for Remnant 2 (Steam) that reads your save, shows which weapons, armor,
mutators, rings, amulets, relics, relic fragments, traits and archetypes you own or are missing, and later suggests run paths for the missing ones.

Steam's own overlay can't host third-party content, so this is a normal window that stays on top.
Put it on a second monitor, or run the game in **borderless windowed** mode so it can sit on top of the game.

## Projects

| Path | What it is |
| --- | --- |
| `src/Remnant2Overlay.App` | WPF overlay window |
| `src/Remnant2Overlay.SaveReader` | Save decompression, owned-item reader, bundled item list (`Data/items.json`) |
| `src/Remnant2Overlay.Icons` | Finds the game install and extracts icons into the local cache (CUE4Parse) |
| `src/Remnant2Overlay.Sync` | Phone sync file, merge rules and Google Drive app data client (shared by overlay and phone app) |
| `src/Remnant2Overlay.Companion` | Phone companion app (Blazor WebAssembly, installable from the browser) |
| `src/Remnant2Overlay.Planner` | Build planner: item stats, damage and defense math, missing items and route for a build |
| `src/Remnant2Overlay.Cli` | Prints owned/total per category and the owned items from a `profile.sav` |
| `tools/Remnant2Overlay.IconExtractor` | Command-line icon extraction, for re-running or debugging it |
| `native/` | In-game panel: UE4SS C++ mod plus a DirectX 12 ImGui panel (Home in game). See [native/README.md](native/README.md) |
| `tools/` scripts | Standalone save decompression (PowerShell/Python), item list builder, how-to guide |

## Getting started (Windows)

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
2. Run the overlay:
   ```
   dotnet run --project src/Remnant2Overlay.App
   ```

## Using the overlay

- On first start it finds Remnant 2 through your Steam libraries and extracts item icons in the background
  into `%LOCALAPPDATA%\Remnant2Overlay\icons`; tiles show initials until their icon arrives. Later starts only
  extract icons that are still missing, and items with no icon aren't searched again until the game files
  change. Use **Game folder…** if the game isn't found, and **Re-extract icons** to rebuild the cache.
- It finds `profile.sav` under `%USERPROFILE%\Saved Games\Remnant2\Steam` automatically, or use **Open save…**.
- It reloads by itself whenever the game writes the save.
- Owned items have a green border; missing items are dimmed. Hover a tile for where it drops.
- Filter by category, world, owned/missing, or search by name or drop source.
- **Ctrl+Shift+O** minimizes the overlay to the taskbar and brings it back. It reopens where you left it, or on your
  main screen if that monitor isn't connected. Starting it again while it's running brings its window up.
- **Run planning**: pick your campaign or adventure (it follows the one you're playing). Tiles are colored
  gold when the item is available in that run, purple when it rolled but needs a quest item or unlock first,
  red when it rolled but you already took or skipped it this run, and grey when it isn't in the run.
  Hover for the reason and exact location. **Run map** shows the rolled worlds, locations (with world
  stones), bosses, events, dungeons and vendors that still have something for you. The banner says when a
  run has nothing new left, and the line below it shows story progress and quest items held.
- **Area map** draws each world of the run with its areas as boxes and the doors between them as lines. Each box lists
  what's in that area, with what spawned and is still to get highlighted, and 🔑 on quest items. It shows which areas are
  next to each other, not distances. The phone app has it at the top of each world in its Run map.
- **Floor plans**: areas you've been in have a plan, from the save alone: the rooms that rolled, where you walked, and the
  exact spots of items that are still there. Click **Floor plan** in a box of the area map, or open **Current area**. The
  phone app has them in its Run map. The game rolls an area's rooms when you first enter it, so the others have no plan
  yet, and some items and doors are known by area only.
- **Current area** shows the area of your last checkpoint: the items you don't have there and what they need (with
  where to get it in this run), the quest items to pick up, and where its doors lead. The save doesn't record where
  you're standing, so it can be one area behind until the game saves again.
- **Unlock chains**: an item's details list what it needs, what that needs in turn and so on, with where each comes
  from, and what having the item opens up. For example, the Override Pin gets you the Tormented Heart, which Nimue turns
  into the Tranquil Heart. Steps that are only described in the how-to note aren't in the chain.
- **Archetypes** count as owned when the character has the engram or has the archetype equipped, and when the archetype
  is unlocked on your account. In that last case the details say to buy the engram from Wallace in Ward 13.
- **Random rings and amulets**: the save names the random drops in each location of the run, so they show as available
  with their location, or as possible in that world but not in this run. Cass's stock isn't in the save, so what she
  sells some of the time only shows as possible.
- **Item details**: click a tile (or an item in the Run map) to open a side panel with its requirements and quest
  info: each prerequisite marked ✓ have / ✗ missing, the crafting material, where it drops in this run, whether
  you've finished the quest or event it comes from, and the how-to-get-it note. Right-click opens details in manual mode.
- **Manual mode**: click tiles to mark them owned or missing yourself (marked with ✎), and pick the world
  you rolled in the world filter. Choices are saved in `%LOCALAPPDATA%\Remnant2Overlay\settings.json`.

## Phone sync

The phone companion shows the same items, run map and quest status as the overlay, and lets you mark items owned or
missing and pick the adventure world from your phone. The overlay and the phone share one file in your Google
Drive's hidden **app data** folder: only this app can read it, it doesn't show up in your Drive, and it doesn't
count against anything you can see. The overlay uploads after every refresh and manual change and checks for
the phone's changes every minute; the phone checks when you open or return to it, every minute while it's on screen,
and when you tap **Sync**. Manual marks made on both sides are merged item by item (the later change wins).

The **Rings** tab sorts every ring by where it stands in the run: in it (with the location), possible in a world you
rolled but not in this run, maybe at Cass, already taken, or from a place or world you didn't roll.

### One-time Google Cloud setup

Both apps sign in through an OAuth client in **your own** Google Cloud project (free). Both clients must be in the
same project, because the app data folder belongs to the project.

1. Open [Google Cloud Console](https://console.cloud.google.com/), create a project (e.g. "Remnant 2 Overlay").
2. **APIs & Services → Library**: enable the **Google Drive API**.
3. **Google Auth Platform** (the OAuth consent screen) → **Get started**: app name "Remnant 2 Overlay", your email,
   audience **External**. Under **Data Access → Add or remove scopes**, add `.../auth/drive.appdata`, `openid` and
   `.../auth/userinfo.email`.
4. Under **Audience**, either add your Google account as a **test user**, or click **Publish app**. In testing mode
   Google expires the overlay's sign-in after 7 days; `drive.appdata` is a non-sensitive scope, so publishing doesn't
   need Google's review for your own use.
5. **Clients → Create client → Desktop app**. Download the JSON and save it as
   `%LOCALAPPDATA%\Remnant2Overlay\google-client.json`.
6. **Clients → Create client → Web application**. Under **Authorized JavaScript origins** add the address you host the
   phone app at (e.g. `https://clboyrun.github.io`; add `http://localhost:5280` too for local testing). Copy the client ID.

### Overlay

Phone sync is automatic once `google-client.json` is in place: the first time the overlay starts, your browser opens
for Google sign-in; after that it signs in by itself on every start. It syncs after every refresh (each time the game
writes the save, which is also when the in-game view updates, and when you switch character or run), after manual
changes, and checks for the phone's changes every minute. The status line under the buttons shows the last sync.
If Google's sign-in has run out, starting the overlay opens your browser to sign in again; if it runs out while the
overlay is open, the **Phone sync** button turns off and the status line says so. Click it to sign in again.
The **Phone sync** button turns it off (signs out, leaving the file in Drive) and back on.

### Hosting the phone app

The app is a static website, so any static host works. The `Companion app` GitHub Actions workflow builds it on every
push to `main` that touches it, and on demand from the Actions tab:

- **GitHub Pages**: Settings → Pages → Source **GitHub Actions**. Pages on a private repository needs a paid GitHub plan.
  Set the repository variable `GOOGLE_WEB_CLIENT_ID` (Settings → Secrets and variables → Actions → Variables) to the
  Web client ID so the app has it built in.
- **Anywhere else** (Netlify Drop, Cloudflare Pages…): download the `companion-site` artifact from the workflow run and
  upload its contents. Add that site's address to the Web client's JavaScript origins. Without the variable set, the
  app asks for the client ID the first time it opens.

On the phone, open the site, tap **Sign in**, and add it to the home screen (Chrome: menu → *Add to Home screen*;
Safari: Share → *Add to Home Screen*). It opens with the last synced data even offline. Google's sign-in token lasts
about an hour, after which it stops checking and the button says **Sign in** again; one tap renews it.

To run it locally: `dotnet run --project src/Remnant2Overlay.Companion` and open http://localhost:5280.

### Console players (no overlay)

The companion also works on its own for players who can't run the overlay, such as on PlayStation or Xbox. Pick
**Console / no overlay** at the top of the app. No sign-in is needed:

- Add a character for each one you play and switch between them from the picker. **Characters** renames or deletes
  the current one.
- Tick items off with the ✓ button as you get them; tap an item's name for where it drops. The world picker narrows
  the list to the adventure you rolled.
- Characters are kept in that browser only. **Characters → Save backup** downloads them as a file, and **Import
  file…** loads that file on another phone or browser (the newer copy of each character wins).
- Steam players without the overlay can import `profile.sav` instead of ticking by hand; every character in the save
  becomes a character in the app, with the archetypes unlocked on your account. Console save files aren't readable this way.

Switching back to **PC with overlay** keeps the console characters; the two modes don't share data.

### Build your character (planner)

**Build your character** at the top of the companion plans a build and compares it with a character:

- **Build**: two archetypes and a skill each, long gun, hand gun and melee (upgrade level, mod, mutator), helm, chest,
  legs, gloves, amulet, four rings, relic, three relic fragments, and trait points (the archetypes' points are
  filled in; the total is checked against 110). Every pick shows its effect text and a wiki link.
- **Stats & DPS**: health, stamina, armor and damage reduction (`armor / (armor + 200)`, combined with flat
  reduction, capped at 80%), weight and weight class, the five resistances; per weapon the DPS range (body shots
  without crits up to every shot a weakspot crit) and expected DPS from crit chance and a weakspot-hit slider. Damage
  follows remnant2.wiki.gg: base × (1 + Σ damage) × (1 + 50% + Σ crit damage) × (1 + weakspot), upgrades add 10%
  of base per level (+20) or 20% for special weapons (+10). Bonuses are read from item descriptions; situational
  ones (after a kill, while bleeding…) start switched off and can be ticked on.
- **What I need**: link the build to a synced PC character or a console character to list what's missing, grouped
  into a route: grab what the current run has, unlock what it gates, buy in Ward 13, then one adventure per world
  with the most build items first. Archetypes (their engrams) and relic fragments are read from the save like other
  items; the few things it can't see, such as legendary fragments, are listed to check by hand.

Builds are kept in that browser. Item stats come from the [Remnant 2 Toolkit](https://github.com/joshpayette/remnant2-toolkit)
(see THIRD_PARTY_NOTICES.md); to refresh them, clone it and run `python tools/build_planner_data.py path/to/remnant2-toolkit`.

## Icon extraction notes

### Mappings file (needed for icons)

Remnant 2's assets are cooked with *unversioned properties*, so they can only be read with a mappings file
(`.usmap`) generated from the running game. You only need to do this once (the game hasn't been patched in
a long time, so the file stays valid):

1. Download the latest [UE4SS](https://github.com/UE4SS-RE/RE-UE4SS/releases) release zip.
2. Extract it into `…\steamapps\common\Remnant2\Remnant2\Binaries\Win64` (next to `Remnant2-Win64-Shipping.exe`).
3. In `UE4SS-settings.ini`, set `GuiConsoleEnabled = 1` and `GuiConsoleVisible = 1`.
4. Start Remnant 2 and get to the main menu. In the UE4SS window, open **Dumpers** and click
   **Generate .usmap file** (or press Ctrl+Numpad 6). It writes `Mappings.usmap` into the Win64 folder.
5. Quit the game. Optionally remove UE4SS again (delete `dwmapi.dll` from Win64).
6. In the overlay click **Re-extract icons**. It finds `Mappings.usmap` in the Win64 folder automatically,
   or you can copy it to `%LOCALAPPDATA%\Remnant2Overlay\` or set `UsmapPath` in `settings.json`.

UE4SS is a third-party mod loader that injects into the game; use it offline and at your own risk.

### Matching

Extraction uses [CUE4Parse](https://github.com/FabianFG/CUE4Parse). It looks for textures with "icon" in
the name inside each item's folder, then anywhere whose name mentions the item. If many icons come out
missing, run the command-line tool to debug:

```
dotnet run --project tools/Remnant2Overlay.IconExtractor -- --list
```

### Collecting map data

`dotnet run --project tools/Remnant2Overlay.IconExtractor -- --maps` makes `remnant2-map-data.zip` on your desktop
(under 30 MB) with what's needed to work out area maps: file names, positions and outlines from the game's levels, quest
and level data, small copies of map-like pictures, and a copy of your saves. It needs the mappings file, and sends
nothing anywhere.

### Options

Options (the overlay reads the same ones from `UnrealVersion` and `UsmapPath` in `settings.json`):

- `--game GAME_UE5_2` Unreal version to read the paks as.
- `--usmap <file>` mappings file, if the game needs one to read assets.
- `--aes <0x…>` key, if the paks are encrypted.
- `--paks <dir>` game folder, if it isn't found through Steam.
- `--out <dir>` output folder.
- `--force` clear the cache and extract everything again.

Results are listed in `index.json` in the output folder. Icons are game assets and are never committed here.

## Build and test

```
dotnet build
dotnet test
```

The WPF app builds on any OS (`EnableWindowsTargeting`) but only runs on Windows. To run the tests against a
real save, set `REMNANT2_PROFILE` to the path of a copy of `profile.sav`. Save files are personal data and
are ignored by git.

## How the save is read

`.sav` files are a 12-byte header followed by zlib chunks (see `SaveFile.cs`). In `profile.sav`, each
character is a nested blob that starts with the `Character_Master_Player` class path. Owned items appear
inside it as asset paths such as
`/Game/World_Base/Items/Trinkets/Rings/AkariWarBand/Ring_AkariWarBand.Ring_AkariWarBand_C`.
Mutators use the internal name `MetaGem_*`.

Rolled worlds, locations, loot sources, quest prerequisites and looted state come from
[lib.remnant2.analyzer](https://github.com/AndrewSav/lib.remnant2.analyzer) (MIT), which reads both
`profile.sav` and the `save_N.sav` world saves. If it can't read the saves (for example right after a game
patch), the app falls back to the simple inventory reader above and shows owned/missing only.

The item list also comes from [lib.remnant2.analyzer](https://github.com/AndrewSav/lib.remnant2.analyzer) (MIT, see
`THIRD_PARTY_NOTICES.md`); rebuild it with `python tools/build_item_db.py path/to/db.json`.

## License

GNU General Public License v3.0 (see `LICENSE`). The build planner's item stats come from the GPL-3.0
[Remnant 2 Toolkit](https://github.com/joshpayette/remnant2-toolkit), so the project is licensed to match. Bundled and
referenced third-party code and data keep their own licenses, listed in `THIRD_PARTY_NOTICES.md`.
