using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>Selects the host display sleep prevention backend.</summary>
internal static class DisplaySleepBackend
{
    /// <summary>Creates the backend for the current operating system.</summary>
    /// <returns>The host backend, or a no-op backend on an unsupported system.</returns>
    internal static IDisplaySleepBackend CreateDefault()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsPowerRequestBackend();
        }

        if (OperatingSystem.IsMacOS())
        {
            return new MacOsPowerAssertionBackend();
        }

        if (OperatingSystem.IsLinux())
        {
            return new LinuxScreenSaverBackend();
        }

        return new NullBackend();
    }

    private sealed class NullBackend : IDisplaySleepBackend
    {
        public bool TryAcquire()
        {
            return false;
        }

        public void Release()
        {
        }

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// Uses a Windows power request (<c>PowerCreateRequest</c>), which keeps
    /// the display and system awake for as long as the request handle lives.
    /// </summary>
    private sealed class WindowsPowerRequestBackend : IDisplaySleepBackend
    {
        private const uint PowerRequestDisplayRequired = 0;
        private const uint PowerRequestSystemRequired = 1;
        private const uint PowerRequestContextSimpleString = 0x1;

        private IntPtr _handle;
        private IntPtr _reason;
        private bool _displayRequested;

        public bool TryAcquire()
        {
            if (_handle != IntPtr.Zero)
            {
                return true;
            }

            if (_reason == IntPtr.Zero)
            {
                _reason = Marshal.StringToHGlobalUni("XGrid is running a game");
            }

            var context = new ReasonContext
            {
                Version = 0,
                Flags = PowerRequestContextSimpleString,
                SimpleReasonString = _reason,
            };
            IntPtr handle = PowerCreateRequest(ref context);
            if (handle == IntPtr.Zero)
            {
                return false;
            }

            if (!PowerSetRequest(handle, PowerRequestDisplayRequired))
            {
                _ = CloseHandle(handle);
                return false;
            }

            _displayRequested = true;
            _ = PowerSetRequest(handle, PowerRequestSystemRequired);
            _handle = handle;
            return true;
        }

        public void Release()
        {
            if (_handle == IntPtr.Zero)
            {
                return;
            }

            if (_displayRequested)
            {
                _ = PowerClearRequest(_handle, PowerRequestDisplayRequired);
                _displayRequested = false;
            }

            _ = PowerClearRequest(_handle, PowerRequestSystemRequired);
            _ = CloseHandle(_handle);
            _handle = IntPtr.Zero;
        }

        public void Dispose()
        {
            Release();
            if (_reason != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_reason);
                _reason = IntPtr.Zero;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ReasonContext
        {
            public uint Version;
            public uint Flags;
            public IntPtr SimpleReasonString;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr PowerCreateRequest(ref ReasonContext context);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PowerSetRequest(IntPtr handle, uint requestType);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PowerClearRequest(IntPtr handle, uint requestType);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);
    }

    /// <summary>Holds an IOKit power assertion that prevents idle display sleep.</summary>
    private sealed class MacOsPowerAssertionBackend : IDisplaySleepBackend
    {
        private const uint AssertionLevelOn = 255;
        private const uint EncodingUtf8 = 0x08000100;

        private uint _assertionId;

        public bool TryAcquire()
        {
            if (_assertionId != 0)
            {
                return true;
            }

            IntPtr type = CFStringCreateWithCString(
                IntPtr.Zero, "PreventUserIdleDisplaySleep", EncodingUtf8);
            IntPtr reason = CFStringCreateWithCString(
                IntPtr.Zero, "XGrid is running a game", EncodingUtf8);
            try
            {
                if (type == IntPtr.Zero || reason == IntPtr.Zero)
                {
                    return false;
                }

                if (IOPMAssertionCreateWithName(type, AssertionLevelOn, reason, out uint id) != 0)
                {
                    return false;
                }

                _assertionId = id;
                return true;
            }
            finally
            {
                if (type != IntPtr.Zero)
                {
                    CFRelease(type);
                }

                if (reason != IntPtr.Zero)
                {
                    CFRelease(reason);
                }
            }
        }

        public void Release()
        {
            if (_assertionId == 0)
            {
                return;
            }

            _ = IOPMAssertionRelease(_assertionId);
            _assertionId = 0;
        }

        public void Dispose()
        {
            Release();
        }

        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        private static extern IntPtr CFStringCreateWithCString(
            IntPtr allocator,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string value,
            uint encoding);

        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        private static extern void CFRelease(IntPtr value);

        [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
        private static extern int IOPMAssertionCreateWithName(
            IntPtr assertionType,
            uint assertionLevel,
            IntPtr reason,
            out uint assertionId);

        [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
        private static extern int IOPMAssertionRelease(uint assertionId);
    }

    /// <summary>
    /// Asks the freedesktop or MATE screen saver service over the session bus
    /// to inhibit the screen saver, matching rpcs3's two service names.
    /// </summary>
    private sealed class LinuxScreenSaverBackend : IDisplaySleepBackend
    {
        private static readonly string[] Services =
        [
            "org.freedesktop.ScreenSaver",
            "org.mate.ScreenSaver",
        ];

        private static readonly Regex CookiePattern = new(
            @"uint32\s+(?<cookie>\d+)",
            RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
            TimeSpan.FromSeconds(1));

        private string? _service;
        private uint _cookie;

        public bool TryAcquire()
        {
            if (_service is not null)
            {
                return true;
            }

            foreach (string service in Services)
            {
                string? output = Run(
                    out int exitCode,
                    "--session",
                    "--print-reply",
                    "--dest=" + service,
                    "/ScreenSaver",
                    service + ".Inhibit",
                    "string:XGrid",
                    "string:XGrid is running a game");
                if (exitCode != 0 || output is null)
                {
                    continue;
                }

                Match match = CookiePattern.Match(output);
                if (match.Success
                    && uint.TryParse(
                        match.Groups["cookie"].Value,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out uint cookie)
                    && cookie != 0)
                {
                    _service = service;
                    _cookie = cookie;
                    return true;
                }
            }

            return false;
        }

        public void Release()
        {
            if (_service is null)
            {
                return;
            }

            _ = Run(
                out _,
                "--session",
                "--dest=" + _service,
                "/ScreenSaver",
                _service + ".UnInhibit",
                "uint32:" + _cookie.ToString(CultureInfo.InvariantCulture));
            _service = null;
            _cookie = 0;
        }

        public void Dispose()
        {
            Release();
        }

        private static string? Run(out int exitCode, params string[] arguments)
        {
            exitCode = -1;
            try
            {
                var info = new ProcessStartInfo
                {
                    FileName = "dbus-send",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                foreach (string argument in arguments)
                {
                    info.ArgumentList.Add(argument);
                }

                using Process? process = Process.Start(info);
                if (process is null)
                {
                    return null;
                }

                if (!process.WaitForExit(2000))
                {
                    process.Kill(entireProcessTree: true);
                    return null;
                }

                exitCode = process.ExitCode;
                // Discard D-Bus error text; a missing screen-saver service is
                // an expected no-op and must not leak to the shell console.
                _ = process.StandardError.ReadToEnd();
                return process.StandardOutput.ReadToEnd();
            }
            catch (Win32Exception)
            {
                return null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }
    }
}
