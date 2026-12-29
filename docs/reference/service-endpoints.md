# Service endpoints

XGrid uses a small set of HTTPS services. Every call is best-effort: a failure
never prevents the emulator from starting or a game from running.

## Endpoints

| Purpose | Method and URL | Authentication | Opt-out |
| --- | --- | --- | --- |
| Usage statistics | `POST https://www.purelogiccode.com/ApplicationStats/stats` | Statistics API key | `XGRID_DISABLE_STATISTICS=1` |
| Bug reports | `POST https://www.purelogiccode.com/bugreport/api/send-bug-report` | Bug-report API key | `XGRID_DISABLE_BUG_REPORTS=1` |
| Donation verification | `POST https://www.purelogiccode.com/api/donations/verify` | Donation API key | Do not check a donation |
| Donation page | `GET https://www.purelogiccode.com/donate?app=xgrid&email=...` | Anonymous | Do not press **Donate** |
| Update manifest | `GET https://github.com/purelogiccode/XGrid/releases/latest/download/update-manifest.json` and `.sig` (beta: `.../releases/download/update-beta/update-manifest.json` and `.sig`) | Anonymous | `XGRID_DISABLE_UPDATE_CHECK=1` |
| Update check | `GET https://api.github.com/repos/purelogiccode/XGrid/releases/latest` | Optional token for rate limits | `XGRID_DISABLE_UPDATE_CHECK=1` |
| Tag fallback | `GET https://api.github.com/repos/purelogiccode/XGrid/tags` | Optional token for rate limits | Same as update check |
| Update download | `GET https://github.com/purelogiccode/XGrid/releases/download/<tag>/<asset>` (or the signed manifest asset URL) | Optional token for private access | Do not press **Download update** |
| Cover catalog | `GET https://assets.purelogiccode.com/xgrid/v1/catalog.json` | Anonymous | Settings → Library → Cover art |
| Cover images | `GET https://assets.purelogiccode.com/xgrid/v1/images/<sha256>.webp` | Anonymous | Settings → Library → Cover art |
| Network-play room | `POST https://lobby.purelogiccode.com/v1/rooms` | Anonymous | Do not host or join |
| Network-play join/status | `POST/GET https://lobby.purelogiccode.com/v1/rooms/<code>` | Anonymous / slot token | Do not host or join |
| Network-play UDP | `lobby-direct.purelogiccode.com:5700`, relay ports `41000-41999` | Room slot token | Do not host or join |
| Chihiro cabinet TCP relay | `lobby-direct.purelogiccode.com:40000-40999` | Room slot token | Do not host or join |

The repository is public. The update check works without a token; a token only
raises GitHub's API rate limit.

## Request summaries

### Statistics

```json
{
  "applicationId": "xgrid",
  "version": "0.10.0"
}
```

More: [Logs and diagnostics](../guides/diagnostics.md).

### Bug report

```json
{
  "message": "=== Environment Details === ...",
  "applicationName": "XGrid",
  "version": "0.10.0",
  "environment": "Windows 10.0; X64; 64-bit process, 64-bit OS",
  "stackTrace": "System.InvalidOperationException: ..."
}
```

More: [Logs and diagnostics](../guides/diagnostics.md) and
[Privacy and data](../legal/privacy.md).

### Donation verification

```json
{
  "email": "donor@example.com",
  "applicationSlug": "xgrid"
}
```

More: [Donation API](donation-api.md).

### Cover catalog

`catalog.json` is a static JSON index. Images are immutable, content-addressed
WebP files named by the SHA-256 of their bytes. Matching runs locally; only the
catalog and matched images are requested. The default endpoint is configurable
under **Settings → Library → Cover art**.

### Network-play lobby

The lobby is only contacted when the user opens **Network Play** and hosts or
joins a room. Creating a room sends the emulator tag, protocol version, game
content id (an XBE title id or file name), display name, console count and
per-console local player count. Joining sends the same metadata plus its local
player count. The lobby returns a six-character join code, UDP rendezvous/relay
endpoints and a WebSocket signaling endpoint for slot presence, readiness and
transport status.

The UDP path carries opaque XGrid Ethernet frames with authenticated v2 lobby
control datagrams. Each console's slot token signs rendezvous registration and
relay registration, and direct or relayed traffic is grouped per console pair. A
Chihiro cabinet link uses the per-room TCP control relay instead; after the
challenge proof and paired preamble it is byte-transparent. The lobby sees the
players' public IP addresses and packet sizes; it does not inspect the game
data. The room slot token authenticates a player to the UDP rendezvous, the TCP
relay, the UDP relay and the signaling socket. The client accepts a missing
protocol version from an older lobby, but refuses a non-zero version or emulator
tag that does not match this build, so a protocol change produces one clear
message instead of a broken session.
More: [Network play](../guides/network-play.md).

## Timeouts and failure behavior

| Client | Timeout | On failure |
| --- | --- | --- |
| Statistics | 8 seconds | Debug log, ignored. |
| Bug report | 12 seconds per report | Queue logs the failure and continues. |
| Donation | 10 seconds | Returns `Unavailable`; the banner stays. |
| Update check | 8 seconds | Debug log, no prompt. |
| Cover catalog | 30 seconds | Keeps the cached catalog; local covers remain. |
| Cover image | 120 seconds | Records a failed cover; local covers remain. |

No service call is retried in a tight loop. The bug-report queue enforces the
service limit of ten reports per minute.

## Overrides

| Variable | Effect |
| --- | --- |
| `XGRID_DISABLE_STATISTICS` | Set to `1` or `true` to skip the launch hit. |
| `XGRID_DISABLE_BUG_REPORTS` | Set to `1` or `true` to stop report uploads. |
| `XGRID_DISABLE_UPDATE_CHECK` | Set to `1` or `true` to skip GitHub. |
| `XGRID_BUGREPORT_API_KEY` | Alternate bug-report key. |
| `XGRID_STATS_API_KEY` | Alternate statistics key. |
| `XGRID_GITHUB_TOKEN` | Optional token for a higher GitHub rate limit. |
| `XGRID_DONATION_ENDPOINT` | Alternate donation verification URL. |
| `XGRID_DONATION_PAGE` | Alternate donation page. |
| `XGRID_DONATION_API_KEY` | Alternate donation key. |

Override values are read once at startup. Missing values fall back to the
compiled defaults. A malformed endpoint is reported as an unavailable service
rather than crashing the shell.
