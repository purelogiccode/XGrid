using System;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>Severity of a frontend or emulator log message.</summary>
public enum LogLevel
{
    /// <summary>Informational progress.</summary>
    Info,

    /// <summary>A recoverable condition worth attention.</summary>
    Warning,

    /// <summary>A failure.</summary>
    Error,

    /// <summary>Detailed diagnostic text.</summary>
    Debug,
}

/// <summary>Broad source of an Activity entry, used for the category filter.</summary>
public enum LogCategory
{
    /// <summary>Startup, shutdown and uncategorized shell messages.</summary>
    General,

    /// <summary>The emulator core, its process and its events.</summary>
    Core,

    /// <summary>Renderer, display, overlay and shader-cache messages.</summary>
    Display,

    /// <summary>Audio backend and endpoint messages.</summary>
    Audio,

    /// <summary>Keyboard, gamepad and input-recording messages.</summary>
    Input,

    /// <summary>Discs, screenshots and video recording.</summary>
    Media,

    /// <summary>Network play and the cabinet link.</summary>
    Network,

    /// <summary>Library scans, covers and shortcuts.</summary>
    Library,

    /// <summary>Save states and the automatic session snapshot.</summary>
    SaveStates,

    /// <summary>Local title patches.</summary>
    Patches,

    /// <summary>Settings and configuration persistence.</summary>
    Settings,

    /// <summary>Memory units and save data.</summary>
    MemoryCards,

    /// <summary>Xbox hard-disk image browser and editor.</summary>
    HardDrive,

    /// <summary>Guest-memory viewer, scans and freeze cheats.</summary>
    Memory,

    /// <summary>Logs, crash reports and exported diagnostics.</summary>
    Diagnostics,
}

/// <summary>One timestamped line in the activity log.</summary>
/// <param name="timestamp">The creation timestamp.</param>
/// <param name="level">The severity.</param>
/// <param name="message">The message text.</param>
/// <param name="category">The source category shown by the category filter.</param>
public sealed class LogEntry(
    DateTimeOffset timestamp,
    LogLevel level,
    string message,
    LogCategory category = LogCategory.General)
{
    /// <summary>Gets the severity.</summary>
    public LogLevel Level { get; } = level;

    /// <summary>Gets the message text.</summary>
    public string Message { get; } = message;

    /// <summary>Gets the source category.</summary>
    public LogCategory Category { get; } = category;

    /// <summary>Gets the local-time clock label.</summary>
    public string TimeText => timestamp.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Gets the severity label.</summary>
    public string LevelText => Level switch
    {
        LogLevel.Warning => "WARN",
        LogLevel.Error => "ERROR",
        LogLevel.Debug => "DEBUG",
        _ => "INFO",
    };

    /// <summary>Gets the category label.</summary>
    public string CategoryText => Category switch
    {
        LogCategory.Core => "Core",
        LogCategory.Display => "Display",
        LogCategory.Audio => "Audio",
        LogCategory.Input => "Input",
        LogCategory.Media => "Media",
        LogCategory.Network => "Network",
        LogCategory.Library => "Library",
        LogCategory.SaveStates => "Save states",
        LogCategory.Patches => "Patches",
        LogCategory.Settings => "Settings",
        LogCategory.MemoryCards => "Memory cards",
        LogCategory.HardDrive => "Hard drive",
        LogCategory.Memory => "Memory",
        LogCategory.Diagnostics => "Diagnostics",
        _ => "General",
    };
}
