# HTTP control transport

Both the primary core and Core2 expose an optional HTTP listener beside the
shell's loopback line channel on Windows, Linux and macOS. It is intended for
scripts, diagnostics and external tools; the shell keeps using the line
channel. Core2 implements both transports in `core/xgrid2/xgrid2_server.c` and
`core/xgrid2/xgrid2_http.c`.

## Connecting

When the core starts with `XGRID_CONTROL_FILE` and `XGRID_CONTROL_TOKEN`, it
writes the line port to the control file and the HTTP port to
`<control-file>.http`. The listener binds `127.0.0.1` only.

Every request needs the token:

```http
Authorization: Bearer <token>
```

`X-XGrid-Token: <token>` also works.

## Endpoints

| Method | Path | Result |
| --- | --- | --- |
| `GET` | `/health` | `{"ok":true}`. |
| `GET` | `/events?after=N` | Event array from sequence `N`. |
| `GET` | `/stats` | The `STATS` result: raw JSON when the command returns JSON, otherwise the envelope with base64 `data`. |
| `GET` | `/config` | Effective-settings JSON from `CONFIG` (both cores). |
| `POST` | `/command` | Runs one line-protocol command from the body. |

`POST /command` returns an envelope with `ok` and, depending on the command,
`value`, `json`, `text` or `data`. Paths and names use the same base64 encoding
as the line channel. Core2 serves its supported line-command subset through
the same route and applies the same `-media-service` gating as its line
channel. Both cores support `CONFIG GET/SET/RESET`; Core2 populates the base
configuration layer from its launch options and environment, and its
`CONFIG`/`DISPLAY` commands update the command layer.

## Example

```powershell
$portText = Get-Content "$env:XGRID_CONTROL_FILE.http" -Raw
$port = [int]$portText
$headers = @{ Authorization = "Bearer $env:XGRID_CONTROL_TOKEN" }
Invoke-RestMethod -Uri "http://127.0.0.1:$port/command" -Method Post `
    -Headers $headers -ContentType 'text/plain' -Body 'PING'
```

## Limits

- Loopback only; no TLS or remote bind.
- 16 KiB request cap and 8 KiB command-body cap.
- One request per connection.
- The token grants the same authority as the line channel; keep it private.

See [HTTP control transport](https://github.com/purelogiccode/XGrid/blob/master/docs/reference/http-transport.md)
for the complete reference.
