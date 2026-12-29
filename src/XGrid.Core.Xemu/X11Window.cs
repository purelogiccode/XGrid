using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Serilog;

namespace XGrid.Core.Xemu;

/// <summary>
/// Minimal Xlib surface used to find and focus the core's separate game window
/// on Linux X11. The shell never receives a frame.
/// </summary>
/// <remarks>
/// Wayland has no foreign-window lookup, so the core's own window is used as a
/// normal top-level window there.
/// </remarks>
internal static class X11Window
{
    private const int RevertToParent = 2;
    private const string LibX11 = "libX11.so.6";

    private static readonly Lock Sync = new();
    private static bool _openAttempted;
    private static IntPtr _display;

    /// <summary>Gets a value indicating whether X11 window focus is available.</summary>
    internal static bool IsSupported =>
        OperatingSystem.IsLinux() && !IsWaylandSession && Display != IntPtr.Zero;

    /// <summary>Gets a value indicating whether the desktop session is Wayland.</summary>
    internal static bool IsWaylandSession =>
        string.Equals(
            Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"),
            "wayland",
            StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the current size of an X11 window.</summary>
    /// <param name="window">The window.</param>
    /// <param name="width">Receives the width.</param>
    /// <param name="height">Receives the height.</param>
    /// <returns>True when the geometry was read.</returns>
    internal static bool TryGetSize(IntPtr window, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (window == IntPtr.Zero || Display == IntPtr.Zero)
        {
            return false;
        }

        lock (Sync)
        {
            if (XGetGeometry(_display, window, out _, out _, out _, out uint w, out uint h, out _, out _) == 0)
            {
                return false;
            }

            width = (int)w;
            height = (int)h;
            return width > 0 && height > 0;
        }
    }

    /// <summary>Gives the core window keyboard focus (it reads SDL input).</summary>
    /// <param name="window">The core's X11 window.</param>
    internal static void FocusWindow(IntPtr window)
    {
        if (window == IntPtr.Zero || Display == IntPtr.Zero)
        {
            return;
        }

        lock (Sync)
        {
            // XMapWindow is asynchronous; a focus request before the server
            // marks the window viewable fails with BadMatch and is lost.
            for (int attempt = 0; attempt < 10; attempt++)
            {
                _ = XSync(_display, 0);
                _ = XSetInputFocus(_display, window, RevertToParent, 0);
                _ = XSync(_display, 0);
                if (XGetInputFocus(_display, out IntPtr focus, out _) != 0 && focus == window)
                {
                    return;
                }

                Thread.Sleep(50);
            }

            Log.Debug("The core window did not take keyboard focus");
        }
    }

    /// <summary>
    /// Marks the core window as transient for the shell window so the window
    /// manager keeps the core window above the frontend.
    /// </summary>
    /// <param name="window">The core's X11 window.</param>
    /// <param name="parent">The shell's X11 window.</param>
    /// <returns>True when the transient hint was set.</returns>
    internal static bool TrySetTransientFor(IntPtr window, IntPtr parent)
    {
        if (window == IntPtr.Zero || parent == IntPtr.Zero || window == parent
            || Display == IntPtr.Zero)
        {
            return false;
        }

        lock (Sync)
        {
            bool applied = XSetTransientForHint(_display, window, parent) != 0;
            _ = XSync(_display, 0);
            return applied;
        }
    }

    /// <summary>Finds the core's top-level X11 window by its title.</summary>
    /// <param name="title">Window title to match.</param>
    /// <returns>The window, or zero when it has not appeared yet.</returns>
    internal static IntPtr FindCoreWindow(string title)
    {
        if (Display == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        lock (Sync)
        {
            IntPtr root = XRootWindow(_display, XDefaultScreen(_display));
            if (XQueryTree(_display, root, out _, out _, out IntPtr children, out uint count) == 0)
            {
                return IntPtr.Zero;
            }

            try
            {
                for (uint i = 0; i < count; i++)
                {
                    IntPtr window = Marshal.ReadIntPtr(children, (int)i * IntPtr.Size);
                    if (window == IntPtr.Zero)
                    {
                        continue;
                    }

                    if (XFetchName(_display, window, out IntPtr name) == 0 || name == IntPtr.Zero)
                    {
                        continue;
                    }

                    try
                    {
                        string? value = ReadTitle(window, name);
                        if (string.Equals(value, title, StringComparison.Ordinal))
                        {
                            return window;
                        }
                    }
                    finally
                    {
                        _ = XFree(name);
                    }
                }
            }
            finally
            {
                _ = XFree(children);
            }

            return IntPtr.Zero;
        }
    }

    private static string? ReadTitle(IntPtr window, IntPtr wmName)
    {
        // SDL sets _NET_WM_NAME (UTF-8) for modern window managers and WM_NAME
        // for the rest; accept either.
        IntPtr netWmName = XInternAtom(_display, "_NET_WM_NAME", 0);
        IntPtr utf8 = XInternAtom(_display, "UTF8_STRING", 0);
        if (netWmName != IntPtr.Zero && utf8 != IntPtr.Zero
            && XGetWindowProperty(
                _display,
                window,
                netWmName,
                0,
                1024,
                0,
                utf8,
                out _,
                out _,
                out _,
                out _,
                out IntPtr property) == 0
            && property != IntPtr.Zero)
        {
            try
            {
                string? value = Marshal.PtrToStringUTF8(property);
                if (!string.IsNullOrEmpty(value))
                {
                    return value;
                }
            }
            finally
            {
                _ = XFree(property);
            }
        }

        return Marshal.PtrToStringUTF8(wmName);
    }

    private static IntPtr Display
    {
        get
        {
            lock (Sync)
            {
                if (_openAttempted)
                {
                    return _display;
                }

                _openAttempted = true;
                if (!OperatingSystem.IsLinux())
                {
                    return IntPtr.Zero;
                }

                try
                {
                    _display = XOpenDisplay(IntPtr.Zero);
                }
                catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
                {
                    Log.Debug(exception, "libX11 is not available for game-window focus");
                    _display = IntPtr.Zero;
                }

                if (_display != IntPtr.Zero)
                {
                    Debug.WriteLine($"X11 display opened for game-window focus: 0x{_display.ToInt64():X}");
                }

                return _display;
            }
        }
    }

    [DllImport(LibX11)]
    private static extern IntPtr XOpenDisplay(IntPtr displayName);

    [DllImport(LibX11)]
    private static extern int XDefaultScreen(IntPtr display);

    [DllImport(LibX11)]
    private static extern IntPtr XRootWindow(IntPtr display, int screenNumber);

    [DllImport(LibX11)]
    private static extern int XGetGeometry(
        IntPtr display,
        IntPtr drawable,
        out IntPtr root,
        out int x,
        out int y,
        out uint width,
        out uint height,
        out uint borderWidth,
        out uint depth);

    [DllImport(LibX11)]
    private static extern int XQueryTree(
        IntPtr display,
        IntPtr window,
        out IntPtr root,
        out IntPtr parent,
        out IntPtr children,
        out uint childCount);

    [DllImport(LibX11)]
    private static extern int XFetchName(IntPtr display, IntPtr window, out IntPtr windowName);

    [DllImport(LibX11)]
    private static extern IntPtr XInternAtom(IntPtr display, string name, int onlyIfExists);

    [DllImport(LibX11)]
    private static extern int XGetWindowProperty(
        IntPtr display,
        IntPtr window,
        IntPtr property,
        long offset,
        long length,
        int delete,
        IntPtr requiredType,
        out IntPtr actualType,
        out int actualFormat,
        out nuint itemCount,
        out nuint bytesAfter,
        out IntPtr propertyData);

    [DllImport(LibX11)]
    private static extern int XFree(IntPtr data);

    [DllImport(LibX11)]
    private static extern int XSetTransientForHint(IntPtr display, IntPtr window, IntPtr propWindow);

    [DllImport(LibX11)]
    private static extern int XSetInputFocus(IntPtr display, IntPtr focus, int revertTo, nuint time);

    [DllImport(LibX11)]
    private static extern int XGetInputFocus(IntPtr display, out IntPtr focus, out int revertTo);

    [DllImport(LibX11)]
    private static extern int XSync(IntPtr display, int discard);
}
