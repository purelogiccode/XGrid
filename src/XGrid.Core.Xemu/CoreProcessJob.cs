using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Serilog;

namespace XGrid.Core.Xemu;

/// <summary>
/// Keeps a child core process inside a Windows job object whose close kills it.
/// The shell holds the only job handle, so a shell exit - including a crash -
/// closes the game window instead of leaving an orphaned core behind.
/// </summary>
internal sealed partial class CoreProcessJob : IDisposable
{
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private const int JobObjectExtendedLimitInformationClass = 9;

    private IntPtr _handle;

    private CoreProcessJob(IntPtr handle)
    {
        _handle = handle;
    }

    /// <summary>
    /// Assigns a started core process to a job that terminates it when the
    /// shell's handle closes. Returns null when the host cannot use a job;
    /// the caller's graceful stop path still applies in that case.
    /// </summary>
    /// <param name="process">The core process that was just started.</param>
    public static CoreProcessJob? TryAssign(Process process)
    {
        try
        {
            return Assign(process);
        }
        catch (Exception exception) when (exception is DllNotFoundException
                                              or EntryPointNotFoundException
                                              or BadImageFormatException
                                              or InvalidOperationException
                                              or Win32Exception)
        {
            Log.Debug(exception, "The core lifetime job is not available");
            return null;
        }
    }

    private static CoreProcessJob? Assign(Process process)
    {
        IntPtr handle = CreateJobObject(IntPtr.Zero, IntPtr.Zero);
        if (handle == IntPtr.Zero)
        {
            Log.Debug(
                new Win32Exception(Marshal.GetLastWin32Error()),
                "Could not create the core lifetime job");
            return null;
        }

        int length = Marshal.SizeOf<JobObjectExtendedLimits>();
        IntPtr information = Marshal.AllocHGlobal(length);
        try
        {
            var limits = new JobObjectExtendedLimits
            {
                BasicLimitInformation = new JobObjectBasicLimits
                {
                    LimitFlags = JobObjectLimitKillOnJobClose,
                },
            };
            Marshal.StructureToPtr(limits, information, false);
            if (!SetInformationJobObject(
                    handle,
                    JobObjectExtendedLimitInformationClass,
                    information,
                    (uint)length))
            {
                Log.Debug(
                    new Win32Exception(Marshal.GetLastWin32Error()),
                    "Could not configure the core lifetime job");
                _ = CloseHandle(handle);
                return null;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(information);
        }

        if (!AssignProcessToJobObject(handle, process.Handle))
        {
            // A shell that itself runs inside a restrictive job may reject a
            // nested assignment on older Windows. Graceful stop still works.
            Log.Debug(
                new Win32Exception(Marshal.GetLastWin32Error()),
                "Could not assign the core to the lifetime job");
            _ = CloseHandle(handle);
            return null;
        }

        return new CoreProcessJob(handle);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_handle != IntPtr.Zero)
        {
            _ = CloseHandle(_handle);
            _handle = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimits
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectIoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimits
    {
        public JobObjectBasicLimits BasicLimitInformation;
        public JobObjectIoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true)]
    private static partial IntPtr CreateJobObject(IntPtr jobAttributes, IntPtr name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(
        IntPtr job,
        int informationClass,
        IntPtr information,
        uint informationLength);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);
}
