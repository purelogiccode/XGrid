using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the Feral GameMode request transitions while a console session runs.</summary>
public sealed class GameModeGuardTests
{
    private sealed class FakeBackend : IGameModeBackend
    {
        public int StartAttempts { get; private set; }

        public int Stops { get; private set; }

        public int Disposals { get; private set; }

        public bool Available { get; set; } = true;

        public bool TryStart()
        {
            StartAttempts++;
            return Available;
        }

        public void Stop()
        {
            Stops++;
        }

        public void Dispose()
        {
            Disposals++;
        }
    }

    [Fact]
    public void EnableGameMode_IsOffByDefault()
    {
        Assert.False(new EmulatorSettings().EnableGameMode);
    }

    [Fact]
    public void RunningSession_RequestsOnceAndReleasesWhenTheSessionEnds()
    {
        var backend = new FakeBackend();
        using var guard = new GameModeGuard(backend);

        guard.Update(true);
        Assert.True(guard.IsActive);
        guard.Update(true);
        guard.Update(true);

        Assert.Equal(1, backend.StartAttempts);
        Assert.Equal(0, backend.Stops);

        guard.Update(false);
        Assert.False(guard.IsActive);
        guard.Update(false);

        Assert.Equal(1, backend.Stops);
    }

    [Fact]
    public void UnavailableBackend_IsNotRetriedUntilTheSessionEnds()
    {
        var backend = new FakeBackend { Available = false };
        using var guard = new GameModeGuard(backend);

        guard.Update(true);
        guard.Update(true);
        guard.Update(true);

        Assert.False(guard.IsActive);
        Assert.Equal(1, backend.StartAttempts);

        guard.Update(false);
        backend.Available = true;
        guard.Update(true);

        Assert.True(guard.IsActive);
        Assert.Equal(2, backend.StartAttempts);
    }

    [Fact]
    public void Dispose_ReleasesTheRequestAndIgnoresLaterUpdates()
    {
        var backend = new FakeBackend();
        var guard = new GameModeGuard(backend);
        guard.Update(true);

        guard.Dispose();
        guard.Dispose();
        guard.Update(true);

        Assert.False(guard.IsActive);
        Assert.Equal(1, backend.Stops);
        Assert.Equal(1, backend.Disposals);
        Assert.Equal(1, backend.StartAttempts);
    }
}
