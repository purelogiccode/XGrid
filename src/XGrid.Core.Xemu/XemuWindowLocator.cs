using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace XGrid.Core.Xemu;

/// <summary>
/// Finds the window the core creates. xemu opens its SDL window on a worker
/// thread, so the handle is not available when the process starts; the locator
/// polls the process's visible top-level windows until the largest one appears.
/// </summary>
internal static unsafe partial class XemuWindowLocator
{
    internal const string CoreTitle = "Console";

    /// <summary>Title of the secondary Core2 game window.</summary>
    internal const string SecondaryCoreTitle = "Console2";

    /// <summary>
    /// Returns the title a core's window uses from its manifest flavor.
    /// </summary>
    /// <param name="isXBased">True for the xbased secondary core.</param>
    /// <returns>The exact game window title.</returns>
    internal static string TitleFor(bool isXBased)
    {
        return isXBased ? SecondaryCoreTitle : CoreTitle;
    }

    /// <summary>Returns the largest visible top-level window owned by a process.</summary>
    /// <param name="processId">Core process id.</param>
    /// <param name="title">Expected core window title.</param>
    /// <returns>The window handle, or zero when the process owns no candidate window.</returns>
    internal static IntPtr Find(int processId, string title = CoreTitle)
    {
        if (OperatingSystem.IsLinux())
        {
            return X11Window.FindCoreWindow(title);
        }

        if (!OperatingSystem.IsWindows())
        {
            return IntPtr.Zero;
        }
        var candidates = new List<IntPtr>(4);
        GCHandle state = GCHandle.Alloc(candidates);
        try
        {
            EnumWindows(&CollectWindow, GCHandle.ToIntPtr(state));
        }
        finally
        {
            state.Free();
        }

        IntPtr best = IntPtr.Zero;
        long bestArea = 0;
        foreach (IntPtr handle in candidates)
        {
            _ = Win32Window.GetWindowThreadProcessId(handle, out uint owner);
            if (owner != processId)
            {
                continue;
            }

            int style = Win32Window.GetWindowLongW(handle, Win32Window.GwlStyle);
            if (!Win32Window.IsTopLevel(unchecked((uint)style))
                || !Win32Window.IsWindowVisible(handle))
            {
                continue;
            }

            if (!Win32Window.GetWindowRect(handle, out Win32Window.Rect rect))
            {
                continue;
            }

            long area = (long)(rect.Right - rect.Left) * (rect.Bottom - rect.Top);
            if (area > bestArea)
            {
                bestArea = area;
                best = handle;
            }
        }

        return best;
    }

    /// <summary>Returns the largest top-level window owned by a process, visible or not.</summary>
    /// <param name="processId">Core process id.</param>
    /// <param name="title">Expected core window title.</param>
    /// <returns>The window handle, or zero when the process owns no top-level window.</returns>
    /// <remarks>
    /// A headless core hides its SDL window, so the embedding locator (which
    /// only accepts visible windows) cannot find it. Closing that window is
    /// still the core's own power-off path.
    /// </remarks>
    internal static IntPtr FindAnyWindow(int processId, string title = CoreTitle)
    {
        if (OperatingSystem.IsLinux())
        {
            return X11Window.FindCoreWindow(title);
        }

        if (!OperatingSystem.IsWindows())
        {
            return IntPtr.Zero;
        }
        var candidates = new List<IntPtr>(4);
        GCHandle state = GCHandle.Alloc(candidates);
        try
        {
            EnumWindows(&CollectWindow, GCHandle.ToIntPtr(state));
        }
        finally
        {
            state.Free();
        }

        IntPtr best = IntPtr.Zero;
        long bestArea = 0;
        foreach (IntPtr handle in candidates)
        {
            _ = Win32Window.GetWindowThreadProcessId(handle, out uint owner);
            if (owner != processId)
            {
                continue;
            }

            int style = Win32Window.GetWindowLongW(handle, Win32Window.GwlStyle);
            if ((style & Win32Window.WsChild) != 0)
            {
                continue;
            }

            if (!Win32Window.GetWindowRect(handle, out Win32Window.Rect rect))
            {
                continue;
            }

            long area = (long)(rect.Right - rect.Left) * (rect.Bottom - rect.Top);
            if (area > bestArea)
            {
                bestArea = area;
                best = handle;
            }
        }

        return best;
    }

    /// <summary>Finds the core window by its XGrid title, hidden or not.</summary>
    /// <param name="processId">Core process id.</param>
    /// <param name="title">Exact window title to match.</param>
    /// <returns>The handle, or zero.</returns>
    internal static IntPtr FindTitled(int processId, string title)
    {
        if (OperatingSystem.IsLinux())
        {
            return X11Window.FindCoreWindow(title);
        }

        if (!OperatingSystem.IsWindows())
        {
            return IntPtr.Zero;
        }
        var candidates = new List<IntPtr>(4);
        GCHandle state = GCHandle.Alloc(candidates);
        try
        {
            EnumWindows(&CollectWindow, GCHandle.ToIntPtr(state));
        }
        finally
        {
            state.Free();
        }

        foreach (IntPtr handle in candidates)
        {
            _ = Win32Window.GetWindowThreadProcessId(handle, out uint owner);
            if (owner != processId)
            {
                continue;
            }

            if (string.Equals(ReadTitle(handle, owner), title, StringComparison.Ordinal))
            {
                return handle;
            }
        }

        return IntPtr.Zero;
    }

    private static string ReadTitle(IntPtr handle, uint ownerProcessId)
    {
        if (ownerProcessId != (uint)Environment.ProcessId)
        {
            // Another process's caption is read without sending it a message.
            int length = Win32Window.GetWindowTextLengthW(handle);
            if (length <= 0)
            {
                return string.Empty;
            }

            char* externalBuffer = stackalloc char[length + 1];
            int externalCopied = Win32Window.GetWindowTextW(handle, externalBuffer, length + 1);
            return externalCopied <= 0 ? string.Empty : new string(externalBuffer, 0, externalCopied);
        }

        // GetWindowText sends WM_GETTEXT to a window in this process and can
        // wait on the core's boot thread. SendMessageTimeout keeps the poll
        // responsive: a busy core window simply fails this attempt and the next
        // poll retries.
        const int MaxTitle = 512;
        const uint TimeoutMs = 100;
        char* buffer = stackalloc char[MaxTitle];
        IntPtr sendResult = Win32Window.SendMessageTimeoutW(
            handle,
            Win32Window.WmGetText,
            MaxTitle,
            buffer,
            Win32Window.SmtoBlock | Win32Window.SmtoAbortIfHung,
            TimeoutMs,
            out IntPtr result);
        if (sendResult == IntPtr.Zero)
        {
            return string.Empty;
        }

        int copied = (int)result;
        return copied <= 0 || copied >= MaxTitle
            ? string.Empty
            : new string(buffer, 0, copied);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static int CollectWindow(IntPtr handle, nint state)
    {
        // Collect hidden windows too: a core started with the display sink
        // hides its SDL window, but that window still owns the close path.
        if (GCHandle.FromIntPtr(state).Target is List<IntPtr> list)
        {
            list.Add(handle);
        }

        return 1;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static unsafe partial void EnumWindows(delegate* unmanaged[Stdcall]<IntPtr, nint, int> callback, nint state);
}
