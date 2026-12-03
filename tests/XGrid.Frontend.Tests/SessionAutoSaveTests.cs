using System;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the automatic session snapshot schedule: the interval starts at launch
/// and restarts after every accepted save, pause saves are one-shot, and a
/// paused console does not also run the interval timer.
/// </summary>
public sealed class SessionAutoSaveTests
{
    [Fact]
    public void DisabledSchedule_NeverReportsATrigger()
    {
        var settings = new EmulatorSettings();
        var schedule = new SessionAutoSaveSchedule(settings, nowMs: 0);

        schedule.Start(nowMs: 0);
        schedule.RequestPauseSave();

        Assert.False(schedule.IsEnabled);
        Assert.Equal(
            SessionAutoSaveReason.None,
            schedule.Peek(nowMs: 10_000_000, paused: false));
    }

    [Fact]
    public void Interval_IsDueAfterTheConfiguredMinutesAndRestartsAfterASave()
    {
        var settings = new EmulatorSettings { AutoSaveStateIntervalMinutes = 5 };
        var schedule = new SessionAutoSaveSchedule(settings, nowMs: 0);
        schedule.Start(nowMs: 0);

        Assert.Equal(SessionAutoSaveReason.None, schedule.Peek(nowMs: 299_999, paused: false));
        Assert.Equal(SessionAutoSaveReason.Interval, schedule.Peek(nowMs: 300_000, paused: false));
        Assert.Equal(SessionAutoSaveReason.None, schedule.Peek(nowMs: 300_000, paused: true));

        schedule.Accepted(nowMs: 300_000, SessionAutoSaveReason.Interval);

        Assert.Equal(SessionAutoSaveReason.None, schedule.Peek(nowMs: 300_001, paused: false));
        Assert.Equal(SessionAutoSaveReason.Interval, schedule.Peek(nowMs: 600_000, paused: false));
    }

    [Fact]
    public void PauseRequest_IsConsumedOnceAndRetriesUntilAccepted()
    {
        var settings = new EmulatorSettings { AutoSaveStateOnPause = true };
        var schedule = new SessionAutoSaveSchedule(settings, nowMs: 0);
        schedule.Start(nowMs: 0);

        schedule.RequestPauseSave();

        Assert.True(schedule.HasPendingPause);
        Assert.Equal(SessionAutoSaveReason.Pause, schedule.Peek(nowMs: 1, paused: true));
        Assert.Equal(SessionAutoSaveReason.Pause, schedule.Peek(nowMs: 2, paused: true));

        schedule.Accepted(nowMs: 2, SessionAutoSaveReason.Pause);

        Assert.False(schedule.HasPendingPause);
        Assert.Equal(SessionAutoSaveReason.None, schedule.Peek(nowMs: 3, paused: true));
    }

    [Fact]
    public void PauseSave_RestartsTheInterval()
    {
        var settings = new EmulatorSettings
        {
            AutoSaveStateOnPause = true,
            AutoSaveStateIntervalMinutes = 1,
        };
        var schedule = new SessionAutoSaveSchedule(settings, nowMs: 0);
        schedule.Start(nowMs: 0);
        schedule.RequestPauseSave();
        _ = schedule.Peek(nowMs: 10, paused: true);
        schedule.Accepted(nowMs: 10, SessionAutoSaveReason.Pause);

        Assert.Equal(SessionAutoSaveReason.None, schedule.Peek(nowMs: 60_009, paused: false));
        Assert.Equal(SessionAutoSaveReason.Interval, schedule.Peek(nowMs: 60_010, paused: false));
    }

    [Fact]
    public void Update_StartsAnEnabledScheduleAndStopsADisabledOne()
    {
        var settings = new EmulatorSettings { AutoSaveStateIntervalMinutes = 10 };
        var schedule = new SessionAutoSaveSchedule(new EmulatorSettings(), nowMs: 0);
        schedule.Start(nowMs: 0);

        schedule.Update(settings, nowMs: 1_000);

        Assert.True(schedule.IsEnabled);
        Assert.Equal(SessionAutoSaveReason.None, schedule.Peek(nowMs: 600_999, paused: false));
        Assert.Equal(SessionAutoSaveReason.Interval, schedule.Peek(nowMs: 601_000, paused: false));

        schedule.Update(new EmulatorSettings(), nowMs: 700_000);

        Assert.False(schedule.IsEnabled);
        Assert.Equal(SessionAutoSaveReason.None, schedule.Peek(nowMs: 2_000_000, paused: false));
    }

    [Fact]
    public void Update_ResetsTheIntervalOnlyWhenTheIntervalChanges()
    {
        var settings = new EmulatorSettings { AutoSaveStateIntervalMinutes = 5 };
        var schedule = new SessionAutoSaveSchedule(settings, nowMs: 0);
        schedule.Start(nowMs: 0);

        schedule.Update(settings, nowMs: 100_000);

        Assert.Equal(SessionAutoSaveReason.None, schedule.Peek(nowMs: 299_999, paused: false));
        Assert.Equal(SessionAutoSaveReason.Interval, schedule.Peek(nowMs: 300_000, paused: false));

        settings.AutoSaveStateIntervalMinutes = 7;
        schedule.Update(settings, nowMs: 300_000);

        Assert.Equal(SessionAutoSaveReason.None, schedule.Peek(nowMs: 719_999, paused: false));
        Assert.Equal(SessionAutoSaveReason.Interval, schedule.Peek(nowMs: 720_000, paused: false));
    }

    [Fact]
    public void Update_ChangingOnlyPauseAutosave_DoesNotResetTheInterval()
    {
        var settings = new EmulatorSettings { AutoSaveStateIntervalMinutes = 5 };
        var schedule = new SessionAutoSaveSchedule(settings, nowMs: 0);
        schedule.Start(nowMs: 0);

        settings.AutoSaveStateOnPause = true;
        schedule.Update(settings, nowMs: 100_000);

        Assert.Equal(SessionAutoSaveReason.Interval, schedule.Peek(nowMs: 300_000, paused: false));
    }

    [Fact]
    public void Update_DisablingPauseAutosave_CancelsThePendingPause()
    {
        var enabled = new EmulatorSettings { AutoSaveStateOnPause = true };
        var schedule = new SessionAutoSaveSchedule(enabled, nowMs: 0);
        schedule.Start(nowMs: 0);
        schedule.RequestPauseSave();

        schedule.Update(new EmulatorSettings(), nowMs: 1);

        Assert.False(schedule.HasPendingPause);
        Assert.Equal(SessionAutoSaveReason.None, schedule.Peek(nowMs: 2, paused: true));
    }

    [Fact]
    public void Stop_SuppressesPendingTriggers()
    {
        var settings = new EmulatorSettings
        {
            AutoSaveStateOnPause = true,
            AutoSaveStateIntervalMinutes = 1,
        };
        var schedule = new SessionAutoSaveSchedule(settings, nowMs: 0);
        schedule.Start(nowMs: 0);
        schedule.RequestPauseSave();
        schedule.Stop();

        Assert.Equal(SessionAutoSaveReason.None, schedule.Peek(nowMs: 10_000_000, paused: false));
        Assert.False(schedule.HasPendingPause);
    }

    [Fact]
    public void Schedule_RejectsMissingSettings()
    {
        Assert.Throws<ArgumentNullException>(
            () => new SessionAutoSaveSchedule(null!, nowMs: 0));
        var schedule = new SessionAutoSaveSchedule(new EmulatorSettings(), nowMs: 0);
        Assert.Throws<ArgumentNullException>(() => schedule.Update(null!, nowMs: 0));
    }
}
