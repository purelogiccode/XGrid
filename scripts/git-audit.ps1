# git-audit.ps1 - report work that a second machine would not see.
#
# XGrid is developed on more than one machine. Git only carries committed work
# that has been pushed: a local branch, an uncommitted edit, a stash or a local
# tag stays in this clone's object database. This script finds all of it so a
# session can end with nothing stranded.
#
# Usage:
#   pwsh -File scripts/git-audit.ps1              # report; fail on unpushed work
#   pwsh -File scripts/git-audit.ps1 -ReportOnly  # report; always exit 0
#   pwsh -File scripts/git-audit.ps1 -IncludeIgnored
#
# The exit code is 1 when a branch, commit, tag, stash or working-tree change
# is not reachable from a remote, so it can gate a session close.

param(
    [switch]$ReportOnly,
    [switch]$IncludeIgnored
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$problems = [System.Collections.Generic.List[string]]::new()

function Section([string]$title) {
    Write-Output ""
    Write-Output "== $title =="
}

function Problem([string]$message) {
    $script:problems.Add($message)
    Write-Output "  [stranded] $message"
}

function Info([string]$message) {
    Write-Output "  $message"
}

try {
    $null = git rev-parse --is-inside-work-tree 2>$null
}
catch {
    Write-Error "Not a git work tree: $root"
    exit 2
}

$branch = (git rev-parse --abbrev-ref HEAD).Trim()
$remotes = @(git remote)
if ($remotes.Count -eq 0) {
    Problem "no git remote is configured; nothing can be pushed"
}

Write-Output "XGrid git audit"
Write-Output "  branch: $branch"
Write-Output "  head:   $((git rev-parse --short HEAD).Trim())"
Write-Output "  remotes: $($remotes -join ', ')"

Section "Local branches"
$branches = @(git for-each-ref --format='%(refname:short)%09%(upstream:short)%09%(upstream:track)' refs/heads)
foreach ($line in $branches) {
    $parts = $line -split "`t"
    $name = $parts[0]
    $upstream = if ($parts.Count -gt 1) { $parts[1] } else { "" }
    $track = if ($parts.Count -gt 2) { $parts[2] } else { "" }
    if ([string]::IsNullOrWhiteSpace($upstream)) {
        Problem "branch '$name' has no upstream; push it with: git push -u origin $name"
    }
    elseif ($track -match 'ahead') {
        Problem "branch '$name' is $track of $upstream; push it with: git push"
    }
    else {
        Info "$name -> $upstream $track"
    }
}

Section "Commits not on any remote"
$unpushed = @(git log --branches --not --remotes --oneline)
if ($unpushed.Count -gt 0) {
    foreach ($commit in $unpushed | Select-Object -First 40) {
        Write-Output "  $commit"
    }
    Problem "$($unpushed.Count) commit(s) exist only in this clone; run: git push --all"
}
else {
    Info "none"
}

Section "Working tree"
$status = @(git status --porcelain)
$tracked = @($status | Where-Object { $_ -notmatch '^\?\?' })
$untracked = @($status | Where-Object { $_ -match '^\?\?' })
if ($tracked.Count -gt 0) {
    foreach ($entry in $tracked | Select-Object -First 40) {
        Write-Output "  $entry"
    }
    Problem "$($tracked.Count) tracked file(s) changed or staged; commit them or discard them"
}
else {
    Info "no tracked changes"
}
if ($untracked.Count -gt 0) {
    foreach ($entry in $untracked | Select-Object -First 40) {
        Write-Output "  $entry"
    }
    Problem "$($untracked.Count) untracked file(s); add the ones that are work, ignore the rest"
}

Section "Stashes"
$stashes = @(git stash list)
if ($stashes.Count -gt 0) {
    foreach ($stash in $stashes) {
        Write-Output "  $stash"
    }
    Problem "$($stashes.Count) stash(es) exist only in this clone; commit and push them"
}
else {
    Info "none"
}

Section "Tags"
$localTags = @(git tag)
if ($localTags.Count -gt 0) {
    $remoteTags = @()
    if ($remotes.Count -gt 0) {
        try {
            $remoteTags = @(git ls-remote --tags $remotes[0] 2>$null |
                ForEach-Object { ($_ -split "`t")[1] -replace '^refs/tags/', '' -replace '\^\{\}$', '' } |
                Select-Object -Unique)
        }
        catch {
            Info "could not read remote tags (offline?); skipping the tag comparison"
        }
    }
    if ($remoteTags.Count -gt 0) {
        $missing = @($localTags | Where-Object { $remoteTags -notcontains $_ })
        if ($missing.Count -gt 0) {
            foreach ($tag in $missing) {
                Write-Output "  $tag"
            }
            Problem "$($missing.Count) tag(s) are local only; run: git push --tags"
        }
        else {
            Info "all $($localTags.Count) tags are on the remote"
        }
    }
}
else {
    Info "none"
}

if ($IncludeIgnored) {
    Section "Ignored paths (not work by policy)"
    $ignored = @(git status --ignored=matching --porcelain |
        Where-Object { $_ -match '^!! ' } |
        ForEach-Object { $_.Substring(3) })
    foreach ($entry in $ignored | Select-Object -First 40) {
        Write-Output "  $entry"
    }
    if ($ignored.Count -gt 40) {
        Info "... and $($ignored.Count - 40) more"
    }
    Info "build output, data/, References2/, dist/ and wt-data/ are ignored on purpose"
}

Write-Output ""
if ($problems.Count -gt 0) {
    Write-Output "STRANDED WORK: $($problems.Count) issue(s)"
    Write-Output "Before switching machines, run:"
    Write-Output "  git add -A; git commit -m '...'; git push --all; git push --tags"
    if (-not $ReportOnly) {
        exit 1
    }
}
else {
    Write-Output "CLEAN: every branch, commit, tag and file change is reachable from the remote."
}
exit 0
