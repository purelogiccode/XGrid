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
| Discord Rich Presence | While a game runs, when enabled | Local Discord client IPC | Settings → Integrations → Enable Discord Rich Presence (off by default) |
| Insignia network profile | While a game runs with the Insignia profile selected | Normal core NAT traffic to Insignia services | Settings → Network → Network profile: Default |
| Insignia connectivity test | Only when you press **Test Insignia connection** | Configured DNS resolver and resolved Xbox Live host | Do not press the test |
| Logs/settings | Local | Data folder | Delete or change level |
| Play history | When a session ends | Local `play-history.json` | Clear the page or delete the file |

## Details

- **Usage hit:** application ID and version only.
- **Bug report:** environment, version, message and exception. A faulted core
  also adds the core build, renderer, graphics device, exit code, newest crash
  report path, recent core events, the core log tail and native backtrace text.
  No game data, firmware, save states, screenshots, binary crash dumps or file
  contents. Paths may appear in an exception, core event or the core log tail.
  Expected input failures, such as a wrong path, an invalid image or a truncated
  snapshot, stay local.
- **Donation email:** stored locally; sent only to the verification API; never
  logged or attached to bug reports.
- **Network play:** sends the emulator tag, game content id, display name, player
  count and public UDP endpoint to the lobby. The relay forwards opaque Ethernet
  frames or the Chihiro cabinet-link TCP stream and does not inspect game data.
- **Covers:** matching runs locally. The catalog host receives the catalog and
  image requests, not your library contents.
- **Discord Rich Presence:** opt-in and off by default; requires
  `XGRID_DISCORD_CLIENT_ID` set to the numeric Discord application id. Talks
  only to the local Discord client IPC endpoint and sends the display title,
  title ID, elapsed time and pause state, process id and nonce; never paths,
  settings or guest data. Disabling clears the activity.
- **Insignia:** optional external Xbox Live replacement. Selecting the Insignia
  profile routes the guest through normal core NAT to Insignia services; XGrid
  never stores Insignia email, subscription codes, gamertags or passwords. The
  manual connectivity test sends one DNS query for `as.xboxlive.com` and probes
  TCP ports 80/443/3074 only when pressed.
- **Local integrations:** the tray icon is local. A Steam shortcut writes only
  `shortcuts.vdf`, keeps a `.bak` backup, refuses while Steam is running and
  never modifies the game image.
- **Logs:** 14 daily files under the local application-data folder. Delete them
  at any time.

Contact: **contact@purelogiccode.com**. Security reports use private reporting
per [SECURITY.md](https://github.com/purelogiccode/XGrid/blob/master/SECURITY.md).

Full page: [Privacy and data](https://github.com/purelogiccode/XGrid/blob/master/docs/legal/privacy.md).
