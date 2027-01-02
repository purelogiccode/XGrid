# Game library

The Library scans configured folders and launches disc images and extracted game
folders. It never copies or modifies your files.

## Add folders

Use **View → Add library folder…**, **Add folder** in the empty state, or
**Settings → Library → Add folder**. Scans are recursive, skip inaccessible
folders and reparse points, read metadata only, and stop at **4,096 entries** per
scan. While a scan runs, the status bar shows files inspected, games found and
completed folders, publishes matching entries incrementally, and offers
**Cancel scan**, which stops between files or folders: a first scan keeps the
matches found so far and a re-check keeps the cached page, which stays visible
while its progress line updates.

## Recognized files

| Extension | Launch | Notes |
| --- | --- | --- |
| `.iso`, `.xiso` | Yes | Optimized XISO or full Redump. |
| `.chd` | Yes | Real-time decode. |
| `.cci` | Yes | Single or split set; list shows the first part once. |
| `.zar` | Yes | Entry form or file-tree form. |
| Folder with `default.xbe` | Yes | Extracted game folder, listed once as **Folder**; synthesized XDVDFS disc. |
| `.m3u`, `.m3u8` | Yes | Multi-disc playlist; referenced discs are hidden under the entry. |
| `.bin` | Chihiro | Sega Chihiro netboot image. |
| `.xbe` | No | Inspection only, unless it is a game folder's `default.xbe`; wrap other XBE files in an image. |

A `.m3u` or `.m3u8` playlist is one **M3U** entry. Relative or absolute disc
paths, comments and blank lines are accepted; discs referenced by a playlist are
hidden from the main list. Launch boots the first disc; the game view shows
**Disc N of M** with a **Next disc** button, and **File → Next disc** does the
same. Cores with live disc control (primary and Core2) swap the tray; a manifest
without it restarts the core with the chosen or next disc and keeps the playlist
position and play session. When the game
asks for the disc to change, XGrid shows a **Next disc** prompt naming the next
playlist image; the manual command remains available.

## Search, filters and sorts

- Platform: **All platforms**, **Xbox** or **Chihiro**. Chihiro entries are
  netboot `.bin` images and carry a Chihiro badge; the choice is remembered.
  GD-ROM sources (cue/bin, CHD, ZIP, XBOXOG ISO) launch from
  **File → Open Chihiro GD-ROM...**, which mounts the source directly.
- Search by title, path, format, title ID, region, year, publisher, developer,
  genre, description or notes.
- Filter: **All games**, **Favorites**, **Played**, **Unplayed**, **Completed**,
  **Broken** or **Hidden**. **Show hidden** includes hidden games in the other
  filters.
- Collection: **All collections**, **Uncategorized** or a user collection.
- Format and region filters narrow the list further.
- Sort: **Title**, **Recently played**, **Most played**, **Release year**,
  **Publisher**, **Format**, **Region**, **Date added** or **Size**.
- Switch **Grid** / **List** in the main toolbar and resize tiles from 128 to
  384 px.

The last scan is cached and shown while the folders are re-checked. Cards load
in pages and covers are decoded only for visible cards, keeping a large library
responsive at startup.

Double-click a card, or select and press **Enter**, to launch. A single click
only selects it. Stopping the game returns to the Library automatically;
**Return to game** goes back to a running title.

## Couch and big-picture layout

**View › Couch layout**, **Settings › Appearance › Couch layout**, or **Apply
handheld preset** switches the Library to large cover-art cards and hides the
dense filter and curation bars. A short **Actions** menu shows the selected
title with **Launch / Resume**, **Pause**/**Resume**, **Stop game**, **Return to
game**, **Game info**, **Settings** and **Standard layout** entries. The
standard layout is unchanged when the switch is off.

A player-1 controller can drive the Library, Settings and dialogs without the
keyboard or mouse: A launches the focused card, Y opens or focuses the action
menu, LB/RB move focus between the cards and menu, B goes back or pauses then
stops a running game, and Back+Start does the same while the core game window
has focus. The focused card keeps a visible accent ring; covers stay local or
downloaded images and never come from core frames. See [Input](Input) for the
full controller map.

## Curation and game info

Right-click a card, or select it and press **Shift+F10** or the Menu key, for
the game menu: Launch/Resume, Game info, Set/Remove cover, Rename, Notes,
Collections, completed/broken/hidden flags, Open folder, Copy title ID/path,
Reset play time, **Game settings...**, **Core** (inherit global core, LLE (Low
Level Emulation Core) or HLE (High Level Emulation Core)), Save states (boot with the last state, choose a
state, or use slots 1-4), Manage patches, Clear shader cache and shortcut
creation. The clicked card is selected first. **Core** saves the per-title
choice immediately without disturbing the other per-title settings.

**Game info** shows title, custom title, path, format, size, disc count, title
ID, XBE version, certificate region, publisher, developer, genre, year, players,
play time, last played, date added, notes, cover provenance and render-test
state. It also shows the selected title's shader-cache file count, size and last
use, with **Refresh** and **Clear this title**, and any curated core suggestion
with its reason and **Use recommended core**, which saves that per-title Core
choice only when clicked. **Per-title settings** in the header opens the full
per-title tuning dialog.
The **Texture packs** card lists the title's PNG/DDS replacement packs, saves
per-pack enable toggles and the guest texture dump switch, and opens the pack or
dump folder; see [Texture packs](Texture-Packs). The global cache budget and
trim stay on the Settings page.

**Rename** stores a display title without renaming the file. **Notes** stores
free-form text. The three flags drive the matching filters. User collections
can be created, renamed, deleted, reordered and used as a filter; deleting a
collection keeps the games. **Uncategorized** shows games in no collection.

**Ctrl**-click selects several games and shows the batch bar: add to collection,
hide, reset play time, clear shader cache and copy title IDs.

Curation state lives in `library-state.json`; favorites and play statistics stay
in `settings.json`. A corrupt or newer state file is backed up and an empty state
is used.

## Shortcuts and render-test badges

**Create desktop shortcut** and **Create Start-menu shortcut** write a shortcut
that runs the normal command line (`--disc "<path>" --fullscreen`). Paths are
quoted, so spaces and non-ASCII names work; the game image is only referenced.
Windows writes a `.lnk`, Linux a `.desktop` file and macOS a desktop `.command`
script.

**Create Steam shortcut** adds a non-Steam shortcut to Steam's `shortcuts.vdf`.
XGrid backs up the existing file as `shortcuts.vdf.bak`, preserves other
shortcuts and refuses while Steam is running. When the file cannot be written, a
dialog offers the copy-ready launch command for Steam's **Add a Non-Steam Game**
setup.

The **Render OK** badge comes from the published render smoke test. It is not a
playability rating. **Hover previews** shows a static render-test screenshot or
the imported custom cover over a card on pointer hover; it is decoded only when
that card is first hovered or its Game info panel opens, and can be disabled in
the library bar or Settings. Hover video/playback previews are not provided;
previews never show live core frames.

## Favorites and play time

Click the star to favorite a game. XGrid records accumulated play time, launch
count and last-played time. State is keyed by XBE title ID when known, otherwise
by image path; the first launch resolves the ID and migrates the entry.

The separate [Play history](Play-History) page lists each completed session with
its start time, duration and result. Library totals and the recent list remain
in `settings.json`.

## Covers

Local covers live in `<data>/covers/` by default. Chihiro `.bin` entries can use
a separate **Chihiro covers folder**; empty auto-detects `Sega Chiriro` or
`Sega Chihiro` beside the local covers folder, then reuses it. XGrid matches a
title-ID file (`4D530002.png`), exact name, annotation-stripped name, token
forms, fuzzy Jaro-Winkler (default 0.85) and subtitle aliases. PNG, JPEG, WebP
and BMP work.

**Set cover…** imports a custom image into `covers/xgrid-custom/` as
`<titleId>.<ext>` (or `xgrid-<hash>.<ext>` without a title ID). **Remove custom
cover** deletes only that managed file. The game image is never modified.

The optional online catalog is content-addressed WebP on Cloudflare R2. It
downloads only matched covers, verifies each SHA-256, and keeps local covers
working offline. Configure it under **Settings → Library → Cover art**.

## Launching and disc swap

If the console is stopped, launching a title powers it on with that disc. If it
is running and the core supports live disc control, XGrid inserts the disc into
the running machine through the core control channel; **Ctrl+E** ejects and
**F5** powers off. Core2 also swaps and ejects live when its manifest lists
`disc-swap`. On a manifest without it, choosing another disc, another Library
game or the next playlist entry stops the core and starts it again with that
image; eject stays disabled, and a **Next disc** change keeps the playlist
position and play session.

Per-title overrides live under **Settings → Titles** and are keyed by title ID
when readable, otherwise by image path. Each row has quick memory, renderer,
filtering, presentation-filter, shader-preset and shader-parameter selectors;
the gear button opens the full nullable delta and an optional input profile,
with an effective-settings view and a comparison against the global
configuration. The **Core** row chooses Inherit, LLE (Low Level Emulation Core) or
HLE (High Level Emulation Core); the same dialog opens directly from **Game settings...**
in the game menu, where the **Core** submenu also saves the choice immediately.
The renderer list follows the core the title will launch with and refreshes when
Core changes. Curated best-core suggestions appear in Game info and the card
tooltip and never override an explicit choice until applied.

Screenshots moved out of the library into their own page. Use **View →
Screenshots** to browse them; click a picture to open it, right-click for
**Open folder**, **Open** and **Delete**, **Refresh** to re-read the folder, or
**Open folder** to browse the PNGs.

Full guide: [Game library](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/library.md).
