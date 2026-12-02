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
/// <param name="Subsystem">Short subsystem name such as <c>core</c>.</param>
/// <param name="Message">Human-readable message.</param>
public sealed record CoreEvent(
    uint Version,
    uint Type,
    uint Level,
    uint Sequence,
    ulong TimestampMs,
    int Value,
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
