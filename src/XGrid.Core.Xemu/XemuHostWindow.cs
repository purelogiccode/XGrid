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
            if (!Win32Window.IsWindow(window))
            {
                return false;
            }

            _ = Win32Window.ShowWindow(window, Win32Window.SwShow);
            _ = Win32Window.SetForegroundWindow(window);
            return true;
        }

        if (X11Window.IsSupported)
        {
            X11Window.FocusWindow(window);
            return true;
        }

        return false;
    }
}
