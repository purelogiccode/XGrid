# Game library

The Library is a folder scanner and launcher. It does not copy, move or modify
your images.

## Adding folders

Use any of these entry points:

- **View → Add library folder…**
- **Add folder** in the empty state
- **Settings → Library → Add folder**

Folders are scanned recursively. A scan:

- follows subdirectories;
- skips inaccessible folders and reparse points;
- stops at **4,096 entries** per scan;
- de-duplicates paths;
- reads only file metadata (name, size, format). It does **not** hash the
  images, open the disc, or decompress a CHD.

While a scan runs, the Library status bar reports files inspected, games found
and completed folders, and publishes matching entries incrementally. When a
cached page is already visible it stays on screen while the progress line
updates, then refreshes if the scan found changes. **Cancel scan** stops
between files or folders; a first scan keeps the matches found so far and a
re-check keeps the cached page.

Add as many roots as you need. Removing a folder from the list does not delete
anything on disk.

## What the scanner recognizes

| Extension | Listed | Launchable | Notes |
| --- | --- | --- | --- |
| `.iso` | Yes | Yes | Optimized XISO or full Redump; the game partition is mapped automatically. |
| `.xiso` | Yes | Yes | Treated like an ISO. |
| `.chd` | Yes | Yes | Compressed disc image, decoded on demand. |
| `.cci` | Yes | Yes | Single part or split set; listed once under the base name. |
| `.zar` | Yes | Yes | Entry-form archive or synthesized file tree. |
| Game folder with `default.xbe` | Yes | Yes | Extracted game listed once as **Folder**; synthesized as an XDVDFS disc and read from the folder on demand. |
| `.m3u` / `.m3u8` | Yes | Yes | Multi-disc playlist; the discs it references are shown under the playlist entry. |
| `.bin` | Yes | Chihiro | Sega Chihiro netboot image; see [Sega Chihiro](chihiro.md). GD-ROM sources launch from **File → Open Chihiro GD-ROM...**. |
| `.xbe` | Yes | No | Shown for inspection, unless it is a game folder's `default.xbe`; wrap other executables in an image to boot. |

A split CCI set (`game.1.cci`, `game.2.cci`, …) is listed once under `game`.
Open the first part and the core discovers the rest. A later part on its own is
not a complete library entry.

A `.m3u` or `.m3u8` file becomes one **M3U** entry. It accepts relative or
absolute disc paths, comments and blank lines; unsupported or missing files are
ignored. Discs referenced by a playlist are hidden from the main list so the
playlist is the single entry. Launching it boots the first disc; use
**File → Open Disc** or **Ctrl+O** to change the disc while the console runs.
When the running title comes from a playlist, the game view shows **Disc N of M**
and a **Next disc** button; **File → Next disc** does the same. A core with live
disc control (both the primary core and Core2) swaps the tray in place; on a
manifest without it, the shell restarts the core with the chosen or next disc
and keeps the playlist position and play session. A Core2 dashboard session
with the `dashboard` feature accepts a live-inserted disc and launches it in
the same process. When the game asks for the disc to change, XGrid
shows a **Next disc** prompt naming the next playlist image; the manual command
remains available.

The library is capped at 4,096 entries per scan. If you have a very large
collection, split it across multiple roots.

## Library controls

The Library header contains:

- **Platform: All platforms / Xbox / Chihiro** filters the collection by
  machine. Chihiro entries are FATX netboot `.bin` images and carry a **Chihiro**
  badge; the Xbox filter hides them. The choice is remembered. GD-ROM sources
  (cue/bin, CHD, ZIP, XBOXOG ISO) launch from **File → Open Chihiro GD-ROM...**
  and are read directly into the DIMM.
- **Search games…** filters as you type by title, path, format, title ID, region,
  year, publisher, developer, genre, description and notes.
- **All games / Favorites / Played / Unplayed / Completed / Broken / Hidden**
  filters the collection. Hidden games stay out of every normal filter until
  **Show hidden** is enabled or the **Hidden** filter is selected.
- **Title / Recently played / Most played / Release year / Publisher / Format /
  Region / Date added / Size** sorts it. Recently played and Date added are
  newest first; Size is largest first.
- **Collection** filters to all games, uncategorized games or one user
  collection. **Format** and **Region** narrow the list further.
- **Icon size** changes the tile size from 128 to 384 pixels.

The main toolbar's **List** and **Grid** buttons switch between the cover grid
and the detailed rows.

The last completed scan is cached in `library-cache.json` in the XGrid data
folder. On the next launch the cached page is shown while the folders are
re-checked; the cache is replaced when files, folders or cover options change.
Cards are loaded in pages and covers are decoded only for the cards in view, so
a large collection does not decode every cover at startup.

Double-click a card, or select it and press `Enter`, to launch. A single click
only selects it. The chosen view, platform filter, curation filters, icon size
and hover-preview switch are saved. Stopping the console returns to the Library
automatically; **Return to game** in the Library header goes back to a running
title.

## Couch and big-picture layout

**View › Couch layout**, the **Couch layout** switch in **Settings ›
Appearance**, or the **Apply handheld preset** button switches the Library to a
big-picture layout: the dense filter and curation bars are hidden, cover-art
cards grow to large tiles, and a short **Actions** menu appears beside the
cards. The menu shows the selected title and offers **Launch / Resume**,
**Pause**/**Resume**, **Stop game**, **Return to game** while a game is running,
**Game info**, **Settings** and **Standard layout**. The standard layout is
unchanged when the switch is off.

A controller can drive the Library, the action menu, Settings and dialogs
without the keyboard or mouse; see [Controllers and input](input.md) for the
pad map. **A** launches the focused card, **Y** opens or focuses the action
menu, **LB**/**RB** move focus between the cards and the menu, **B** goes back
or pauses then stops a running game, and **Back + Start** does the same while
the core game window has focus. The focused card and button keep a visible
accent focus ring. The layout is saved as `CouchLayout` in `settings.json`;
covers remain local or downloaded still images, never core frames.

## Selection, context menu and batch actions

- Right-click a card or row, or select it and press `Shift+F10` or the Menu key,
  to open the game menu. The click selects the card first.
- `Enter` launches the selected game. Arrow keys, `Home` and `End` move through
  the grid or list. The focused card keeps a visible accent ring.
- `Ctrl`-click (and `Shift`-click where the platform supports it) selects several
  games. When two or more are selected, the batch bar appears above the list.
- The game menu contains: **Launch / Resume**, **Game info…**, **Set cover…**,
  **Remove custom cover**, **Rename…**, **Notes…**, **Collections**,
  **Mark completed**, **Mark broken**, **Hide from library**, **Open folder**,
  **Copy title ID**, **Copy path**, **Reset play time**, **Game settings...**,
  **Core** (inherit global core, LLE (Low Level Emulation Core) or HLE (High Level Emulation Core)),
  **Save states** (boot with last state, choose a state, slots 1-4),
  **Manage patches**, **Clear shader cache**,
  **Create desktop shortcut** and **Create Start-menu shortcut**. The **Core**
  submenu saves the per-title choice immediately and leaves the other per-title
  settings untouched.
- Batch actions add the selection to a collection, hide it, reset play time,
  clear each title's shader cache or copy the resolved title IDs.

## Game information panel

**Game info…** opens a panel with the title, custom title, path,
folder, format, size, disc count, title ID, XBE version, certificate region,
regions from the file name, publisher, developer, genre, year, players, play
time, last played, date added, notes, cover provenance and render-test state.
It never opens the game image for writing. The panel also shows the selected
title's shader-cache file count, size and last use, with **Refresh** and
**Clear this title**; the global cache budget and trim remain on the Settings
page. When the built-in curated core list has an entry for the title, the panel
shows the suggested core and its reason with **Use recommended core**, which
saves that per-title Core choice only when clicked. **Per-title settings** in the
header opens the same tuning dialog as the library gear button. The **Texture
packs** card lists the title's
PNG/DDS replacement packs, saves per-pack enable toggles and the guest texture
dump switch, and opens the pack or dump folder; see
[Texture packs](texture-packs.md).

## Notes, custom titles and flags

- **Rename…** sets a display title. Leave the field empty to restore the scanned
  title. The image file is not renamed.
- **Notes…** stores free-form notes for the title.
- **Mark completed**, **Mark broken** and **Hide from library** toggle the three
  curation flags. The **Completed**, **Broken** and **Hidden** filters show each
  group; **Show hidden** includes hidden games in the other filters.
- The **Game info** panel and the card tooltip show the flags and notes; the
  card tooltip also includes any curated core recommendation and reason.

## Collections

- **New** creates a collection from the curation bar. **Rename** and **Delete**
  act on the collection selected in the **Collection** box; deleting a
  collection keeps the games, notes and play time.
- The arrow buttons reorder collections. The order is saved.
- **Add to collection** in the game menu adds the selected game (or the whole
  batch selection) to a collection.
- **Uncategorized** shows games that belong to no collection. A game may belong
  to several collections.

## Library state

Curation state is stored in `library-state.json`, not `settings.json`:
collections, notes, hidden/completed/broken flags, custom titles, imported cover
paths, date added and the saved filters. Favorites and play statistics stay in
`settings.json` so an older XGrid still understands them. The file has a schema
version; a missing version is migrated in place, a newer schema or corrupt JSON
is backed up as `library-state.json.newer` or `.bak` and an empty state is used.
Entries for games that disappear from the folders are kept, so moving a drive
back restores the notes and flags.

## Shortcuts and render-test badges

- **Create desktop shortcut** and **Create Start-menu shortcut** write a Windows
  `.lnk` that runs `XGrid --disc "<path>" --fullscreen` (Linux writes a
  `.desktop` file; macOS writes a desktop `.command` script). The path is
  quoted, so spaces and non-ASCII names work. The game image is only referenced.
- **Create Steam shortcut** adds a non-Steam shortcut to Steam's `shortcuts.vdf`,
  backing up the existing file as `shortcuts.vdf.bak` and preserving other
  shortcuts. It refuses while Steam is running and offers a copy-ready manual
  launch command when the file cannot be written.
- When `docs/compatibility.json` (or a cached copy from the published gallery) is
  available, a **Render OK** badge marks a title whose render smoke test
  produced a frame. The badge tooltip says **render smoke test, not
  playability**. The catalog is matched by title ID first, then image file name,
  then display name.
- **Hover previews** shows a static render-test screenshot (or the imported custom
  cover) over a card when the pointer enters it. The image is decoded only when
  that card is first hovered or its Game info panel opens; visible cards and
  scrolling do not start preview decodes. Hover playback or video previews are
  not provided: previews stay still images from local files, never live core
  frames. Disable hover previews in the curation bar or Settings.

## Favorites and play time

- Click the star on a card or row to add or remove a favorite.
- XGrid records accumulated play time, launch count and last-played time when a
  game starts and when the console stops.
- **Recently played** and **Most played**, and the **Played** and **Unplayed**
  filters, use this state.

State is keyed by the XBE certificate title ID when known, otherwise by the image
path. The first launch resolves the title ID and migrates the favorite/play-time
entry, so renamed or moved images keep their state once XGrid has seen them
launch. The resolved ID is cached in `LibraryTitleIds` so later scans do not open
every disc.

The separate [Play history](play-history.md) page lists each completed session
with its start time, duration and result; the Library totals and recent list stay
in `settings.json`.

## Titles and title IDs

- For a **disc image**, the display title comes from the file name. Region,
  language and revision groups such as `(USA)`, `(Europe)` and `(En,Fr,De)` are
  removed from the card title.
- For an **extracted game folder** or a **loose XBE**, XGrid reads the
  certificate title name when the title is resolved. A folder with `default.xbe`
  becomes one **Folder** entry instead of a loose executable.
- The **title ID** is resolved on launch, not during the folder scan, so adding a
  large CHD collection does not decompress every image. The launch uses the
  resolved ID for per-title overrides, favorites and play time.
- Homebrew images that never set a certificate ID share a placeholder ID, so
  their file names remain the distinguishing text.

## Cover art

The Library shows a cover thumbnail when one is available. A missing or
unreadable image is shown as a disc placeholder; it never hides the game.

### Local covers

Covers live in a folder you choose, never beside the disc. The default is:

```text
<data>/covers/
```

Set a different folder under **Settings → Library → Cover art → Local covers
folder**, or use **Browse**.

Chihiro `.bin` entries use **Chihiro covers folder** on the same page. Leave it
empty to auto-detect a `Sega Chiriro` or `Sega Chihiro` folder beside the local
covers folder, which matches the Simple Launcher layout; if neither exists, the
shared local folder is reused. This keeps a Simple Launcher collection such as
`images\Microsoft Xbox` and `images\Sega Chiriro` separate without extra
configuration.

The library matches covers in this order:

1. A file named with the XBE title ID: `4D530002.png`.
2. An exact file base name: `Halo - Combat Evolved.png`.
3. An annotation-stripped exact name: `Halo - Combat Evolved (USA).png` matches
   **Halo - Combat Evolved**.
4. Token-order and compound-word forms.
5. A fuzzy Jaro-Winkler match. The default threshold is **0.85**; raise it under
   **Settings → Library → Cover art** to prefer a missing cover over a wrong one.
6. Subtitle aliases (`A - B - C` also matches `B - C` and `C`).

Sequel numbers are protected: `Halo` does not match `Halo 2`. Region and release
year from the image file name break ties. Annotation stripping ignores `(USA)`,
`(Europe)`, `(En,Fr,De)`, `[!]`, `(Rev 1)` and similar groups.

PNG, JPEG, WebP and BMP are supported.

### Custom covers

**Set cover…** in the game menu copies the chosen image into
`<covers>/xgrid-custom/` as `<titleId>.<ext>` when the XBE title ID is known, or
`xgrid-<hash>.<ext>` for a title without a certificate ID. **Remove custom
cover** deletes only that managed file and restores the matched cover. The
imported image is decoded from the managed folder; the game image is never
modified or touched.

### Online covers

The optional online catalog uses a content-addressed layout hosted on Cloudflare
R2:

```text
https://assets.purelogiccode.com/xgrid/v1/catalog.json
```

XGrid:

- caches the catalog under `<data>/covers-cache/` and revalidates it with
  `If-None-Match`;
- matches an exact XBE title ID first, then exact and fuzzy titles/aliases;
- downloads only covers matched to games in your library, at most four at a time;
- verifies every image against its SHA-256 id before publishing it to the cache;
- keeps local covers working when the network or catalog is unavailable.

Enable **Use the online cover catalog** and **Download missing covers
automatically** under **Settings → Library → Cover art**. The catalog URL is
editable, so a self-hosted bucket or a `file://` catalog works too.

Use **Refresh** to fetch the catalog now; **Clear cache** removes the catalog and
downloaded images. The catalog host never receives your library contents or game
paths. See [Privacy and data](../legal/privacy.md).

## Launching

Double-click a card or press `Enter` on the selection. XGrid powers on the core
with:

- the selected disc image;
- the effective global settings;
- any matching per-title override;
- the library title in the status bar and session log.

If the console is already running, choosing another game **swaps the disc**
instead of restarting it. Choosing the running title again returns to its game
view. Use **File → Eject Disc** (`Ctrl+E`) to leave the tray empty, or
**Emulation → Power On / Off** (`F5`) to power off. Swapping uses the core
control channel in the separate process.

## Per-title overrides

Open **Settings → Titles → Add override** and choose a disc or XBE image. XGrid
keys the override by the XBE certificate title ID when possible, otherwise by the
image path.

The row's quick selectors set guest memory (64, 128 or 256 MB experimental), the
renderer, texture filtering, the presentation filter, shader preset and shader
preset parameters. The gear button opens
**Per-title settings**: the **CPU clock** row caps guest instruction issue for
this title (Off, Stock Xbox 733 MHz or 1.4 GHz modded); the **Core** row can
force the LLE (Low Level Emulation Core) or the HLE (High Level Emulation Core)
for that title or inherit the global choice.
Every graphics field can be inherited, overridden or reset individually, the
effective configuration can be compared with the global one and copied, and an
optional input profile can replace the global bindings, player assignment and
stick options for that title. The renderer list follows the core the title will
launch with and refreshes when the Core row changes; a saved renderer the core
cannot offer falls back to inherit.

Right-click a library game and choose **Game settings...** to open this surface
directly; **Core** in the same menu switches inherit/LLE/HLE and saves
immediately. If the curated best-core list has a suggestion for the title, the
dialog shows it as a note only and never replaces an explicit Core choice.

Unset values inherit the global configuration. Overrides apply when the title
is launched from the Library or **Open Disc**.

## Missing games

If a game does not appear:

1. Check the extension is supported.
2. Confirm the folder is in the list and still exists.
3. Press **Rescan** or use **View → Rescan library**.
4. Check **Activity** for scan errors.
5. Remember the 4,096-entry cap.

If a game appears but does not boot, see
[Compatibility](../reference/compatibility.md) and
[Troubleshooting](../reference/troubleshooting.md).

## Screenshots

Screenshots no longer occupy a strip under the game list. Use **View →
Screenshots** to open the dedicated gallery page, where you can click a picture
to open it, right-click for **Open folder**, **Open** and **Delete**, **Refresh**
the folder, or **Open folder** in the file manager.

**F8** saves the console picture while a game is running; with no console, it
saves the shell window. See [Screenshots](screenshots.md).
