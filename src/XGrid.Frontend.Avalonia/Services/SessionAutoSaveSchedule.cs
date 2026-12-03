using System;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>Why the automatic session snapshot is due.</summary>
public enum SessionAutoSaveReason
{
    /// <summary>No automatic save is due.</summary>
    None,

    /// <summary>The console just paused and pause autosave is enabled.</summary>
    Pause,

    /// <summary>The configured interval elapsed.</summary>
    Interval,
}

/// <summary>
/// Decides when the shell should write the automatic <c>xgrid-session</c>
/// snapshot. The caller owns the core request: it asks for the next reason,
/// then reports whether the request was accepted so the schedule can advance.
/// A failed or refused request leaves a pause trigger pending so it is retried
/// on the next tick; an interval trigger is retried once it is due again.
/// </summary>
public sealed class SessionAutoSaveSchedule
{
    private bool _saveOnPause;
    private int _intervalMinutes;
    private bool _running;
    private bool _pausePending;
    private long _nextDueMs;

    /// <summary>Creates a schedule for the supplied session settings.</summary>
    /// <param name="settings">Settings that enable pause or interval autosave.</param>
    /// <param name="nowMs">Current millisecond clock value.</param>
    public SessionAutoSaveSchedule(EmulatorSettings settings, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _saveOnPause = settings.AutoSaveStateOnPause;
        _intervalMinutes = Math.Clamp(
            settings.AutoSaveStateIntervalMinutes,
            0,
            EmulatorSettings.MaxAutoSaveIntervalMinutes);
        _nextDueMs = nowMs;
    }

    /// <summary>Gets a value indicating whether either trigger is enabled.</summary>
    public bool IsEnabled => _saveOnPause || _intervalMinutes > 0;

    /// <summary>Gets a value indicating whether a pause trigger is waiting for a free request slot.</summary>
    public bool HasPendingPause => _pausePending;

    /// <summary>Starts the schedule for a new session.</summary>
    /// <param name="nowMs">Current millisecond clock value.</param>
    public void Start(long nowMs)
    {
        _running = IsEnabled;
        _pausePending = false;
        _nextDueMs = nowMs + IntervalMs;
    }

    /// <summary>Stops the schedule after the console stops.</summary>
    public void Stop()
    {
        _running = false;
        _pausePending = false;
    }

    /// <summary>Applies edited session settings without saving immediately.</summary>
    /// <param name="settings">The updated settings.</param>
    /// <param name="nowMs">Current millisecond clock value.</param>
    public void Update(EmulatorSettings settings, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(settings);
        int interval = Math.Clamp(
            settings.AutoSaveStateIntervalMinutes,
            0,
            EmulatorSettings.MaxAutoSaveIntervalMinutes);
        bool intervalChanged = _intervalMinutes != interval;
        _saveOnPause = settings.AutoSaveStateOnPause;
        _intervalMinutes = interval;
        if (!_saveOnPause)
        {
            _pausePending = false;
        }

        if (!IsEnabled)
        {
            Stop();
            return;
        }

        if (!_running)
        {
            Start(nowMs);
            return;
        }

        if (intervalChanged)
        {
            _nextDueMs = nowMs + IntervalMs;
        }
    }

    /// <summary>
    /// Requests a pause autosave. Only the transition into the paused state
    /// should call this, so unpausing does not schedule another save.
    /// </summary>
    public void RequestPauseSave()
    {
        if (_running && _saveOnPause)
        {
            _pausePending = true;
        }
    }

    /// <summary>
    /// Reports the trigger that is due, without consuming it. Interval saves
    /// wait while the console is paused; the pause trigger already covers that
    /// state and repeated paused snapshots add no value.
    /// </summary>
    /// <param name="nowMs">Current millisecond clock value.</param>
    /// <param name="paused">True while the guest is paused.</param>
    /// <returns>The due trigger, or <see cref="SessionAutoSaveReason.None"/>.</returns>
    public SessionAutoSaveReason Peek(long nowMs, bool paused)
    {
        if (!_running)
        {
            return SessionAutoSaveReason.None;
        }

        if (_pausePending)
        {
            return SessionAutoSaveReason.Pause;
        }

        if (_intervalMinutes > 0 && !paused && nowMs >= _nextDueMs)
        {
            return SessionAutoSaveReason.Interval;
        }

        return SessionAutoSaveReason.None;
    }

    /// <summary>
    /// Consumes a trigger after the core accepted the save request. Every
    /// accepted save restarts the interval so a pause save does not trigger a
    /// second snapshot moments later.
    /// </summary>
    /// <param name="nowMs">Current millisecond clock value.</param>
    /// <param name="reason">The trigger reported by <see cref="Peek"/>.</param>
    public void Accepted(long nowMs, SessionAutoSaveReason reason)
    {
        if (reason == SessionAutoSaveReason.None)
        {
            return;
        }

        if (reason == SessionAutoSaveReason.Pause)
        {
            _pausePending = false;
        }

        _nextDueMs = nowMs + IntervalMs;
    }

    private long IntervalMs => _intervalMinutes * 60_000L;
}
