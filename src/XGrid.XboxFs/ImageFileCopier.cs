using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace XGrid.XboxFs;

/// <summary>
/// Copies an image file, preserving sparse holes so a raw hard-disk
/// transaction does not allocate a second full-size file for unused sectors.
/// </summary>
internal static partial class ImageFileCopier
{
    private const uint FsctlSetSparse = 0x000900C4;
    private const uint FsctlQueryAllocatedRanges = 0x000940CF;
    private const int ErrorHandleEof = 38;
    private const int RangeBufferCount = 64;
    private const int CopyBufferBytes = 4 * 1024 * 1024;

    [StructLayout(LayoutKind.Sequential)]
    private struct AllocatedRange
    {
        public long FileOffset;
        public long Length;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(
        SafeFileHandle device,
        uint ioControlCode,
        IntPtr inputBuffer,
        int inputBufferSize,
        IntPtr outputBuffer,
        int outputBufferSize,
        out int bytesReturned,
        IntPtr overlapped);

    /// <summary>Copies a file to a new destination path.</summary>
    /// <param name="sourcePath">Existing source file.</param>
    /// <param name="destinationPath">Destination path that must not exist.</param>
    public static void Copy(string sourcePath, string destinationPath)
    {
        if (OperatingSystem.IsWindows())
        {
            if (TrySparseCopyWindows(sourcePath, destinationPath))
            {
                return;
            }

            File.Copy(sourcePath, destinationPath, overwrite: false);
            return;
        }

        if (TrySparseCopyPortable(sourcePath, destinationPath))
        {
            return;
        }

        File.Copy(sourcePath, destinationPath, overwrite: false);
    }

    private static bool TrySparseCopyPortable(string sourcePath, string destinationPath)
    {
        try
        {
            using var source = new FileStream(
                sourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite);
            using var destination = new FileStream(
                destinationPath,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None);
            long length = source.Length;
            destination.SetLength(length);
            byte[] buffer = new byte[CopyBufferBytes];
            long offset = 0;
            while (offset < length)
            {
                int count = (int)Math.Min(buffer.Length, length - offset);
                source.ReadExactly(buffer, 0, count);
                if (buffer.AsSpan(0, count).IndexOfAnyExcept((byte)0) >= 0)
                {
                    destination.Position = offset;
                    destination.Write(buffer, 0, count);
                }

                offset += count;
            }

            return true;
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or NotSupportedException)
        {
            TryDelete(destinationPath);
            return false;
        }
    }

    private static bool TrySparseCopyWindows(string sourcePath, string destinationPath)
    {
        if (!File.GetAttributes(sourcePath).HasFlag(FileAttributes.SparseFile))
        {
            return false;
        }

        try
        {
            using var source = new FileStream(
                sourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite);
            using var destination = new FileStream(
                destinationPath,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None);
            long length = source.Length;
            if (!DeviceIoControl(
                    destination.SafeFileHandle,
                    FsctlSetSparse,
                    IntPtr.Zero,
                    0,
                    IntPtr.Zero,
                    0,
                    out _,
                    IntPtr.Zero))
            {
                throw new IOException(
                    "Could not mark the hard-disk copy sparse.",
                    new Win32Exception(Marshal.GetLastWin32Error()));
            }

            destination.SetLength(length);
            int rangeSize = Marshal.SizeOf<AllocatedRange>();
            int outputSize = rangeSize * RangeBufferCount;
            IntPtr input = Marshal.AllocHGlobal(rangeSize);
            IntPtr output = Marshal.AllocHGlobal(outputSize);
            try
            {
                long searchOffset = 0;
                long remainder = length;
                byte[] buffer = new byte[CopyBufferBytes];
                while (remainder > 0)
                {
                    Marshal.StructureToPtr(
                        new AllocatedRange { FileOffset = searchOffset, Length = remainder },
                        input,
                        fDeleteOld: false);
                    if (!DeviceIoControl(
                            source.SafeFileHandle,
                            FsctlQueryAllocatedRanges,
                            input,
                            rangeSize,
                            output,
                            outputSize,
                            out int returned,
                            IntPtr.Zero))
                    {
                        if (Marshal.GetLastWin32Error() == ErrorHandleEof)
                        {
                            break;
                        }

                        throw new IOException(
                            "Could not query the allocated ranges of the hard-disk image.",
                            new Win32Exception(Marshal.GetLastWin32Error()));
                    }

                    int count = returned / rangeSize;
                    if (count <= 0)
                    {
                        break;
                    }

                    long lastEnd = searchOffset;
                    for (int index = 0; index < count; index++)
                    {
                        AllocatedRange range = Marshal.PtrToStructure<AllocatedRange>(
                            output + (index * rangeSize));
                        if (range.Length <= 0)
                        {
                            continue;
                        }

                        CopyRange(source, destination, range.FileOffset, range.Length, buffer);
                        lastEnd = range.FileOffset + range.Length;
                    }

                    if (lastEnd <= searchOffset)
                    {
                        break;
                    }

                    remainder = length - lastEnd;
                    searchOffset = lastEnd;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(input);
                Marshal.FreeHGlobal(output);
            }

            return true;
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or Win32Exception)
        {
            TryDelete(destinationPath);
            return false;
        }
    }

    private static void CopyRange(
        FileStream source,
        FileStream destination,
        long offset,
        long length,
        byte[] buffer)
    {
        source.Position = offset;
        destination.Position = offset;
        long remaining = length;
        while (remaining > 0)
        {
            int count = (int)Math.Min(remaining, buffer.Length);
            source.ReadExactly(buffer, 0, count);
            destination.Write(buffer, 0, count);
            remaining -= count;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // The caller falls back to File.Copy and reports its own error.
        }
    }
}
