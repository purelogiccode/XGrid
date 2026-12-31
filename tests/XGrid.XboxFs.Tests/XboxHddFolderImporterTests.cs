using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace XGrid.XboxFs.Tests;

public sealed class XboxHddFolderImporterTests : IDisposable
{
    private const uint TitleId = 0x4D530053u;
    private static readonly byte[] SignatureKey =
        [0x51, 0x52, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5A, 0x5B, 0x5C, 0x5D, 0x5E, 0x5F, 0x50];
    private static readonly byte[] LegacyHdKey =
    [
        (byte)'0', (byte)'0', (byte)'0', (byte)'0', (byte)'0', (byte)'0',
        (byte)'0', (byte)'0', (byte)'0', (byte)'1', 0x00, 0x50, 0xF2, 0x00,
        0x00, 0x01,
    ];

    private readonly string _directory;

    public XboxHddFolderImporterTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "xgrid-hdd-folder-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temporary folder must not fail a test run.
        }
    }

    [Fact]
    public void ImportSavesFromFolder_PlansMacAndResignsForFreshFolder()
    {
        byte[] sourceHdKey = Enumerable.Range(1, 16).Select(index => (byte)index).ToArray();
        byte[] sourceMac = [0x00, 0x50, 0xF2, 0xC5, 0x81, 0x30];
        string source = Path.Combine(_directory, "fresh-saves");
        Directory.CreateDirectory(Path.Combine(source, "UDATA", "4d530053", "000000000001"));
        Directory.CreateDirectory(Path.Combine(source, "TDATA", "4d530053"));
        File.WriteAllBytes(
            Path.Combine(source, "eeprom.bin"),
            XboxEeprom.Create(sourceHdKey, sourceMac));
        XboxHmacKey sourceTitleKey = XboxSaveImporter.DeriveTitleKey(
            XboxKnownKeys.RetailCertificate,
            SignatureKey);
        byte[] save = SignedSave(sourceTitleKey, XboxHmacKey.FromKey(sourceHdKey));
        File.WriteAllBytes(
            Path.Combine(source, "UDATA", "4d530053", "000000000001", "save.dat"),
            save);
        File.WriteAllBytes(
            Path.Combine(source, "UDATA", "4d530053", "TitleMeta.xbx"),
            Encoding.ASCII.GetBytes("TitleName=Test Game"));
        File.WriteAllBytes(
            Path.Combine(source, "TDATA", "4d530053", "ContentMeta.xbx"),
            SignedContentMeta(0x1111_2222_3333_4444UL, sourceHdKey));

        string hdd = Path.Combine(_directory, "fresh-hdd");
        XboxSaveImportResult result = XboxHddFolderImporter.ImportSavesFromFolder(
            source,
            hdd,
            new XboxHddFolderImportOptions
            {
                TitleKeys = BuildCatalog(TitleId),
                Limits = new XboxHddLimits(16 * 1024 * 1024, 128 * 1024 * 1024, 1024),
            });

        Assert.Equal(3, result.FilesImported);
        Assert.Equal(1, result.TitlesImported);
        Assert.Equal(1, result.SignaturesResigned);
        Assert.Equal(1, result.ContentMetaResigned);
        Assert.Equal(0, result.UnsignedFiles);
        Assert.Equal(0, result.MissingTitleKeys);
        Assert.Equal(0, result.ReencryptedFiles);

        string partition = Path.Combine(hdd, "Partition1");
        byte[] writtenSave = File.ReadAllBytes(
            Path.Combine(partition, "UDATA", "4d530053", "000000000001", "save.dat"));
        XboxHmacKey destinationTitleKey = XboxSaveImporter.DeriveTitleKey(
            XboxKnownKeys.RetailCertificate,
            SignatureKey);
        XboxHmacKey legacyHd = XboxHmacKey.FromKey(LegacyHdKey);
        Assert.True(VerifySave(writtenSave, destinationTitleKey, legacyHd));
        Assert.Equal(
            "TitleName=Test Game",
            Encoding.ASCII.GetString(File.ReadAllBytes(
                Path.Combine(partition, "UDATA", "4d530053", "TitleMeta.xbx"))));
        Assert.True(VerifyContentMeta(
            File.ReadAllBytes(Path.Combine(partition, "TDATA", "4d530053", "ContentMeta.xbx")),
            legacyHd));

        string macPath = Path.Combine(hdd, "eeprom.mac");
        Assert.True(File.Exists(macPath));
        string macText = File.ReadAllText(macPath);
        Assert.Equal(13, macText.Length);
        Assert.EndsWith("\n", macText, StringComparison.Ordinal);
        Assert.StartsWith("0050F2", macText, StringComparison.Ordinal);
        byte[] plannedMac = Convert.FromHexString(macText.Trim());
        Assert.Equal(0, plannedMac[0] & 1);
        Assert.Empty(Directory.EnumerateDirectories(hdd, ".xgrid-import-*", SearchOption.TopDirectoryOnly));

        string notePath = Path.Combine(hdd, "imported", "4d530053.txt");
        Assert.True(File.Exists(notePath));
        string note = File.ReadAllText(notePath);
        Assert.Contains("console " + Convert.ToHexString(sourceHdKey).ToLowerInvariant(), note, StringComparison.Ordinal);
        Assert.DoesNotContain("title ", note, StringComparison.Ordinal);

        File.WriteAllBytes(
            Path.Combine(source, "UDATA", "4d530053", "000000000001", "save.dat"),
            SignedSave(sourceTitleKey, XboxHmacKey.FromKey(sourceHdKey), salt: 9));
        XboxSaveImportResult overwrite = XboxHddFolderImporter.ImportSavesFromFolder(
            source,
            hdd,
            new XboxHddFolderImportOptions
            {
                OverwriteExisting = true,
                TitleKeys = BuildCatalog(TitleId),
            });
        Assert.Equal(3, overwrite.FilesImported);
        Assert.Equal(1, overwrite.SignaturesResigned);
        Assert.Equal(macText, File.ReadAllText(macPath));
        string noteAfter = File.ReadAllText(notePath);
        Assert.Equal(1, noteAfter.Split("console ").Length - 1);
    }

    [Fact]
    public void ImportSavesFromFolder_ReencryptsMacBoundSaveForPlannedMac()
    {
        const uint titleId = 0x54430006u;
        const uint seed = 0x1D2C3B4A;
        byte[] sourceHdKey = Enumerable.Range(0x21, 16).Select(index => (byte)index).ToArray();
        byte[] sourceMac = [0x00, 0x50, 0xF2, 0xC5, 0x81, 0x30];
        const int bodyLength = 4096;
        byte[] plain = new byte[bodyLength];
        for (int i = 1; i < plain.Length - 23; i++)
        {
            plain[i] = i % 97 < 40 ? (byte)0 : (byte)((i * 11) + 5);
        }

        "Lightning Offering Guy\0"u8.CopyTo(plain.AsSpan(plain.Length - 23));
        byte[] save = new byte[24 + bodyLength];
        BinaryPrimitives.WriteUInt32LittleEndian(save.AsSpan(20, 4), seed);
        plain.CopyTo(save, 24);
        byte[] encrypted = save.AsSpan(24).ToArray();
        SaveMacCrypto.EncryptForTesting(encrypted, seed, sourceMac);
        encrypted.CopyTo(save, 24);
        XboxHmacKey sourceTitleKey = XboxSaveImporter.DeriveTitleKey(
            XboxKnownKeys.RetailCertificate,
            SignatureKey);
        byte[] roaming = sourceTitleKey.Compute(save.AsSpan(20));
        XboxHmacKey.FromKey(sourceHdKey).Compute(roaming).CopyTo(save, 0);

        string source = Path.Combine(_directory, "mac-saves");
        Directory.CreateDirectory(Path.Combine(source, "UDATA", "54430006", "0001"));
        File.WriteAllBytes(Path.Combine(source, "eeprom.bin"), XboxEeprom.Create(sourceHdKey, sourceMac));
        File.WriteAllBytes(Path.Combine(source, "UDATA", "54430006", "0001", "ups.dat"), save);

        string hdd = Path.Combine(_directory, "mac-hdd");
        XboxSaveImportResult result = XboxHddFolderImporter.ImportSavesFromFolder(
            source,
            hdd,
            new XboxHddFolderImportOptions
            {
                TitleKeys = BuildCatalog(titleId),
            });

        Assert.Equal(1, result.FilesImported);
        Assert.Equal(1, result.ReencryptedFiles);
        Assert.Equal(1, result.SignaturesResigned);
        byte[] plannedMacBytes = Convert.FromHexString(
            File.ReadAllText(Path.Combine(hdd, "eeprom.mac")).Trim());
        byte[] expectedBody = (byte[])plain.Clone();
        SaveMacCrypto.EncryptForTesting(expectedBody, seed, plannedMacBytes);
        byte[] written = File.ReadAllBytes(
            Path.Combine(hdd, "Partition1", "UDATA", "54430006", "0001", "ups.dat"));
        Assert.Equal(expectedBody, written.AsSpan(24).ToArray());
        XboxHmacKey destinationTitleKey = XboxSaveImporter.DeriveTitleKey(
            XboxKnownKeys.RetailCertificate,
            SignatureKey);
        Assert.True(VerifySave(written, destinationTitleKey, XboxHmacKey.FromKey(LegacyHdKey)));
    }

    [Fact]
    public void ImportFromXemu_IntoFolderCopiesBothTreesAndResignsThem()
    {
        using var sourceHdd = new XboxHddTestImage(_directory, "xemu.qcow2", qcow2: true);
        byte[] sourceHdKey = Enumerable.Range(1, 16).Select(index => (byte)index).ToArray();
        byte[] sourceMac = [0x00, 0x50, 0xF2, 0xC5, 0x81, 0x30];
        string sourceEeprom = WriteBytes("xemu-eeprom.bin", XboxEeprom.Create(sourceHdKey, sourceMac));
        XboxHmacKey sourceTitleKey = XboxSaveImporter.DeriveTitleKey(
            XboxKnownKeys.RetailCertificate,
            SignatureKey);
        byte[] save = SignedSave(sourceTitleKey, XboxHmacKey.FromKey(sourceHdKey));
        SeedFile(sourceHdd.Path, "\\UDATA\\4d530053\\000000000001", "save.dat", save);
        SeedFile(
            sourceHdd.Path,
            "\\TDATA\\4d530053",
            "ContentMeta.xbx",
            SignedContentMeta(0x2222_3333_4444_5555UL, sourceHdKey));
        string config = Path.Combine(_directory, "xemu.toml");
        File.WriteAllText(
            config,
            $"""
            [sys.files]
            hdd_path = '{sourceHdd.Path.Replace("\\", "/", StringComparison.Ordinal)}'
            eeprom_path = '{sourceEeprom.Replace("\\", "/", StringComparison.Ordinal)}'
            bootrom_path = 'missing/mcpx.bin'
            flashrom_path = 'missing/bios.bin'
            """);

        string hdd = Path.Combine(_directory, "xemu-hdd");
        XboxSaveImportResult result = XboxHddFolderImporter.ImportFromXemu(
            config,
            hdd,
            new XboxHddFolderImportOptions
            {
                TitleKeys = BuildCatalog(TitleId),
            });

        Assert.Equal(2, result.FilesImported);
        Assert.Equal(1, result.TitlesImported);
        Assert.Equal(1, result.SignaturesResigned);
        Assert.Equal(1, result.ContentMetaResigned);
        Assert.Equal(0, result.UnsignedFiles);
        XboxHmacKey destinationTitleKey = XboxSaveImporter.DeriveTitleKey(
            XboxKnownKeys.RetailCertificate,
            SignatureKey);
        XboxHmacKey legacyHd = XboxHmacKey.FromKey(LegacyHdKey);
        byte[] writtenSave = File.ReadAllBytes(
            Path.Combine(hdd, "Partition1", "UDATA", "4d530053", "000000000001", "save.dat"));
        Assert.True(VerifySave(writtenSave, destinationTitleKey, legacyHd));
        Assert.True(VerifyContentMeta(
            File.ReadAllBytes(Path.Combine(hdd, "Partition1", "TDATA", "4d530053", "ContentMeta.xbx")),
            legacyHd));
    }

    [Fact]
    public void ImportContentFromFolder_MarksInstalledAndResignsExistingContent()
    {
        byte[] sourceHdKey = Enumerable.Range(0x51, 16).Select(index => (byte)index).ToArray();
        string source = Path.Combine(_directory, "content-source", "4d530053", "$u");
        Directory.CreateDirectory(source);
        byte[] importedMeta = SignedContentMeta(
            TitleId,
            sourceHdKey,
            xcsf: true,
            installedBit: false);
        File.WriteAllBytes(Path.Combine(source, "ContentMeta.xbx"), importedMeta);
        File.WriteAllBytes(Path.Combine(source, "update.bin"), Enumerable.Range(0, 64).Select(i => (byte)i).ToArray());

        string hdd = Path.Combine(_directory, "content-hdd");
        string existingDir = Path.Combine(hdd, "Partition1", "TDATA", "4d530053", "$c", "existing");
        Directory.CreateDirectory(existingDir);
        byte[] existingMeta = SignedContentMeta(
            TitleId,
            sourceHdKey,
            xcsf: true,
            installedBit: false);
        File.WriteAllBytes(Path.Combine(existingDir, "ContentMeta.xbx"), existingMeta);

        XboxContentImportResult result = XboxHddFolderImporter.ImportContentFromFolder(
            source,
            hdd,
            new XboxHddFolderImportOptions());

        Assert.Equal(2, result.FilesImported);
        Assert.Equal(1, result.TitlesImported);
        Assert.Equal(2, result.ContentMetaResigned);
        Assert.False(File.Exists(Path.Combine(hdd, "eeprom.mac")));
        XboxHmacKey legacyHd = XboxHmacKey.FromKey(LegacyHdKey);
        foreach (string path in new[]
                 {
                     Path.Combine(hdd, "Partition1", "TDATA", "4d530053", "$u", "ContentMeta.xbx"),
                     Path.Combine(existingDir, "ContentMeta.xbx"),
                 })
        {
            byte[] data = File.ReadAllBytes(path);
            Assert.Equal(1, data[0x20] & 1);
            Assert.True(VerifyContentMeta(data, legacyHd));
        }

        Assert.Equal(
            64,
            File.ReadAllBytes(Path.Combine(hdd, "Partition1", "TDATA", "4d530053", "$u", "update.bin")).Length);
    }

    [Fact]
    public void ImportSavesFromFolder_ConflictRollsBackAndRemovesStaging()
    {
        byte[] sourceHdKey = Enumerable.Range(1, 16).Select(index => (byte)index).ToArray();
        string source = Path.Combine(_directory, "conflict-saves");
        Directory.CreateDirectory(Path.Combine(source, "UDATA", "4d530053", "0001"));
        Directory.CreateDirectory(Path.Combine(source, "TDATA", "4d530053"));
        File.WriteAllBytes(
            Path.Combine(source, "UDATA", "4d530053", "0001", "save.dat"),
            SignedSave(
                XboxSaveImporter.DeriveTitleKey(XboxKnownKeys.RetailCertificate, SignatureKey),
                XboxHmacKey.FromKey(sourceHdKey)));
        File.WriteAllBytes(
            Path.Combine(source, "UDATA", "4d530053", "TitleMeta.xbx"),
            Encoding.ASCII.GetBytes("Updated"));
        File.WriteAllBytes(
            Path.Combine(source, "TDATA", "4d530053", "ContentMeta.xbx"),
            SignedContentMeta(TitleId, sourceHdKey));

        string hdd = Path.Combine(_directory, "conflict-hdd");
        string existingDir = Path.Combine(hdd, "Partition1", "UDATA", "4d530053", "0001");
        Directory.CreateDirectory(existingDir);
        string existingSave = Path.Combine(existingDir, "save.dat");
        File.WriteAllBytes(existingSave, Encoding.ASCII.GetBytes("old"));

        IOException error = Assert.Throws<IOException>(() => XboxHddFolderImporter.ImportSavesFromFolder(
            source,
            hdd,
            new XboxHddFolderImportOptions
            {
                TitleKeys = BuildCatalog(TitleId),
            }));

        Assert.Contains("already exists", error.Message, StringComparison.Ordinal);
        Assert.Equal("old", Encoding.ASCII.GetString(File.ReadAllBytes(existingSave)));
        Assert.False(File.Exists(Path.Combine(hdd, "Partition1", "UDATA", "4d530053", "TitleMeta.xbx")));
        Assert.False(Directory.Exists(Path.Combine(hdd, "Partition1", "TDATA")));
        Assert.False(File.Exists(Path.Combine(hdd, "eeprom.mac")));
        Assert.Empty(Directory.EnumerateDirectories(hdd, ".xgrid-import-*"));
    }

    [Fact]
    public void ImportSavesFromFolder_UsesExistingEepromIdentity()
    {
        byte[] sourceHdKey = Enumerable.Range(1, 16).Select(index => (byte)index).ToArray();
        byte[] destinationHdKey = Enumerable.Range(0x41, 16).Select(index => (byte)index).ToArray();
        byte[] destinationMac = [0x00, 0x50, 0xF2, 0x12, 0xC2, 0xEB];
        string source = Path.Combine(_directory, "eeprom-saves");
        Directory.CreateDirectory(Path.Combine(source, "UDATA", "4d530053", "0001"));
        File.WriteAllBytes(
            Path.Combine(source, "eeprom.bin"),
            XboxEeprom.Create(sourceHdKey, [0x00, 0x50, 0xF2, 0x33, 0x44, 0x55]));
        File.WriteAllBytes(
            Path.Combine(source, "UDATA", "4d530053", "0001", "save.dat"),
            SignedSave(
                XboxSaveImporter.DeriveTitleKey(XboxKnownKeys.RetailCertificate, SignatureKey),
                XboxHmacKey.FromKey(sourceHdKey)));

        string hdd = Path.Combine(_directory, "eeprom-hdd");
        Directory.CreateDirectory(hdd);
        File.WriteAllBytes(Path.Combine(hdd, "eeprom.bin"), XboxEeprom.Create(destinationHdKey, destinationMac));

        XboxSaveImportResult result = XboxHddFolderImporter.ImportSavesFromFolder(
            source,
            hdd,
            new XboxHddFolderImportOptions
            {
                TitleKeys = BuildCatalog(TitleId),
            });

        Assert.Equal(1, result.FilesImported);
        Assert.Equal(1, result.SignaturesResigned);
        Assert.False(File.Exists(Path.Combine(hdd, "eeprom.mac")));
        byte[] written = File.ReadAllBytes(
            Path.Combine(hdd, "Partition1", "UDATA", "4d530053", "0001", "save.dat"));
        XboxHmacKey destinationTitleKey = XboxSaveImporter.DeriveTitleKey(
            XboxKnownKeys.RetailCertificate,
            SignatureKey);
        Assert.True(VerifySave(written, destinationTitleKey, XboxHmacKey.FromKey(destinationHdKey)));
    }

    [Fact]
    public void ImportSavesFromFolder_UsesPlainLegacyEepromLayout()
    {
        byte[] sourceHdKey = Enumerable.Range(1, 16).Select(index => (byte)index).ToArray();
        byte[] clearHdKey =
        [
            0x10, 0x11, 0x12, 0x13, 0x14, 0x15, 0x16, 0x17, 0x18, 0x19,
            0x00, 0x50, 0xF2, 0x21, 0x22, 0x23,
        ];
        string source = Path.Combine(_directory, "plain-saves");
        Directory.CreateDirectory(Path.Combine(source, "UDATA", "4d530053", "0001"));
        File.WriteAllBytes(
            Path.Combine(source, "eeprom.bin"),
            XboxEeprom.Create(sourceHdKey, [0x00, 0x50, 0xF2, 0x33, 0x44, 0x55]));
        File.WriteAllBytes(
            Path.Combine(source, "UDATA", "4d530053", "0001", "save.dat"),
            SignedSave(
                XboxSaveImporter.DeriveTitleKey(XboxKnownKeys.RetailCertificate, SignatureKey),
                XboxHmacKey.FromKey(sourceHdKey)));

        string hdd = Path.Combine(_directory, "plain-hdd");
        Directory.CreateDirectory(hdd);
        byte[] eeprom = new byte[256];
        clearHdKey.CopyTo(eeprom, 0x36);
        File.WriteAllBytes(Path.Combine(hdd, "eeprom.bin"), eeprom);

        XboxSaveImportResult result = XboxHddFolderImporter.ImportSavesFromFolder(
            source,
            hdd,
            new XboxHddFolderImportOptions
            {
                TitleKeys = BuildCatalog(TitleId),
            });

        Assert.Equal(1, result.FilesImported);
        Assert.Equal(1, result.SignaturesResigned);
        Assert.False(File.Exists(Path.Combine(hdd, "eeprom.mac")));
        byte[] written = File.ReadAllBytes(
            Path.Combine(hdd, "Partition1", "UDATA", "4d530053", "0001", "save.dat"));
        XboxHmacKey destinationTitleKey = XboxSaveImporter.DeriveTitleKey(
            XboxKnownKeys.RetailCertificate,
            SignatureKey);
        Assert.True(VerifySave(written, destinationTitleKey, XboxHmacKey.FromKey(clearHdKey)));
    }

    private static byte[] SignedSave(XboxHmacKey titleKey, XboxHmacKey hdKey, byte salt = 3)
    {
        byte[] data = new byte[256];
        for (int i = 20; i < data.Length; i++)
        {
            data[i] = (byte)((i * 7) + salt);
        }

        byte[] roaming = titleKey.Compute(data.AsSpan(20));
        byte[] locked = hdKey.Compute(roaming);
        locked.CopyTo(data, 0);
        return data;
    }

    private static bool VerifySave(byte[] data, XboxHmacKey titleKey, XboxHmacKey hdKey)
    {
        byte[] roaming = titleKey.Compute(data.AsSpan(20));
        return data.AsSpan(0, 20).SequenceEqual(hdKey.Compute(roaming));
    }

    private static byte[] SignedContentMeta(
        ulong seed,
        byte[] hdKey,
        bool xcsf = false,
        bool installedBit = true)
    {
        byte[] data = new byte[0x40];
        for (int i = 0x14; i < data.Length; i++)
        {
            data[i] = (byte)(((i * 13) + (int)(seed & 0xFF)) & 0xFF);
        }

        if (xcsf)
        {
            "XCSF"u8.CopyTo(data.AsSpan(0x14));
            data[0x20] = (byte)(installedBit ? 1 : 0);
        }

        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x18, 4), (uint)data.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x24, 4), TitleId);
        byte[] titleId = data.AsSpan(0x24, 4).ToArray();
        XboxHmacKey hd = XboxHmacKey.FromKey(hdKey);
        byte[] contentKey = hd.Compute(titleId);
        byte[] signature = XboxHmacKey.FromKey(contentKey).Compute(data.AsSpan(0x14, data.Length - 0x14));
        signature.CopyTo(data, 0);
        return data;
    }

    private static bool VerifyContentMeta(byte[] data, XboxHmacKey hdKey)
    {
        uint headerSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0x18, 4));
        byte[] contentKey = hdKey.Compute(data.AsSpan(0x24, 4));
        byte[] expected = XboxHmacKey.FromKey(contentKey).Compute(data.AsSpan(0x14, (int)headerSize - 0x14));
        return data.AsSpan(0, 20).SequenceEqual(expected);
    }

    private static XboxTitleKeyCatalog BuildCatalog(uint titleId)
    {
        var catalog = new XboxTitleKeyCatalog();
        Assert.True(catalog.AddFromExecutable(BuildXbe(titleId)));
        return catalog;
    }

    private static byte[] BuildXbe(uint titleId)
    {
        byte[] image = new byte[0x800];
        BinaryPrimitives.WriteUInt32LittleEndian(image, 0x48454258u);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x104, 4), 0x00010000u);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x118, 4), 0x00010200u);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x208, 4), titleId);
        SignatureKey.CopyTo(image, 0x2C0);
        return image;
    }

    private string WriteBytes(string name, byte[] data)
    {
        string path = Path.Combine(_directory, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    private static void SeedFile(string imagePath, string directory, string name, byte[] data)
    {
        using XboxHddImage image = XboxHddImage.Open(imagePath, writable: true);
        XboxHddPartition partition = image.FindPartition("E")!;
        FatxFileSystem volume = image.OpenVolume(partition);
        EnsureSeedDirectory(image, volume, directory);
        MemoryCardWriter.ImportBytes(image.Disk, volume, directory, name, data);
    }

    private static void EnsureSeedDirectory(XboxHddImage image, FatxFileSystem volume, string path)
    {
        string current = "\\";
        foreach (string part in path.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            bool exists = volume.ListDirectory(current).Any(entry =>
                entry.IsDirectory && entry.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (!exists)
            {
                MemoryCardWriter.CreateDirectory(image.Disk, volume, current, part);
            }

            current = string.Equals(current, "\\", StringComparison.Ordinal)
                ? "\\" + part
                : current + "\\" + part;
        }
    }
}
