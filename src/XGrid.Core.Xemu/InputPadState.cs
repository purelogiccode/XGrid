using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace XGrid.Core.Xemu;

/// <summary>Xbox controller button bits stored in a pad record.</summary>
public static class InputPadButtons
{
    /// <summary>The A button.</summary>
    public const uint A = 1u << 0;

    /// <summary>The B button.</summary>
    public const uint B = 1u << 1;

    /// <summary>The X button.</summary>
    public const uint X = 1u << 2;

    /// <summary>The Y button.</summary>
    public const uint Y = 1u << 3;

    /// <summary>D-pad left.</summary>
    public const uint DPadLeft = 1u << 4;

    /// <summary>D-pad up.</summary>
    public const uint DPadUp = 1u << 5;

    /// <summary>D-pad right.</summary>
    public const uint DPadRight = 1u << 6;

    /// <summary>D-pad down.</summary>
    public const uint DPadDown = 1u << 7;

    /// <summary>Back button.</summary>
    public const uint Back = 1u << 8;

    /// <summary>Start button.</summary>
    public const uint Start = 1u << 9;

    /// <summary>White button.</summary>
    public const uint White = 1u << 10;

    /// <summary>Black button.</summary>
    public const uint Black = 1u << 11;

    /// <summary>Left stick click.</summary>
    public const uint LeftStick = 1u << 12;

    /// <summary>Right stick click.</summary>
    public const uint RightStick = 1u << 13;

    /// <summary>Guide button.</summary>
    public const uint Guide = 1u << 14;

    private static readonly (uint Mask, string Name)[] ButtonNames =
    [
        (A, "A"),
        (B, "B"),
        (X, "X"),
        (Y, "Y"),
        (DPadLeft, "Left"),
        (DPadUp, "Up"),
        (DPadRight, "Right"),
        (DPadDown, "Down"),
        (Back, "Back"),
        (Start, "Start"),
        (White, "White"),
        (Black, "Black"),
        (LeftStick, "L3"),
        (RightStick, "R3"),
        (Guide, "Guide"),
    ];

    /// <summary>Returns the pressed button names for a mask.</summary>
    /// <param name="buttons">XID-style button mask.</param>
    /// <returns>A comma-separated list, or an empty string when neutral.</returns>
    public static string Describe(uint buttons)
    {
        if (buttons == 0)
        {
            return string.Empty;
        }

        var names = new List<string>();
        foreach ((uint mask, string name) in ButtonNames)
        {
            if ((buttons & mask) != 0)
            {
                names.Add(name);
            }
        }

        return string.Join(", ", names);
    }

    /// <summary>Returns the short symbolic flags for a mask.</summary>
    /// <param name="buttons">XID-style button mask.</param>
    /// <returns>Fifteen characters, one per button.</returns>
    public static string FormatFlags(uint buttons)
    {
        ReadOnlySpan<char> names = "ABXYLURDKSWB34G";
        Span<char> flags = stackalloc char[names.Length];
        for (int index = 0; index < names.Length; index++)
        {
            flags[index] = (buttons & (1u << index)) != 0 ? names[index] : '-';
        }

        return new string(flags);
    }
}

/// <summary>
/// One pad's complete input state: digital buttons, four stick axes and two
/// triggers, in the layout shared by the XGDI record and <c>.xgin</c> files.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct InputPadState : IEquatable<InputPadState>
{
    /// <summary>Creates a pad state.</summary>
    /// <param name="buttons">XID-style button mask.</param>
    /// <param name="leftX">Left stick X, -32768 to 32767.</param>
    /// <param name="leftY">Left stick Y, -32768 to 32767.</param>
    /// <param name="rightX">Right stick X, -32768 to 32767.</param>
    /// <param name="rightY">Right stick Y, -32768 to 32767.</param>
    /// <param name="leftTrigger">Left trigger, 0 to 32767.</param>
    /// <param name="rightTrigger">Right trigger, 0 to 32767.</param>
    public InputPadState(
        uint buttons,
        int leftX,
        int leftY,
        int rightX,
        int rightY,
        int leftTrigger,
        int rightTrigger)
    {
        Buttons = buttons;
        LeftX = leftX;
        LeftY = leftY;
        RightX = rightX;
        RightY = rightY;
        LeftTrigger = leftTrigger;
        RightTrigger = rightTrigger;
    }

    /// <summary>Gets the neutral pad state.</summary>
    public static InputPadState Neutral => default;

    /// <summary>Gets the XID-style button mask.</summary>
    public uint Buttons { get; }

    /// <summary>Gets the left stick X axis.</summary>
    public int LeftX { get; }

    /// <summary>Gets the left stick Y axis.</summary>
    public int LeftY { get; }

    /// <summary>Gets the right stick X axis.</summary>
    public int RightX { get; }

    /// <summary>Gets the right stick Y axis.</summary>
    public int RightY { get; }

    /// <summary>Gets the left trigger value.</summary>
    public int LeftTrigger { get; }

    /// <summary>Gets the right trigger value.</summary>
    public int RightTrigger { get; }

    /// <summary>Gets a value indicating whether any input is active.</summary>
    public bool IsActive => !IsNeutral;

    /// <summary>Gets a value indicating whether every field is zero.</summary>
    public bool IsNeutral =>
        Buttons == 0
        && LeftX == 0
        && LeftY == 0
        && RightX == 0
        && RightY == 0
        && LeftTrigger == 0
        && RightTrigger == 0;

    /// <summary>Reads one 32-byte pad record from a sample.</summary>
    /// <param name="source">At least 32 bytes of little-endian pad data.</param>
    /// <returns>The decoded pad state.</returns>
    public static InputPadState Read(ReadOnlySpan<byte> source)
    {
        if (source.Length < 32)
        {
            throw new ArgumentException("A pad record needs 32 bytes.", nameof(source));
        }

        return new InputPadState(
            BinaryPrimitives.ReadUInt32LittleEndian(source),
            BinaryPrimitives.ReadInt32LittleEndian(source[4..]),
            BinaryPrimitives.ReadInt32LittleEndian(source[8..]),
            BinaryPrimitives.ReadInt32LittleEndian(source[12..]),
            BinaryPrimitives.ReadInt32LittleEndian(source[16..]),
            BinaryPrimitives.ReadInt32LittleEndian(source[20..]),
            BinaryPrimitives.ReadInt32LittleEndian(source[24..]));
    }

    /// <summary>Writes this pad state as one 32-byte pad record.</summary>
    /// <param name="destination">At least 32 bytes of destination storage.</param>
    public void Write(Span<byte> destination)
    {
        if (destination.Length < 32)
        {
            throw new ArgumentException("A pad record needs 32 bytes.", nameof(destination));
        }

        BinaryPrimitives.WriteUInt32LittleEndian(destination, Buttons);
        BinaryPrimitives.WriteInt32LittleEndian(destination[4..], LeftX);
        BinaryPrimitives.WriteInt32LittleEndian(destination[8..], LeftY);
        BinaryPrimitives.WriteInt32LittleEndian(destination[12..], RightX);
        BinaryPrimitives.WriteInt32LittleEndian(destination[16..], RightY);
        BinaryPrimitives.WriteInt32LittleEndian(destination[20..], LeftTrigger);
        BinaryPrimitives.WriteInt32LittleEndian(destination[24..], RightTrigger);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[28..], 0u);
    }

    /// <inheritdoc />
    public bool Equals(InputPadState other)
    {
        return Buttons == other.Buttons
               && LeftX == other.LeftX
               && LeftY == other.LeftY
               && RightX == other.RightX
               && RightY == other.RightY
               && LeftTrigger == other.LeftTrigger
               && RightTrigger == other.RightTrigger;
    }

    /// <inheritdoc />
    public override bool Equals(object? obj)
    {
        return obj is InputPadState other && Equals(other);
    }

    /// <inheritdoc />
    public override int GetHashCode()
    {
        return HashCode.Combine(
            Buttons,
            LeftX,
            LeftY,
            RightX,
            RightY,
            LeftTrigger,
            RightTrigger);
    }

    /// <summary>Compares two pad states.</summary>
    /// <param name="left">First state.</param>
    /// <param name="right">Second state.</param>
    /// <returns>True when every field is equal.</returns>
    public static bool operator ==(InputPadState left, InputPadState right)
    {
        return left.Equals(right);
    }

    /// <summary>Compares two pad states.</summary>
    /// <param name="left">First state.</param>
    /// <param name="right">Second state.</param>
    /// <returns>True when any field differs.</returns>
    public static bool operator !=(InputPadState left, InputPadState right)
    {
        return !left.Equals(right);
    }
}
