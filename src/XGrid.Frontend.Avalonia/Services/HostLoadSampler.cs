using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>One host-load sample shown on the Activity page.</summary>
/// <param name="SystemCpuPercent">Whole-host CPU use, or null when the host cannot report it.</param>
/// <param name="ProcessCpuPercent">This shell process's share of the whole host.</param>
/// <param name="ThreadCount">Threads owned by this process, or 0 when unavailable.</param>
/// <param name="WorkingSetBytes">Current working set in bytes.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct HostLoadSample(
    double? SystemCpuPercent,
    double ProcessCpuPercent,
    int ThreadCount,
    long WorkingSetBytes)
{
    /// <summary>Formats the compact Activity header line.</summary>
    /// <returns>One line describing CPU, threads and memory.</returns>
    public string Describe()
    {
        string cpu = SystemCpuPercent is { } system
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"Host {system:0}% CPU · XGrid {ProcessCpuPercent:0}%")
            : string.Create(
                CultureInfo.InvariantCulture,
                $"XGrid {ProcessCpuPercent:0}% CPU");
        string threads = ThreadCount > 0
            ? string.Create(
                CultureInfo.InvariantCulture,
                $" · {ThreadCount} threads")
            : string.Empty;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{cpu}{threads} · {WorkingSetBytes / 1048576.0:0} MB");
    }
}

/// <summary>
/// Samples whole-host and shell-process CPU use, thread count and working set
/// for the Activity page. Sampling is cheap enough for one call per second and
/// never touches the console picture.
/// </summary>
internal sealed partial class HostLoadSampler : IDisposable
{
    private readonly Process _process;
    private long _lastTimestamp;
    private TimeSpan _lastProcessTime;
    private ulong _lastIdle;
    private ulong _lastKernel;
    private ulong _lastUser;
    private bool _hasBaseline;
    private bool _systemTimesAvailable = OperatingSystem.IsWindows();
    private bool _disposed;

    /// <summary>Creates a sampler for the current shell process.</summary>
    internal HostLoadSampler()
    {
        _process = Process.GetCurrentProcess();
    }

    /// <summary>Samples the host, or returns null until a baseline exists.</summary>
    /// <returns>The current sample, or null on the first call or a read failure.</returns>
    internal HostLoadSample? Sample()
    {
        if (_disposed)
        {
            return null;
        }

        try
        {
            long now = Stopwatch.GetTimestamp();
            TimeSpan processTime = _process.TotalProcessorTime;

            if (!_hasBaseline)
            {
                _ = ReadSystemCpuPercent();
                RememberBaseline(now, processTime);
                return null;
            }

            double wallSeconds = Stopwatch.GetElapsedTime(_lastTimestamp, now).TotalSeconds;
            if (wallSeconds <= 0.05)
            {
                return null;
            }

            double processDelta = (processTime - _lastProcessTime).TotalSeconds;
            double processPercent = Math.Clamp(
                processDelta / wallSeconds / Environment.ProcessorCount * 100.0,
                0,
                100);

            double? systemPercent = ReadSystemCpuPercent();
            int threads = ReadThreadCount();
            long workingSet = _process.WorkingSet64;

            RememberBaseline(now, processTime);
            return new HostLoadSample(systemPercent, processPercent, threads, workingSet);
        }
        catch (Exception exception) when (exception is InvalidOperationException
                                              or Win32Exception
                                              or NotSupportedException)
        {
            Log.Debug(exception, "A host load sample could not be read");
            return null;
        }
    }

    private void RememberBaseline(long timestamp, TimeSpan processTime)
    {
        _lastTimestamp = timestamp;
        _lastProcessTime = processTime;
        _hasBaseline = true;
    }

    private double? ReadSystemCpuPercent()
    {
        if (OperatingSystem.IsWindows() && _systemTimesAvailable)
        {
            try
            {
                if (GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user))
                {
                    ulong idleTicks = ToUInt64(idle);
                    ulong kernelTicks = ToUInt64(kernel);
                    ulong userTicks = ToUInt64(user);
                    double? value = ReadWindowsCpuPercent(idleTicks, kernelTicks, userTicks);
                    _lastIdle = idleTicks;
                    _lastKernel = kernelTicks;
                    _lastUser = userTicks;
                    return value;
                }
            }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
            {
                _systemTimesAvailable = false;
                Log.Debug(exception, "System CPU times are not available on this host");
            }

            return null;
        }

        if (OperatingSystem.IsLinux())
        {
            return ReadLinuxCpuPercent();
        }

        return null;
    }

    private double? ReadWindowsCpuPercent(ulong idle, ulong kernel, ulong user)
    {
        if (_lastKernel == 0 && _lastUser == 0 && _lastIdle == 0)
        {
            return null;
        }

        ulong totalDelta = kernel + user - _lastKernel - _lastUser;
        ulong idleDelta = idle - _lastIdle;
        if (totalDelta == 0 || idleDelta > totalDelta)
        {
            return null;
        }

        return Math.Clamp((totalDelta - idleDelta) * 100.0 / totalDelta, 0, 100);
    }

    private double? ReadLinuxCpuPercent()
    {
        try
        {
            string first;
            using (var reader = new StreamReader("/proc/stat"))
            {
                first = reader.ReadLine() ?? string.Empty;
            }

            string[] parts = first.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 5 || !string.Equals(parts[0], "cpu", StringComparison.Ordinal))
            {
                return null;
            }

            ulong total = 0;
            ulong idle = 0;
            // /proc/stat reports USER_HZ ticks. guest and guest_nice are
            // already included in user and nice, so only user..steal count.
            int fields = Math.Min(parts.Length, 9);
            for (int index = 1; index < fields; index++)
            {
                if (!ulong.TryParse(parts[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong value))
                {
                    break;
                }

                total += value;
                if (index is 4 or 5)
                {
                    idle += value;
                }
            }

            if (total == 0)
            {
                return null;
            }

            if (_lastUser == 0 && _lastKernel == 0 && _lastIdle == 0)
            {
                _lastKernel = total;
                _lastIdle = idle;
                return null;
            }

            ulong totalDelta = total - _lastKernel;
            ulong idleDelta = idle - _lastIdle;
            _lastKernel = total;
            _lastIdle = idle;
            if (totalDelta == 0 || idleDelta > totalDelta)
            {
                return null;
            }

            return Math.Clamp((totalDelta - idleDelta) * 100.0 / totalDelta, 0, 100);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "The Linux CPU counters could not be read");
            return null;
        }
    }

    private int ReadThreadCount()
    {
        try
        {
            ProcessThreadCollection threads = _process.Threads;
            int count = threads.Count;
            foreach (ProcessThread thread in threads)
            {
                thread.Dispose();
            }

            return count;
        }
        catch (Exception exception) when (exception is InvalidOperationException
                                              or Win32Exception
                                              or NotSupportedException)
        {
            Log.Debug(exception, "The process thread count could not be read");
            return 0;
        }
    }

    private static ulong ToUInt64(FileTime value)
    {
        return ((ulong)value.High << 32) | value.Low;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _process.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(
        out FileTime idleTime,
        out FileTime kernelTime,
        out FileTime userTime);
}
