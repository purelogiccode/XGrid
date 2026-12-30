# Memory cards and save data

XGrid manages Xbox memory units (XMU) on the **Memory cards** page. A memory
unit is an 8 MB FATX-formatted card that the console sees as USB storage in one
of the two expansion slots on a controller. Game saves live on the card; VM
snapshots are separate and are covered by [Save states](save-states.md).

Both the primary core and the secondary xbased core (Core2) support memory
cards. Core2 loads each image at its controller slot, keeps the extracted card
files under `xemu/mu/slotN` while it runs, and writes the folder back into the
8 MiB FATX image when the card is ejected or the core stops cleanly. A Core2
manifest that omits `memory-units` still disables attach/create/edit and
rejects card paths at launch; select the primary core or a Core2 build with the
feature for those older binaries.

> The Xbox Live Communicator (XBLC) is a headset, not storage. It is configured
> under **Settings > Audio** instead, and a slot holds either the headset or a
> memory card. The console's own hard disk is managed separately on the
> [Hard drive](hdd-manager.md) page.

## Attach a card

1. Power on the console, or open the page before powering on.
2. Select a player and expansion slot.
3. Choose **Attach...** and pick a `.img`, `.bin` or `.xmu` FATX image.
4. Choose **Create...** instead to make a blank 8 MB card.

Attaching while the console runs creates the USB device immediately. When the
console is off, the card is saved for the next power-on. The same image cannot
be mounted in two slots.

**Eject** removes the card. Eject and re-attach instead of replacing a mounted
card in place; the core needs the old file released before another device is
created on the same port. With Core2, a game's saves live in the card's working
folder while it is attached and are written back into its FATX image when the
card is ejected or the console stops cleanly; eject (or power off) before
copying the image file or browsing saves written during that session.

> Ejecting while a game or the dashboard is writing can corrupt a save. Power
> off first when you can.

## Browse and manage saves

Select a slot to see its FATX tree. Folders open in place; **Up** returns to the
parent. Select a file and choose **Export...** to copy it to the host.

- **Import...** copies one host file into the current folder under the same
  name. FATX names are printable ASCII of at most 42 characters.
- **New folder** creates a folder in the current location.
- **Rename...** changes an entry's name. Renaming a game's save folder can make
  the game stop finding that save; rename files inside a save folder instead
  unless you know the title tolerates a new folder name.
- **Delete** prompts for confirmation. Deleting a folder also deletes
  everything inside it. The previous image remains in the card's backup, so a
  mistaken deletion can be undone until the next edit replaces that backup.

Every change requires the card to be **ejected**. The buttons are disabled while
a running console has the card attached, because the emulated device must
release the image before its file can be replaced. Each edit is written to a
temporary copy, read back to verify it and only then moved over the original, so
a failed edit leaves the card unchanged. The browser does not overwrite an
existing name.

Before the verified copy replaces the image, XGrid saves the previous image
beside it as `<image>.bak`. After the first successful edit, **Restore backup**
appears next to the card path. It asks for confirmation, validates the backup as
FATX and swaps it in, keeping the backup so the restore can be repeated. A
failed or interrupted restore leaves the current card intact.

A card may be read while the console runs, but a file being written at that
moment may be incomplete. Export after the game has finished saving.

## Card attachment

For the primary core, cards configured on the page are written to the generated
`xemu.toml` as `[input.peripherals.portN]` entries and are present at the next
launch. For Core2, the shell passes them as `--mu PLAYER:SLOT:PATH` launch
options (`0:0` is Player 1 slot A, `3:1` is Player 4 slot B). In a running
session the shell sends attach and eject operations over the local control
channel; Core2 loads and writes back the FATX image around the per-slot working
folder. The card contents are still read by the shell for browsing.

The shell supplies its own pads on Windows, Linux and macOS, so a card can
attach to any of the four players even when no physical Xbox controller is
connected.

## Format

Memory units use the FATX layout xemu creates:

| Field | Value |
| --- | --- |
| Image size | 8 MiB |
| Superblock | 4096 bytes, `FATX` magic |
| Cluster size | 4 sectors (2 KiB) |
| FAT | 16-bit |
| Root cluster | 1 |

A blank card has an empty root directory. The guest formats and writes the card
as it would a real memory unit; XGrid only creates the initial FATX volume.
Core2 also reads and writes cards formatted with 16 KiB (32-sector) clusters,
which some older xbased volumes use; it keeps the image's own cluster size.

## Troubleshooting

| Symptom | Reason |
| --- | --- |
| "No controller is bound to that player" | The core has not bound a pad to that port yet. Start the console and try again. |
| "The memory-card image is missing or not writable" | The file is gone, read-only or locked by another program. |
| "That file is not a FATX memory unit" | The image is not an Xbox memory unit, or its superblock is damaged. |
| "Eject the current memory card before attaching another one" | A card is mounted in that slot. Eject it first. |
| "That memory card is already attached to Player ..." | The same image is mounted in another slot. |
| The browser shows an empty folder | The card is blank, or the save was not written by the guest yet. |
| "The memory card does not have enough free space" | The imported file is larger than the card's free clusters. |
| "The file name is longer than 42 characters" or "contains characters FATX cannot store" | Rename the host file to printable ASCII of at most 42 characters. |
| Import, rename, delete or new folder is disabled | Eject the card first; a mounted card cannot be rewritten. |
| Restore backup is not shown | The card has not had a successful edit since it was attached, so no backup exists yet. |
| "An entry named ... already exists" | Choose a different name; the browser never overwrites. |
| "Directory nesting is too deep to delete safely" | The card's FATX tree is damaged. Export anything readable and use a fresh image. |

See [Configuration](../reference/configuration.md) for the `MemoryCards` setting
and the generated peripheral sections.
