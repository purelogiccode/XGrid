using System;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the shell's one-at-a-time memory-unit runner: accepted requests poll
/// until the core completes or fails, and a silent core is abandoned.
/// </summary>
public sealed class MemoryCardChangeRunnerTests
{
    [Fact]
    public void Attach_ReportsSuccessWhenTheCoreCompletes()
    {
        var cards = new FakeCards();
        var runner = new MemoryCardChangeRunner(cards, clock: () => 0);

        Assert.True(runner.TryAttach(1, 0, @"C:\cards\one.img", out string problem), problem);
        Assert.True(runner.IsBusy);
        Assert.Equal(XemuMemoryCardStatus.Pending, cards.Status);

        cards.Status = XemuMemoryCardStatus.Completed;
        MemoryCardChangeResult? result = runner.Poll();

        Assert.NotNull(result);
        Assert.True(result.Succeeded);
        Assert.Equal(MemoryCardOperation.Attach, result.Operation);
        Assert.Equal(1, result.Player);
        Assert.Equal(0, result.Slot);
        Assert.Contains("Player 2", result.Message, StringComparison.Ordinal);
        Assert.Null(runner.Poll());
    }

    [Fact]
    public void Detach_ReportsTheCoreError()
    {
        var cards = new FakeCards();
        var runner = new MemoryCardChangeRunner(cards, clock: () => 0);
        Assert.True(runner.TryDetach(0, 1, out _));

        cards.Status = XemuMemoryCardStatus.Failed;
        cards.Error = "The card is busy.";
        MemoryCardChangeResult? result = runner.Poll();

        Assert.NotNull(result);
        Assert.False(result.Succeeded);
        Assert.Equal(MemoryCardOperation.Detach, result.Operation);
        Assert.Equal("The card is busy.", result.Message);
    }

    [Fact]
    public void Poll_TimesOutWhenTheCoreNeverAnswers()
    {
        var cards = new FakeCards();
        var clock = new MutableClock();
        var runner = new MemoryCardChangeRunner(cards, timeoutMs: 100, clock: () => clock.Now);
        Assert.True(runner.TryAttach(0, 0, "card.img", out _));
        clock.Now = 101;

        MemoryCardChangeResult? result = runner.Poll();

        Assert.NotNull(result);
        Assert.False(result.Succeeded);
        Assert.Contains("did not answer", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Poll_TreatsAResetCoreAsAFailure()
    {
        var cards = new FakeCards();
        var runner = new MemoryCardChangeRunner(cards, clock: () => 0);
        Assert.True(runner.TryAttach(0, 0, "card.img", out _));

        cards.Status = XemuMemoryCardStatus.Idle;
        MemoryCardChangeResult? result = runner.Poll();

        Assert.NotNull(result);
        Assert.False(result.Succeeded);
        Assert.Contains("did not answer", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TryStart_RefusesASecondRequestAndInvalidSlots()
    {
        var cards = new FakeCards();
        var runner = new MemoryCardChangeRunner(cards, clock: () => 0);

        Assert.True(runner.TryAttach(0, 0, "card.img", out _));
        Assert.False(runner.TryDetach(0, 0, out string busy));
        Assert.Contains("progress", busy, StringComparison.Ordinal);

        cards.Status = XemuMemoryCardStatus.Completed;
        _ = runner.Poll();
        Assert.False(runner.TryAttach(4, 0, "card.img", out string badPlayer));
        Assert.Contains("slot", badPlayer, StringComparison.Ordinal);
        Assert.False(runner.TryAttach(0, 2, "card.img", out string badSlot));
        Assert.Contains("slot", badSlot, StringComparison.Ordinal);
    }

    [Fact]
    public void Runner_ReportsUnsupportedWithoutACoreService()
    {
        var runner = new MemoryCardChangeRunner(null);

        Assert.False(runner.IsSupported);
        Assert.False(runner.TryAttach(0, 0, "card.img", out string problem));
        Assert.Contains("not available", problem, StringComparison.Ordinal);
    }

    private sealed class MutableClock
    {
        public long Now { get; set; }
    }

    private sealed class FakeCards : ICoreMemoryCards
    {
        public XemuMemoryCardStatus Status { get; set; } = XemuMemoryCardStatus.Idle;

        public string Error { get; set; } = string.Empty;

        public bool IsAttached(int player, int slot) => Status != XemuMemoryCardStatus.Idle;

        public string GetPath(int player, int slot) => "card.img";

        public bool TryAttach(int player, int slot, string path, out string problem)
        {
            problem = string.Empty;
            Status = XemuMemoryCardStatus.Pending;
            return true;
        }

        public bool TryDetach(int player, int slot, out string problem)
        {
            problem = string.Empty;
            Status = XemuMemoryCardStatus.Pending;
            return true;
        }
    }
}
