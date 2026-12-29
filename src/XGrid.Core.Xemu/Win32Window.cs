using System;
using System.Runtime.InteropServices;

namespace XGrid.Core.Xemu;

/// <summary>
/// The Win32 calls needed to find, focus and close the core's separate game
/// window.
/// </summary>
/// <remarks>
/// Host-only interop (a window manager facility), inventoried in
/// <c>docs/legal/porting-policy.md</c> section 2. No emulator semantics live
/// here.
/// </remarks>
internal static partial class Win32Window
{
    internal const int GwlStyle = -16;
    internal const int GwlpHwndParent = -8;

    internal const uint GwOwner = 4;

    internal const uint WsVisible = 0x10000000;
    internal const uint WsChild = 0x40000000;

    internal const int SwShow = 5;

    internal const uint WmClose = 0x0010;
    internal const uint WmGetText = 0x000D;

    internal const uint SmtoBlock = 0x0001;
    internal const uint SmtoAbortIfHung = 0x0002;

    /// <summary>Registers a window message name and returns its identifier.</summary>
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    internal static partial uint RegisterWindowMessageW(string name);

    /// <summary>Brings a window to the foreground and gives it focus.</summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetForegroundWindow(IntPtr hWnd);

    /// <summary>Returns the window that currently has the foreground.</summary>
    [LibraryImport("user32.dll")]
    internal static partial IntPtr GetForegroundWindow();

    /// <summary>Gets the identifier of the calling thread.</summary>
    [LibraryImport("kernel32.dll")]
    internal static partial uint GetCurrentThreadId();

    /// <summary>
    /// Joins the calling thread to another thread's input queue, which lets a
    /// background process hand the foreground to its own child window.
    /// </summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool AttachThreadInput(
        uint idAttach,
        uint idAttachTo,
        [MarshalAs(UnmanagedType.Bool)] bool attach);

    /// <summary>Raises a window to the top of the non-topmost z-order.</summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool BringWindowToTop(IntPtr hWnd);

    /// <summary>Sets keyboard focus to a window in the calling input queue.</summary>
    [LibraryImport("user32.dll")]
    internal static partial IntPtr SetFocus(IntPtr hWnd);

    /// <summary>Reads a window style value.</summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial int GetWindowLongW(IntPtr hWnd, int index);

    /// <summary>Writes a pointer-sized window style or owner value.</summary>
    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    internal static partial IntPtr SetWindowLongPtrW(IntPtr hWnd, int index, IntPtr value);

    /// <summary>Returns a related window in the specified direction.</summary>
    [LibraryImport("user32.dll")]
    internal static partial IntPtr GetWindow(IntPtr hWnd, uint command);

    /// <summary>Shows or hides a window in the requested state.</summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ShowWindow(IntPtr hWnd, int command);

    /// <summary>Returns whether a handle identifies an existing window.</summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool IsWindow(IntPtr hWnd);

    /// <summary>Returns whether a window and its ancestors are visible.</summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool IsWindowVisible(IntPtr hWnd);

    /// <summary>Posts a message to a window message queue.</summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool PostMessageW(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    /// <summary>Gets the thread and process that own a window.</summary>
    [LibraryImport("user32.dll")]
    internal static partial uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    /// <summary>Gets the length of a window caption or control text.</summary>
    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextLengthW")]
    internal static partial int GetWindowTextLengthW(IntPtr hWnd);

    /// <summary>Copies a window caption or control text into a buffer.</summary>
    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextW")]
    internal static unsafe partial int GetWindowTextW(IntPtr hWnd, char* text, int maxCount);

    /// <summary>
    /// Copies a window caption or control text into a buffer without blocking
    /// indefinitely on a busy window thread.
    /// </summary>
    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)]
    internal static unsafe partial IntPtr SendMessageTimeoutW(
        IntPtr hWnd,
        uint message,
        IntPtr wParam,
        char* lParam,
        uint flags,
        uint timeout,
        out IntPtr result);

    /// <summary>Gets a window rectangle in screen coordinates.</summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetWindowRect(IntPtr hWnd, out Rect rect);

    /// <summary>Describes a native rectangle in device units.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }

    /// <summary>Returns whether a window style is a visible top-level window.</summary>
    internal static bool IsTopLevel(uint style)
    {
        return (style & WsVisible) != 0 && (style & WsChild) == 0;
    }

    /// <summary>
    /// Makes <paramref name="owner"/> the owner of a top-level window, which
    /// keeps the window above its owner in the z-order.
    /// </summary>
    /// <param name="window">Window whose owner changes.</param>
    /// <param name="owner">Window that should own it.</param>
    /// <returns>True when the window is owned by <paramref name="owner"/>.</returns>
    internal static bool TrySetOwner(IntPtr window, IntPtr owner)
    {
        if (!IsWindow(window) || !IsWindow(owner) || window == owner)
        {
            return false;
        }

        if (GetWindow(window, GwOwner) == owner)
        {
            return true;
        }

        Marshal.SetLastPInvokeError(0);
        _ = SetWindowLongPtrW(window, GwlpHwndParent, owner);
        return GetWindow(window, GwOwner) == owner;
    }

    /// <summary>
    /// Brings an existing top-level window to the foreground. Windows refuses
    /// the request when a background process calls it directly, so the caller
    /// joins the current foreground thread's input queue for the duration of
    /// the call. The original queue state is restored afterwards.
    /// </summary>
    /// <param name="window">Window handle to activate.</param>
    /// <returns>True when the window is the foreground window afterwards.</returns>
    internal static bool TryBringToForeground(IntPtr window)
    {
        if (!IsWindow(window))
        {
            return false;
        }

        if (GetForegroundWindow() == window)
        {
            return true;
        }

        _ = ShowWindow(window, SwShow);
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
            _ = BringWindowToTop(window);
            _ = SetForegroundWindow(window);
            _ = SetFocus(window);
            if (GetForegroundWindow() == window)
            {
                return true;
            }

            // A window that is still restoring may reject the first request.
            // Repeat without changing its size or window state.
            _ = ShowWindow(window, SwShow);
            _ = BringWindowToTop(window);
            _ = SetForegroundWindow(window);
            _ = SetFocus(window);
            return GetForegroundWindow() == window;
        }
        finally
        {
            if (attached)
            {
                _ = AttachThreadInput(currentThread, foregroundThread, attach: false);
            }
        }
    }
}
