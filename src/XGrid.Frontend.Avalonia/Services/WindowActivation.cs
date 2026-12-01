using System;
using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Brings the shell window to the foreground when a fullscreen launch starts.
/// </summary>
/// <remarks>
/// Windows can withhold the foreground from a process that was started in the
/// background. A fullscreen launch should still open on top, so this helper
/// makes the request through the foreground thread's input queue. It is
/// host-only Win32 interop; it does not touch emulation or the console picture.
/// </remarks>
internal static partial class WindowActivation
{
    private const int SwRestore = 9;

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
        if (GetForegroundWindow() == handle)
        {
            return true;
        }

        // Windows refuses SetForegroundWindow when the process was started
        // without foreground rights. Attaching to the current foreground
        // thread's input queue for the duration of the call makes the request
        // valid; the original queue is restored afterwards.
        IntPtr foreground = GetForegroundWindow();
        uint foregroundThread = foreground == IntPtr.Zero
            ? 0
            : GetWindowThreadProcessId(foreground, out _);
        uint currentThread = GetCurrentThreadId();
        bool attached = foregroundThread != 0
                        && foregroundThread != currentThread
                        && AttachThreadInput(currentThread, foregroundThread, attach: true);
        try
        {
            // Raising the window is separate from giving it focus: a process
            // can be made the foreground process without its window moving to
            // the top of the z-order.
            _ = BringWindowToTop(handle);
            _ = SetForegroundWindow(handle);
            _ = SetFocus(handle);
            if (GetForegroundWindow() == handle)
            {
                return true;
            }

            // A shell that is still restoring may not accept the foreground
            // until it has returned to its normal show state.
            _ = ShowWindow(handle, SwRestore);
            _ = BringWindowToTop(handle);
            _ = SetForegroundWindow(handle);
            _ = SetFocus(handle);
            return GetForegroundWindow() == handle;
        }
        finally
        {
            if (attached)
            {
                _ = AttachThreadInput(currentThread, foregroundThread, attach: false);
            }
        }
    }

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachThreadInput(
        uint idAttach,
        uint idAttachTo,
        [MarshalAs(UnmanagedType.Bool)] bool attach);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BringWindowToTop(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    private static partial IntPtr SetFocus(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(IntPtr hWnd, int command);
}
