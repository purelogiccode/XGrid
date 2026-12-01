using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Serilog;

namespace XGrid.Core.Xemu;

/// <summary>
/// Minimal Xlib surface used to attach the core's SDL window to the Avalonia
/// window on Linux X11. Reparenting keeps the core's own GL context and
/// swapchain; the shell never receives a frame.
/// </summary>
/// <remarks>
/// Wayland has no foreign-surface reparenting, so the separate-window path
/// stays in use there until the core can create a subsurface of the shell's
/// surface.
/// </remarks>
internal static class X11Window
{
    private const int RevertToParent = 2;
    private const int ShapeInput = 2;
    private const int ShapeSet = 0;
    private const int Unsorted = 0;
    private const string LibX11 = "libX11.so.6";
    private const string LibXext = "libXext.so.6";

    private static readonly Lock Sync = new();
    private static bool _openAttempted;
    private static bool _shapeLoadAttempted;
    private static IntPtr _display;
    private static XShapeCombineRectanglesDelegate? _shapeCombineRectangles;

    /// <summary>Gets a value indicating whether X11 embedding is available.</summary>
    internal static bool IsSupported =>
        OperatingSystem.IsLinux() && !IsWaylandSession && Display != IntPtr.Zero;

    /// <summary>Gets a value indicating whether the desktop session is Wayland.</summary>
    internal static bool IsWaylandSession =>
        string.Equals(
            Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"),
            "wayland",
            StringComparison.OrdinalIgnoreCase);

    /// <summary>Creates a black child window that fills its parent on resize.</summary>
    /// <param name="parent">Avalonia's X11 window.</param>
    /// <returns>The child window, or zero when X11 is unavailable.</returns>
    internal static IntPtr CreateChild(IntPtr parent)
    {
        if (parent == IntPtr.Zero || Display == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        lock (Sync)
        {
            IntPtr child = XCreateSimpleWindow(_display, parent, 0, 0, 1, 1, 0, 0, 0);
            if (child != IntPtr.Zero)
            {
                _ = XMapWindow(_display, child);
                _ = XFlush(_display);
            }

            return child;
        }
    }

    /// <summary>Destroys a child window created by <see cref="CreateChild"/>.</summary>
    /// <param name="window">The child window.</param>
    internal static void DestroyChild(IntPtr window)
    {
        if (window == IntPtr.Zero || Display == IntPtr.Zero)
        {
            return;
        }

        lock (Sync)
        {
            _ = XDestroyWindow(_display, window);
            _ = XFlush(_display);
        }
    }

    /// <summary>Reparents the core window into the host child and maps it.</summary>
    /// <param name="child">The core's X11 window.</param>
    /// <param name="host">The host child window.</param>
    /// <param name="width">Width in pixels.</param>
    /// <param name="height">Height in pixels.</param>
    internal static void Reparent(IntPtr child, IntPtr host, int width, int height)
    {
        if (child == IntPtr.Zero || host == IntPtr.Zero || Display == IntPtr.Zero)
        {
            return;
        }

        lock (Sync)
        {
            _ = XReparentWindow(_display, child, host, 0, 0);
            _ = XMoveResizeWindow(_display, child, 0, 0, (uint)Math.Max(1, width), (uint)Math.Max(1, height));
            _ = XMapWindow(_display, child);
            _ = XRaiseWindow(_display, child);
            _ = XFlush(_display);
        }
    }

    /// <summary>Returns the core window to the root when it is detached.</summary>
    /// <param name="child">The core's X11 window.</param>
    internal static void Detach(IntPtr child)
    {
        if (child == IntPtr.Zero || Display == IntPtr.Zero)
        {
            return;
        }

        lock (Sync)
        {
            _ = XUnmapWindow(_display, child);
            IntPtr root = XRootWindow(_display, XDefaultScreen(_display));
            _ = XReparentWindow(_display, child, root, 0, 0);
            _ = XFlush(_display);
        }
    }

    /// <summary>Moves and resizes the embedded core window.</summary>
    /// <param name="child">The core's X11 window.</param>
    /// <param name="width">Width in pixels.</param>
    /// <param name="height">Height in pixels.</param>
    internal static void Resize(IntPtr child, int width, int height)
    {
        if (child == IntPtr.Zero || Display == IntPtr.Zero)
        {
            return;
        }

        lock (Sync)
        {
            _ = XMoveResizeWindow(_display, child, 0, 0, (uint)Math.Max(1, width), (uint)Math.Max(1, height));
            _ = XFlush(_display);
        }
    }

    /// <summary>Maps or unmaps the core window without detaching it.</summary>
    /// <param name="child">The core's X11 window.</param>
    /// <param name="visible">True to show the picture.</param>
    internal static void SetVisible(IntPtr child, bool visible)
    {
        if (child == IntPtr.Zero || Display == IntPtr.Zero)
        {
            return;
        }

        lock (Sync)
        {
            _ = visible ? XMapWindow(_display, child) : XUnmapWindow(_display, child);
            _ = XFlush(_display);
        }
    }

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

    /// <summary>Returns keyboard focus to the shell host after a reparent.</summary>
    /// <param name="host">The host child window.</param>
    internal static void FocusHost(IntPtr host)
    {
        if (host == IntPtr.Zero || Display == IntPtr.Zero)
        {
            return;
        }

        lock (Sync)
        {
            // Focus the Avalonia window, not the bare host child, so the shell
            // keeps the keyboard after the picture is clicked or mapped.
            IntPtr target = host;
            if (XQueryTree(_display, host, out _, out IntPtr parent, out _, out _) != 0
                && parent != IntPtr.Zero)
            {
                target = parent;
            }

            _ = XSetInputFocus(_display, target, RevertToParent, 0);
            _ = XFlush(_display);
        }
    }

    /// <summary>
    /// Makes the core window ignore pointer input so clicks reach the shell.
    /// </summary>
    /// <param name="window">The embedded core window.</param>
    /// <remarks>
    /// SDL grabs the keyboard when its window is clicked. On an Xbox launch the
    /// shell publishes the pads and handles the shortcuts, so keeping the core
    /// window input-transparent is the X11 counterpart of the Windows
    /// <c>WS_EX_TRANSPARENT</c> style. Chihiro launches keep the default input
    /// shape because the cabinet controls live in the core.
    /// </remarks>
    internal static void SetInputTransparent(IntPtr window)
    {
        if (window == IntPtr.Zero || Display == IntPtr.Zero)
        {
            return;
        }

        lock (Sync)
        {
            XShapeCombineRectanglesDelegate? shape = ShapeCombineRectangles;
            if (shape is null)
            {
                Log.Debug("libXext has no XShapeCombineRectangles; the picture can still take a click");
                return;
            }

            // An empty input region makes the window transparent to pointer
            // events without changing what it paints.
            shape(_display, window, ShapeInput, 0, 0, IntPtr.Zero, 0, Unsorted, ShapeSet);
            _ = XFlush(_display);
        }
    }

    private static XShapeCombineRectanglesDelegate? ShapeCombineRectangles
    {
        get
        {
            if (_shapeLoadAttempted)
            {
                return _shapeCombineRectangles;
            }

            _shapeLoadAttempted = true;
            if (NativeLibrary.TryLoad(LibXext, out IntPtr library)
                && NativeLibrary.TryGetExport(library, "XShapeCombineRectangles", out IntPtr export))
            {
                _shapeCombineRectangles =
                    Marshal.GetDelegateForFunctionPointer<XShapeCombineRectanglesDelegate>(export);
            }

            return _shapeCombineRectangles;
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
                    Log.Debug(exception, "libX11 is not available for display embedding");
                    _display = IntPtr.Zero;
                }

                if (_display != IntPtr.Zero)
                {
                    Debug.WriteLine($"X11 display opened for embedding: 0x{_display.ToInt64():X}");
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
    private static extern IntPtr XCreateSimpleWindow(
        IntPtr display,
        IntPtr parent,
        int x,
        int y,
        uint width,
        uint height,
        uint borderWidth,
        nuint border,
        nuint background);

    [DllImport(LibX11)]
    private static extern int XDestroyWindow(IntPtr display, IntPtr window);

    [DllImport(LibX11)]
    private static extern int XMapWindow(IntPtr display, IntPtr window);

    [DllImport(LibX11)]
    private static extern int XUnmapWindow(IntPtr display, IntPtr window);

    [DllImport(LibX11)]
    private static extern int XRaiseWindow(IntPtr display, IntPtr window);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void XShapeCombineRectanglesDelegate(
        IntPtr display,
        IntPtr window,
        int destinationKind,
        int xOffset,
        int yOffset,
        IntPtr rectangles,
        int count,
        int ordering,
        int operation);

    [DllImport(LibX11)]
    private static extern int XReparentWindow(IntPtr display, IntPtr window, IntPtr parent, int x, int y);

    [DllImport(LibX11)]
    private static extern int XMoveResizeWindow(IntPtr display, IntPtr window, int x, int y, uint width, uint height);

    [DllImport(LibX11)]
    private static extern int XFlush(IntPtr display);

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
    private static extern int XSetInputFocus(IntPtr display, IntPtr focus, int revertTo, nuint time);

    [DllImport(LibX11)]
    private static extern int XGetInputFocus(IntPtr display, out IntPtr focus, out int revertTo);

    [DllImport(LibX11)]
    private static extern int XSync(IntPtr display, int discard);
}
