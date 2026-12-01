using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace XGrid.Core.Xemu;

/// <summary>
/// Finds the window the core creates. xemu opens its SDL window on a worker
/// thread, so the handle is not available when the process starts; the locator
/// polls the process's visible top-level windows until the largest one appears.
/// </summary>
internal static unsafe partial class XemuWindowLocator
{
    /// <summary>
    /// Waits for the core's main window.
    /// </summary>
    /// <param name="processId">Core process id.</param>
    /// <param name="timeout">How long to wait.</param>
    /// <param name="cancelled">Optional cancellation check.</param>
    /// <returns>The window handle, or <see cref="IntPtr.Zero"/> on timeout.</returns>
    internal static IntPtr WaitForMainWindow(int processId, TimeSpan timeout, Func<bool>? cancelled = null)
    {
        long deadline = Stopwatch.GetTimestamp() + (long)(timeout.TotalSeconds * Stopwatch.Frequency);
        while (Stopwatch.GetTimestamp() < deadline)
        {
            if (cancelled is not null && cancelled())
            {
                return IntPtr.Zero;
            }

            IntPtr handle = Find(processId);
            if (handle != IntPtr.Zero)
            {
                return handle;
            }

            Thread.Sleep(50);
        }

        return IntPtr.Zero;
    }

    /// <summary>Returns the largest visible top-level window owned by a process.</summary>
    /// <param name="processId">Core process id.</param>
    /// <param name="requireVisible">False to accept a hidden window (the embedding case).</param>
    /// <returns>The window handle, or zero when the process owns no candidate window.</returns>
    internal static IntPtr Find(int processId, bool requireVisible = true)
    {
        if (OperatingSystem.IsLinux())
        {
            return X11Window.FindCoreWindow("XGridCore");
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
            if (!Win32Window.IsEmbeddable(unchecked((uint)style))
                || (requireVisible && !Win32Window.IsWindowVisible(handle)))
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
    /// <returns>The window handle, or zero when the process owns no top-level window.</returns>
    /// <remarks>
    /// A headless core hides its SDL window, so the embedding locator (which
    /// only accepts visible windows) cannot find it. Closing that window is
    /// still the core's own power-off path.
    /// </remarks>
    internal static IntPtr FindAnyWindow(int processId)
    {
        if (OperatingSystem.IsLinux())
        {
            return X11Window.FindCoreWindow("XGridCore");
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

    /// <summary>
    /// Finds the largest visible top-level window of a given window class.
    /// </summary>
    /// <param name="processId">Process id.</param>
    /// <param name="className">Exact Win32 class name, for example <c>SDL_app</c>.</param>
    /// <returns>The window handle, or zero when the process owns no matching window.</returns>
    /// <remarks>
    /// The in-process core shares the shell's process, so a class filter is the
    /// only safe way to pick its SDL window instead of the Avalonia main window.
    /// </remarks>
    internal static IntPtr FindClass(int processId, string className)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(className);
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
            if (owner != processId
                || !string.Equals(ReadClassName(handle), className, StringComparison.Ordinal)
                || !Win32Window.IsWindowVisible(handle))
            {
                continue;
            }

            int style = Win32Window.GetWindowLongW(handle, Win32Window.GwlStyle);
            if (!Win32Window.IsEmbeddable(unchecked((uint)style))
                || !Win32Window.GetWindowRect(handle, out Win32Window.Rect rect))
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

    private static string ReadClassName(IntPtr handle)
    {
        char* buffer = stackalloc char[256];
        int copied = Win32Window.GetClassNameW(handle, buffer, 256);
        return copied <= 0 ? string.Empty : new string(buffer, 0, copied);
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
            (IntPtr)MaxTitle,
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
