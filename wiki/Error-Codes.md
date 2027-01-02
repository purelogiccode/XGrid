# Error and status reference

Start with the **Activity** page and the rolling log; both hold the full message.

## XGrid exit codes

| Code | Meaning |
| --- | --- |
| `0` | Clean run. |
| `1` | Core failure or summary write failure. |
| `2` | Configuration or media validation failed. |
| `3` | Core ran but published no frames. |

## Startup and settings

| Message | Action |
| --- | --- |
| Settings could not be read | XGrid moves the file to `settings.json.bak` and uses defaults. Restore it if needed. |
| Settings use a newer schema | XGrid moves the file to `settings.json.newer` and uses defaults. Update XGrid to load it. |
| Settings are not accessible | Fix data-folder permissions. |
| Emulator binary was not found | Set **Core** to **LLE (Low Level Emulation Core)** or **Explicit core binary path**, set `XGRID_CORE`, or install the packaged core. |
| The HLE (High Level Emulation Core) binary (XGridCore2) was not found | Build Core2, set `XGRID_CORE2`, or select another core in **Settings > Emulator**. |
| Configured core binary was not found | Choose an existing binary under **Settings > Emulator > Explicit core binary path**. |
| Choose a BIOS image first | Configure the BIOS in **Settings → System**. |
| Firmware is not configured yet | Same as above. |

## Display

| Symptom | Action |
| --- | --- |
| White game view | The core was slow to create or attach its display. Wait a few seconds; if it stays white, stop the console and start the game again. The separate core process isolates a stalled core. |

## Chihiro

| Code | Meaning | Fix |
| --- | --- | --- |
| **Error 05** | Region/cabinet check failed. | Try another **Region**. |
| **Error 14** | Network firmware version rejected. | Add `ver1305.bin`; MJ2 needs 12.06, MJ3 13.05. |
| `is not a FATX image` | The image is a GD-ROM or encrypted. | Use **File → Open Chihiro GD-ROM...** or convert it to netboot format. |
| `is not a Chihiro BIOS` | Wrong flash ROM. | Use `chihiro_xbox_bios.bin`. |

## Network play

| Status | Meaning | Action |
| --- | --- | --- |
| HTTP `404` | Room code expired or does not exist. | Ask the host for a new code. |
| HTTP `429` | Lobby rate limit. | Wait a minute. |
| `invalid_response` | Unreadable JSON from the lobby. | Update XGrid; check the lobby. |
| Waiting for other consoles | No other console has registered yet. | Share the code. |
| Waiting for game traffic | A console is joined; the game has not used the network. | Open System Link/LAN in the game. |
| Room status is unavailable | Lobby signaling failed; room traffic may still work. | Check the lobby address and `/healthz`. |
| Direct never connects | NAT/firewall. | Use Auto or Relay only. |

The emulated Xbox kernel shows its own error screens. XGrid does not remap them;
record the exact code and the core log.

## More

- [Error and status reference](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/error-codes.md)
- [Troubleshooting](Troubleshooting)
- [Network play](Network-Play)
