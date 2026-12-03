using System;
using System.Runtime.InteropServices;

namespace XGrid.Core.Xemu;

/// <summary>
/// Embeds the core's window inside a shell window: reparents it, strips the
/// top-level chrome, and keeps it filling the host's client area.
/// </summary>
/// <remarks>
/// Reparenting (rather than copying frames) is the whole performance argument:
/// the core keeps its own OpenGL context and swapchain, and the shell adds no
/// per-frame work at all. The embedded child does not take activation, so the
/// shell window keeps keyboard focus and its mapped pad input stays live.
/// </remarks>
public sealed class XemuWindowEmbedder : IDisposable
{
    private IntPtr _host;
    private IntPtr _owner;
    private IntPtr _child;
    private int _width;
    private int _height;
    private bool _overlay;
    private bool _visible = true;
    private bool _disposed;

    /// <summary>
    /// Gets a value indicating whether reparenting a foreign window is
    /// available on this platform. Window embedding is a Windows integration.
    /// </summary>
    public static bool IsSupported => OperatingSystem.IsWindows() || X11Window.IsSupported;

    /// <summary>Gets a value indicating whether a core window is currently hosted.</summary>
    public bool IsEmbedded => _child != IntPtr.Zero;

    /// <summary>
    /// Gets or sets a value indicating whether the core window may take
    /// keyboard focus when the picture is clicked. Xbox launches keep focus on
    /// the shell because it publishes the pad state; a Chihiro reads SDL
    /// keyboard/gamepad input directly, so its picture must be focusable.
    /// </summary>
    public bool TakeFocus { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the core window stays a
    /// top-level window owned by the shell instead of being reparented as a
    /// child. Vulkan presentation requires a top-level window (WSI cannot
    /// target a child), so the shell positions the overlay over the picture
    /// area and keeps it out of the taskbar.
    /// </summary>
    public bool Overlay { get; set; }

    /// <summary>Gets a value indicating whether the core window is hosted by a specific surface.</summary>
    /// <param name="host">Host window handle to test.</param>
    /// <remarks>
    /// A page swap can destroy the native host while the core window survives.
    /// Re-embedding is only safe when the host is the one the child is already
    /// parented to; otherwise the child must be moved to the new host.
    /// </remarks>
    public bool IsEmbeddedIn(IntPtr host) => _child != IntPtr.Zero && _host == host;

    /// <summary>Shows and focuses a core window that runs as a separate game window.</summary>
    /// <param name="window">Native core window handle.</param>
    public static void Focus(IntPtr window)
    {
        if (!OperatingSystem.IsWindows() || window == IntPtr.Zero
            || !Win32Window.IsWindow(window))
        {
            return;
        }

        _ = Win32Window.ShowWindow(window, Win32Window.SwShow);
        _ = Win32Window.SetForegroundWindow(window);
    }

    /// <summary>
    /// Gets the embedded core window and its current client size.
    /// </summary>
    /// <param name="window">Receives the native core window handle.</param>
    /// <param name="width">Receives the client width in physical pixels.</param>
    /// <param name="height">Receives the client height in physical pixels.</param>
    /// <returns><c>true</c> when a live embedded window is available.</returns>
    public bool TryGetDisplayWindow(out IntPtr window, out int width, out int height)
    {
        window = _child;
        width = 0;
        height = 0;
        if (!OperatingSystem.IsWindows())
        {
            return _child != IntPtr.Zero && X11Window.TryGetSize(_child, out width, out height);
        }

        if (_child == IntPtr.Zero || !Win32Window.IsWindow(_child)
            || !Win32Window.IsWindowVisible(_child)
            || !Win32Window.GetClientRect(_child, out Win32Window.Rect rect))
        {
            return false;
        }

        width = Math.Max(1, rect.Right - rect.Left);
        height = Math.Max(1, rect.Bottom - rect.Top);
        return true;
    }

    /// <summary>
    /// Reparents <paramref name="child"/> into <paramref name="host"/> and
    /// makes it fill the host's client area.
    /// </summary>
    /// <param name="host">Shell window or child control that owns the display area.</param>
    /// <param name="child">The core's top-level window.</param>
    /// <param name="widthPx">Initial width in physical pixels.</param>
    /// <param name="heightPx">Initial height in physical pixels.</param>
    public void Embed(IntPtr host, IntPtr child, int widthPx, int heightPx)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (host == IntPtr.Zero)
        {
            throw new ArgumentException("The host window handle is null.", nameof(host));
        }

        if (child == IntPtr.Zero)
        {
            throw new ArgumentException("The core window handle is null.", nameof(child));
        }

        if (_child != IntPtr.Zero)
        {
            Detach();
        }

        if (!OperatingSystem.IsWindows())
        {
            X11Window.Reparent(child, host, widthPx, heightPx);
            _host = host;
            _child = child;
            _width = Math.Max(1, widthPx);
            _height = Math.Max(1, heightPx);
            if (TakeFocus)
            {
                X11Window.FocusWindow(child);
            }
            else
            {
                // SDL grabs the keyboard when its window is clicked. Make the
                // picture input-transparent so the shell keeps focus and its
                // pad poll, then pin focus to the shell.
                X11Window.SetInputTransparent(child);
                X11Window.FocusHost(host);
            }
            return;
        }

        // A child window cannot own a menu; clear it before the style change so
        // the client area is the whole window.
        if (Overlay)
        {
            EmbedOverlay(host, child, widthPx, heightPx);
            return;
        }

        _ = Win32Window.SetMenu(child, IntPtr.Zero);

        uint style = unchecked((uint)Win32Window.GetWindowLongW(child, Win32Window.GwlStyle));
        style &= ~(Win32Window.WsPopup
                   | Win32Window.WsCaption
                   | Win32Window.WsThickFrame
                   | Win32Window.WsMinimizeBox
                   | Win32Window.WsMaximizeBox
                   | Win32Window.WsSysMenu
                   | Win32Window.WsBorder
                   | Win32Window.WsDlgFrame);
        style |= Win32Window.WsChild | Win32Window.WsVisible | Win32Window.WsClipChildren | Win32Window.WsClipSiblings;
        _ = Win32Window.SetWindowLongW(child, Win32Window.GwlStyle, unchecked((int)style));

        uint exStyle = unchecked((uint)Win32Window.GetWindowLongW(child, Win32Window.GwlExStyle));
        exStyle &= ~(Win32Window.WsExAppWindow
                     | Win32Window.WsExWindowEdge
                     | Win32Window.WsExClientEdge
                     | Win32Window.WsExDlgModalFrame
                     | Win32Window.WsExToolWindow);
        if (TakeFocus)
        {
            // A Chihiro reads SDL input directly; clicking the picture must
            // focus the core so the cabinet keys and gamepad reach it.
            exStyle &= ~(Win32Window.WsExNoActivate | Win32Window.WsExTransparent);
        }
        else
        {
            // Keep activation on the shell window. The shell's key handlers and
            // pad poll are what publish Xbox input; if a click on the picture
            // activated the core window, the shell would see the main window as
            // inactive and publish neutral pads.
            //
            // Transparent hit-testing is required as well: a child window can
            // still take keyboard focus on a click without activating, which
            // would send Space straight to the guest and hide the shell's
            // fast-forward shortcut. Mouse clicks now reach the Avalonia host,
            // and focus stays on the shell.
            exStyle |= Win32Window.WsExNoActivate | Win32Window.WsExTransparent;
        }
        _ = Win32Window.SetWindowLongW(child, Win32Window.GwlExStyle, unchecked((int)exStyle));

        // SetParent answers the previous parent, which is null for a top-level
        // window, so the result only means failure when the last error is set.
        // The authoritative check is the parent afterwards.
        Marshal.SetLastPInvokeError(0);
        _ = Win32Window.SetParent(child, host);
        if (Win32Window.GetParent(child) != host)
        {
            throw new XemuConfigurationException(
                "The core window could not be reparented into the shell (error "
                + Marshal.GetLastPInvokeError().ToString(System.Globalization.CultureInfo.InvariantCulture)
                + ").");
        }

        _host = host;
        _child = child;
        _width = Math.Max(1, widthPx);
        _height = Math.Max(1, heightPx);
        ApplyGeometry();
    }

    /// <summary>Shows or hides the hosted core window without detaching it.</summary>
    /// <param name="visible">True to show the core picture, false to hide it.</param>
    /// <remarks>
    /// A native child window is not clipped by the shell's visual tree, so a
    /// page change must hide it explicitly. The core keeps running and painting
    /// into its hidden swapchain.
    /// </remarks>
    public void SetVisible(bool visible)
    {
        _visible = visible;
        if (!OperatingSystem.IsWindows())
        {
            X11Window.SetVisible(_child, visible);
            return;
        }

        if (_child != IntPtr.Zero && Win32Window.IsWindow(_child))
        {
            _ = Win32Window.SetWindowPos(
                _child,
                IntPtr.Zero,
                0,
                0,
                0,
                0,
                Win32Window.SwpNoZOrder | Win32Window.SwpNoActivate
                | Win32Window.SwpNoSize | Win32Window.SwpNoCopyBits
                | Win32Window.SwpAsyncWindowPos
                | (visible ? Win32Window.SwpShowWindow : Win32Window.SwpHideWindow));

            if (visible)
            {
                // Invalidate only. RedrawWindow can synchronously send paint
                // messages to the core thread and block the caller while the
                // guest is busy booting; the core's next present repaints the
                // invalidated child.
                _ = Win32Window.InvalidateRect(_child, IntPtr.Zero, erase: true);
            }
        }
    }

    /// <summary>Resizes the embedded window to the display rectangle.</summary>
    /// <param name="widthPx">Width in physical pixels.</param>
    /// <param name="heightPx">Height in physical pixels.</param>
    public void Resize(int widthPx, int heightPx)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_child == IntPtr.Zero)
        {
            return;
        }

        int width = Math.Max(1, widthPx);
        int height = Math.Max(1, heightPx);
        if (width == _width && height == _height)
        {
            return;
        }

        _width = width;
        _height = height;
        if (!OperatingSystem.IsWindows())
        {
            X11Window.Resize(_child, width, height);
            return;
        }

        ApplyGeometry();
    }

    /// <summary>
    /// Returns the core window to the desktop. Called before the core exits so
    /// a window that outlives the shell is never a child of a destroyed host.
    /// </summary>
    public void Detach()
    {
        if (_child == IntPtr.Zero)
        {
            return;
        }

        IntPtr child = _child;
        _child = IntPtr.Zero;
        _host = IntPtr.Zero;
        _owner = IntPtr.Zero;
        if (!OperatingSystem.IsWindows())
        {
            X11Window.Detach(child);
            return;
        }

        if (Win32Window.IsWindow(child))
        {
            // Hide first: returning the child to the desktop while it is still
            // visible makes the core flash as a separate top-level window.
            _ = Win32Window.ShowWindow(child, Win32Window.SwHide);
            if (_overlay)
            {
                _ = Win32Window.SetWindowLongPtrW(
                    child, Win32Window.GwlpHwndParent, IntPtr.Zero);
                _overlay = false;
            }
            else
            {
                _ = Win32Window.SetParent(child, IntPtr.Zero);
            }
        }
    }

    /// <summary>Releases the embedding without closing the core window.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Detach();
    }

    private void ApplyGeometry()
    {
        if (_overlay)
        {
            // The overlay is a top-level window, so its position is in screen
            // coordinates. Track the host control's client origin; the shell
            // calls Reposition when the window or the layout moves.
            var origin = default(Win32Window.Point);
            _ = Win32Window.ClientToScreen(_host, ref origin);
            _ = Win32Window.SetWindowPos(
                _child,
                _owner != IntPtr.Zero ? _owner : IntPtr.Zero,
                origin.X,
                origin.Y,
                _width,
                _height,
                Win32Window.SwpNoActivate | Win32Window.SwpNoCopyBits
                | Win32Window.SwpAsyncWindowPos
                | (_visible ? Win32Window.SwpShowWindow
                            : Win32Window.SwpNoZOrder));
            return;
        }

        // Never let Windows copy the old client bits into the newly exposed
        // strip. The core's swapchain is not a GDI surface, so a copied strip
        // shows stale or smeared rows along the bottom until the next present.
        _ = Win32Window.SetWindowPos(
            _child,
            IntPtr.Zero,
            0,
            0,
            _width,
            _height,
            Win32Window.SwpNoZOrder | Win32Window.SwpNoActivate
            | Win32Window.SwpFrameChanged | Win32Window.SwpNoCopyBits
            // The core owns the child window on its own thread; without the
            // async flag SetWindowPos waits for that thread and can stall the
            // shell for a second while the guest is booting.
            | Win32Window.SwpAsyncWindowPos
            | (_visible ? Win32Window.SwpShowWindow
                        : Win32Window.SwpNoZOrder));

        // A reparent or resize can leave the bottom/right edge unpainted when
        // WM_SIZE and the next swapchain present race. Invalidate the whole
        // child so the core's next frame covers the full client area. Use
        // InvalidateRect, not RedrawWindow: the latter can block this thread
        // waiting for the core's message loop while a game is initialising.
        _ = Win32Window.InvalidateRect(_child, IntPtr.Zero, erase: true);
    }

    /// <summary>
    /// Resends the overlay geometry. Called by the shell when the window or the
    /// display control moves; child embedding does not need it.
    /// </summary>
    public void Reposition()
    {
        if (_overlay && _child != IntPtr.Zero && Win32Window.IsWindow(_child))
        {
            ApplyGeometry();
        }
    }

    private void EmbedOverlay(IntPtr host, IntPtr child, int widthPx, int heightPx)
    {
        IntPtr owner = Win32Window.GetAncestor(host, Win32Window.GaRoot);
        if (owner == IntPtr.Zero)
        {
            owner = host;
        }

        _ = Win32Window.SetMenu(child, IntPtr.Zero);

        uint style = unchecked((uint)Win32Window.GetWindowLongW(
            child, Win32Window.GwlStyle));
        style &= ~(Win32Window.WsCaption | Win32Window.WsThickFrame
                   | Win32Window.WsMinimizeBox | Win32Window.WsMaximizeBox
                   | Win32Window.WsSysMenu | Win32Window.WsBorder
                   | Win32Window.WsDlgFrame | Win32Window.WsChild);
        style |= Win32Window.WsPopup | Win32Window.WsVisible
                 | Win32Window.WsClipSiblings | Win32Window.WsClipChildren;
        _ = Win32Window.SetWindowLongW(child, Win32Window.GwlStyle,
                                       unchecked((int)style));

        uint exStyle = unchecked((uint)Win32Window.GetWindowLongW(
            child, Win32Window.GwlExStyle));
        exStyle &= ~(Win32Window.WsExAppWindow | Win32Window.WsExWindowEdge
                     | Win32Window.WsExClientEdge
                     | Win32Window.WsExDlgModalFrame);
        exStyle |= Win32Window.WsExToolWindow;
        if (TakeFocus)
        {
            exStyle &= ~(Win32Window.WsExNoActivate | Win32Window.WsExTransparent);
        }
        else
        {
            exStyle |= Win32Window.WsExNoActivate | Win32Window.WsExTransparent;
        }
        _ = Win32Window.SetWindowLongW(child, Win32Window.GwlExStyle,
                                       unchecked((int)exStyle));

        // An owned top-level window stays above the shell without becoming a
        // child, which is what Vulkan presentation needs.
        _ = Win32Window.SetWindowLongPtrW(child, Win32Window.GwlpHwndParent,
                                          owner);

        _overlay = true;
        _host = host;
        _owner = owner;
        _child = child;
        _width = Math.Max(1, widthPx);
        _height = Math.Max(1, heightPx);
        ApplyGeometry();
    }
}
