# Play history

The **Play history** page records completed console sessions so you can see when
you played a title, how long the session lasted and whether it ended normally.

Open it from **View > Play history** or the toolbar's **History** button.

## What is recorded

- A session starts when a game launches and the core process starts successfully.
  With Core2, a title launched from the guest dashboard is followed by its
  core-reported title id and starts its own session; a title returning to the
  dashboard ends that session while the console stays powered on.
- The session ends when the console is stopped, the guest powers off, or the
  core faults.
- Each row shows the title, local start and end time, duration and result
  (**Stopped** or **Faulted**).
- The list is newest first. The most recent 500 sessions are kept.

The page is separate from the Library's **Recently played** list and its
accumulated play time. The Library keeps aggregate totals in `settings.json`;
Play history keeps individual sessions in its own file.

## What is not recorded

- Dashboard-only power-on sessions. Launch a game from the Library to create a
  history entry.
- Disc swaps during a running session, including a **Next disc** restart on a
  core without live disc control. The session keeps the title it launched with
  and its timer keeps running.
- Failed power-on attempts before the core starts.
- A session still running when XGrid itself is killed before it can stop the
  core cleanly. A normal Stop or power-off writes the row.

## Storage

The history is stored at:

```text
<data>/play-history.json
```

It is written through a temporary file and rename. A corrupt file is moved to
`play-history.json.bak` and a file from a newer schema is moved to
`play-history.json.newer`; XGrid starts a fresh history instead of failing to
open the page. The file is local to this computer and is not sent anywhere.

## Controls

- **Refresh** reloads the page from `play-history.json`.
- **Open folder** shows the XGrid data folder.
- **Clear** deletes every completed session immediately; there is no undo.

The page also shows a **Playing now** banner while a game session is being
timed. The active session is appended to the list when the console stops.
