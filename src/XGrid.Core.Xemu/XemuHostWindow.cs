using System;

namespace XGrid.Core.Xemu;

/// <summary>
/// Finds and focuses the core's separate top-level game window. The shell never
/// reparents or embeds the picture; the core owns the window and its swapchain.
/// </summary>
public static class XemuHostWindow
{
    /// <summary>
    /// Gets a value indicating whether the shell can locate and focus the core
    /// window on this host.
    /// </summary>
    public static bool IsSupported => OperatingSystem.IsWindows() || X11Window.IsSupported;

    /// <summary>
    /// Keeps the core window above the shell window while both are open. On
    /// Windows the core window is owned by the shell window; on X11 it is a
    /// transient window for the shell window.
    /// </summary>
    /// <param name="window">Native core window handle.</param>
    /// <param name="owner">Native shell window handle.</param>
    /// <returns>True when the relationship was applied or already present.</returns>
    public static bool TryKeepAbove(IntPtr window, IntPtr owner)
    {
        if (window == IntPtr.Zero || owner == IntPtr.Zero || window == owner)
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            return Win32Window.TrySetOwner(window, owner);
        }

        if (X11Window.IsSupported)
        {
            return X11Window.TrySetTransientFor(window, owner);
        }

        return false;
    }

    /// <summary>Brings a core game window to the foreground.</summary>
    /// <param name="window">Native core window handle.</param>
    /// <returns>True when the window was focused.</returns>
    public static bool TryFocus(IntPtr window)
    {
        if (window == IntPtr.Zero)
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            return Win32Window.TryBringToForeground(window);
        }

        if (X11Window.IsSupported)
        {
            X11Window.FocusWindow(window);
            return true;
        }

        return false;
    }
}
