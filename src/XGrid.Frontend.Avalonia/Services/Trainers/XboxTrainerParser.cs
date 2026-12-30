using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace XGrid.Frontend.Avalonia.Services.Trainers;

/// <summary>
/// Parses Xbox scene <c>.etm</c> and <c>.xbtf</c> trainer files: their option
/// list, title ids, entry point, and the XBE build timestamp checks found in
/// the trainer's x86 code.
/// </summary>
internal static class XboxTrainerParser
{
    private const int MinimumHeaderBytes = 0x1E;

    /// <summary>Loads and parses one trainer file.</summary>
    /// <param name="path">Trainer file path.</param>
    /// <param name="trainer">Receives the parsed trainer.</param>
    /// <param name="problem">Receives a readable error, or an empty string.</param>
    /// <returns>True when the file is a valid trainer.</returns>
    internal static bool TryLoad(string path, out XboxTrainer? trainer, out string problem)
    {
        trainer = null;
        problem = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            problem = "The trainer file path is empty.";
            return false;
        }

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                problem = "The trainer file does not exist.";
                return false;
            }

            if ((info.Attributes & FileAttributes.ReparsePoint) != FileAttributes.None)
            {
                problem = "The trainer file is a reparse point.";
                return false;
            }

            if (info.Length < 0x40 || info.Length > XboxTrainer.MaxFileBytes)
            {
                problem = "The trainer file is empty, too small or larger than 1 MiB.";
                return false;
            }

            byte[] bytes = File.ReadAllBytes(path);
            string extension = info.Extension;
            bool xbtf = string.Equals(extension, ".xbtf", StringComparison.OrdinalIgnoreCase);
            if (!xbtf && !string.Equals(extension, ".etm", StringComparison.OrdinalIgnoreCase))
            {
                problem = "Only .etm and .xbtf trainer files are supported.";
                return false;
            }

            return TryParse(bytes, xbtf, out trainer, out problem);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException
                                              or ArgumentException)
        {
            problem = "The trainer file could not be read: " + exception.Message;
            return false;
        }
    }

    /// <summary>Parses one trainer file's bytes.</summary>
    /// <param name="file">Complete file bytes.</param>
    /// <param name="xbtf">Whether the file is scrambled .xbtf form.</param>
    /// <param name="trainer">Receives the parsed trainer.</param>
    /// <param name="problem">Receives a readable error, or an empty string.</param>
    /// <returns>True when the bytes are a valid trainer.</returns>
    internal static bool TryParse(
        ReadOnlySpan<byte> file,
        bool xbtf,
        out XboxTrainer? trainer,
        out string problem)
    {
        trainer = null;
        problem = string.Empty;
        if (file.Length < 0x40 || file.Length > XboxTrainer.MaxFileBytes)
        {
            problem = "The trainer file is empty, too small or larger than 1 MiB.";
            return false;
        }

        byte[] raw = file.ToArray();
        if (xbtf)
        {
            Unscramble(raw);
        }

        int dataStart = 0;
        if (xbtf)
        {
            int keyEnd = Array.IndexOf(raw, (byte)0, 4);
            if (keyEnd < 0)
            {
                problem = "The .xbtf key text is not terminated.";
                return false;
            }

            int keyLength = keyEnd - 4;
            if (keyLength < 7 || raw[4 + 6] != (byte)'-' || keyEnd + 1 >= raw.Length)
            {
                problem = "The .xbtf key text is damaged.";
                return false;
            }

            int textStart = keyEnd + 1;
            int textEnd = Array.IndexOf(raw, (byte)0, textStart);
            if (textEnd < 0 || textEnd + 1 + MinimumHeaderBytes > raw.Length)
            {
                problem = "The .xbtf header is truncated.";
                return false;
            }

            dataStart = textEnd + 1;
        }

        int size = raw.Length - dataStart;
        if (size < MinimumHeaderBytes)
        {
            problem = "The trainer header is truncated.";
            return false;
        }

        uint optionsOffset = ReadUInt32(raw, dataStart + 0x0A);
        uint textsOffset = ReadUInt32(raw, dataStart + 0x0E);
        uint idsOffset = ReadUInt32(raw, dataStart + 0x12);
        if (textsOffset > (uint)size
            || optionsOffset >= textsOffset
            || optionsOffset >= (uint)size
            || idsOffset > (uint)(size - 12))
        {
            problem = "The trainer header offsets are invalid.";
            return false;
        }

        uint[] titleIds =
        [
            ReadUInt32(raw, dataStart + (int)idsOffset),
            ReadUInt32(raw, dataStart + (int)idsOffset + 4),
            ReadUInt32(raw, dataStart + (int)idsOffset + 8),
        ];

        string name = string.Empty;
        var labels = new List<string>(XboxTrainer.MaxOptions);
        uint maxTexts = textsOffset - optionsOffset + 2;
        for (uint index = 0; index < maxTexts && textsOffset + (index * 4) + 4 <= (uint)size; index++)
        {
            uint textOffset = ReadUInt32(raw, dataStart + (int)textsOffset + (int)(index * 4));
            if (textOffset == 0)
            {
                break;
            }

            if (textOffset >= (uint)size)
            {
                problem = "The trainer text table points past the file.";
                return false;
            }

            string text = ReadText(raw, dataStart + (int)textOffset);
            if (index == 0)
            {
                name = text;
            }
            else if (index >= 2 && labels.Count < XboxTrainer.MaxOptions)
            {
                labels.Add(text);
            }
        }

        uint entryFrom16 = ReadUInt32(raw, dataStart + 0x16);
        uint entryFrom1A = ReadUInt32(raw, dataStart + 0x1A);
        uint entryOffset = xbtf && entryFrom1A != 0 ? entryFrom1A : entryFrom16;
        if (entryOffset >= (uint)size)
        {
            problem = "The trainer entry point is outside the file.";
            return false;
        }

        ScanBuildChecks(raw.AsSpan(dataStart), out bool checksBuild, out List<uint> buildTimes);
        trainer = new XboxTrainer
        {
            Name = name.Length > 0 ? name : "Unnamed trainer",
            Labels = labels,
            TitleIds = titleIds,
            IsXbtf = xbtf,
            EntryOffset = (int)entryOffset,
            ChecksBuild = checksBuild,
            BuildTimes = buildTimes,
        };
        return true;
    }

    private static uint ReadUInt32(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
    }

    private static uint ReadUInt32At(ReadOnlySpan<byte> data, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
    }

    private static string ReadText(byte[] raw, int offset)
    {
        int maximum = Math.Min(raw.Length - offset, 87);
        int length = 0;
        while (length < maximum && raw[offset + length] != 0)
        {
            length++;
        }

        var builder = new StringBuilder(length);
        for (int index = 0; index < length; index++)
        {
            byte value = raw[offset + index];
            if (value < 0x20 || value == 0x7F)
            {
                builder.Append(' ');
            }
            else
            {
                builder.Append((char)value);
            }
        }

        return builder.ToString().Trim();
    }

    private static void Unscramble(byte[] bytes)
    {
        byte seed = (byte)(bytes[0x27] + bytes[0x2F] + bytes[0x37]);
        uint first = BinaryPrimitives.ReadUInt32LittleEndian(bytes) ^ (seed * 0xFFFFFFu);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, first);
        byte key = bytes[0];
        uint subtract = 0;
        for (int index = 4, left = bytes.Length - 4; left > 0; index++, left--)
        {
            bytes[index] ^= key;
            bytes[index] = (byte)(bytes[index] - (byte)subtract);
            subtract += (uint)(3 + left);
        }
    }

    private static void ScanBuildChecks(
        ReadOnlySpan<byte> code,
        out bool checksBuild,
        out List<uint> buildTimes)
    {
        checksBuild = false;
        buildTimes = [];
        var seen = new HashSet<uint>();
        for (int index = 0; index < code.Length; index++)
        {
            byte first = code[index];
            if (first == 0x81
                && index + 10 <= code.Length
                && code[index + 1] == 0x3D
                && code[index + 2] == 0x14
                && code[index + 3] == 0x01
                && code[index + 4] == 0x01
                && code[index + 5] == 0x00)
            {
                checksBuild = true;
                AddBuildTime(ReadUInt32At(code, index + 6), seen, buildTimes);
                index += 9;
                continue;
            }

            if (first == 0xBF
                && index + 10 <= code.Length
                && code[index + 1] == 0x14
                && code[index + 2] == 0x01
                && code[index + 3] == 0x01
                && code[index + 4] == 0x00)
            {
                if (code[index + 5] == 0x81
                    && code[index + 6] == 0x3F
                    && index + 11 <= code.Length)
                {
                    checksBuild = true;
                    AddBuildTime(ReadUInt32At(code, index + 7), seen, buildTimes);
                }
                else if (code[index + 5] == 0x81
                         && code[index + 6] == 0xFF
                         && index + 11 <= code.Length)
                {
                    checksBuild = true;
                    AddBuildTime(ReadUInt32At(code, index + 7), seen, buildTimes);
                }

                continue;
            }

            if (first == 0xA1
                && index + 9 <= code.Length
                && code[index + 1] == 0x14
                && code[index + 2] == 0x01
                && code[index + 3] == 0x01
                && code[index + 4] == 0x00)
            {
                checksBuild = true;
                FindRegisterCompare(code, index + 5, 0x3D, ref seen, buildTimes);
                continue;
            }

            if (first == 0x8B
                && index + 11 <= code.Length
                && code[index + 1] is >= 0x05 and <= 0x3D
                && (code[index + 1] & 0x07) == 0x05
                && code[index + 2] == 0x14
                && code[index + 3] == 0x01
                && code[index + 4] == 0x01
                && code[index + 5] == 0x00)
            {
                byte register = (byte)((code[index + 1] >> 3) & 0x07);
                byte modRm = (byte)(0xF8 | register);
                checksBuild = true;
                FindRegisterCompare(code, index + 6, modRm, ref seen, buildTimes);
            }
        }
    }

    private static void FindRegisterCompare(
        ReadOnlySpan<byte> code,
        int start,
        byte modRm,
        ref HashSet<uint> seen,
        List<uint> times)
    {
        int end = Math.Min(code.Length, start + 48);
        for (int index = start; index + 6 <= end; index++)
        {
            if ((modRm == 0x3D && code[index] == 0x3D)
                || (modRm != 0x3D && code[index] == 0x81 && code[index + 1] == modRm))
            {
                int immediate = modRm == 0x3D ? index + 1 : index + 2;
                if (immediate + 4 <= code.Length)
                {
                    AddBuildTime(ReadUInt32At(code, immediate), seen, times);
                }

                return;
            }
        }
    }

    private static void AddBuildTime(uint value, HashSet<uint> seen, List<uint> times)
    {
        if (value < 0x39000000u || value >= 0x48000000u || !seen.Add(value))
        {
            return;
        }

        times.Add(value);
    }

    /// <summary>Formats a build timestamp for diagnostics and tooltips.</summary>
    /// <param name="timestamp">XBE header timestamp.</param>
    /// <returns>An eight-digit hexadecimal timestamp text.</returns>
    internal static string FormatTimestamp(uint timestamp)
    {
        return "0x" + timestamp.ToString("X8", CultureInfo.InvariantCulture);
    }
}
