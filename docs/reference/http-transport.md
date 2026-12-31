# HTTP control transport

The core normally exposes a token-authenticated line channel to the shell. An
optional HTTP listener runs beside it for scripts, diagnostics and external
tools. It uses the same command dispatcher, event ring and token; it never
carries the picture or guest memory outside the validated command handlers.
Both the primary core and Core2 expose the line channel and listener with the
same contract on Windows, Linux and macOS; Core2's line and HTTP servers live in
`core/xgrid2/xgrid2_server.c` and `core/xgrid2/xgrid2_http.c`.

## Enabling

The listener starts with the line channel. The core reads
`XGRID_CONTROL_FILE` and `XGRID_CONTROL_TOKEN` from its environment, writes the
line port to the control file and the HTTP port to `<control-file>.http`.
The shell sets those variables for a separate core process; a tool that starts
its own core can do the same.

After the file exists, the request URL is
`http://127.0.0.1:<port>`. The listener binds loopback only and handles one
request per connection.

## Authentication

Every request needs the token:

```http
Authorization: Bearer <token>
```

`X-XGrid-Token: <token>` is accepted as a shortcut. A missing or wrong token
returns `401` with `WWW-Authenticate: Bearer`.

## Endpoints

| Method | Path | Result |
| --- | --- | --- |
| `GET` | `/health` | `{"ok":true}` when authenticated. |
| `GET` | `/events?after=N` | The event array from sequence `N` onward. |
| `GET` | `/stats` | The `STATS` result: raw JSON when the command returns JSON, otherwise the command envelope with the payload base64-encoded in `data`. |
| `GET` | `/config` | The effective-settings JSON from `CONFIG`. |
| `POST` | `/command` | Runs the text in the body, exactly as the line channel would. |

### POST /command

The body is one command line, such as `PING`, `STATS`,
`DISPLAY FPS 60`, `SNAPSHOT SAVE <base64 name>` or
`MEDIA PROBE <base64 path>`. String arguments and paths use the same base64
encoding as the line channel.

The response is a JSON envelope:

```json
{"ok":true,"value":1}
{"ok":true,"json":{"frames":1234}}
{"ok":true,"text":"..."}
{"ok":false,"status":-2}
```

`value` is the command's integer result. `json` is present when the command
returned a JSON document; `text` contains other UTF-8 text; `data` contains
base64 for binary payloads such as a memory read.

### GET /events

`after` is the last sequence number already seen, so a poller can request only
new events. The response is the event array as `application/json`, not a JSON
string.

### GET /stats and GET /config

These are convenience aliases for the corresponding commands. Their payload is
returned as raw JSON when the command returns a JSON document; otherwise the
usual command envelope carries the result (for example, Core2's binary `STATS`
snapshot is base64-encoded in `data`). Both cores implement `CONFIG GET`,
`CONFIG SET` and `CONFIG RESET`; Core2 seeds the settings resolver from its
launch options (reported in the configuration layer with source `toml`),
environment variables and the command layer used by `CONFIG` and `DISPLAY`.
Core2 serves its own line command set through `POST /command` and the same
`-media-service` gating as the line channel.

## Examples

```powershell
$portText = Get-Content "$env:XGRID_CONTROL_FILE.http" -Raw
$port = [int]$portText
$headers = @{ Authorization = "Bearer $env:XGRID_CONTROL_TOKEN" }
Invoke-RestMethod -Uri "http://127.0.0.1:$port/stats" -Headers $headers
Invoke-RestMethod -Uri "http://127.0.0.1:$port/command" -Method Post `
    -Headers $headers -ContentType 'text/plain' -Body 'PING'
```

```bash
PORT=$(cat "$XGRID_CONTROL_FILE.http")
curl -H "Authorization: Bearer $XGRID_CONTROL_TOKEN" \
     "http://127.0.0.1:$PORT/events?after=0"
```

## Limits and safety

- Loopback only; there is no TLS and no remote bind option.
- Request headers and line are capped at 16 KiB; the command body is capped at
  8 KiB.
- One request is handled per connection and the connection closes after the
  response.
- `POST /command` has the same authority as the line channel. Protect the token
  like a password and do not expose the port through a proxy.
- A stopped core removes both port files.

The HTTP listener is optional tooling. The shell keeps using the line channel,
and neither transport carries the emulated picture.
