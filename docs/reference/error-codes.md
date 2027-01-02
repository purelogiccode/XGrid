# Error and status reference

This page collects the codes XGrid itself produces and the codes you are likely
to see from the emulated console or the lobby service. The **Activity** page and
the rolling log always have the full message; start there before changing a
setting.

## XGrid exit codes

Headless runs and the validation CLI use a small, stable set:

| Code | Meaning | What to do |
| --- | --- | --- |
| `0` | Clean run. | None. |
| `1` | Core failure, or the requested summary could not be written. | Read the core log and the first Activity error. |
| `2` | Configuration or media validation failed. | Fix the path, firmware or media argument. |
| `3` | The core ran but published no frames. | Check the renderer, core build and display sink. |

## Settings and startup

| Message | Meaning | Fix |
| --- | --- | --- |
| The settings file could not be read | The file is corrupt or unreadable. | XGrid moves it to `settings.json.bak` and uses defaults. Restore the backup if needed. |
| The settings file uses a newer schema | A newer XGrid wrote the file. | It is moved to `settings.json.newer` and defaults are used; update XGrid to load it. |
| The settings file is not accessible | Permissions or a locked file. | Fix the data-folder permissions; see [Data folders](data-folders.md). |
| The emulator binary was not found | The LLE core path is missing. | Set **Core** to **LLE (Low Level Emulation Core)** or **Explicit core binary path**, set `XGRID_CORE`, or install the packaged core. |
| The HLE (High Level Emulation Core) binary (XGridCore2) was not found | HLE is selected but Core2 is missing. | Build Core2, set `XGRID_CORE2`, or select another core in **Settings > Emulator**. |
| The configured core binary was not found | The explicit core path is empty or missing. | Choose an existing path under **Settings > Emulator > Explicit core binary path**. |
| Choose a BIOS image first | No firmware is configured. | Set the BIOS in **Settings → System**; see [First boot](../getting-started/first-boot.md). |
| Firmware is not configured yet | The shell can start but cannot power on. | Same as above. |
| A newer build is available | The GitHub check found a newer release. | Download it from the dialog or open the release page. |
| The release publishes no package for this platform | The release has no asset for the running RID. | Open the release page and choose a package manually. |
| The downloaded file did not match the published SHA-256 | The transfer is corrupt or the checksum file disagrees. | Try **Download update** again; verify the checksum manually if it repeats. |
| The release checksum file has no entry for ... | The release publishes no checksum for that asset. | Do not run the file; report the release. |

## Core and media validation

The shell refuses a launch before it starts the core when a required path or
media header is invalid. The message names the failing input.

| Area | Typical failure | Check |
| --- | --- | --- |
| Xbox firmware | Flash ROM, MCPX, EEPROM or HDD missing | Configure all four paths. |
| Chihiro firmware | `chihiro_xbox_bios.bin`, media-board or EEPROM file missing | Use the exact file names in [Sega Chihiro](../guides/chihiro.md). |
| Disc image | Unsupported extension or truncated header | Try an ISO or the original image. |
| Chihiro netboot | Not FATX, encrypted, or a GD-ROM image | Convert the disc first. |
| Save state | Wrong machine, wrong image or read-only store | Use the same image and a writable store. |

## Xbox dashboard codes

The emulated Xbox kernel displays its own two-digit error screen. XGrid does not
rewrite or replace those codes. Record the exact number and the first lines of
the core log, then check [Compatibility](compatibility.md) and the title's entry.

Common causes are a missing or mismatched HDD image, a region mismatch, a
damaged dashboard, or firmware that does not belong to the selected machine.
Do not change several settings at once; change one input, power-cycle and retry.

## Chihiro codes

| Code or message | Meaning | Fix |
| --- | --- | --- |
| **Error 05** | Region/cabinet check failed. | Try another **Region** in **Settings → System → Sega Chihiro**. |
| **Error 14** | Network-board firmware version rejected. | Put `ver1305.bin` in the Chihiro firmware folder. MJ2 needs 12.06; MJ3 needs 13.05. |
| SEGABOOT waits or stays black | The media board or netboot image did not load. | Check the five required firmware files and the game's `boot.id`. |
| `is not a FATX image` | The `.bin` is still a GD-ROM or encrypted image. | Convert it to netboot format. |
| `is not a Chihiro BIOS` | The configured flash ROM is an Xbox BIOS. | Use `chihiro_xbox_bios.bin`. |

See [Sega Chihiro](../guides/chihiro.md#troubleshooting) for the complete
firmware table.

## Lobby and network-play status

| Status | Meaning | Action |
| --- | --- | --- |
| HTTP `400` | The lobby rejected the room metadata. | Check the lobby address and select a launchable game. |
| HTTP `401` / `403` | The room token is missing or no longer valid. | Close the dialog and host/join again. |
| HTTP `404` | The room code does not exist or expired. | Ask the host for a new code. |
| HTTP `429` | The lobby rate limit was reached. | Wait a minute and retry. |
| `invalid_response` | The lobby returned JSON XGrid could not read. | Update XGrid; check the lobby health page. |
| `Waiting for other consoles` | The room exists but no other console has registered yet. | Share the code. |
| `Consoles joined, waiting for game traffic` | A console is registered; the game has not sent network traffic. | Open the title's System Link/LAN screen. |
| `Room status is unavailable; the room itself is still usable.` | The lobby WebSocket signaling channel could not connect; UDP traffic can still work. | Check the lobby address and `/healthz`. |
| Direct never connects | NAT or firewall blocks the punched path. | Use **Auto** or **Relay only**. |

The lobby returns its own stable error codes in some responses. The message is
shown in the Network Play dialog; the Activity log keeps the HTTP status.

## Service failures

Usage statistics, bug reports and the update check are best-effort. A failure
does not stop a launch.

| Service | Failure behaviour |
| --- | --- |
| Usage statistics | Debug log entry; the application continues. |
| Bug report | Queued on a background worker; a failed send is not retried forever. |
| Update check | Debug log entry; retried on the next launch. |
| Donation check | The banner remains; the dialog explains the reason. |
| Cover catalog | Cached catalog is used when available; local covers remain. |

## Related pages

- [Troubleshooting](troubleshooting.md)
- [Logs and diagnostics](../guides/diagnostics.md)
- [Network play](../guides/network-play.md)
- [Sega Chihiro](../guides/chihiro.md)
- [Compatibility](compatibility.md)
