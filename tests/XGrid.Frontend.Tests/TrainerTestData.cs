using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace XGrid.Frontend.Tests;

/// <summary>Builds synthetic .etm and .xbtf trainer files for shell tests.</summary>
internal static class TrainerTestData
{
    internal const uint DefaultTitleId = 0x4D530004u;

    internal static byte[] BuildEtm(
        uint titleId = DefaultTitleId,
        string name = "Test Trainer",
        IReadOnlyList<string>? labels = null,
        IReadOnlyList<uint>? buildTimes = null)
    {
        const int size = 0x100;
        byte[] data = new byte[size];
        Array.Fill(data, (byte)0x90);
        BuildHeader(data, titleId, name, labels ?? ["Infinite Health", "Max Ammo"], buildTimes);
        return data;
    }

    internal static byte[] BuildXbtf(
        uint titleId = DefaultTitleId,
        string name = "Test Trainer",
        IReadOnlyList<string>? labels = null,
        IReadOnlyList<uint>? buildTimes = null)
    {
        const int dataSize = 0x100;
        byte[] data = new byte[dataSize];
        Array.Fill(data, (byte)0x90);
        BuildHeader(data, titleId, name, labels ?? ["Infinite Health", "Max Ammo"], buildTimes);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x16, 4), 0xE0);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x1A, 4), 0xC0);

        byte[] key = Encoding.ASCII.GetBytes("ABCDEF-G");
        byte[] scroller = Encoding.ASCII.GetBytes("Test scroller");
        int prefix = 4 + key.Length + 1 + scroller.Length + 1;
        byte[] clear = new byte[prefix + dataSize];
        clear[0] = 0x5A;
        clear[1] = 0x12;
        clear[2] = 0x34;
        clear[3] = 0x56;
        key.CopyTo(clear, 4);
        scroller.CopyTo(clear, 4 + key.Length + 1);
        data.CopyTo(clear, prefix);

        byte[] encrypted = new byte[clear.Length];
        clear.CopyTo(encrypted, 0);
        uint sub = 0;
        for (int index = 4; index < encrypted.Length; index++)
        {
            uint left = (uint)(encrypted.Length - index);
            encrypted[index] = (byte)((clear[index] + (byte)sub) ^ clear[0]);
            sub += 3 + left;
        }

        byte seed = (byte)(encrypted[0x27] + encrypted[0x2F] + encrypted[0x37]);
        uint first = BinaryPrimitives.ReadUInt32LittleEndian(clear) ^ (seed * 0xFFFFFFu);
        BinaryPrimitives.WriteUInt32LittleEndian(encrypted.AsSpan(0, 4), first);
        return encrypted;
    }

    private static void BuildHeader(
        byte[] data,
        uint titleId,
        string name,
        IReadOnlyList<string> labels,
        IReadOnlyList<uint>? buildTimes)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x0A, 4), 0x40);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x0E, 4), 0x50);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x12, 4), 0x30);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x16, 4), 0xC0);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x1A, 4), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x30, 4), titleId);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x34, 4), 0x11111111u);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x38, 4), 0);

        List<string> texts = [name, "Credits", .. labels];
        int textOffset = 0x68;
        for (int index = 0; index < 5; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                data.AsSpan(0x50 + (index * 4), 4),
                index < texts.Count ? (uint)textOffset : 0u);
            if (index < texts.Count)
            {
                byte[] bytes = Encoding.ASCII.GetBytes(texts[index]);
                int max = 0xE0 - textOffset - 1;
                int length = Math.Min(bytes.Length, max);
                bytes.AsSpan(0, length).CopyTo(data.AsSpan(textOffset, length));
                data[textOffset + length] = 0;
                textOffset += length + 1;
                textOffset = (textOffset + 3) & ~3;
            }
        }

        data[0x40] = 1;
        data[0x41] = 0;
        if (buildTimes is { Count: > 0 })
        {
            ReadOnlySpan<byte> movEdi = [0xBF, 0x14, 0x01, 0x01, 0x00, 0x81, 0x3F];
            movEdi.CopyTo(data.AsSpan(0xC0));
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0xC7, 4), buildTimes[0]);
            data[0xCB] = 0xC3;
        }
        else
        {
            data[0xC0] = 0x90;
            data[0xC1] = 0x90;
            data[0xC2] = 0xC3;
        }
    }

    internal static string WriteEtm(string directory, string fileName, uint titleId = DefaultTitleId)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, fileName);
        File.WriteAllBytes(path, BuildEtm(titleId));
        return path;
    }
}
