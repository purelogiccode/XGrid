using System;
using System.Collections.Generic;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the shell side of save states: one request at a time, named slots, and
/// one completion message per request. The core writes the machine's state as
/// an internal snapshot of the hard disk image, so the shell only queues and
/// polls - these tests make that contract explicit without a running core.
/// </summary>
public sealed class SaveStateRunnerTests
{
    [Fact]
    public void TrySave_QueuesTheSlotNameAndWaits()
    {
        var service = new FakeSaveStateService();
        var runner = new SaveStateRunner(service, clock: () => 1000);

        Assert.True(runner.TrySave(2, out string problem));
        Assert.Empty(problem);
        Assert.True(runner.IsBusy);
        Assert.Equal(XemuSaveStateOperation.Save, runner.Operation);
        Assert.Equal(2, runner.Slot);
        Assert.Equal(["save:xgrid-slot-2"], service.Calls);
        Assert.Null(runner.Poll());
    }

    [Fact]
    public void TrySaveThenTryLoad_RoundTripsTheSameSlot()
    {
        var service = new FakeSaveStateService();
        var runner = new SaveStateRunner(service, clock: () => 1000);

        Assert.True(runner.TrySave(3, out _));
        service.Status = XemuSaveStateStatus.Completed;
        SaveStateResult? saved = runner.Poll();
        Assert.NotNull(saved);
        Assert.True(saved.Succeeded);
        Assert.Equal("Saved state to slot 3.", saved.Message);

        Assert.True(runner.TryLoad(3, out _));
        service.Status = XemuSaveStateStatus.Completed;
        SaveStateResult? loaded = runner.Poll();
        Assert.NotNull(loaded);
        Assert.True(loaded.Succeeded);
        Assert.Equal("Loaded state from slot 3.", loaded.Message);

        Assert.Equal(["save:xgrid-slot-3", "load:xgrid-slot-3"], service.Calls);
        Assert.False(runner.IsBusy);
    }

    [Fact]
    public void Poll_ReportsOneResultAndThenStaysQuiet()
    {
        var service = new FakeSaveStateService();
        var runner = new SaveStateRunner(service, clock: () => 1000);
        Assert.True(runner.TryDelete(1, out _));
        service.Status = XemuSaveStateStatus.Completed;

        Assert.NotNull(runner.Poll());
        Assert.Null(runner.Poll());
        Assert.False(runner.IsBusy);
    }

    [Fact]
    public void Poll_ReportsTheCoreError()
    {
        var service = new FakeSaveStateService();
        var runner = new SaveStateRunner(service, clock: () => 1000);
        Assert.True(runner.TrySave(1, out _));
        service.Status = XemuSaveStateStatus.Failed;
        service.Error = "Could not create snapshot: no space";

        SaveStateResult? result = runner.Poll();

        Assert.NotNull(result);
        Assert.False(result.Succeeded);
        Assert.Equal("Could not create snapshot: no space", result.Message);
    }

    [Fact]
    public void PendingProgress_DescribesOperationsAndElapsedTime()
    {
        var now = new System.Runtime.CompilerServices.StrongBox<long>(1000);
        var service = new FakeSaveStateService();
        var runner = new SaveStateRunner(service, clock: () => now.Value);

        Assert.Equal(string.Empty, runner.DescribePending());
        Assert.Equal(string.Empty, runner.PendingProgressText);
        Assert.Equal(0, runner.ElapsedMilliseconds);

        Assert.True(runner.TrySave(2, out _));
        Assert.True(runner.IsBusy);
        Assert.Equal("Saving state to slot 2...", runner.DescribePending());
        Assert.Equal("Saving state to slot 2... (0.0 s)", runner.PendingProgressText);
        now.Value = 1500;
        Assert.Equal(500, runner.ElapsedMilliseconds);
        Assert.Equal("Saving state to slot 2... (0.5 s)", runner.PendingProgressText);

        service.Status = XemuSaveStateStatus.Completed;
        Assert.NotNull(runner.Poll());
        Assert.Equal(string.Empty, runner.DescribePending());
        Assert.Equal(string.Empty, runner.PendingProgressText);
        Assert.Equal(0, runner.ElapsedMilliseconds);

        Assert.True(runner.TryLoadSession(out _));
        Assert.Equal("Loading the saved session...", runner.DescribePending());
        service.Status = XemuSaveStateStatus.Completed;
        Assert.NotNull(runner.Poll());

        Assert.True(runner.TrySaveSession(out _));
        Assert.Equal("Saving the session state...", runner.DescribePending());
        service.Status = XemuSaveStateStatus.Completed;
        Assert.NotNull(runner.Poll());

        Assert.True(runner.TryDeleteNamed("named-state", out _));
        Assert.Equal("Deleting state 'named-state'...", runner.DescribePending());
        service.Status = XemuSaveStateStatus.Completed;
        Assert.NotNull(runner.Poll());
    }

    [Fact]
    public void TrySave_RefusesASecondRequestWhileOneIsRunning()
    {
        var service = new FakeSaveStateService();
        var runner = new SaveStateRunner(service, clock: () => 1000);
        Assert.True(runner.TrySave(1, out _));

        Assert.False(runner.TryLoad(1, out string problem));

        Assert.Contains("previous save state", problem, StringComparison.Ordinal);
        Assert.Equal(["save:xgrid-slot-1"], service.Calls);
    }

    [Fact]
    public void TrySave_RefusesWhenTheHostingModeHasNoService()
    {
        var runner = new SaveStateRunner(service: null);

        Assert.False(runner.IsSupported);
        Assert.False(runner.TrySave(1, out string problem));
        Assert.Contains("control channel", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void TrySaveSession_QueuesTheAutomaticSnapshot()
    {
        var service = new FakeSaveStateService();
        var runner = new SaveStateRunner(service, clock: () => 1000);

        Assert.True(runner.TrySaveSession(out string problem));
        Assert.Empty(problem);
        Assert.True(runner.IsSession);
        Assert.Equal(0, runner.Slot);
        Assert.Equal(SaveStateRunner.SessionName, runner.Name);
        Assert.Equal(["save:xgrid-session"], service.Calls);

        service.Status = XemuSaveStateStatus.Completed;
        SaveStateResult? result = runner.Poll();
        Assert.NotNull(result);
        Assert.True(result.Succeeded);
        Assert.Equal("Saved the session state.", result.Message);
    }

    [Fact]
    public void TryLoadSession_NamesTheSessionInItsCompletionMessage()
    {
        var service = new FakeSaveStateService();
        var runner = new SaveStateRunner(service, clock: () => 1000);

        Assert.True(runner.TryLoadSession(out _));
        service.Status = XemuSaveStateStatus.Completed;

        SaveStateResult? result = runner.Poll();

        Assert.NotNull(result);
        Assert.Equal("Loaded the saved session.", result.Message);
        Assert.Equal(["load:xgrid-session"], service.Calls);
    }

    [Fact]
    public void TrySaveSession_QueuesTheBackupGeneration()
    {
        var service = new FakeSaveStateService();
        var runner = new SaveStateRunner(service, clock: () => 1000);

        Assert.True(runner.TrySaveSession(SessionSnapshotNames.Backup, out string problem));

        Assert.Empty(problem);
        Assert.True(runner.IsSession);
        Assert.Equal(SessionSnapshotNames.Backup, runner.Name);
        Assert.Equal(["save:xgrid-session-backup"], service.Calls);

        service.Status = XemuSaveStateStatus.Completed;
        SaveStateResult? result = runner.Poll();
        Assert.NotNull(result);
        Assert.True(result.Succeeded);
    }

    [Theory]
    [InlineData("xgrid-slot-1")]
    [InlineData("xgrid-slot-4")]
    [InlineData("xgrid-session-old")]
    [InlineData("")]
    public void TrySaveSession_RefusesANameThatIsNotASessionGeneration(string name)
    {
        var service = new FakeSaveStateService();
        var runner = new SaveStateRunner(service, clock: () => 1000);

        Assert.False(runner.TrySaveSession(name, out string problem));

        Assert.Contains("not recognised", problem, StringComparison.Ordinal);
        Assert.Empty(service.Calls);
        Assert.False(runner.IsBusy);
    }

    [Fact]
    public void TryDeleteSession_QueuesTheNamedGeneration()
    {
        var service = new FakeSaveStateService();
        var runner = new SaveStateRunner(service, clock: () => 1000);

        Assert.True(runner.TryDeleteSession(SessionSnapshotNames.Backup, out _));

        Assert.True(runner.IsSession);
        Assert.Equal(["delete:xgrid-session-backup"], service.Calls);
    }

    [Fact]
    public void TrySaveSession_RefusesWhenTheHostingModeHasNoService()
    {
        var runner = new SaveStateRunner(service: null);

        Assert.False(runner.TrySaveSession(out string problem));
        Assert.Contains("control channel", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void TrySave_RefusesASlotOutsideTheMenu()
    {
        var service = new FakeSaveStateService();
        var runner = new SaveStateRunner(service, clock: () => 1000);

        Assert.False(runner.TrySave(0, out _));
        Assert.False(runner.TrySave(5, out _));
        Assert.Empty(service.Calls);
    }

    [Fact]
    public void Poll_AbandonsARequestTheCoreNeverAnswers()
    {
        var now = new System.Runtime.CompilerServices.StrongBox<long>(1000);
        var service = new FakeSaveStateService();
        var runner = new SaveStateRunner(service, timeoutMs: 500, clock: () => now.Value);
        Assert.True(runner.TrySave(1, out _));

        now.Value += 400;
        Assert.Null(runner.Poll());

        now.Value += 200;
        SaveStateResult? result = runner.Poll();

        Assert.NotNull(result);
        Assert.False(result.Succeeded);
        Assert.Contains("did not answer", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Refresh_ReportsTheNumberOfSnapshots()
    {
        var service = new FakeSaveStateService();
        service.Names = ["xgrid-slot-1", "xgrid-slot-4"];
        var runner = new SaveStateRunner(service, clock: () => 1000);
        Assert.True(runner.TryRefresh(out _));
        service.Status = XemuSaveStateStatus.Completed;

        SaveStateResult? result = runner.Poll();

        Assert.NotNull(result);
        Assert.True(result.Succeeded);
        Assert.Equal("Save states: 2 found.", result.Message);
        Assert.Equal(["refresh:"], service.Calls);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(4, true)]
    [InlineData(0, false)]
    [InlineData(5, false)]
    public void IsValidSlot_AcceptsOnlyTheMenuSlots(int slot, bool expected)
    {
        Assert.Equal(expected, SaveStateRunner.IsValidSlot(slot));
    }

    [Fact]
    public void SlotName_IsStableForTheDiskImage()
    {
        Assert.Equal("xgrid-slot-1", SaveStateRunner.SlotName(1));
        Assert.Equal("xgrid-slot-4", SaveStateRunner.SlotName(4));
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
