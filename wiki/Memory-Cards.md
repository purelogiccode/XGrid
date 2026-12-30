# Memory cards and save data

XGrid manages Xbox memory units (XMU) on the **Memory cards** page. A memory
unit is an 8 MB FATX card that appears as USB storage in one of the two
expansion slots on a controller. It is separate from VM snapshots; see
[Save States](Save-States).

Both the primary core and the secondary xbased core (Core2) support memory
cards. Core2 extracts an attached image into `xemu/mu/slotN` and writes the
folder back into the 8 MiB FATX image on eject or clean shutdown. A Core2
manifest without `memory-units` still disables the controls and rejects card
paths at launch.

> The Xbox Live Communicator (XBLC) is a headset, not storage. Configure it
> under **Settings > Audio** instead; a slot holds either the headset or a
> memory card. The console's own hard disk is managed on the
> [Hard drive](Hard-Drive) page.

## Attach and create

1. Select a player and expansion slot.
2. Choose **Attach...** to use an existing `.img`, `.bin` or `.xmu` image.
3. Choose **Create...** to make a blank 8 MB FATX card.

Attaching while the console runs mounts the card immediately. With the console
off, the choice is saved for the next power-on. The same image cannot be used in
two slots at once.

Choose **Eject** to remove a card. Eject before attaching a different card to
the same slot; replacing a mounted card in place is refused because the old
file must be released first. Ejecting while the console is writing can corrupt
a save, so power off first when possible. Core2 writes its working folder back
into the card's FATX image when the card is ejected or the console stops
cleanly; copy or browse the image file after that.

## Browse and manage saves

Select a slot to browse its folders. **Up** returns to the parent folder, and
**Export...** copies the selected save file to the host.

- **Import...** copies one host file into the current folder under the same
  name. FATX names are printable ASCII of at most 42 characters.
- **New folder** creates a folder in the current location.
- **Rename...** changes an entry's name. Renaming a game's save folder can make
  the game stop finding that save.
- **Delete** asks for confirmation. Deleting a folder removes everything inside
  it; the previous image stays in the card's backup until the next edit.

Every edit writes a temporary copy, reads it back to verify it, and only then
replaces the original image, so a failed edit leaves the card unchanged. The
card must be ejected for any edit; the buttons are disabled while the running
console has it attached. A card can be read while the console runs, but a file
being written at that moment may be incomplete.

Before the verified copy replaces the image, XGrid saves the previous image as
`<image>.bak`. After the first successful edit, **Restore backup** appears next
to the card path; it asks for confirmation and swaps the validated backup in.
The backup is kept, so the restore can be repeated.

## Card attachment

Configured cards are written to the generated `xemu.toml` for the primary core,
and passed as `--mu PLAYER:SLOT:PATH` options for Core2; both restore them at
the next launch. While a console runs, the core attaches and ejects cards
through the local control channel. Browsing uses the shell's FATX reader;
import rewrites a detached image through a verified temporary copy.

## Format

Memory units use an 8 MiB FATX image with a 4096-byte superblock, 4-sector
clusters, a 16-bit FAT and root cluster 1. XGrid creates the initial empty FATX
volume; the guest formats and writes the card like a real memory unit.

## Troubleshooting

| Message | Reason |
| --- | --- |
| No controller is bound | The core has not bound a pad to that port yet. Start the console and retry. |
| Image missing or not writable | The file is gone, read-only or locked. |
| Not a FATX memory unit | The image is not a memory unit or its superblock is damaged. |
| Eject the current card first | A card is mounted in that slot. |
| Card already attached to Player ... | The same image is mounted in another slot. |
| Not enough free space | The imported file is larger than the card's free clusters. |
| Name too long or has unsupported characters | Use printable ASCII of at most 42 characters. |
| Import, rename, delete or new folder is disabled | Eject the card first; a mounted card cannot be rewritten. |
| Restore backup is not shown | No successful edit has created a backup yet. |
| An entry named ... already exists | Choose a different name; nothing is overwritten. |
| Directory nesting is too deep | The FATX tree is damaged; export what is readable and use a fresh image. |

See [Configuration](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/configuration.md)
for the persisted setting and generated peripheral sections.
