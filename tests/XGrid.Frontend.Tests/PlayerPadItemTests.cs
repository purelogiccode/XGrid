using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.ViewModels;
using XGrid.Input;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the Settings → Input player rows: a persisted XInput slot maps to one
/// choice, "No gamepad" is -1, and an unknown slot falls back to no gamepad.
/// The slot is an XInput user index on Windows and an SDL gamepad index elsewhere.
/// </summary>
public sealed class PlayerPadItemTests
{
    [Fact]
    public void EachSlotRoundTripsThroughTheRow()
    {
        for (int slot = -1; slot < 4; slot++)
        {
            var item = new PlayerPadItem(player: 2, slot);
            Assert.Equal(slot, item.ToSlot());
        }
    }

    [Fact]
    public void ControllerKindRoundTripsThroughTheRow()
    {
        var item = new PlayerPadItem(player: 1, slot: 0, XemuControllerKinds.SteelBattalion);

        Assert.Equal(XemuControllerKinds.SteelBattalion, item.ToControllerKind());
        Assert.Equal("Steel Battalion controller", item.SelectedKind.Label);
    }

    [Fact]
    public void UnknownControllerKindFallsBackToTheGamepad()
    {
        var item = new PlayerPadItem(player: 3, slot: 1, "bogus");

        Assert.Equal(XemuControllerKinds.Gamepad, item.ToControllerKind());
        Assert.Equal("Xbox Controller", item.SelectedKind.Label);
    }

    [Fact]
    public void TheNoneChoiceMapsToMinusOne()
    {
        var item = new PlayerPadItem(player: 1, slot: -1);

        Assert.Equal("No gamepad", item.Selected.Label);
        Assert.Equal(-1, item.ToSlot());
    }

    [Fact]
    public void AnUnknownSlotFallsBackToNoGamepad()
    {
        var item = new PlayerPadItem(player: 3, slot: 9);

        Assert.Equal("No gamepad", item.Selected.Label);
        Assert.Equal(-1, item.ToSlot());
    }

    [Fact]
    public void ADetectedPadShowsItsPlayerSlotAndFriendlyName()
    {
        var item = new DetectedPadItem(new HostPadDevice(1, "Xbox 360 Controller", "SDL"));

        Assert.Equal("Controller 2 - Xbox 360 Controller", item.DisplayName);
    }
}
