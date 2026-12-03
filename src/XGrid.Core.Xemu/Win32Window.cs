using System;
using System.Runtime.InteropServices;

namespace XGrid.Core.Xemu;

/// <summary>
/// The Win32 calls needed to host a foreign top-level window inside the shell:
/// reparenting, style surgery, geometry and message delivery.
/// </summary>
/// <remarks>
/// Host-only interop (a window manager facility), inventoried in
/// <c>docs/porting-policy.md</c> section 2. No emulator semantics live here.
/// </remarks>
internal static partial class Win32Window
{
    internal const int GwlStyle = -16;
    internal const int GwlExStyle = -20;
    internal const int GwlpHwndParent = -8;

    internal const uint WsPopup = 0x80000000;
    internal const uint WsChild = 0x40000000;
    internal const uint WsVisible = 0x10000000;
    internal const uint WsClipSiblings = 0x04000000;
    internal const uint WsClipChildren = 0x02000000;
    internal const uint WsBorder = 0x00800000;
    internal const uint WsDlgFrame = 0x00400000;
    internal const uint WsCaption = 0x00C00000;
    internal const uint WsSysMenu = 0x00080000;
    internal const uint WsThickFrame = 0x00040000;
    internal const uint WsMinimizeBox = 0x00020000;
    internal const uint WsMaximizeBox = 0x00010000;

    internal const uint WsExAppWindow = 0x00040000;
    internal const uint WsExWindowEdge = 0x00000100;
    internal const uint WsExClientEdge = 0x00000200;
    internal const uint WsExDlgModalFrame = 0x00000001;
    internal const uint WsExToolWindow = 0x00000080;
    internal const uint WsExTransparent = 0x00000020;
    internal const uint WsExNoActivate = 0x08000000;

    internal const uint SwpNoZOrder = 0x0004;
    internal const uint SwpNoActivate = 0x0010;
    internal const uint SwpFrameChanged = 0x0020;
    internal const uint SwpShowWindow = 0x0040;
    internal const uint SwpNoSize = 0x0001;
    internal const uint SwpHideWindow = 0x0080;
    internal const uint SwpNoCopyBits = 0x0100;
    internal const uint SwpAsyncWindowPos = 0x4000;

    internal const int SwShow = 5;

    internal const int SwHide = 0;

    internal const uint WmClose = 0x0010;

    internal const uint WmGetText = 0x000D;

    internal const uint GaRoot = 2;

    internal const uint SmtoBlock = 0x0001;

    internal const uint SmtoAbortIfHung = 0x0002;

    /// <summary>Sets the parent window for the embedded core display.</summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    /// <summary>Gets the parent window of a window handle.</summary>
    [LibraryImport("user32.dll")]
    internal static partial IntPtr GetParent(IntPtr hWnd);

    /// <summary>Gets an ancestor (owner or root) of a window handle.</summary>
    [LibraryImport("user32.dll")]
    internal static partial IntPtr GetAncestor(IntPtr hWnd, uint flags);

    /// <summary>Writes a pointer-sized window style or owner value.</summary>
    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    internal static partial IntPtr SetWindowLongPtrW(
        IntPtr hWnd, int index, IntPtr value);

    /// <summary>Converts a client coordinate to a screen coordinate.</summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ClientToScreen(IntPtr hWnd, ref Point point);

    /// <summary>Registers a window message name and returns its identifier.</summary>
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    internal static partial uint RegisterWindowMessageW(string name);

    /// <summary>Moves and resizes a window without changing its z-order owner.</summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    /// <summary>Brings a window to the foreground and gives it focus.</summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetForegroundWindow(IntPtr hWnd);

    /// <summary>Marks a rectangle for repainting.</summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool InvalidateRect(
        IntPtr hWnd, IntPtr rect, [MarshalAs(UnmanagedType.Bool)] bool erase);

    /// <summary>Reads a window style or extended style value.</summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial int GetWindowLongW(IntPtr hWnd, int index);

    /// <summary>Writes a window style or extended style value.</summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial int SetWindowLongW(IntPtr hWnd, int index, int value);

    /// <summary>Assigns or removes a window menu.</summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetMenu(IntPtr hWnd, IntPtr hMenu);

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

    /// <summary>Copies a window class name into a buffer.</summary>
    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
    internal static unsafe partial int GetClassNameW(IntPtr hWnd, char* className, int maxCount);

    /// <summary>Gets a window client rectangle in client coordinates.</summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetClientRect(IntPtr hWnd, out Rect rect);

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

    /// <summary>Describes a native point in device units.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Point
    {
        internal int X;
        internal int Y;
    }

    /// <summary>Creates a window with the requested class, style and parent.</summary>
    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", SetLastError = true,
        StringMarshalling = StringMarshalling.Utf16)]
    internal static partial IntPtr CreateWindowExW(
        uint exStyle,
        string className,
        string windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        IntPtr parent,
        IntPtr menu,
        IntPtr instance,
        IntPtr param);

    /// <summary>Destroys a window and releases its native resources.</summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DestroyWindow(IntPtr hWnd);

    /// <summary>Returns whether a window style can be hosted as a child display surface.</summary>
    internal static bool IsEmbeddable(uint style)
    {
        return (style & WsVisible) != 0 && (style & WsChild) == 0;
    }
}
