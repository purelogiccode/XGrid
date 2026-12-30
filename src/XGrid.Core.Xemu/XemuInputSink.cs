using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;

namespace XGrid.Core.Xemu;

/// <summary>
/// Publishes the shell's pad states to the core and reads the core's rumble
/// output. The core reads one record per Xbox port from a Windows named section
/// or a POSIX shared-memory file when it is started with
/// <c>XGRID_INPUT_SHM</c>, which is the only input path that works while the
/// shell owns presentation (no SDL window).
/// </summary>
/// <remarks>
/// Layout is defined in <c>core/xgrid-core/input/xgrid-input.h</c>: a 16-byte
/// header (magic, version, pad count and the core's speed multiplier) followed
/// by four 56-byte pad records. Each record has a 40-byte shell-to-core input
/// part (button mask, four stick axes, two triggers, a sequence word and the
/// shell's monotonic publish time in nanoseconds) and a 16-byte core-to-shell
/// rumble tail (left/right strength, sequence and two reserved words). A Steel
/// Battalion port packs its state into the same seven input words via
/// <see cref="SbcPadState.WriteWords"/>, so recording and replay preserve it
/// unchanged. After the pads is a 16-byte core-to-shell mouse record
/// (cumulative relative X/Y, button mask and a sequence word), followed by the
/// shell-to-core mouse capture request flag. The total section is 272 bytes.
/// </remarks>
public sealed class XemuInputSink : IDisposable
{
    /// <summary>The number of pads the shell publishes, one per Xbox port.</summary>
    public const int PadCount = 4;

    private const uint Magic = 0x49444758; // 'XGDI'
    private const uint Version = 5;
    private const uint HeaderSize = 16;
    private const uint InputSize = 40;
    private const uint OutputSize = 16;
    private const uint PadStride = InputSize + OutputSize;
    private const uint SequenceOffset = 28;
    private const uint PublishOffset = 32;
    private const uint MouseOffset = HeaderSize + (PadStride * PadCount);
    private const uint MouseSize = 16;
    private const uint MouseCaptureOffset = MouseOffset + MouseSize;
    private const uint Size = MouseCaptureOffset + 16;

    private readonly string _name;
    private readonly uint[] _sequence = new uint[PadCount];
    private MemoryMappedFile? _mapping;
    private MemoryMappedViewAccessor? _view;
    private bool _disposed;
    private int _lastMouseX;
    private int _lastMouseY;

    /// <summary>
    /// Gets a value indicating whether the host shared-section input path is
    /// available on this platform: a named section on Windows or a shared
    /// memory file on Linux and macOS.
    /// </summary>
    public static bool IsSupported =>
        OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    /// <summary>Creates a writer for a named section.</summary>
    /// <param name="name">Section name the core was started with.</param>
    public XemuInputSink(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _name = name;
    }

    /// <summary>Creates a section name for one launch.</summary>
    /// <returns>
    /// A session-local Windows section name, or a shared-memory file path on
    /// Linux and macOS, that the core and shell agree on.
    /// </returns>
    public static string CreateName()
    {
        string name = "XGridInput-" + Guid.NewGuid().ToString("N");
        if (OperatingSystem.IsWindows())
        {
            return "Local\\" + name;
        }

        string? runtimeDirectory = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        string directory = !string.IsNullOrWhiteSpace(runtimeDirectory) && Directory.Exists(runtimeDirectory)
            ? runtimeDirectory
            : Path.GetTempPath();
        return Path.Combine(directory, name + ".shm");
    }

    /// <summary>Publishes one pad state.</summary>
    /// <param name="pad">Xbox port index, 0 to <see cref="PadCount"/> - 1.</param>
    /// <param name="buttons">xemu's XID button mask (see the core header).</param>
    /// <param name="lx">Left stick X, -32768..32767.</param>
    /// <param name="ly">Left stick Y, -32768..32767.</param>
    /// <param name="rx">Right stick X, -32768..32767.</param>
    /// <param name="ry">Right stick Y, -32768..32767.</param>
    /// <param name="lt">Left trigger, 0..32767.</param>
    /// <param name="rt">Right trigger, 0..32767.</param>
    public void Write(int pad, uint buttons, int lx, int ly, int rx, int ry, int lt, int rt)
    {
        Span<uint> words = stackalloc uint[7];
        words[0] = buttons;
        words[1] = (uint)lx;
        words[2] = (uint)ly;
        words[3] = (uint)rx;
        words[4] = (uint)ry;
        words[5] = (uint)lt;
        words[6] = (uint)rt;
        WriteWords(pad, words);
    }

    /// <summary>Publishes one port's Steel Battalion state.</summary>
    /// <param name="pad">Xbox port index, 0 to <see cref="PadCount"/> - 1.</param>
    /// <param name="state">Steel Battalion controller state.</param>
    public void WriteSbc(int pad, SbcPadState state)
    {
        Span<uint> words = stackalloc uint[SbcPadState.WordCount];
        state.WriteWords(words);
        WriteWords(pad, words);
    }

    private void WriteWords(int pad, ReadOnlySpan<uint> words)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(pad);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pad, PadCount);

        if (!EnsureOpen())
        {
            return;
        }

        MemoryMappedViewAccessor view = _view!;
        uint offset = HeaderSize + ((uint)pad * PadStride);

        // Seqlock: odd while the record is being written, even when stable.
        // The core retries when it sees an odd or changed sequence.
        _sequence[pad]++;
        view.Write(offset + SequenceOffset, _sequence[pad]);
        view.Write(0, Magic);
        view.Write(4, Version);
        view.Write(8, (uint)PadCount);
        for (int index = 0; index < words.Length && index < 7; index++)
        {
            view.Write(offset + ((uint)index * 4), words[index]);
        }

        view.Write(offset + PublishOffset, HostMonotonicNanoseconds());
        _sequence[pad]++;
        view.Write(offset + SequenceOffset, _sequence[pad]);
        // The section is pagefile-backed and shared with the core, so the
        // writes are already coherent; FlushViewOfFile would only add latency.
    }

    /// <summary>
    /// Converts the host monotonic clock to nanoseconds using the same clock
    /// the cores read: QueryPerformanceCounter on Windows and CLOCK_MONOTONIC
    /// on POSIX hosts.
    /// </summary>
    private static ulong HostMonotonicNanoseconds()
    {
        long ticks = Stopwatch.GetTimestamp();
        long frequency = Stopwatch.Frequency;
        if (ticks <= 0 || frequency <= 0)
        {
            return 0;
        }

        ulong whole = (ulong)(ticks / frequency);
        ulong remainder = (ulong)(ticks % frequency);
        return (whole * 1_000_000_000UL)
               + ((remainder * 1_000_000_000UL) / (ulong)frequency);
    }

    /// <summary>Publishes a neutral state for every pad.</summary>
    public void WriteNeutral()
    {
        for (int pad = 0; pad < PadCount; pad++)
        {
            Write(pad, 0, 0, 0, 0, 0, 0, 0);
        }
    }

    /// <summary>
    /// Tells the core whether a click in its game window should capture the
    /// mouse for the shell's mouse stick or mouse button bindings.
    /// </summary>
    /// <param name="requested">True to allow click-to-capture and relative motion.</param>
    public void SetMouseCaptureRequested(bool requested)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!EnsureOpen())
        {
            return;
        }

        _view!.Write(MouseCaptureOffset, requested ? 1u : 0u);
    }

    /// <summary>Reads the core's relative mouse motion and button state.</summary>
    /// <returns>
    /// Motion accumulated since the previous read, the held button mask, or a
    /// zero report while the core has not published mouse state.
    /// </returns>
    public MouseReport ReadMouse()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!EnsureOpen() || _view!.ReadUInt32(0) != Magic || _view.ReadUInt32(4) != Version)
        {
            return default;
        }

        for (int attempt = 0; attempt < 4; attempt++)
        {
            uint before = _view.ReadUInt32(MouseOffset + 12);
            if ((before & 1u) != 0)
            {
                continue;
            }

            int totalX = _view.ReadInt32(MouseOffset);
            int totalY = _view.ReadInt32(MouseOffset + 4);
            uint buttons = _view.ReadUInt32(MouseOffset + 8);
            Thread.MemoryBarrier();
            uint after = _view.ReadUInt32(MouseOffset + 12);
            if (before == after)
            {
                int deltaX = unchecked(totalX - _lastMouseX);
                int deltaY = unchecked(totalY - _lastMouseY);
                _lastMouseX = totalX;
                _lastMouseY = totalY;
                return new MouseReport(deltaX, deltaY, buttons);
            }
        }

        return default;
    }

    /// <summary>Reads the core's current speed multiplier (1 is real time).</summary>
    /// <returns>The multiplier published by the core, or 1 when unavailable.</returns>
    public int ReadSpeed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!EnsureOpen())
        {
            return 1;
        }

        uint speed = _view!.ReadUInt32(12);
        return speed is >= 1 and <= 8 ? (int)speed : 1;
    }

    /// <summary>Reads one pad's rumble output.</summary>
    /// <param name="pad">Xbox port index, 0 to <see cref="PadCount"/> - 1.</param>
    /// <returns>
    /// The latest strengths and sequence, or the default value when the core
    /// has not published an update or the section layout does not match.
    /// </returns>
    public RumbleReport ReadRumble(int pad)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(pad);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pad, PadCount);

        if (!EnsureOpen() || _view!.ReadUInt32(4) != Version)
        {
            return default;
        }

        uint offset = HeaderSize + ((uint)pad * PadStride) + InputSize;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            uint before = _view.ReadUInt32(offset + 4);
            if ((before & 1u) != 0)
            {
                continue;
            }

            ushort left = _view.ReadUInt16(offset);
            ushort right = _view.ReadUInt16(offset + 2);
            Thread.MemoryBarrier();
            uint after = _view.ReadUInt32(offset + 4);
            if (before == after)
            {
                return new RumbleReport(left, right, after);
            }
        }

        return default;
    }

    /// <summary>Releases the section.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _view?.Dispose();
        _view = null;
        _mapping?.Dispose();
        _mapping = null;
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.Delete(_name);
            }
            catch (IOException)
            {
                // The core may still hold the file open on a stalled exit;
                // the runtime directory cleans it up later.
            }
            catch (UnauthorizedAccessException)
            {
                // Same as above: the mapping is already closed, so a leftover
                // file is harmless.
            }
        }
    }

    private bool EnsureOpen()
    {
        if (!IsSupported)
        {
            return false;
        }

        if (_view is not null)
        {
            return true;
        }

        if (OperatingSystem.IsWindows())
        {
            _mapping = MemoryMappedFile.CreateNew(_name, Size);
        }
        else
        {
            _mapping = MemoryMappedFile.CreateFromFile(
                _name,
                FileMode.OpenOrCreate,
                mapName: null,
                capacity: Size,
                MemoryMappedFileAccess.ReadWrite);
        }

        _view = _mapping.CreateViewAccessor(0, Size, MemoryMappedFileAccess.ReadWrite);
        return true;
    }

    /// <summary>One pad's rumble output from the core.</summary>
    /// <param name="Left">Left motor strength, 0..65535.</param>
    /// <param name="Right">Right motor strength, 0..65535.</param>
    /// <param name="Sequence">Core update counter; changes when the values may have changed.</param>
    [StructLayout(LayoutKind.Sequential)]
    public readonly record struct RumbleReport(ushort Left, ushort Right, uint Sequence);

    /// <summary>Relative mouse motion and buttons from the core.</summary>
    /// <param name="DeltaX">Horizontal pixels moved since the previous read.</param>
    /// <param name="DeltaY">Vertical pixels moved, screen down positive.</param>
    /// <param name="Buttons">Held button mask (bit 0 left, 1 middle, 2 right, 3 X1, 4 X2).</param>
    [StructLayout(LayoutKind.Sequential)]
    public readonly record struct MouseReport(int DeltaX, int DeltaY, uint Buttons);
}
