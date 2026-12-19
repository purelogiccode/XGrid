using System;
using System.Globalization;
using System.Text;
using XGrid.Frontend.Avalonia.Services.Patches;

namespace XGrid.Frontend.Avalonia.Services.Memory;

/// <summary>Text encodings supported by string scans.</summary>
internal enum MemoryStringEncoding
{
    /// <summary>UTF-8 / ASCII text.</summary>
    Utf8,

    /// <summary>UTF-16 little-endian text.</summary>
    Utf16Le,
}

/// <summary>
/// Parses and formats the small little-endian values shown by the memory
/// workbench. Addresses and byte strings use the same syntax as patch files.
/// </summary>
internal static class MemoryValue
{
    /// <summary>Value widths offered by the scanner and watch list.</summary>
    public static readonly int[] Widths = [1, 2, 4];

    /// <summary>Largest value the scanner and watch list can hold.</summary>
    public const int MaxWidth = 4;

    /// <summary>Largest text pattern accepted by string scans, in characters.</summary>
    public const int MaxStringCharacters = 128;

    /// <summary>Largest encoded text pattern accepted by string scans, in bytes.</summary>
    public const int MaxStringBytes = 256;

    /// <summary>Returns true when a value width is one of 1, 2 or 4 bytes.</summary>
    /// <param name="width">Candidate width.</param>
    /// <returns>True when supported.</returns>
    public static bool IsSupportedWidth(int width)
    {
        return width is 1 or 2 or 4;
    }

    /// <summary>Encodes text for a string scan.</summary>
    /// <param name="text">Text entered by the user.</param>
    /// <param name="encoding">Target encoding.</param>
    /// <param name="bytes">Receives the encoded bytes.</param>
    /// <param name="error">Receives the parse or limit error.</param>
    /// <returns>True when the text is non-empty and fits the scan limit.</returns>
    public static bool TryParseString(
        string? text,
        MemoryStringEncoding encoding,
        out byte[] bytes,
        out string error)
    {
        bytes = [];
        error = string.Empty;
        if (string.IsNullOrEmpty(text))
        {
            error = "Enter text to scan for.";
            return false;
        }

        if (text.Length > MaxStringCharacters)
        {
            error = string.Create(
                CultureInfo.InvariantCulture,
                $"Text scans are limited to {MaxStringCharacters} characters.");
            return false;
        }

        bytes = encoding == MemoryStringEncoding.Utf16Le
            ? Encoding.Unicode.GetBytes(text)
            : Encoding.UTF8.GetBytes(text);
        if (bytes.Length > MaxStringBytes)
        {
            error = string.Create(
                CultureInfo.InvariantCulture,
                $"The encoded text is limited to {MaxStringBytes} bytes.");
            bytes = [];
            return false;
        }

        return true;
    }

    /// <summary>Maps a text scan kind to its string encoding.</summary>
    /// <param name="kind">Text scan kind.</param>
    /// <returns>The matching string encoding.</returns>
    public static MemoryStringEncoding EncodingForKind(MemoryScanKind kind)
    {
        return kind == MemoryScanKind.TextUtf16Le
            ? MemoryStringEncoding.Utf16Le
            : MemoryStringEncoding.Utf8;
    }

    /// <summary>Decodes candidate bytes for a string scan.</summary>
    /// <param name="bytes">Encoded bytes.</param>
    /// <param name="encoding">Source encoding.</param>
    /// <returns>The decoded text.</returns>
    public static string FormatString(ReadOnlySpan<byte> bytes, MemoryStringEncoding encoding)
    {
        return encoding == MemoryStringEncoding.Utf16Le
            ? Encoding.Unicode.GetString(bytes)
            : Encoding.UTF8.GetString(bytes);
    }

    /// <summary>Parses a guest physical address in the patch-file format.</summary>
    /// <param name="text">Address text, with or without a <c>0x</c> prefix.</param>
    /// <param name="address">Receives the address.</param>
    /// <returns>True when the text is hexadecimal and fits 32 bits.</returns>
    public static bool TryParseAddress(string? text, out uint address)
    {
        return TitlePatchStore.TryParseAddress(text, out address);
    }

    /// <summary>
    /// Parses an unsigned value as decimal or <c>0x</c> hexadecimal and encodes
    /// it little-endian at the requested width.
    /// </summary>
    /// <param name="text">Value entered by the user.</param>
    /// <param name="width">Value width in bytes: 1, 2 or 4.</param>
    /// <param name="bytes">Receives the little-endian bytes.</param>
    /// <param name="error">Receives the parse error.</param>
    /// <returns>True when the text fits the width.</returns>
    public static bool TryParseValue(
        string? text,
        int width,
        out byte[] bytes,
        out string error)
    {
        bytes = [];
        error = string.Empty;
        if (!IsSupportedWidth(width))
        {
            error = "Choose a value width of 1, 2 or 4 bytes.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Enter a value to scan for.";
            return false;
        }

        string trimmed = text.Trim();
        ulong value;
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            string hex = trimmed[2..];
            if (hex.Length is 0 or > 8
                || !uint.TryParse(
                    hex,
                    NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture,
                    out uint parsedHex))
            {
                error = "Enter a hexadecimal value such as 0x64.";
                return false;
            }

            value = parsedHex;
        }
        else
        {
            if (!uint.TryParse(
                    trimmed,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out uint parsedDecimal))
            {
                error = "Enter a decimal value or a 0x-prefixed hexadecimal value.";
                return false;
            }

            value = parsedDecimal;
        }

        ulong maximum = width switch
        {
            1 => byte.MaxValue,
            2 => ushort.MaxValue,
            _ => uint.MaxValue,
        };
        if (value > maximum)
        {
            error = string.Create(
                CultureInfo.InvariantCulture,
                $"The value does not fit in {width} byte(s).");
            return false;
        }

        bytes = new byte[width];
        for (int index = 0; index < width; index++)
        {
            bytes[index] = (byte)(value >> (index * 8));
        }

        return true;
    }

    /// <summary>Formats a value as a little-endian hexadecimal integer.</summary>
    /// <param name="bytes">Little-endian value bytes.</param>
    /// <returns>Text such as <c>0x0064</c>, or an empty string for no bytes.</returns>
    public static string FormatValue(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        if (!IsSupportedWidth(bytes.Length))
        {
            return "0x" + FormatBytes(bytes).Replace(" ", string.Empty, StringComparison.Ordinal);
        }

        uint value = 0;
        for (int index = 0; index < bytes.Length; index++)
        {
            value |= (uint)bytes[index] << (index * 8);
        }

        string format = bytes.Length switch
        {
            1 => "X2",
            2 => "X4",
            _ => "X8",
        };
        return "0x" + value.ToString(format, CultureInfo.InvariantCulture);
    }

    /// <summary>Formats bytes as spaced uppercase hexadecimal pairs.</summary>
    /// <param name="bytes">Bytes to format.</param>
    /// <returns>Text such as <c>64 00 00 00</c>, or an empty string.</returns>
    public static string FormatBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        string hex = Convert.ToHexString(bytes);
        var text = new char[hex.Length + (bytes.Length - 1)];
        int position = 0;
        for (int byteIndex = 0; byteIndex < bytes.Length; byteIndex++)
        {
            if (byteIndex > 0)
            {
                text[position++] = ' ';
            }

            text[position++] = hex[byteIndex * 2];
            text[position++] = hex[(byteIndex * 2) + 1];
        }

        return new string(text);
    }

    /// <summary>
    /// Parses a direct hex write payload using the patch-file byte syntax and
    /// enforces the 1 MiB transfer limit.
    /// </summary>
    /// <param name="text">Hex bytes, optionally separated by spaces or commas.</param>
    /// <param name="bytes">Receives the parsed bytes.</param>
    /// <param name="error">Receives the parse or size error.</param>
    /// <returns>True when the payload is valid.</returns>
    public static bool TryParseWriteBytes(
        string? text,
        out byte[] bytes,
        out string error)
    {
        bytes = [];
        error = string.Empty;
        if (!TitlePatchStore.TryParseBytes(text, out byte[] parsed))
        {
            error = "Enter hexadecimal bytes such as 64 00 00 00.";
            return false;
        }

        if (parsed.Length > MemoryAccess.MaxTransferBytes)
        {
            error = "A direct write is limited to 1 MiB.";
            return false;
        }

        bytes = parsed;
        return true;
    }
}
