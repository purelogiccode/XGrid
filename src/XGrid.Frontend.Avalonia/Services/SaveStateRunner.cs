using System;
using System.Collections.Generic;
using System.Globalization;
using XGrid.Core.Xemu;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>The outcome of one save-state request the shell waited on.</summary>
public sealed class SaveStateResult
{
    /// <summary>Creates a result.</summary>
    /// <param name="succeeded">True when the core finished the request.</param>
    /// <param name="message">What to log and toast.</param>
    public SaveStateResult(bool succeeded, string message)
    {
        Succeeded = succeeded;
        Message = message;
    }

    /// <summary>Gets a value indicating whether the core finished the request.</summary>
    public bool Succeeded { get; }

    /// <summary>Gets the message that describes what happened.</summary>
    public string Message { get; }
}

/// <summary>
/// Turns the core's one-at-a-time save-state requests into a shell operation:
/// named slots, a single outstanding request and one completion message. The
/// core writes a save state as an internal snapshot of the machine's snapshot
/// store, so the work happens on the core's own loop and this type waits by
/// polling.
/// </summary>
public sealed class SaveStateRunner
{
    /// <summary>The number of quick slots the shell offers.</summary>
    public const int SlotCount = SaveStateSlotNames.SlotCount;

    /// <summary>The primary snapshot name used for save-on-exit and resume-on-start.</summary>
    public const string SessionName = SessionSnapshotNames.Primary;

    private readonly ISaveStateService? _service;
    private readonly Func<long> _clock;
    private readonly long _timeoutMs;
    private bool _pending;
    private long _startedAt;
    private long _deadline;
    private XemuSaveStateOperation _operation;
    private int _slot;
    private string _name = string.Empty;

    /// <summary>Creates a runner over one core's save-state service.</summary>
    /// <param name="service">Core service, or null when the core cannot provide it.</param>
    /// <param name="timeoutMs">How long one request may take before it is abandoned.</param>
    /// <param name="clock">Millisecond clock (tests pass their own).</param>
    public SaveStateRunner(ISaveStateService? service, long timeoutMs = 120_000, Func<long>? clock = null)
    {
        _service = service;
        _timeoutMs = timeoutMs;
        _clock = clock ?? (static () => Environment.TickCount64);
    }

    /// <summary>Gets a value indicating whether the core can save states.</summary>
    public bool IsSupported => _service is not null;

    /// <summary>Gets the snapshot names reported by the last refresh.</summary>
    public IReadOnlyList<string> Names => _service?.Names ?? [];

    /// <summary>Gets the snapshots and VM-state sizes reported by the last refresh.</summary>
    public IReadOnlyList<SaveStateSnapshot> Snapshots
    {
        get
        {
            if (_service is ISaveStateDetails details)
            {
                return details.Snapshots;
            }

            IReadOnlyList<string> names = Names;
            var snapshots = new SaveStateSnapshot[names.Count];
            for (int index = 0; index < names.Count; index++)
            {
                snapshots[index] = new SaveStateSnapshot(names[index], 0);
            }

            return snapshots;
        }
    }

    /// <summary>Gets the VM-state size of a snapshot, or 0 when unknown.</summary>
    /// <param name="name">Snapshot name.</param>
    public long SnapshotSize(string name)
    {
        foreach (SaveStateSnapshot snapshot in Snapshots)
        {
            if (string.Equals(snapshot.Name, name, StringComparison.Ordinal))
            {
                return snapshot.VmStateBytes;
            }
        }

        return 0;
    }

    /// <summary>Gets a value indicating whether a request is still running.</summary>
    public bool IsBusy => _pending;

    /// <summary>Gets the milliseconds elapsed since the running request started, or 0.</summary>
    public long ElapsedMilliseconds => _pending ? Math.Max(0, _clock() - _startedAt) : 0;

    /// <summary>Gets the slot the running (or last) request used, or 0.</summary>
    public int Slot => _slot;

    /// <summary>Gets the snapshot name the running (or last) request used.</summary>
    public string Name => _name;

    /// <summary>Gets a value indicating whether the last request was for the session snapshot.</summary>
    public bool IsSession => SessionSnapshotNames.IsSession(_name);

    /// <summary>Gets the running (or last) request's operation.</summary>
    public XemuSaveStateOperation Operation => _operation;

    /// <summary>Describes the pending request, or an empty string when the runner is idle.</summary>
    public string DescribePending()
    {
        if (!_pending)
        {
            return string.Empty;
        }

        if (_operation == XemuSaveStateOperation.Refresh)
        {
            return "Refreshing save states...";
        }

        if (IsSession)
        {
            return _operation switch
            {
                XemuSaveStateOperation.Save => "Saving the session state...",
                XemuSaveStateOperation.Load => "Loading the saved session...",
                XemuSaveStateOperation.Delete => "Deleting the session state...",
                _ => "Refreshing save states...",
            };
        }

        if (_slot != 0)
        {
            string slot = _slot.ToString(CultureInfo.InvariantCulture);
            return _operation switch
            {
                XemuSaveStateOperation.Save => "Saving state to slot " + slot + "...",
                XemuSaveStateOperation.Load => "Loading state from slot " + slot + "...",
                XemuSaveStateOperation.Delete => "Deleting the state in slot " + slot + "...",
                _ => "Refreshing save states...",
            };
        }

        return _operation switch
        {
            XemuSaveStateOperation.Save => "Saving state '" + _name + "'...",
            XemuSaveStateOperation.Load => "Loading state '" + _name + "'...",
            XemuSaveStateOperation.Delete => "Deleting state '" + _name + "'...",
            _ => "Refreshing save states...",
        };
    }

    /// <summary>Gets the pending description with elapsed seconds, or an empty string when idle.</summary>
    public string PendingProgressText => _pending
        ? string.Create(
            CultureInfo.InvariantCulture,
            $"{DescribePending()} ({ElapsedMilliseconds / 1000.0:0.0} s)")
        : string.Empty;

    /// <summary>Gets the legacy global snapshot name for a slot.</summary>
    /// <param name="slot">Slot number, 1 to <see cref="SlotCount"/>.</param>
    public static string SlotName(int slot)
    {
        return SaveStateSlotNames.Global(slot);
    }

    /// <summary>Gets the snapshot name for a slot inside a title's namespace.</summary>
    /// <param name="slot">Slot number, 1 to <see cref="SlotCount"/>.</param>
    /// <param name="titleId">XBE certificate title id, or 0 when unknown.</param>
    public static string SlotName(int slot, uint titleId)
    {
        return SaveStateSlotNames.ForTitle(titleId, slot);
    }

    /// <summary>Gets a value indicating whether a slot number is one the shell offers.</summary>
    /// <param name="slot">Slot number.</param>
    public static bool IsValidSlot(int slot)
    {
        return SaveStateSlotNames.IsValidSlot(slot);
    }

    /// <summary>
    /// Resolves the snapshot a quick load or delete should use. A per-title
    /// slot wins; a legacy global slot is the backward-compatible fallback.
    /// </summary>
    /// <param name="slot">Slot number.</param>
    /// <param name="titleId">Running title id, or 0 when unknown.</param>
    /// <returns>The snapshot name to request.</returns>
    public string ResolveSlotName(int slot, uint titleId)
    {
        string titleName = SaveStateSlotNames.ForTitle(titleId, slot);
        if (Contains(titleName))
        {
            return titleName;
        }

        if (titleId != 0)
        {
            string legacy = SaveStateSlotNames.Global(slot);
            if (Contains(legacy))
            {
                return legacy;
            }
        }

        return titleName;
    }

    /// <summary>Queues a save of one legacy/global slot.</summary>
    /// <param name="slot">Slot number.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    public bool TrySave(int slot, out string problem)
    {
        return TrySave(slot, 0, out problem);
    }

    /// <summary>Queues a save of one slot for a title.</summary>
    /// <param name="slot">Slot number.</param>
    /// <param name="titleId">Running title id, or 0 to use the legacy name.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    public bool TrySave(int slot, uint titleId, out string problem)
    {
        if (!ValidateSlot(slot, out problem))
        {
            return false;
        }

        return TryStart(
            XemuSaveStateOperation.Save,
            slot,
            SaveStateSlotNames.ForTitle(titleId, slot),
            out problem);
    }

    /// <summary>Queues a load of one legacy/global slot.</summary>
    /// <param name="slot">Slot number.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    public bool TryLoad(int slot, out string problem)
    {
        return TryLoad(slot, 0, out problem);
    }

    /// <summary>Queues a load of one slot, preferring the title's namespace.</summary>
    /// <param name="slot">Slot number.</param>
    /// <param name="titleId">Running title id, or 0 when unknown.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    public bool TryLoad(int slot, uint titleId, out string problem)
    {
        if (!ValidateSlot(slot, out problem))
        {
            return false;
        }

        return TryStart(
            XemuSaveStateOperation.Load,
            slot,
            ResolveSlotName(slot, titleId),
            out problem);
    }

    /// <summary>Queues a delete of one legacy/global slot.</summary>
    /// <param name="slot">Slot number.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    public bool TryDelete(int slot, out string problem)
    {
        return TryDelete(slot, 0, out problem);
    }

    /// <summary>Queues a delete of one slot, preferring the title's namespace.</summary>
    /// <param name="slot">Slot number.</param>
    /// <param name="titleId">Running title id, or 0 when unknown.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    public bool TryDelete(int slot, uint titleId, out string problem)
    {
        if (!ValidateSlot(slot, out problem))
        {
            return false;
        }

        return TryStart(
            XemuSaveStateOperation.Delete,
            slot,
            ResolveSlotName(slot, titleId),
            out problem);
    }

    /// <summary>Queues a save of an explicit snapshot name.</summary>
    /// <param name="name">Snapshot name.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    public bool TrySaveNamed(string name, out string problem)
    {
        return TryStart(XemuSaveStateOperation.Save, ParseSlot(name), name, out problem);
    }

    /// <summary>Queues a load of an explicit snapshot name.</summary>
    /// <param name="name">Snapshot name.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    public bool TryLoadNamed(string name, out string problem)
    {
        return TryStart(XemuSaveStateOperation.Load, ParseSlot(name), name, out problem);
    }

    /// <summary>Queues a delete of an explicit snapshot name.</summary>
    /// <param name="name">Snapshot name.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    public bool TryDeleteNamed(string name, out string problem)
    {
        return TryStart(XemuSaveStateOperation.Delete, ParseSlot(name), name, out problem);
    }

    /// <summary>Queues a save of the automatic session snapshot.</summary>
    /// <param name="problem">Why the request was refused, if it was.</param>
    public bool TrySaveSession(out string problem)
    {
        return TrySaveSession(SessionName, out problem);
    }

    /// <summary>Queues a save of one automatic session generation.</summary>
    /// <param name="name">Primary or backup session snapshot name.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    public bool TrySaveSession(string name, out string problem)
    {
        return TryStartSession(XemuSaveStateOperation.Save, name, out problem);
    }

    /// <summary>Queues a load of the automatic session snapshot.</summary>
    /// <param name="problem">Why the request was refused, if it was.</param>
    public bool TryLoadSession(out string problem)
    {
        return TryLoadSession(SessionName, out problem);
    }

    /// <summary>Queues a load of one automatic session generation.</summary>
    /// <param name="name">Primary or backup session snapshot name.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    public bool TryLoadSession(string name, out string problem)
    {
        return TryStartSession(XemuSaveStateOperation.Load, name, out problem);
    }

    /// <summary>Queues a delete of the automatic session snapshot.</summary>
    /// <param name="problem">Why the request was refused, if it was.</param>
    public bool TryDeleteSession(out string problem)
    {
        return TryDeleteSession(SessionName, out problem);
    }

    /// <summary>Queues a delete of one automatic session generation.</summary>
    /// <param name="name">Primary or backup session snapshot name.</param>
    /// <param name="problem">Why the request was refused, if it was.</param>
    public bool TryDeleteSession(string name, out string problem)
    {
        return TryStartSession(XemuSaveStateOperation.Delete, name, out problem);
    }

    /// <summary>Queues a re-read of the snapshot names.</summary>
    /// <param name="problem">Why the request was refused, if it was.</param>
    public bool TryRefresh(out string problem)
    {
        return TryStart(XemuSaveStateOperation.Refresh, 0, string.Empty, out problem);
    }

    /// <summary>
    /// Reports the finished request, or null while it is still running. A
    /// request reports once; later calls return null.
    /// </summary>
    public SaveStateResult? Poll()
    {
        if (!_pending || _service is null)
        {
            return null;
        }

        XemuSaveStateStatus status = _service.Status;
        if (status == XemuSaveStateStatus.Pending)
        {
            if (_clock() <= _deadline)
            {
                return null;
            }

            _pending = false;
            return new SaveStateResult(false, "The emulator did not answer the save-state request.");
        }

        _pending = false;
        if (status == XemuSaveStateStatus.Failed)
        {
            string error = _service.Error;
            return new SaveStateResult(
                false,
                string.IsNullOrWhiteSpace(error) ? "The emulator could not complete the save state." : error);
        }

        return new SaveStateResult(true, DescribeSuccess());
    }

    private static bool ValidateSlot(int slot, out string problem)
    {
        if (IsValidSlot(slot))
        {
            problem = string.Empty;
            return true;
        }

        problem = "Save states use slots 1 to "
                  + SlotCount.ToString(CultureInfo.InvariantCulture)
                  + ".";
        return false;
    }

    private bool TryStartSession(
        XemuSaveStateOperation operation,
        string name,
        out string problem)
    {
        if (!SessionSnapshotNames.IsSession(name))
        {
            problem = "The automatic session snapshot name is not recognised.";
            return false;
        }

        return TryStart(operation, 0, name, out problem);
    }

    private bool TryStart(
        XemuSaveStateOperation operation,
        int slot,
        string name,
        out string problem)
    {
        problem = string.Empty;
        if (_service is null)
        {
            problem = "Save states need the core control channel.";
            return false;
        }

        if (_pending)
        {
            problem = "The emulator is still working on the previous save state.";
            return false;
        }

        if (operation != XemuSaveStateOperation.Refresh && string.IsNullOrWhiteSpace(name))
        {
            problem = "The save-state snapshot name is empty.";
            return false;
        }

        if (operation != XemuSaveStateOperation.Refresh && name.Length > 255)
        {
            problem = "The save-state snapshot name is too long.";
            return false;
        }

        if (operation != XemuSaveStateOperation.Refresh && slot != 0 && !IsValidSlot(slot))
        {
            problem = "Save states use slots 1 to " + SlotCount.ToString(CultureInfo.InvariantCulture) + ".";
            return false;
        }

        bool accepted = operation switch
        {
            XemuSaveStateOperation.Save => _service.TrySave(name, out problem),
            XemuSaveStateOperation.Load => _service.TryLoad(name, out problem),
            XemuSaveStateOperation.Delete => _service.TryDelete(name, out problem),
            _ => _service.TryRefresh(out problem),
        };
        if (!accepted)
        {
            return false;
        }

        _pending = true;
        _operation = operation;
        _slot = slot;
        _name = name;
        _startedAt = _clock();
        _deadline = _startedAt + _timeoutMs;
        return true;
    }

    private string DescribeSuccess()
    {
        if (IsSession)
        {
            return _operation switch
            {
                XemuSaveStateOperation.Save => "Saved the session state.",
                XemuSaveStateOperation.Load => "Loaded the saved session.",
                XemuSaveStateOperation.Delete => "Deleted the saved session.",
                _ => describeRefresh(),
            };
        }

        if (_slot != 0)
        {
            string number = _slot.ToString(CultureInfo.InvariantCulture);
            return _operation switch
            {
                XemuSaveStateOperation.Save => "Saved state to slot " + number + ".",
                XemuSaveStateOperation.Load => "Loaded state from slot " + number + ".",
                XemuSaveStateOperation.Delete => "Deleted the state in slot " + number + ".",
                _ => describeRefresh(),
            };
        }

        return _operation switch
        {
            XemuSaveStateOperation.Save => "Saved state '" + _name + "'.",
            XemuSaveStateOperation.Load => "Loaded state '" + _name + "'.",
            XemuSaveStateOperation.Delete => "Deleted state '" + _name + "'.",
            _ => describeRefresh(),
        };

        string describeRefresh()
        {
            return "Save states: "
                   + (_service?.Names.Count ?? 0).ToString(CultureInfo.InvariantCulture)
                   + " found.";
        }
    }

    private bool Contains(string name)
    {
        IReadOnlyList<string> names = Names;
        for (int index = 0; index < names.Count; index++)
        {
            if (string.Equals(names[index], name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static int ParseSlot(string name)
    {
        return SaveStateSlotNames.TryParse(name, out _, out int slot) ? slot : 0;
    }
}
