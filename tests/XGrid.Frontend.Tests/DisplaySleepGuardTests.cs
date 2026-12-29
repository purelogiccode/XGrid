using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the display sleep request transitions while a console session runs.</summary>
public sealed class DisplaySleepGuardTests
{
    private sealed class FakeBackend : IDisplaySleepBackend
    {
        public int AcquireAttempts { get; private set; }

        public int Releases { get; private set; }

        public int Disposals { get; private set; }

        public bool Available { get; set; } = true;

        public bool TryAcquire()
        {
            AcquireAttempts++;
            return Available;
        }

        public void Release()
        {
            Releases++;
        }

        public void Dispose()
        {
            Disposals++;
        }
    }

    [Fact]
    public void PreventDisplaySleep_IsOnByDefault()
    {
        Assert.True(new EmulatorSettings().PreventDisplaySleep);
    }

    [Fact]
    public void RunningSession_AcquiresOnceAndReleasesWhenTheSessionEnds()
    {
        var backend = new FakeBackend();
        using var guard = new DisplaySleepGuard(backend);

        guard.Update(true);
        Assert.True(guard.IsActive);
        guard.Update(true);
        guard.Update(true);

        Assert.Equal(1, backend.AcquireAttempts);
        Assert.Equal(0, backend.Releases);

        guard.Update(false);
        Assert.False(guard.IsActive);
        guard.Update(false);

        Assert.Equal(1, backend.Releases);
    }

    [Fact]
    public void UnavailableBackend_IsNotRetriedUntilTheSessionEnds()
    {
        var backend = new FakeBackend { Available = false };
        using var guard = new DisplaySleepGuard(backend);

        guard.Update(true);
        guard.Update(true);
        guard.Update(true);

        Assert.False(guard.IsActive);
        Assert.Equal(1, backend.AcquireAttempts);

        // The next session (or a settings toggle) tries again.
        guard.Update(false);
        backend.Available = true;
        guard.Update(true);

        Assert.True(guard.IsActive);
        Assert.Equal(2, backend.AcquireAttempts);
    }

    [Fact]
    public void Dispose_ReleasesTheRequestAndIgnoresLaterUpdates()
    {
        var backend = new FakeBackend();
        var guard = new DisplaySleepGuard(backend);
        guard.Update(true);

        guard.Dispose();
        guard.Dispose();
        guard.Update(true);

        Assert.False(guard.IsActive);
        Assert.Equal(1, backend.Releases);
        Assert.Equal(1, backend.Disposals);
        Assert.Equal(1, backend.AcquireAttempts);
    }
}
