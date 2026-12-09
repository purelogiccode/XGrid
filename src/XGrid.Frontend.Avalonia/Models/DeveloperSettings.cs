using XGrid.Core.Xemu;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>
/// Developer-only debugger launch options. The QEMU gdbstub is off by default
/// and listens on loopback unless remote access is explicitly enabled.
/// </summary>
public sealed class DeveloperSettings
{
    /// <summary>The default QEMU gdbstub TCP port.</summary>
    public const int DefaultGdbPort = XemuLaunchSettings.DefaultGdbPort;

    /// <summary>The smallest valid gdbstub TCP port.</summary>
    public const int MinGdbPort = 1;

    /// <summary>The largest valid gdbstub TCP port.</summary>
    public const int MaxGdbPort = 65535;

    /// <summary>
    /// Gets or sets a value indicating whether the core opens the QEMU
    /// gdbstub for this launch.
    /// </summary>
    public bool GdbEnabled { get; set; }

    /// <summary>Gets or sets the TCP port the gdbstub listens on.</summary>
    public int GdbPort { get; set; } = DefaultGdbPort;

    /// <summary>
    /// Gets or sets a value indicating whether the guest starts paused and
    /// waits for a debugger to continue it.
    /// </summary>
    public bool GdbStartPaused { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the gdbstub may listen on
    /// non-loopback interfaces. Off by default; enabling it exposes the guest
    /// to the local network.
    /// </summary>
    public bool GdbAllowRemote { get; set; }

    /// <summary>Gets or sets the XBE used to build the gdb symbol script.</summary>
    public string SymbolXbePath { get; set; } = string.Empty;

    /// <summary>Gets or sets the symbol file used to build the gdb symbol script.</summary>
    public string SymbolFilePath { get; set; } = string.Empty;

    /// <summary>Creates an independent copy of these options.</summary>
    /// <returns>A detached copy.</returns>
    public DeveloperSettings Clone()
    {
        return new DeveloperSettings
        {
            GdbEnabled = GdbEnabled,
            GdbPort = GdbPort,
            GdbStartPaused = GdbStartPaused,
            GdbAllowRemote = GdbAllowRemote,
            SymbolXbePath = SymbolXbePath,
            SymbolFilePath = SymbolFilePath,
        };
    }

    /// <summary>Clamps and repairs values loaded from disk.</summary>
    public void Normalize()
    {
        if (GdbPort is < MinGdbPort or > MaxGdbPort)
        {
            GdbPort = DefaultGdbPort;
        }
    }
}
