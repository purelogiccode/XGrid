# Play history

The **Play history** page lists completed console sessions: title, local start
time, duration and whether the session stopped or faulted. Open it from
**View > Play history** or the toolbar's **History** button.

- A row is added when a game launched from the Library stops, powers off or
  faults. With Core2's `dashboard` feature, a title launched from the guest
  dashboard starts its own session when the core reports its title id; returning
  to the dashboard completes it in place.
- Dashboard-only sessions and disc swaps during a session (including a **Next
  disc** restart on a core without live disc control) do not add rows.
- The newest 500 sessions are kept.
- The history is stored in `<data>/play-history.json`, separate from the
  Library's aggregate play time in `settings.json`.
- A corrupt file is backed up as `play-history.json.bak` and a newer schema as
  `play-history.json.newer`.
- **Refresh** reloads the file, **Open folder** shows the data folder and
  **Clear** deletes every recorded session.

Full guide: [Play history](https://github.com/purelogiccode/XGrid/blob/master/docs/guides/play-history.md).
