using System;
using System.Collections.Generic;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the per-title quick-slot namespace and the legacy fallback.</summary>
public sealed class SaveStateSlotNamesTests
{
    [Fact]
    public void GlobalSlotName_IsStableForBackwardCompatibility()
    {
        Assert.Equal("xgrid-slot-1", SaveStateSlotNames.Global(1));
        Assert.Equal("xgrid-slot-4", SaveStateSlotNames.Global(4));
    }

    [Fact]
    public void TitleSlotName_NamespacesTheTitleId()
    {
        Assert.Equal("xgrid-slot-4D530002-1", SaveStateSlotNames.ForTitle(0x4D530002, 1));
        Assert.Equal("xgrid-slot-4D530002-4", SaveStateSlotNames.ForTitle(0x4D530002, 4));
        Assert.Equal("xgrid-slot-2", SaveStateSlotNames.ForTitle(0, 2));
    }

    [Theory]
    [InlineData("xgrid-slot-1", 0u, 1)]
    [InlineData("xgrid-slot-4D530002-3", 0x4D530002u, 3)]
    public void TryParse_ReadsManagedSlotNames(string name, uint titleId, int slot)
    {
        Assert.True(SaveStateSlotNames.TryParse(name, out uint actualTitleId, out int actualSlot));
        Assert.Equal(titleId, actualTitleId);
        Assert.Equal(slot, actualSlot);
    }

    [Theory]
    [InlineData("xgrid-slot-0")]
    [InlineData("xgrid-slot-5")]
    [InlineData("xgrid-session")]
    [InlineData("xgrid-slot-4D530002")]
    [InlineData("xgrid-slot-4D530002-0")]
    [InlineData("other")]
    [InlineData("")]
    public void TryParse_RejectsOtherNames(string name)
    {
        Assert.False(SaveStateSlotNames.TryParse(name, out _, out _));
    }

    [Fact]
    public void Runner_SavesIntoTheTitleNamespace()
    {
        var service = new FakeSaveStateService();
        var runner = new SaveStateRunner(service, clock: () => 1000);

        Assert.True(runner.TrySave(1, 0x4D530002, out _));

        Assert.Equal(["save:xgrid-slot-4D530002-1"], service.Calls);
        Assert.Equal(1, runner.Slot);
        Assert.Equal("xgrid-slot-4D530002-1", runner.Name);
    }

    [Fact]
    public void Runner_LoadsTheTitleSlotWhenItExists()
    {
        var service = new FakeSaveStateService
        {
            Names = ["xgrid-slot-1", "xgrid-slot-4D530002-1"],
        };
        var runner = new SaveStateRunner(service, clock: () => 1000);

        Assert.True(runner.TryLoad(1, 0x4D530002, out _));

        Assert.Equal(["load:xgrid-slot-4D530002-1"], service.Calls);
    }

    [Fact]
    public void Runner_LoadsALegacyGlobalSlotWhenTheTitleSlotIsMissing()
    {
        var service = new FakeSaveStateService { Names = ["xgrid-slot-2"] };
        var runner = new SaveStateRunner(service, clock: () => 1000);

        Assert.True(runner.TryLoad(2, 0x4D530002, out _));

        Assert.Equal(["load:xgrid-slot-2"], service.Calls);
    }

    [Fact]
    public void Runner_DeletesALegacyGlobalSlotWhenTheTitleSlotIsMissing()
    {
        var service = new FakeSaveStateService { Names = ["xgrid-slot-3"] };
        var runner = new SaveStateRunner(service, clock: () => 1000);

        Assert.True(runner.TryDelete(3, 0x4D530002, out _));

        Assert.Equal(["delete:xgrid-slot-3"], service.Calls);
    }

    [Fact]
    public void Runner_NamedRequestsKeepTheParsedSlot()
    {
        var service = new FakeSaveStateService();
        var runner = new SaveStateRunner(service, clock: () => 1000);

        Assert.True(runner.TrySaveNamed("xgrid-slot-4D530002-3", out _));

        Assert.Equal(3, runner.Slot);
        Assert.Equal("xgrid-slot-4D530002-3", runner.Name);
        Assert.False(runner.IsSession);
    }

    [Fact]
    public void Runner_RejectsAnOverlongSnapshotName()
    {
        var service = new FakeSaveStateService();
        var runner = new SaveStateRunner(service, clock: () => 1000);

        Assert.False(runner.TrySaveNamed(new string('a', 256), out string problem));
        Assert.NotEmpty(problem);
        Assert.Empty(service.Calls);
    }

    [Fact]
    public void SlotNameOverloads_AgreeWithTheHelper()
    {
        Assert.Equal(SaveStateSlotNames.Global(2), SaveStateRunner.SlotName(2));
        Assert.Equal(
            SaveStateSlotNames.ForTitle(0x4D530004, 2),
            SaveStateRunner.SlotName(2, 0x4D530004));
    }

    private sealed class FakeSaveStateService : ISaveStateService
    {
        public List<string> Calls { get; } = [];

        public XemuSaveStateStatus Status { get; set; }

        public string Error { get; set; } = string.Empty;

        public IReadOnlyList<string> Names { get; set; } = Array.Empty<string>();

        public bool TrySave(string name, out string problem)
        {
            return Queue("save", name, out problem);
        }

        public bool TryLoad(string name, out string problem)
        {
            return Queue("load", name, out problem);
        }

        public bool TryDelete(string name, out string problem)
        {
            return Queue("delete", name, out problem);
        }

        public bool TryRefresh(out string problem)
        {
            return Queue("refresh", string.Empty, out problem);
        }

        private bool Queue(string operation, string name, out string problem)
        {
            problem = string.Empty;
            Calls.Add(operation + ":" + name);
            Status = XemuSaveStateStatus.Pending;
            return true;
        }
    }
}
