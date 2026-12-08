using System;
using Avalonia.Controls;
using XGrid.Core.Xemu;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Brings the shell window to the foreground when a fullscreen launch starts.
/// </summary>
/// <remarks>
/// Windows can withhold the foreground from a process that was started in the
/// background. The host-window helper joins the current foreground thread's
/// input queue for the duration of the request; the same helper focuses the
/// core's separate game window, so both windows use one handoff path. It is
/// host-only Win32 interop and does not touch emulation or the console picture.
/// </remarks>
internal static class WindowActivation
{
    /// <summary>Tries to make <paramref name="window"/> the foreground window.</summary>
    /// <param name="window">Shell window that should receive the foreground.</param>
    /// <returns>True when Windows reports the window as foreground afterwards.</returns>
    public static bool BringToForeground(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        // A disabled window is behind a modal dialog. Taking the foreground
        // would put the fullscreen shell over the dialog.
        if (!window.IsEnabled)
        {
            return false;
        }

        IntPtr handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        window.Activate();
        if (window.WindowState == WindowState.Minimized)
        {
            // ShowWindow(SW_SHOW) leaves a minimized window minimized; the
            // shell must be restored before it can own the foreground.
            window.WindowState = WindowState.Normal;
        }

        return XemuHostWindow.TryFocus(handle);
    }
}
