namespace XGrid.Core.Xemu;

/// <summary>Categories carried by a core event.</summary>
public static class CoreEventType
{
    /// <summary>A log line.</summary>
    public const uint Log = 0;

    /// <summary>A lifecycle state change.</summary>
    public const uint State = 1;

    /// <summary>A renderer notice.</summary>
    public const uint Renderer = 2;

    /// <summary>A crash report.</summary>
    public const uint Crash = 3;

    /// <summary>One effective runtime setting.</summary>
    public const uint Config = 4;
}

/// <summary>Severities carried by a core event.</summary>
public static class CoreEventLevel
{
    /// <summary>Informational.</summary>
    public const uint Info = 0;

    /// <summary>Warning.</summary>
    public const uint Warning = 1;

    /// <summary>Error.</summary>
    public const uint Error = 2;
}

/// <summary>Stable event codes carried by <see cref="CoreEvent.Code"/>.</summary>
public static class CoreEventCode
{
    /// <summary>No specific code.</summary>
    public const uint None = 0;

    /// <summary>The renderer lost its device.</summary>
    public const uint RendererDeviceLost = 1;

    /// <summary>The configured renderer was unavailable and a fallback ran.</summary>
    public const uint RendererFallback = 2;

    /// <summary>Required firmware is missing.</summary>
    public const uint FirmwareMissing = 3;

    /// <summary>A disc image could not be read or changed.</summary>
    public const uint DiscInvalid = 4;

    /// <summary>A save state did not match the running machine.</summary>
    public const uint SnapshotMismatch = 5;

    /// <summary>The control channel rejected authentication.</summary>
    public const uint ControlAuth = 6;

    /// <summary>A setting was invalid.</summary>
    public const uint ConfigInvalid = 7;

    /// <summary>The core crashed.</summary>
    public const uint Crash = 8;

    /// <summary>A machine already ran in this process.</summary>
    public const uint MachineClaimed = 9;

    /// <summary>A lifecycle phase failed.</summary>
    public const uint LifecycleFailed = 10;

    /// <summary>The core's statistics tick interval elapsed.</summary>
    public const uint StatsTick = 11;

    /// <summary>Esc was pressed in the core's own window.</summary>
    public const uint HostEscape = 12;

    /// <summary>The core game window gained or lost focus (value 1 or 0).</summary>
    public const uint HostFocus = 15;

    /// <summary>The core game window was minimized or restored (value 1 or 0).</summary>
    public const uint HostMinimize = 16;

    /// <summary>A shell shortcut was pressed in the core window (value is the action).</summary>
    public const uint HostShortcut = 17;

    /// <summary>The guest asked for a disc change (value 1 for an eject request, 0 for a read probe).</summary>
    public const uint DiscSwapRequest = 18;

    /// <summary>The running program changed in-process; value is the new XBE title id.</summary>
    public const uint TitleChanged = 19;

    /// <summary>The Xbox dashboard is running again after a game returned to firmware.</summary>
    public const uint DashboardShown = 20;
}

/// <summary>Action values carried by <see cref="CoreEventCode.HostShortcut"/>.</summary>
public static class CoreHostShortcut
{
    /// <summary>Quick save (F6).</summary>
    public const int QuickSave = 1;

    /// <summary>Quick load (F7).</summary>
    public const int QuickLoad = 2;

    /// <summary>Start or stop recording (F9).</summary>
    public const int ToggleRecording = 3;

    /// <summary>Pause or resume (P).</summary>
    public const int PauseToggle = 4;

    /// <summary>Step one frame (F10).</summary>
    public const int StepFrame = 5;
}

/// <summary>
/// One event from the core's ring. The shell mirrors these into Serilog and the
/// Activity log; the core is the only producer.
/// </summary>
/// <param name="Version">Event layout version.</param>
/// <param name="Type">One of <see cref="CoreEventType"/>.</param>
/// <param name="Level">One of <see cref="CoreEventLevel"/>.</param>
/// <param name="Sequence">Monotonic event sequence.</param>
/// <param name="TimestampMs">Producer timestamp in milliseconds.</param>
/// <param name="Value">Event-specific integer (exit code, renderer id, ...).</param>
/// <param name="Code">Stable <see cref="CoreEventCode"/>; 0 when unspecified.</param>
/// <param name="Subsystem">Short subsystem name such as <c>core</c>.</param>
/// <param name="Message">Human-readable message.</param>
public sealed record CoreEvent(
    uint Version,
    uint Type,
    uint Level,
    uint Sequence,
    ulong TimestampMs,
    int Value,
    uint Code,
    string Subsystem,
    string Message)
{
    /// <summary>Gets a value indicating whether the event is an error.</summary>
    public bool IsError => Level >= CoreEventLevel.Error;

    /// <summary>Gets a value indicating whether the event is a warning.</summary>
    public bool IsWarning => Level == CoreEventLevel.Warning;

    /// <summary>Formats the event for the Activity log.</summary>
    /// <returns>A single line prefixed with the subsystem.</returns>
    public string Format()
    {
        string subsystem = string.IsNullOrWhiteSpace(Subsystem) ? "core" : Subsystem;
        return $"[core:{subsystem}] {Message}";
    }
}
