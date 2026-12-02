using System;
using System.IO;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the crash marker: an active launch counts once on the next start, a
/// clean stop resets the count, and an aborted start is not a crash.
/// </summary>
public sealed class CrashGuardTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-crash-guard-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void LoadStartupState_WhenNoMarkerExists_ReturnsZero()
    {
        Assert.Equal(0, new CrashGuard(_directory).LoadStartupState());
    }

    [Fact]
    public void LoadStartupState_WhenALaunchWasActive_CountsOneCrash()
    {
        var guard = new CrashGuard(_directory);
        guard.BeginLaunch("Halo; renderer=OPENGL; audio=wasapi");

        var next = new CrashGuard(_directory);
        Assert.Equal(1, next.LoadStartupState());
        Assert.Contains("Halo", next.LastLaunchSummary, StringComparison.Ordinal);

        // The same marker is not counted again on a later start.
        Assert.Equal(1, new CrashGuard(_directory).LoadStartupState());
    }

    [Fact]
    public void CompleteCleanStop_ResetsTheCount()
    {
        var guard = new CrashGuard(_directory);
        guard.BeginLaunch("first");
        Assert.Equal(1, new CrashGuard(_directory).LoadStartupState());

        guard.CompleteCleanStop();

        Assert.Equal(0, new CrashGuard(_directory).LoadStartupState());
    }

    [Fact]
    public void RecordCrash_IncrementsTheCount()
    {
        var guard = new CrashGuard(_directory);
        guard.BeginLaunch("first");
        guard.RecordCrash("assertion failed");

        var next = new CrashGuard(_directory);
        Assert.Equal(1, next.LoadStartupState());
        Assert.Contains("assertion", next.LastLaunchSummary, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadStartupState_RecordsWhenTheFailedLaunchBegan()
    {
        var guard = new CrashGuard(_directory);
        DateTimeOffset before = DateTimeOffset.UtcNow;
        guard.BeginLaunch("Halo");

        var next = new CrashGuard(_directory);
        Assert.Equal(1, next.LoadStartupState());
        Assert.NotNull(next.LastFailureAtUtc);
        Assert.True(next.LastFailureAtUtc >= before.AddSeconds(-1));
    }

    [Fact]
    public void AbortLaunch_DoesNotCountAsACrash()
    {
        var guard = new CrashGuard(_directory);
        guard.BeginLaunch("bad path");
        guard.AbortLaunch();

        Assert.Equal(0, new CrashGuard(_directory).LoadStartupState());
    }

    [Fact]
    public void Reset_ClearsTheMarker()
    {
        var guard = new CrashGuard(_directory);
        guard.BeginLaunch("first");
        guard.Reset();

        Assert.Equal(0, new CrashGuard(_directory).LoadStartupState());
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
