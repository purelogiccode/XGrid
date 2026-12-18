namespace XGrid.Diagnostics;

/// <summary>The shell work that must be idle before an update is applied.</summary>
public sealed record UpdateActivity
{
    /// <summary>Gets a value indicating whether an emulated game is running.</summary>
    public bool GameRunning { get; init; }

    /// <summary>Gets a value indicating whether a video recording is in progress.</summary>
    public bool Recording { get; init; }

    /// <summary>Gets a value indicating whether an input recording is in progress.</summary>
    public bool InputRecording { get; init; }

    /// <summary>Gets a value indicating whether a save-state write is in flight.</summary>
    public bool SaveStateWrite { get; init; }

    /// <summary>Returns why the update must wait, or null when the shell is idle.</summary>
    /// <returns>A readable reason, or <see langword="null"/>.</returns>
    public string? DescribeBlock()
    {
        if (GameRunning)
        {
            return "A game is running. Stop it before applying an update.";
        }

        if (Recording)
        {
            return "A video recording is in progress. Stop it before applying an update.";
        }

        if (InputRecording)
        {
            return "An input recording is in progress. Stop it before applying an update.";
        }

        if (SaveStateWrite)
        {
            return "A save-state write is in progress. Wait for it to finish before applying an update.";
        }

        return null;
    }
}

/// <summary>The outcome kind of an update apply, rollback or startup handshake.</summary>
public enum UpdateApplyStatus
{
    /// <summary>The package was staged for the next exit.</summary>
    Scheduled,

    /// <summary>A queued install was cancelled.</summary>
    Cancelled,

    /// <summary>The update was applied and is waiting for its startup handshake.</summary>
    Applied,

    /// <summary>The update was applied and confirmed by a successful start.</summary>
    Confirmed,

    /// <summary>The failed update was rolled back to the previous version.</summary>
    RolledBack,

    /// <summary>The host was not in a state where the update could be applied.</summary>
    Refused,

    /// <summary>The update could not be applied or verified.</summary>
    Failed,

    /// <summary>There is no pending update handshake.</summary>
    NoPending,
}

/// <summary>The result of an update apply, queue, rollback or startup check.</summary>
public sealed record UpdateApplyResult
{
    /// <summary>Gets the outcome kind.</summary>
    public UpdateApplyStatus Status { get; init; }

    /// <summary>Gets a value indicating whether the requested operation completed.</summary>
    public bool Succeeded => Status is UpdateApplyStatus.Scheduled
        or UpdateApplyStatus.Cancelled
        or UpdateApplyStatus.Applied
        or UpdateApplyStatus.Confirmed
        or UpdateApplyStatus.RolledBack
        or UpdateApplyStatus.NoPending;

    /// <summary>Gets the readable result or failure message.</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>Gets the update version, when known.</summary>
    public string? Version { get; init; }

    /// <summary>Gets the application path that was replaced or backed up.</summary>
    public string? InstallPath { get; init; }

    /// <summary>Gets the frontend executable to launch after the update, when known.</summary>
    public string? RestartPath { get; init; }

    /// <summary>Gets the rollback backup path, when one exists.</summary>
    public string? RollbackPath { get; init; }

    internal static UpdateApplyResult Failure(UpdateApplyStatus status, string message)
    {
        return new UpdateApplyResult
        {
            Status = status,
            Message = message,
        };
    }
}

/// <summary>The result of beginning a shell start against a pending update.</summary>
public enum UpdateStartupHandshakeStatus
{
    /// <summary>No update is waiting for a startup handshake.</summary>
    NoPending,

    /// <summary>The pending version may continue starting.</summary>
    Pending,

    /// <summary>The new version completed its startup handshake.</summary>
    Confirmed,

    /// <summary>The new version failed to start twice and the previous version must be restored.</summary>
    RollbackRequired,
}

/// <summary>The result of an update startup handshake step.</summary>
public sealed record UpdateStartupHandshakeResult
{
    /// <summary>Gets the handshake status.</summary>
    public UpdateStartupHandshakeStatus Status { get; init; }

    /// <summary>Gets a readable message.</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>Gets the update version involved, when any.</summary>
    public string? Version { get; init; }

    /// <summary>Gets the previous version, when a rollback is required or confirmed.</summary>
    public string? PreviousVersion { get; init; }

    /// <summary>Gets the rollback backup path, when a rollback is required.</summary>
    public string? RollbackPath { get; init; }
}
