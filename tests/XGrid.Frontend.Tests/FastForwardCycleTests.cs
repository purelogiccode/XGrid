using XGrid.Frontend.Avalonia.ViewModels;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the Space fast-forward cycle: normal -> 4x -> 8x -> normal, with a
/// control-channel multiplier between steps moving to the next step.
/// </summary>
public sealed class FastForwardCycleTests
{
    [Theory]
    [InlineData(1, 4)]
    [InlineData(4, 8)]
    [InlineData(8, 1)]
    [InlineData(0, 4)]
    [InlineData(2, 4)]
    [InlineData(5, 8)]
    [InlineData(12, 1)]
    public void NextFastForwardMultiplier_CyclesThrough4x8xNormal(
        int current,
        int expected)
    {
        Assert.Equal(expected, MainWindowViewModel.NextFastForwardMultiplier(current));
    }
}
