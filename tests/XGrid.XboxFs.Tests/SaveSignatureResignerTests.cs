using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using Xunit;

namespace XGrid.XboxFs.Tests;

public sealed class SaveSignatureResignerTests
{
    private static readonly byte[] SourceTitleKey = Enumerable(0x11, 16);
    private static readonly byte[] SourceHdKey = Enumerable(0x21, 16);
    private static readonly byte[] DestinationTitleKey = Enumerable(0x31, 16);
    private static readonly byte[] DestinationHdKey = Enumerable(0x41, 16);
    private static readonly byte[] SourceMac = [0x00, 0x50, 0xF2, 0xC5, 0x81, 0x30];

    [Fact]
    public void ResignsEaHeaderAndBlockSignatures()
    {
        const uint n = 20764;
        byte[] data = new byte[n];
        "20CM"u8.CopyTo(data);
        WriteU32(data, 4, n);
        WriteU32(data, 8, 192);
        WriteU32(data, 12, 20496);
        for (uint i = 76; i < n; i++)
        {
            data[i] = (byte)((i * 7) + 3);
        }

        PutSig(data, 0x10, SourceTitleKey, 76, 268);
        PutSig(data, 0x24, SourceTitleKey, 268, n);
        PutSig(data, 56, SourceTitleKey, 0, 56);

        SaveSigningOutcome outcome = Run([new SaveSigningFile("PLAYER1", data)], 0x45410049);

        Assert.Equal(3, outcome.Resigned);
        Assert.True(VerifySig(data, 0x10, DestinationTitleKey, 76, 268));
        Assert.True(VerifySig(data, 0x24, DestinationTitleKey, 268, n));
        Assert.True(VerifySig(data, 56, DestinationTitleKey, 0, 56));
    }

    [Fact]
    public void ResignsNestedHeaderAndWholeFileSignatures()
    {
        const uint n = 4096;
        byte[] data = new byte[n];
        for (uint i = 0; i < n; i++)
        {
            data[i] = (byte)((i * 13) + 1);
        }

        PutSig(data, 12, SourceTitleKey, 0, 12);
        PutSig(data, n - 20, SourceTitleKey, 0, n - 20);

        SaveSigningOutcome outcome = Run([new SaveSigningFile("save", data)], 0x4D530004);

        Assert.Equal(2, outcome.Resigned);
        Assert.True(VerifySig(data, 12, DestinationTitleKey, 0, 12));
        Assert.True(VerifySig(data, n - 20, DestinationTitleKey, 0, n - 20));
    }

    [Fact]
    public void ResignsPowerOfTwoBlockChains()
    {
        const uint n = 17941;
        byte[] data = new byte[n];
        for (uint i = 0; i < n; i++)
        {
            data[i] = (byte)((i * 7) + 3);
        }

        for (uint a = 0; a < n; a += 8192)
        {
            uint e = n - a > 8192 ? a + 8192 : n;
            PutSig(data, e - 20, SourceTitleKey, a, e - 20);
        }

        SaveSigningOutcome outcome = Run([new SaveSigningFile("save", data)], 0x4D530004);

        Assert.Equal(3, outcome.Resigned);
        for (uint a = 0; a < n; a += 8192)
        {
            uint e = n - a > 8192 ? a + 8192 : n;
            Assert.True(VerifySig(data, e - 20, DestinationTitleKey, a, e - 20));
        }
    }

    [Fact]
    public void ResignsHeaderChains()
    {
        const uint n = 98304;
        const uint blockSize = 8192;
        byte[] data = new byte[n];
        for (uint i = 0; i < n; i++)
        {
            data[i] = (byte)((i * 11) + 1);
        }

        WriteU32(data, 0, 20);
        WriteU32(data, 4, blockSize);
        WriteU32(data, 8, 1);
        PutSig(data, 12, SourceTitleKey, 0, 12);
        for (uint a = 32; a < n; a += blockSize + 20)
        {
            uint e = n - a > blockSize + 20 ? a + blockSize : n - 20;
            PutSig(data, e, SourceTitleKey, a, e);
        }

        SaveSigningOutcome outcome = Run([new SaveSigningFile("save", data)], 0x4D530004);

        Assert.True(VerifySig(data, 12, DestinationTitleKey, 0, 12));
        for (uint a = 32; a < n; a += blockSize + 20)
        {
            uint e = n - a > blockSize + 20 ? a + blockSize : n - 20;
            Assert.True(VerifySig(data, e, DestinationTitleKey, a, e));
        }

        Assert.True(outcome.Resigned >= 2);
    }

    [Fact]
    public void ResignsWideAndDeepSignatureLayouts()
    {
        const uint n = 195;
        byte[] nightfire = new byte[n];
        for (uint i = 0; i < n; i++)
        {
            nightfire[i] = (byte)((i * 29) + 7);
        }

        "KXS\x17"u8.CopyTo(nightfire);
        WriteU32(nightfire, 4, n);
        PutSig(nightfire, 9, SourceTitleKey, 29, n);
        SaveSigningOutcome nightfireOutcome = Run([new SaveSigningFile("save", nightfire)], 0x4D530004);
        Assert.Equal(1, nightfireOutcome.Resigned);
        Assert.True(VerifySig(nightfire, 9, DestinationTitleKey, 29, n));

        const uint nascarLength = 9709;
        byte[] nascar = new byte[nascarLength];
        for (uint i = 0; i < 6000; i++)
        {
            nascar[i] = (byte)((i * 23) + 5);
        }

        PutSig(nascar, 13, SourceTitleKey, 33, nascarLength - 20);
        PutSig(nascar, nascarLength - 20, SourceTitleKey, 13, nascarLength - 20);
        SaveSigningOutcome nascarOutcome = Run([new SaveSigningFile("save", nascar)], 0x4D530004);
        Assert.True(
            nascarOutcome.Resigned == 2,
            $"NASCAR resigned={nascarOutcome.Resigned} unsigned={nascarOutcome.UnsignedFiles}");
        Assert.True(VerifySig(nascar, 13, DestinationTitleKey, 33, nascarLength - 20));
        Assert.True(VerifySig(nascar, nascarLength - 20, DestinationTitleKey, 13, nascarLength - 20));

        byte[] spy = new byte[4128];
        for (uint i = 0; i < 1000; i++)
        {
            spy[i] = (byte)((i * 31) + 17);
        }

        WriteU32(spy, 0, 4096);
        PutSig(spy, 4, SourceTitleKey, 24, 24 + 4096);
        SaveSigningOutcome spyOutcome = Run([new SaveSigningFile("save", spy)], 0x4D530004);
        Assert.Equal(1, spyOutcome.Resigned);
        Assert.True(VerifySig(spy, 4, DestinationTitleKey, 24, 24 + 4096));
    }

    [Fact]
    public void ResignsZeroedPlaceSignatures()
    {
        const uint n = 98304;
        byte[] toniHawk = new byte[n];
        for (uint i = 20; i < n; i++)
        {
            toniHawk[i] = i < 45928 ? (byte)((i * 5) + 9) : (byte)0x69;
        }

        byte[] signed = (byte[])toniHawk.Clone();
        SignZeroedInPlace(signed, SourceTitleKey, 0);
        SaveSigningOutcome outcome = Run([new SaveSigningFile("save", signed)], 0x41560049);
        Assert.Equal(1, outcome.Resigned);
        Assert.True(VerifyZeroed(signed, DestinationTitleKey, 0));

        const uint buffyLength = 131748;
        byte[] buffy = new byte[buffyLength];
        byte[] head = [0x13, 0, 1, 0, 0x40, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0];
        head.CopyTo(buffy, 0);
        for (uint i = 36; i < 9000; i++)
        {
            buffy[i] = (byte)((i * 11) + 7);
        }

        SignZeroedInPlace(buffy, SourceTitleKey, 16);
        SaveSigningOutcome buffyOutcome = Run([new SaveSigningFile("buffy 1.ses", buffy)], 0x45410012);
        Assert.Equal(1, buffyOutcome.Resigned);
        Assert.True(VerifyZeroed(buffy, DestinationTitleKey, 16));
    }

    [Fact]
    public void ResignsErfSidecarSignatures()
    {
        const uint n = 0xA0 + (3 * 16) + (3 * 8) + 5000;
        const uint resources = 0xA0 + (3 * 16);
        const uint content = resources + (3 * 8);
        byte[] saveGame = new byte[n];
        "MOD V1.0"u8.CopyTo(saveGame);
        WriteU32(saveGame, 0x10, 3);
        WriteU32(saveGame, 0x14, 0xA0);
        WriteU32(saveGame, 0x18, 0xA0);
        WriteU32(saveGame, 0x1C, resources);
        for (uint i = 0xA0; i < n; i++)
        {
            saveGame[i] = (byte)((i * 3) + 17);
        }

        byte[] length = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(length, n);
        byte[] headerSig = Hmac(SourceTitleKey, saveGame.AsSpan(0, 0xA0), length);
        byte[] headerVarSig = Hmac(SourceTitleKey, saveGame.AsSpan(0xA0, (int)(content - 0xA0)));
        byte[] dataSig = Hmac(SourceTitleKey, saveGame.AsSpan((int)content));
        byte[] info = Encoding.ASCII.GetBytes("savenfo of slot 3, a GFF of the area, the time played and the party");
        byte[] infoSig = Hmac(SourceTitleKey, info);

        var files = new List<SaveSigningFile>
        {
            new("SAVEGAME.sav", saveGame),
            new("SAVE_HEADER.sig", headerSig),
            new("SAVE_HEADERVAR.sig", headerVarSig),
            new("SAVE_DATA.sig", dataSig),
            new("savenfo.res", info),
            new("SAVE_INFO.sig", infoSig),
        };

        SaveSigningOutcome outcome = Run(files, 0x4C410003);

        Assert.Equal(0, outcome.UnsignedFiles);
        byte[] expectedHeader = HmacWithLength(
            XboxHmacKey.FromKey(DestinationTitleKey),
            saveGame.AsSpan(0, 0xA0),
            n);
        Assert.Equal(expectedHeader, files[1].Data);
        Assert.Equal(Hmac(DestinationTitleKey, saveGame.AsSpan(0xA0, (int)(content - 0xA0))), files[2].Data);
        Assert.Equal(Hmac(DestinationTitleKey, saveGame.AsSpan((int)content)), files[3].Data);
        Assert.Equal(Hmac(DestinationTitleKey, info), files[5].Data);
        Assert.Equal(saveGame, files[0].Data);
    }

    [Fact]
    public void ResignsConsoleLockedAndGenericSidecarSignatures()
    {
        byte[] lockedData = new byte[512];
        for (int i = 0; i < lockedData.Length; i++)
        {
            lockedData[i] = (byte)((i * 3) + 1);
        }

        byte[] roaming = Hmac(SourceTitleKey, lockedData.AsSpan(0, lockedData.Length - 20));
        byte[] locked = Hmac(SourceHdKey, roaming);
        locked.CopyTo(lockedData, lockedData.Length - 20);
        SaveSigningOutcome lockedOutcome = Run([new SaveSigningFile("save.dat", lockedData)], 0x4D530004);
        Assert.Equal(1, lockedOutcome.Resigned);
        byte[] expectedRoaming = Hmac(DestinationTitleKey, lockedData.AsSpan(0, lockedData.Length - 20));
        byte[] expectedLocked = Hmac(DestinationHdKey, expectedRoaming);
        Assert.Equal(expectedLocked, lockedData.AsSpan(lockedData.Length - 20, 20).ToArray());

        byte[] sidecarData = new byte[128];
        for (int i = 0; i < sidecarData.Length; i++)
        {
            sidecarData[i] = (byte)((i * 5) + 7);
        }

        byte[] fullRoaming = Hmac(SourceTitleKey, sidecarData);
        byte[] signatureFile = Hmac(SourceHdKey, fullRoaming);
        var files = new List<SaveSigningFile>
        {
            new("save.dat", sidecarData),
            new("save.dat.sig", signatureFile),
        };

        SaveSigningOutcome sidecarOutcome = Run(files, 0x4D530004);
        Assert.Equal(1, sidecarOutcome.Resigned);
        byte[] expectedFull = Hmac(DestinationTitleKey, sidecarData);
        Assert.Equal(Hmac(DestinationHdKey, expectedFull), files[1].Data);
    }

    [Fact]
    public void ResignsContentMetaForDestinationHdKey()
    {
        byte[] data = new byte[0x40];
        for (int i = 0x14; i < data.Length; i++)
        {
            data[i] = (byte)(i + 1);
        }

        WriteU32(data, 0x18, 0x40);
        WriteU32(data, 0x24, 0x4D530053);

        byte[] titleId = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(titleId, 0x4D530053);
        byte[] contentKey = Hmac(SourceHdKey, titleId);
        Hmac(contentKey, data.AsSpan(0x14, 0x2C)).CopyTo(data, 0);

        SaveSigningOutcome outcome = Run([new SaveSigningFile("ContentMeta.xbx", data)], 0x4D530053);

        Assert.Equal(1, outcome.ContentMetaResigned);
        byte[] expectedKey = Hmac(DestinationHdKey, titleId);
        Assert.Equal(Hmac(expectedKey, data.AsSpan(0x14, 0x2C)), data.AsSpan(0, 20).ToArray());
    }

    [Fact]
    public void ReencryptsMacBoundSaveForDestinationConsole()
    {
        const uint n = 24 + 4096;
        const uint seed = 0x1D2C3B4A;
        byte[] data = new byte[n];
        byte[] plain = new byte[n - 24];
        for (int i = 1; i < plain.Length - 23; i++)
        {
            plain[i] = i % 97 < 40 ? (byte)0 : (byte)((i * 11) + 5);
        }

        "Lightning Offering Guy\0"u8.CopyTo(plain.AsSpan(plain.Length - 23));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20, 4), seed);
        plain.CopyTo(data, 24);
        byte[] body = data.AsSpan(24).ToArray();
        SaveMacCrypto.EncryptForTesting(body, seed, SourceMac);
        body.CopyTo(data, 24);
        byte[] roaming = Hmac(SourceTitleKey, data.AsSpan(20));
        Hmac(SourceHdKey, roaming).CopyTo(data, 0);

        byte[] destinationMac = [0x00, 0x50, 0xF2, 0x12, 0xC2, 0xEB];
        SaveSigningOutcome outcome = Run([new SaveSigningFile("ups.dat", data)], 0x54430006);

        Assert.Equal(1, outcome.ReencryptedFiles);
        Assert.Equal(1, outcome.Resigned);
        byte[] expectedBody = (byte[])plain.Clone();
        SaveMacCrypto.EncryptForTesting(expectedBody, seed, destinationMac);
        Assert.Equal(expectedBody, data.AsSpan(24).ToArray());
        byte[] expectedRoaming = Hmac(DestinationTitleKey, data.AsSpan(20));
        Assert.Equal(Hmac(DestinationHdKey, expectedRoaming), data.AsSpan(0, 20).ToArray());
    }

    [Fact]
    public void LeavesFilesWithoutMatchingSignatureUnchanged()
    {
        byte[] data = [.. Enumerable(0x77, 64)];
        byte[] copy = (byte[])data.Clone();
        SaveSigningOutcome outcome = Run([new SaveSigningFile("save.dat", data)], 0x4D530004);
        Assert.Equal(1, outcome.UnsignedFiles);
        Assert.Equal(0, outcome.Resigned);
        Assert.Equal(copy, data);
    }

    private static SaveSigningOutcome Run(IReadOnlyList<SaveSigningFile> files, uint titleId)
    {
        return SaveSignatureResigner.ResignDirectory(
            files,
            titleId,
            XboxHmacKey.FromKey(SourceTitleKey),
            XboxHmacKey.FromKey(DestinationTitleKey),
            XboxHmacKey.FromKey(SourceHdKey),
            XboxHmacKey.FromKey(DestinationHdKey),
            recryptMacBoundSave: true,
            SourceMac,
            [0x00, 0x50, 0xF2, 0x12, 0xC2, 0xEB]);
    }

    private static byte[] Enumerable(byte start, int count)
    {
        byte[] bytes = new byte[count];
        for (int i = 0; i < count; i++)
        {
            bytes[i] = (byte)(start + i);
        }

        return bytes;
    }

    private static void WriteU32(byte[] data, uint offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)offset, 4), value);
    }

    private static byte[] Hmac(byte[] key, ReadOnlySpan<byte> data)
    {
        return XboxHmacKey.FromKey(key).Compute(data);
    }

    private static byte[] Hmac(byte[] key, ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        return XboxHmacKey.FromKey(key).Compute(first, second);
    }

    private static byte[] HmacWithLength(XboxHmacKey key, ReadOnlySpan<byte> data, uint length)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, length);
        return key.Compute(data, bytes);
    }

    private static void PutSig(byte[] data, uint offset, byte[] key, uint start, uint end)
    {
        byte[] sig = Hmac(key, data.AsSpan((int)start, (int)(end - start)));
        sig.CopyTo(data, (int)offset);
    }

    private static bool VerifySig(byte[] data, uint offset, byte[] key, uint start, uint end)
    {
        byte[] sig = Hmac(key, data.AsSpan((int)start, (int)(end - start)));
        return data.AsSpan((int)offset, 20).SequenceEqual(sig);
    }

    private static void SignZeroedInPlace(byte[] data, byte[] key, int offset)
    {
        Array.Clear(data, offset, 20);
        byte[] sig = Hmac(key, data);
        sig.CopyTo(data, offset);
    }

    private static bool VerifyZeroed(byte[] data, byte[] key, int offset)
    {
        byte[] copy = (byte[])data.Clone();
        Array.Clear(copy, offset, 20);
        byte[] expected = Hmac(key, copy);
        return data.AsSpan(offset, 20).SequenceEqual(expected);
    }
}
