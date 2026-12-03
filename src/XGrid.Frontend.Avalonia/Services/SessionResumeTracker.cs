using System;
using System.Collections.Generic;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>The next step after a save-state refresh while a resume is pending.</summary>
public enum SessionResumeStep
{
    /// <summary>No resume is pending.</summary>
    None,

    /// <summary>The snapshot was found and is compatible; load it when the guest is ready.</summary>
    Load,

    /// <summary>The snapshot store may still be opening; refresh again.</summary>
    Retry,

    /// <summary>The snapshot belongs to another build, title or hard-disk image.</summary>
    Incompatible,

    /// <summary>No session snapshot appeared before the retry budget ran out.</summary>
    NotFound,
}

/// <summary>
/// Tracks the automatic session resume: the snapshot store may not be open on
/// the first refresh, so a missing snapshot is retried a bounded number of
/// times, and a found snapshot waits for the guest's early boot before it is
/// loaded. The sidecar-selected generation is preferred; without one, the
/// primary name wins over the backup. One successful load consumes the found
/// state, so the same snapshot is never restored twice.
/// </summary>
public sealed class SessionResumeTracker
{
    private readonly int _maxAttempts;
    private readonly long _delayMs;
    private readonly string? _expectedName;
    private bool _pending;
    private bool _found;
    private string? _foundName;
    private int _attempts;
    private long _notBefore;

    /// <summary>Creates a tracker.</summary>
    /// <param name="maxAttempts">
    /// How many refreshes may report a missing snapshot before the resume is
    /// abandoned. The core may still be opening the hard-disk image.
    /// </param>
    /// <param name="delayMs">
    /// How long to wait after <see cref="Begin"/> before the snapshot may be
    /// loaded. Loading during the retail boot's first seconds trips a DSP
    /// state assertion in the core.
    /// </param>
    /// <param name="expectedName">
    /// The session generation recorded by the sidecar, the primary name for a
    /// sidecar written before the two-generation layout, or null to accept
    /// whichever session generation the store reports.
    /// </param>
    public SessionResumeTracker(
        int maxAttempts = 50,
        long delayMs = 12_000,
        string? expectedName = SessionSnapshotNames.Primary)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxAttempts);
        ArgumentOutOfRangeException.ThrowIfNegative(delayMs);

        _maxAttempts = maxAttempts;
        _delayMs = delayMs;
        _expectedName = string.IsNullOrEmpty(expectedName) ? null : expectedName;
    }

    /// <summary>Gets a value indicating whether a refresh is still being watched.</summary>
    public bool IsPending => _pending;

    /// <summary>Gets a value indicating whether a compatible snapshot is waiting for the delay.</summary>
    public bool IsFound => _found;

    /// <summary>Gets the session generation found by the last refresh, or null.</summary>
    public string? FoundName => _foundName;

    /// <summary>Starts watching for a session snapshot.</summary>
    /// <param name="nowMs">Current millisecond clock value.</param>
    public void Begin(long nowMs)
    {
        _pending = true;
        _found = false;
        _foundName = null;
        _attempts = 0;
        _notBefore = nowMs + _delayMs;
    }

    /// <summary>Stops watching and forgets any found snapshot.</summary>
    public void Cancel()
    {
        _pending = false;
        _found = false;
        _foundName = null;
        _attempts = 0;
    }

    /// <summary>
    /// Evaluates one completed refresh and reports the next step.
    /// </summary>
    /// <param name="names">Snapshot names reported by the refresh.</param>
    /// <param name="describeMismatch">
    /// Called only when the session snapshot exists; returns why it cannot be
    /// resumed, or null when it is compatible.
    /// </param>
    /// <returns>The step to take and, for an incompatible snapshot, the reason.</returns>
    public (SessionResumeStep Step, string? Problem) HandleRefresh(
        IReadOnlyList<string> names,
        Func<string?> describeMismatch)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(describeMismatch);

        if (!_pending)
        {
            return (SessionResumeStep.None, null);
        }

        string? found = FindSession(names);
        if (found is not null)
        {
            _pending = false;
            _attempts = 0;
            string? problem = describeMismatch();
            if (problem is not null)
            {
                return (SessionResumeStep.Incompatible, problem);
            }

            _found = true;
            _foundName = found;
            return (SessionResumeStep.Load, null);
        }

        if (_attempts++ < _maxAttempts)
        {
            return (SessionResumeStep.Retry, null);
        }

        _pending = false;
        _attempts = 0;
        return (SessionResumeStep.NotFound, null);
    }

    /// <summary>
    /// Takes the found snapshot once the guest has had time to boot. A found
    /// state is consumed by the first successful take.
    /// </summary>
    /// <param name="nowMs">Current millisecond clock value.</param>
    /// <returns>True when the caller should queue the session load.</returns>
    public bool TryTakeLoad(long nowMs)
    {
        if (!_found || nowMs < _notBefore)
        {
            return false;
        }

        _found = false;
        return true;
    }

    private string? FindSession(IReadOnlyList<string> names)
    {
        if (_expectedName is not null)
        {
            return Contains(names, _expectedName) ? _expectedName : null;
        }

        if (Contains(names, SessionSnapshotNames.Primary))
        {
            return SessionSnapshotNames.Primary;
        }

        return Contains(names, SessionSnapshotNames.Backup)
            ? SessionSnapshotNames.Backup
            : null;
    }

    private static bool Contains(IReadOnlyList<string> names, string name)
    {
        for (int i = 0; i < names.Count; i++)
        {
            if (string.Equals(names[i], name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
