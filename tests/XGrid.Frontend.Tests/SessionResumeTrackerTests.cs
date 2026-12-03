using System;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the automatic session resume: a missing snapshot is retried while the
/// snapshot store opens, a compatible snapshot waits for the guest's early
/// boot, and one successful load consumes the found state.
/// </summary>
public sealed class SessionResumeTrackerTests
{
    [Fact]
    public void FoundSnapshot_WaitsForTheDelayAndLoadsOnce()
    {
        var tracker = new SessionResumeTracker(maxAttempts: 2, delayMs: 12_000);
        tracker.Begin(nowMs: 1_000);

        (SessionResumeStep step, string? problem) =
            tracker.HandleRefresh([SaveStateRunner.SessionName], static () => null);

        Assert.Equal(SessionResumeStep.Load, step);
        Assert.Null(problem);
        Assert.False(tracker.IsPending);
        Assert.True(tracker.IsFound);
        Assert.False(tracker.TryTakeLoad(12_999));
        Assert.True(tracker.TryTakeLoad(13_000));
        Assert.False(tracker.TryTakeLoad(13_001));
        Assert.False(tracker.IsFound);
    }

    [Fact]
    public void FoundSnapshot_RecordsTheBackupGenerationFromTheSidecar()
    {
        var tracker = new SessionResumeTracker(
            delayMs: 0,
            expectedName: SessionSnapshotNames.Backup);
        tracker.Begin(nowMs: 1_000);

        (SessionResumeStep step, string? problem) = tracker.HandleRefresh(
            [SessionSnapshotNames.Primary, SessionSnapshotNames.Backup],
            static () => null);

        Assert.Equal(SessionResumeStep.Load, step);
        Assert.Null(problem);
        Assert.Equal(SessionSnapshotNames.Backup, tracker.FoundName);
        Assert.True(tracker.IsFound);
    }

    [Fact]
    public void ExpectedGeneration_IgnoresTheOtherGeneration()
    {
        var tracker = new SessionResumeTracker(
            maxAttempts: 0,
            delayMs: 0,
            expectedName: SessionSnapshotNames.Backup);
        tracker.Begin(nowMs: 0);

        (SessionResumeStep step, _) = tracker.HandleRefresh(
            [SessionSnapshotNames.Primary],
            static () => null);

        Assert.Equal(SessionResumeStep.NotFound, step);
        Assert.Null(tracker.FoundName);
    }

    [Fact]
    public void NoExpectedName_AcceptsWhicheverGenerationTheStoreReports()
    {
        var tracker = new SessionResumeTracker(delayMs: 0, expectedName: null);
        tracker.Begin(nowMs: 0);

        (SessionResumeStep step, _) = tracker.HandleRefresh(
            [SessionSnapshotNames.Backup],
            static () => null);

        Assert.Equal(SessionResumeStep.Load, step);
        Assert.Equal(SessionSnapshotNames.Backup, tracker.FoundName);
    }

    [Fact]
    public void NoExpectedName_PrefersThePrimaryGeneration()
    {
        var tracker = new SessionResumeTracker(delayMs: 0, expectedName: null);
        tracker.Begin(nowMs: 0);

        _ = tracker.HandleRefresh(
            [SessionSnapshotNames.Backup, SessionSnapshotNames.Primary],
            static () => null);

        Assert.Equal(SessionSnapshotNames.Primary, tracker.FoundName);
    }

    [Fact]
    public void MissingSnapshot_RetriesThenReportsNotFound()
    {
        var tracker = new SessionResumeTracker(maxAttempts: 2, delayMs: 0);
        tracker.Begin(nowMs: 0);

        Assert.Equal(SessionResumeStep.Retry, tracker.HandleRefresh([], static () => null).Step);
        Assert.Equal(SessionResumeStep.Retry, tracker.HandleRefresh([], static () => null).Step);

        (SessionResumeStep step, string? problem) =
            tracker.HandleRefresh([], static () => null);

        Assert.Equal(SessionResumeStep.NotFound, step);
        Assert.Null(problem);
        Assert.False(tracker.IsPending);
        Assert.Equal(SessionResumeStep.None, tracker.HandleRefresh([], static () => null).Step);
    }

    [Fact]
    public void IncompatibleSnapshot_ReportsTheProblemAndNeverLoads()
    {
        var tracker = new SessionResumeTracker();
        tracker.Begin(nowMs: 0);

        (SessionResumeStep step, string? problem) = tracker.HandleRefresh(
            [SaveStateRunner.SessionName],
            static () => "the snapshot was written by another core build");

        Assert.Equal(SessionResumeStep.Incompatible, step);
        Assert.Equal("the snapshot was written by another core build", problem);
        Assert.False(tracker.IsPending);
        Assert.False(tracker.IsFound);
        Assert.False(tracker.TryTakeLoad(1_000_000));
    }

    [Fact]
    public void MismatchCheck_RunsOnlyWhenTheSessionSnapshotExists()
    {
        int calls = 0;
        var tracker = new SessionResumeTracker(maxAttempts: 1, delayMs: 0);
        tracker.Begin(nowMs: 0);

        _ = tracker.HandleRefresh(
            ["xgrid-slot-1"],
            () =>
            {
                calls++;
                return null;
            });

        Assert.Equal(0, calls);
    }

    [Fact]
    public void Cancel_StopsTheResume()
    {
        var tracker = new SessionResumeTracker();
        tracker.Begin(nowMs: 0);
        _ = tracker.HandleRefresh([SaveStateRunner.SessionName], static () => null);

        tracker.Cancel();

        Assert.False(tracker.IsPending);
        Assert.False(tracker.IsFound);
        Assert.False(tracker.TryTakeLoad(1_000_000));
        Assert.Equal(SessionResumeStep.None, tracker.HandleRefresh([], static () => null).Step);
    }

    [Fact]
    public void Begin_AfterALoad_AllowsANewResume()
    {
        var tracker = new SessionResumeTracker(delayMs: 0);
        tracker.Begin(nowMs: 0);
        _ = tracker.HandleRefresh([SaveStateRunner.SessionName], static () => null);
        Assert.True(tracker.TryTakeLoad(0));

        tracker.Begin(nowMs: 5_000);
        (SessionResumeStep step, _) =
            tracker.HandleRefresh([SaveStateRunner.SessionName], static () => null);

        Assert.Equal(SessionResumeStep.Load, step);
        Assert.True(tracker.TryTakeLoad(5_000));
    }

    [Fact]
    public void Cancel_ForgetsTheFoundGeneration()
    {
        var tracker = new SessionResumeTracker(delayMs: 0, expectedName: null);
        tracker.Begin(nowMs: 0);
        _ = tracker.HandleRefresh([SessionSnapshotNames.Backup], static () => null);
        Assert.Equal(SessionSnapshotNames.Backup, tracker.FoundName);

        tracker.Cancel();

        Assert.Null(tracker.FoundName);
    }

    [Fact]
    public void NullArguments_AreRejected()
    {
        var tracker = new SessionResumeTracker();

        Assert.Throws<ArgumentNullException>(
            () => tracker.HandleRefresh(null!, static () => null));
        Assert.Throws<ArgumentNullException>(
            () => tracker.HandleRefresh(Array.Empty<string>(), null!));
    }

    [Fact]
    public void InvalidOptions_AreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SessionResumeTracker(maxAttempts: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SessionResumeTracker(delayMs: -1));
    }
}
