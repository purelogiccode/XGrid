using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace XGrid.Input.Tests;

/// <summary>
/// Pins the host-pad enumeration contract used by the Settings page: only the
/// four player slots exist, and a listed device has a usable name and backend.
/// </summary>
public sealed class HostPadReadersTests
{
    [Fact]
    public void Enumerate_ReturnsUniqueValidSlots()
    {
        IReadOnlyList<HostPadDevice> devices = HostPadReaders.Enumerate();

        Assert.All(devices, device => Assert.True(
            device.Slot is >= 0 and < HostPadReaders.MaxSlots
            && !string.IsNullOrWhiteSpace(device.Name)
            && !string.IsNullOrWhiteSpace(device.Backend),
            "A host pad must use a valid slot and have a name and backend."));
        Assert.Equal(devices.Count, devices.Select(device => device.Slot).Distinct().Count());
    }

    [Fact]
    public void Create_RejectsSlotsOutsideTheFourPorts()
    {
        Assert.Null(HostPadReaders.Create(-1));
        Assert.Null(HostPadReaders.Create(HostPadReaders.MaxSlots));
    }

    [Fact]
    public void ChoosePad_ReclaimsAnUnownedPadWhenTheRememberedControllerIsGone()
    {
        int[] instances = [10, 11];
        string?[] guids = ["pad-a", "pad-b"];
        var owned = new HashSet<int> { 10 };

        int chosen = SdlGamepadReader.ChoosePad(instances, guids, "pad-a", 0, owned);

        Assert.Equal(1, chosen);
    }

    [Fact]
    public void ChoosePad_NeverDuplicatesAPadOwnedByAnotherReader()
    {
        int[] instances = [10, 11];
        string?[] guids = ["same-model", "same-model"];
        var owned = new HashSet<int> { 10 };

        int chosen = SdlGamepadReader.ChoosePad(instances, guids, "same-model", 0, owned);

        Assert.Equal(1, chosen);
    }

    [Fact]
    public void ChoosePad_ReturnsMinusOneWhenEveryPadIsOwned()
    {
        int[] instances = [10];
        string?[] guids = ["pad-a"];
        var owned = new HashSet<int> { 10 };

        Assert.Equal(-1, SdlGamepadReader.ChoosePad(instances, guids, "pad-a", 0, owned));
        Assert.Equal(-1, SdlGamepadReader.ChoosePad(instances, guids, null, 0, owned));
    }

    [Fact]
    public void ChoosePad_UsesTheConfiguredSlotForANewReader()
    {
        int[] instances = [10, 11, 12];
        string?[] guids = ["pad-a", "pad-b", "pad-c"];
        var owned = new HashSet<int> { 10 };

        Assert.Equal(1, SdlGamepadReader.ChoosePad(instances, guids, null, 1, owned));
        Assert.Equal(-1, SdlGamepadReader.ChoosePad(instances, guids, null, 0, owned));
    }
}
