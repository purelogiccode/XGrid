# Privacy and data

XGrid runs locally. It does not require an account, does not upload game data and
does not include advertising or third-party analytics SDKs. The network features
are deliberately small, documented and optional.

## Summary

| Data | When | Where it goes | Can it be disabled? |
| --- | --- | --- | --- |
| Usage hit | Once at launch | ApplicationStats service | `XGRID_DISABLE_STATISTICS=1` |
| Warning/error bug report | When the app logs a warning or error | Bug-report service | `XGRID_DISABLE_BUG_REPORTS=1` |
| Donation email | When you check a donation or a saved address is refreshed | Donation verification API | Do not use **I already donated** |
| Cover catalog and images | When online covers are enabled and the library scans or downloads matched covers | Cloudflare R2 custom domain | Settings → Library → Cover art → **Use the online cover catalog** |
| Update check | Once at launch | GitHub API | `XGRID_DISABLE_UPDATE_CHECK=1` |
| Network-play room | Only when you host or join | Lobby service and its UDP relay | Do not use Network Play |
| Discord Rich Presence | While a game runs, when enabled | Local Discord client IPC | Settings → Integrations → **Enable Discord Rich Presence** (off by default) |
| Insignia network profile | While a game runs with the Insignia profile selected | Normal core NAT internet traffic to Insignia services | Settings → Network → **Network profile: Default** |
| Insignia connectivity test | Only when you press **Test Insignia connection** | Configured DNS resolver and resolved Xbox Live host on the configured ports | Do not press the test |
| Log file | Continuously | Local data folder | Delete the file; set `XGRID_LOG_LEVEL` |
| Settings | When changed | Local `settings.json` | Delete the file |
| Play history | When a session ends | Local `play-history.json` | Clear the page or delete the file |

## Usage statistics

The shell and headless runner send one `POST` per launch with:

- application id `xgrid`;
- the product version.

No email, machine name, hardware identifier, game title or path is sent. A
failure is ignored. The call is fire-and-forget and never delays the first frame.
The validation CLI does not send statistics.

## Bug reports

Reportable warnings and errors are queued and sent to the centralized bug-report
service. A report contains:

- the application name and version;
- the operating system, architecture, process/OS bitness, processor count, base
  directory and temporary path;
- the warning/error message;
- the exception type, message, source and stack trace, when an exception exists;
- for a faulted native core, a `=== Core Details ===` block with the core
  version, commit, renderer, graphics device, exit code, uptime, newest crash
  report path, recent core events and the tail of the core log, plus the native
  backtrace text.

Reports do not contain firmware, disc images, save states, screenshots,
recordings, the contents of game files or the binary crash dump. Paths may
appear in an exception message, the core log tail or core events if the code
that failed included them. The local log file contains the same event and is
useful when a report cannot be sent.

Expected input failures, such as a wrong path, an invalid image or a truncated
snapshot, are written to the local log only and are not submitted.

## Donation email

The optional donation email is stored locally in `settings.json`. It is sent only
to the donation verification API, only when you ask to check a donation or when a
previously saved address is refreshed at startup. It is never written to the log
and never attached to bug reports. The confirmed donation flag is local; the
website holds the donation record and the email you used there.

## Online cover art

The online cover catalog is optional and can be turned off under **Settings →
Library → Cover art**. When enabled, XGrid downloads the static `catalog.json`
and, for games that match locally, the content-addressed cover images. Matching
runs on your machine; game titles, paths and library contents are **not** sent to
the catalog host.

Requests go to the configured catalog URL (the default is
`assets.purelogiccode.com`), with the usual HTTP headers including the
`XGrid-CoverService/1.0` user agent and `If-None-Match` for catalog caching.
Catalog and image responses are cached under `<data>/covers-cache/` and can be
cleared at any time.

## Network play

Network play contacts the lobby only when you host or join a room. The lobby
receives:

- the emulator tag `xgrid` and protocol version;
- the game content id (XBE title id or file name);
- your display name and player count;
- your public IP address and UDP endpoint, so the other player can reach you or
  the relay can carry the session.

The room code and slot tokens are bearer secrets. The relay forwards opaque
Ethernet frames, or the Chihiro cabinet-link TCP stream, and does not inspect the
game data. The service is not an account system and does not receive firmware,
disc images or save states. More: [Network play](../guides/network-play.md).

## Discord Rich Presence

Discord Rich Presence is opt-in and off by default (**Settings →
Integrations**). When enabled, XGrid talks only to the local Discord client over
its named pipe on Windows or Unix domain socket on Linux and macOS. It sends
the running game's display title, XBE title ID, elapsed time and
running/paused state, plus the process id and a nonce required by the IPC
protocol. It never sends file paths, settings, media, firmware, save states or
any other guest data, and it adds no native dependency. A Discord client must
be running locally and `XGRID_DISCORD_CLIENT_ID` must be set to the numeric
Discord application id used for the handshake; without it the option stays
inactive. Disabling the option clears the activity and closes the connection.

## Insignia mode

Insignia is an optional external Xbox Live replacement service. Selecting the
**Xbox Live (Insignia)** network profile under **Settings → Network** makes the
core NAT hand the configured primary resolver (`46.101.64.175` by default) to
the guest and route the console's internet traffic through Insignia while a game
runs, just like normal NAT networking. The console then contacts Insignia
services under the user's own Insignia account. XGrid does not operate Insignia,
does not register accounts and never stores your Insignia email, subscription
code, gamertag or password.

The **Test Insignia connection** action is host-side and runs only when you
press it: it sends a DNS query for `as.xboxlive.com` to the configured primary
or secondary resolver and attempts a TCP connection to the resolved address on
ports 80, 443 and 3074. It does not start the emulator or register anything.
Turning the profile back to **Default** removes the DNS override and the
Insignia routing for the next launch. System Link launches always override the
Insignia profile and use only the local LAN bridge.

## Local integrations

The optional tray icon and Steam shortcut writer stay local. A Steam shortcut
addition writes only Steam's `shortcuts.vdf`, keeps a `shortcuts.vdf.bak` backup
beside it, refuses while Steam is running and never modifies the game image.
The manual fallback copies a launch command to the clipboard; nothing is
uploaded.

## Logs

Serilog writes rolling files under the per-user local application-data folder
(`%LOCALAPPDATA%\XGrid\logs` on Windows). Fourteen daily files are retained. The
log includes startup details, configured paths and diagnostic messages; it does
not include the donation email. Delete the folder at any time.

## Update check

The update check asks the GitHub API for the latest release or tag of the public
repository. It sends a user-agent built from the application name and version.
`XGRID_GITHUB_TOKEN` is optional and only raises the API rate limit; it is never
logged.

Downloading an update is a separate request driven by the signed manifest or
an explicit download action. XGrid fetches the release manifest, the package
and (on the fallback path) its `SHA256SUMS` file from GitHub, uses them only to
verify the download, and stores the verified file under the local
application-data folder in `XGrid/updates/<version>/`. Installation asks for
consent unless the user enables automatic staged install; the update state,
pending startup handshake and rollback backup stay local in `XGrid/updates/`
and never contain user game data. No update request contacts any other
service.

## Website

The donation page, bug-report service, statistics service and product downloads
are hosted by PureLogicCode. Their server-side retention and payment processing
are described on the website and by the payment provider. XGrid does not control
those records.

## Contact

Privacy questions: **contact@purelogiccode.com**. Security reports:
**contact@purelogiccode.com** or GitHub private vulnerability reporting. See
[`SECURITY.md`](https://github.com/purelogiccode/XGrid/blob/master/SECURITY.md).

## Related pages

- [Service endpoints](../reference/service-endpoints.md)
- [Logs and diagnostics](../guides/diagnostics.md)
- [Supporting XGrid](../guides/donations.md)
