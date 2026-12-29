using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using Xunit;

namespace XGrid.XboxFs.Tests;

public sealed class XboxKeysTests
{
    [Fact]
    public void Sha1AndHmacMatchKnownVectors()
    {
        XboxSha1State sha = XboxSha1State.Create();
        sha.Update("abc"u8);
        Assert.Equal(
            "A9993E364706816ABA3E25717850C26C9CD0D89D",
            Convert.ToHexString(sha.Finish()));

        byte[] key = new byte[20];
        Array.Fill(key, (byte)0x0b);
        XboxHmacKey hmac = XboxHmacKey.FromKey(key);
        Assert.Equal(
            "B617318655057264E28BC0B6FB378C8EF146BE00",
            Convert.ToHexString(hmac.Compute("Hi There"u8)));
    }

    [Fact]
    public void RetailCertificateRawKeyMatchesPublishedMidstates()
    {
        XboxHmacKey legacy = XboxHmacKey.FromMidstates(
            [0x432B4992u, 0x3BAB3F8Du, 0x45A301C7u, 0x256B055Bu, 0xAB7BAF97u],
            [0xF380693Eu, 0x98ED4F6Eu, 0x739B79F9u, 0x4A5FFC10u, 0xC443D3B3u]);
        byte[] data = "xbox certificate key"u8.ToArray();
        Assert.Equal(legacy.Compute(data), XboxKnownKeys.RetailCertificate.Compute(data));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void EepromDecryptsAllKnownKeyVersions(int keyIndex)
    {
        byte[] hdKey = [.. Enumerable.Range(1, 16).Select(value => (byte)value)];
        byte[] mac = [0x00, 0x50, 0xF2, 0x12, 0x34, 0x56];
        byte[] image = CreateEepromWithKey(keyIndex, hdKey, mac);

        XboxEepromData parsed = XboxEeprom.Read(image);

        Assert.Equal(hdKey, parsed.HdKey);
        Assert.Equal(mac, parsed.MacAddress);
    }

    [Fact]
    public void EepromRejectsATamperedOrTruncatedImage()
    {
        byte[] image = XboxEeprom.Create(
            [.. Enumerable.Range(1, 16).Select(value => (byte)value)],
            [0x00, 0x50, 0xF2, 0x12, 0x34, 0x56]);
        Assert.True(XboxEeprom.TryRead(image, out _, out _));
        image[0] ^= 0x01;
        Assert.False(XboxEeprom.TryRead(image, out _, out _));
        Assert.False(XboxEeprom.TryRead(image.AsSpan(0, XboxEeprom.MinimumSize - 1), out _, out _));
    }

    [Fact]
    public void BiosKeyExtractionReportsBadInputs()
    {
        Assert.False(XboxBiosKeys.TryExtractCertificateKey(
            new byte[256],
            new byte[0x40000],
            out _,
            out string reason));
        Assert.Contains("512", reason, StringComparison.Ordinal);

        Assert.False(XboxBiosKeys.TryExtractCertificateKey(
            new byte[512],
            new byte[0x40000],
            out _,
            out reason));
        Assert.Contains("MCPX 1.0", reason, StringComparison.Ordinal);

        Assert.False(XboxBiosKeys.TryExtractCertificateKey("", "", out _, out reason));
        Assert.Contains("boot ROM", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void XemuConfigurationParsesSysFilesStrings()
    {
        string directory = Path.Combine(Path.GetTempPath(), "xgrid-xemu-toml-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string configPath = Path.Combine(directory, "xemu.toml");
            File.WriteAllText(
                configPath,
                """
                [sys.files]
                hdd_path = 'disks/xbox.qcow2'
                eeprom_path = "disks/my eeprom.bin"
                bootrom_path = 'fw/mcpx.bin'
                flashrom_path = "fw/bios.bin"
                [other]
                hdd_path = 'ignored'
                """);

            XemuConfiguration config = XemuConfiguration.Read(configPath);

            Assert.Equal(configPath, config.ConfigPath);
            Assert.Equal(Path.Combine(directory, "disks", "xbox.qcow2"), config.HddPath);
            Assert.Equal(Path.Combine(directory, "disks", "my eeprom.bin"), config.EepromPath);
            Assert.Equal(Path.Combine(directory, "fw", "mcpx.bin"), config.BootRomPath);
            Assert.Equal(Path.Combine(directory, "fw", "bios.bin"), config.FlashRomPath);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static byte[] CreateEepromWithKey(int keyIndex, byte[] hdKey, byte[] mac)
    {
        byte[] image = new byte[256];
        Span<byte> plain = image.AsSpan(0x14, 0x1C);
        for (int i = 0; i < 8; i++)
        {
            plain[i] = (byte)(0x20 + i);
        }

        hdKey.CopyTo(plain[8..]);
        BinaryPrimitives.WriteUInt32LittleEndian(plain[24..], 1);
        XboxHmacKey key = XboxKnownKeys.EepromKeys[keyIndex];
        key.Compute(plain).CopyTo(image, 0);
        byte[] seed = key.Compute(image.AsSpan(0, 20));
        XboxRc4.Transform(seed, plain);
        mac.CopyTo(image, 0x40);
        return image;
    }
}
