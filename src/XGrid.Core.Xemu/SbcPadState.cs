using System;
using System.Runtime.InteropServices;

namespace XGrid.Core.Xemu;

/// <summary>
/// A Steel Battalion controller report state. The 26-byte XID report exposes
/// 39 buttons, two byte-sized aiming axes, three signed 16-bit levers, three
/// 16-bit pedals, a tuner and a gear; this struct is also packed into the
/// seven standard XGDI input words for its port so the existing recorder and
/// replay path keeps every field.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct SbcPadState : IEquatable<SbcPadState>
{
    /// <summary>Flag bit reporting that the right stick is driving the aiming lever.</summary>
    public const byte PadAimFlag = 0x01;

    /// <summary>Number of 32-bit words used in the XGDI input record.</summary>
    public const int WordCount = 7;

    /// <summary>Gets or sets the 39-button bitmask (bit 0 is the main weapon).</summary>
    public ulong Buttons { get; set; }

    /// <summary>Gets or sets the aiming lever X axis, 0 to 255 (128 centered).</summary>
    public byte AimX { get; set; }

    /// <summary>Gets or sets the aiming lever Y axis, 0 to 255 (128 centered).</summary>
    public byte AimY { get; set; }

    /// <summary>Gets or sets the rotation lever, -32767 to 32767.</summary>
    public short Rotation { get; set; }

    /// <summary>Gets or sets the sight-change stick X axis, -32767 to 32767.</summary>
    public short SightX { get; set; }

    /// <summary>Gets or sets the sight-change stick Y axis, -32767 to 32767.</summary>
    public short SightY { get; set; }

    /// <summary>Gets or sets the left (slide) pedal, 0 to 65535.</summary>
    public ushort LeftPedal { get; set; }

    /// <summary>Gets or sets the middle (brake) pedal, 0 to 65535.</summary>
    public ushort MiddlePedal { get; set; }

    /// <summary>Gets or sets the right (accelerator) pedal, 0 to 65535.</summary>
    public ushort RightPedal { get; set; }

    /// <summary>Gets or sets the tuner dial, 0 to 15.</summary>
    public byte Tuner { get; set; }

    /// <summary>Gets or sets the gear lever (-2 reverse, -1 neutral, 1 to 5 gears).</summary>
    public sbyte Gear { get; set; }

    /// <summary>Gets or sets the internal flags (see <see cref="PadAimFlag"/>).</summary>
    public byte Flags { get; set; }

    /// <summary>Gets the neutral state: centered aiming, neutral gear and no buttons.</summary>
    public static SbcPadState Neutral => new()
    {
        AimX = 128,
        AimY = 128,
        Gear = -1,
    };

    /// <summary>Writes the seven XGDI words for this state.</summary>
    /// <param name="words">Destination of at least <see cref="WordCount"/> words.</param>
    public readonly void WriteWords(Span<uint> words)
    {
        if (words.Length < WordCount)
        {
            throw new ArgumentException($"Expected {WordCount} input words.", nameof(words));
        }

        words[0] = (uint)Buttons;
        words[1] = (uint)((Buttons >> 32) & 0xffu)
                   | ((uint)AimX << 8)
                   | ((uint)AimY << 16)
                   | ((uint)(Tuner & 0x0f) << 24);
        words[2] = (ushort)Rotation | ((uint)(ushort)SightX << 16);
        words[3] = (ushort)SightY
                   | ((uint)(byte)Gear << 16)
                   | ((uint)Flags << 24);
        words[4] = LeftPedal | ((uint)MiddlePedal << 16);
        words[5] = RightPedal;
        words[6] = 0;
    }

    /// <summary>Reads the seven XGDI words back into a state.</summary>
    /// <param name="words">Source words.</param>
    /// <returns>The decoded state.</returns>
    public static SbcPadState ReadWords(ReadOnlySpan<uint> words)
    {
        if (words.Length < WordCount)
        {
            throw new ArgumentException($"Expected {WordCount} input words.", nameof(words));
        }

        return new SbcPadState
        {
            Buttons = words[0] | ((ulong)(words[1] & 0xffu) << 32),
            AimX = (byte)(words[1] >> 8),
            AimY = (byte)(words[1] >> 16),
            Tuner = (byte)((words[1] >> 24) & 0x0fu),
            Rotation = (short)(words[2] & 0xffffu),
            SightX = (short)(words[2] >> 16),
            SightY = (short)(words[3] & 0xffffu),
            Gear = (sbyte)((words[3] >> 16) & 0xffu),
            Flags = (byte)(words[3] >> 24),
            LeftPedal = (ushort)(words[4] & 0xffffu),
            MiddlePedal = (ushort)(words[4] >> 16),
            RightPedal = (ushort)(words[5] & 0xffffu),
        };
    }

    /// <inheritdoc />
    public readonly bool Equals(SbcPadState other)
    {
        return Buttons == other.Buttons
               && AimX == other.AimX
               && AimY == other.AimY
               && Rotation == other.Rotation
               && SightX == other.SightX
               && SightY == other.SightY
               && LeftPedal == other.LeftPedal
               && MiddlePedal == other.MiddlePedal
               && RightPedal == other.RightPedal
               && Tuner == other.Tuner
               && Gear == other.Gear
               && Flags == other.Flags;
    }

    /// <inheritdoc />
    public override readonly bool Equals(object? obj)
    {
        return obj is SbcPadState other && Equals(other);
    }

    /// <inheritdoc />
    public override readonly int GetHashCode()
    {
        return HashCode.Combine(
            Buttons,
            AimX,
            AimY,
            Rotation,
            SightX,
            SightY,
            LeftPedal,
            (MiddlePedal, RightPedal, Tuner, Gear, Flags));
    }

    /// <summary>Compares two states for equality.</summary>
    public static bool operator ==(SbcPadState left, SbcPadState right)
    {
        return left.Equals(right);
    }

    /// <summary>Compares two states for inequality.</summary>
    public static bool operator !=(SbcPadState left, SbcPadState right)
    {
        return !left.Equals(right);
    }
}
