# Game library

The Library scans configured folders and launches disc images. It never copies or
modifies your files.

## Add folders

Use **View → Add library folder…**, **Add folder** in the empty state, or
**Settings → Library → Add folder**. Scans are recursive, skip inaccessible
folders and reparse points, read metadata only, and stop at **4,096 entries** per
scan.

## Recognized files

| Extension | Launch | Notes |
| --- | --- | --- |
| `.iso`, `.xiso` | Yes | Optimized XISO or full Redump. |
| `.chd` | Yes | Real-time decode. |
| `.cci` | Yes | Single or split set; list shows the first part once. |
| `.zar` | Yes | Entry form or file-tree form. |
| `.m3u`, `.m3u8` | Yes | Multi-disc playlist; referenced discs are hidden under the entry. |
| `.bin` | Chihiro | Sega Chihiro netboot image. |
| `.xbe` | No | Inspection only; wrap it in an image. |

A `.m3u` or `.m3u8` playlist is one **M3U** entry. Relative or absolute disc
paths, comments and blank lines are accepted; discs referenced by a playlist are
hidden from the main list. Launch boots the first disc; the game view shows
**Disc N of M** with a **Next disc** button, and **File → Next disc** does the
same. The automatic insert prompt is still pending.

## Search, filters and sorts

- Platform: **All platforms**, **Xbox** or **Chihiro**. Chihiro entries are
  netboot `.bin` images and carry a Chihiro badge; the choice is remembered.
  GD-ROM sources (cue/bin, CHD, ZIP, XBOXOG ISO) launch from
  **File → Open Chihiro GD-ROM...**, which caches a FATX image on first use.
- Search by title, path, format, title ID, region, year, publisher, developer,
  genre or description.
- Filter: **All games**, **Favorites**, **Played**, **Unplayed**.
- Sort: **Title**, **Recently played**, **Most played**, **Release year**,
  **Publisher**.
- Switch **Grid** / **List** in the main toolbar and resize tiles from 128 to
  384 px.

The last scan is cached and shown while the folders are re-checked. Cards load
in pages and covers are decoded only for visible cards, keeping a large library
responsive at startup.

Double-click a card, or select and press **Enter**, to launch. A single click
only selects it. Stopping the game returns to the Library automatically;
**Return to game** goes back to a running title.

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

The optional online catalog is content-addressed WebP on Cloudflare R2. It
downloads only matched covers, verifies each SHA-256, and keeps local covers
working offline. Configure it under **Settings → Library → Cover art**.

## Launching and disc swap

If the console is stopped, launching a title powers it on with that disc. If it
is running, XGrid inserts the disc into the running machine through the core
control channel. **Ctrl+E** ejects; **F5** powers off.

Per-title overrides live under **Settings → Titles** and are keyed by title ID
when readable, otherwise by image path.

Screenshots moved out of the library into their own page. Use **View →
Screenshots** to browse them; click a picture to open it, right-click for
**Open folder**, **Open** and **Delete**, **Refresh** to re-read the folder, or
**Open folder** to browse the PNGs.

Full guide: [Game library](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/library.md).
