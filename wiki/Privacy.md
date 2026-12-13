# Privacy and data

XGrid runs locally. It does not require an account, upload game data, show ads or
include third-party analytics SDKs.

| Data | When | Where | Opt-out |
| --- | --- | --- | --- |
| Usage hit | Once at launch | ApplicationStats | `XGRID_DISABLE_STATISTICS=1` |
| Bug report | On a reportable warning/error | Bug-report service | `XGRID_DISABLE_BUG_REPORTS=1` |
| Donation email | Donation check | Donation API | Do not check |
| Cover catalog/images | Online covers enabled | Cloudflare R2 | Settings → Library → Cover art |
| Update check | Once per day at launch | Signed manifest on GitHub releases | `XGRID_DISABLE_UPDATE_CHECK=1` |
| Update download | Automatically after a check, or when you choose **Download update** | GitHub release assets | Settings → Updates → automatic download |
| Network-play room | Only when hosting/joining | Lobby and UDP relay | Do not use Network Play |
| Logs/settings | Local | Data folder | Delete or change level |
| Play history | When a session ends | Local `play-history.json` | Clear the page or delete the file |

## Details

- **Usage hit:** application ID and version only.
- **Bug report:** environment, version, message and exception. A faulted core
  also adds the core build, renderer, graphics device, exit code and native
  backtrace text. No game data, firmware, save states, screenshots, binary
  crash dumps or file contents. Paths may appear in an exception. Expected input
  failures, such as a wrong path, an invalid image or a truncated snapshot, stay
  local.
- **Donation email:** stored locally; sent only to the verification API; never
  logged or attached to bug reports.
- **Network play:** sends the emulator tag, game content id, display name, player
  count and public UDP endpoint to the lobby. The relay forwards opaque Ethernet
  frames or the Chihiro cabinet-link TCP stream and does not inspect game data.
- **Covers:** matching runs locally. The catalog host receives the catalog and
  image requests, not your library contents.
- **Logs:** 14 daily files under the local application-data folder. Delete them
  at any time.

Contact: **contact@purelogiccode.com**. Security reports use private reporting
per [SECURITY.md](https://github.com/purelogiccode/XGrid/blob/master/SECURITY.md).

Full page: [Privacy and data](https://github.com/purelogiccode/XGrid/blob/master/docs/legal/privacy.md).
