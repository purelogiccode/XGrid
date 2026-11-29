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
| Settings are not accessible | Fix data-folder permissions. |
| Emulator binary was not found | Set **Emulator binary**, `XGRID_XEMU_CORE`, or install the packaged core. |
| Choose a BIOS image first | Configure the BIOS in **Settings → System**. |
| Firmware is not configured yet | Same as above. |

## Chihiro

| Code | Meaning | Fix |
| --- | --- | --- |
| **Error 05** | Region/cabinet check failed. | Try another **Region**. |
| **Error 14** | Network firmware version rejected. | Add `ver1305.bin`; MJ2 needs 12.06, MJ3 13.05. |
| `is not a FATX image` | The image is still a GD-ROM or encrypted. | Convert it to netboot format. |
| `is not a Chihiro BIOS` | Wrong flash ROM. | Use `chihiro_xbox_bios.bin`. |

## Network play

| Status | Meaning | Action |
| --- | --- | --- |
| HTTP `404` | Room code expired or does not exist. | Ask the host for a new code. |
| HTTP `429` | Lobby rate limit. | Wait a minute. |
| `invalid_response` | Unreadable JSON from the lobby. | Update XGrid; check the lobby. |
| Waiting for player 2 | Peer has not joined. | Share the code. |
| Waiting for game traffic | Peer joined; the game has not used the network. | Open System Link/LAN in the game. |
| Direct never connects | NAT/firewall. | Use Auto or Relay only. |

The emulated Xbox kernel shows its own error screens. XGrid does not remap them;
record the exact code and the core log.

## More

- [Error and status reference](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/error-codes.md)
- [Troubleshooting](Troubleshooting)
- [Network play](Network-Play)
