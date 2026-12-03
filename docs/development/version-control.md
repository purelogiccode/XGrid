# Working across machines

XGrid is developed on more than one machine. Git carries **committed work that
was pushed**; everything else stays in the clone that created it. That includes
local branches, stashes, local tags and uncommitted edits. A clone on another
machine cannot see them, and a restored or re-created working copy cannot bring
them back.

## Session close

Run the audit before switching machines or ending a session:

```powershell
pwsh -File scripts/git-audit.ps1
```

The script reports and fails on:

- a local branch with no upstream;
- a branch that is ahead of its upstream;
- commits reachable only from local branches;
- tracked changes and untracked files;
- stashes;
- tags that are not on the remote.

Close the session with:

```powershell
git add -A
git commit -m "<subsystem>: <what changed>"
git push --all origin
git push --tags origin
pwsh -File scripts/git-audit.ps1
```

The audit must print `CLEAN` before the machine is left. Use
`-ReportOnly` when you want the report without a non-zero exit code, and
`-IncludeIgnored` to list ignored paths.

## What is not tracked on purpose

The audit does not treat these as stranded work, because the repository policy
keeps them out of git:

| Path | Reason |
| --- | --- |
| `data/`, `*.bin`, `*.iso`, `*.qcow2`, `*.xbe` | firmware, HDD images and game data are never committed |
| `References2/`, `References/` | read-only third-party oracle material |
| `dist/`, `build/`, `bin/`, `obj/`, `artifacts/`, `publish/` | build output |
| `wt-data/`, `runs/` | local probe and benchmark scratch |
| `.idea/`, `.vs/`, `*.user` | editor state |

If a file is excluded by one of those patterns and is real work (a new script, a
test fixture, a patch record), move it out of the ignored path or add a narrow
negation to `.gitignore` in the same change.

## Recovering work from another clone

If a branch exists only on another machine, recover it there and push it:

```powershell
git branch -vv
git log --branches --not --remotes --oneline
git push -u origin <branch>
```

When the machine cannot reach the network, export everything to a bundle and
copy the single file:

```powershell
git bundle create xgrid-<date>.bundle --all
# on this machine
git fetch /path/to/xgrid-<date>.bundle '*:refs/remotes/bundle/*'
```

Uncommitted work is not part of a bundle. Commit it first, or write a patch with
`git diff` plus `git status`.

## Related

- [Building from source](building.md)
- [Quality gates](quality-gates.md)
- [Release checklist](release-checklist.md)
