using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace XGrid.XboxFs.Tests;

public sealed class XboxSaveImporterTests : IDisposable
{
    private const uint TitleId = 0x4D530053u;
    private static readonly byte[] SignatureKey =
        [0x51, 0x52, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5A, 0x5B, 0x5C, 0x5D, 0x5E, 0x5F, 0x50];

    private readonly string _directory;

    public XboxSaveImporterTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "xgrid-save-import-" + Guid.NewGuid().ToString("N"));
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
    public void ImportSavesFromFolder_ResignsSavesAndContentForDestinationConsole()
    {
        using var destination = new XboxHddTestImage(_directory, "destination.qcow2", qcow2: true);
        byte[] sourceHdKey = Enumerable.Range(1, 16).Select(index => (byte)index).ToArray();
        byte[] sourceMac = [0x00, 0x50, 0xF2, 0xC5, 0x81, 0x30];
        byte[] destinationHdKey = Enumerable.Range(0x21, 16).Select(index => (byte)index).ToArray();
        byte[] destinationMac = [0x00, 0x50, 0xF2, 0x12, 0xC2, 0xEB];
        string sourceEeprom = WriteBytes("source-eeprom.bin", XboxEeprom.Create(sourceHdKey, sourceMac));
        string destinationEeprom = WriteBytes("destination-eeprom.bin", XboxEeprom.Create(destinationHdKey, destinationMac));

        string source = Path.Combine(_directory, "saves");
        Directory.CreateDirectory(Path.Combine(source, "UDATA", "4d530053", "000000000001"));
        Directory.CreateDirectory(Path.Combine(source, "TDATA", "4d530053"));
        XboxHmacKey sourceTitleKey = DeriveTitleKey(SignatureKey);
        XboxHmacKey sourceHd = XboxHmacKey.FromKey(sourceHdKey);
        byte[] save = SignedSave(sourceTitleKey, sourceHd);
        File.WriteAllBytes(Path.Combine(source, "UDATA", "4d530053", "000000000001", "save.dat"), save);
        File.WriteAllBytes(
            Path.Combine(source, "UDATA", "4d530053", "TitleMeta.xbx"),
            Encoding.ASCII.GetBytes("TitleName=Test Game"));
        File.WriteAllBytes(
            Path.Combine(source, "TDATA", "4d530053", "ContentMeta.xbx"),
            SignedContentMeta(0x1111_2222_3333_4444UL, sourceHdKey));

        var catalog = new XboxTitleKeyCatalog();
        Assert.True(catalog.AddFromExecutable(BuildXbe(TitleId, SignatureKey)));
        XboxSaveImportResult result = XboxSaveImporter.ImportSavesFromFolder(
            source,
            destination.Path,
            new XboxSaveImportOptions
            {
                DestinationEepromPath = destinationEeprom,
                SourceEepromPath = sourceEeprom,
                SourceBiosPath = Path.Combine(_directory, "unused-source-bios.bin"),
                SourceMcpxRomPath = Path.Combine(_directory, "unused-source-mcpx.bin"),
                Limits = new XboxHddLimits(16 * 1024 * 1024, 128 * 1024 * 1024, 1024),
                TitleKeys = catalog,
            });

        Assert.Equal(3, result.FilesImported);
        Assert.Equal(1, result.TitlesImported);
        Assert.Equal(1, result.SignaturesResigned);
        Assert.Equal(1, result.ContentMetaResigned);
        Assert.Equal(0, result.ReencryptedFiles);
        Assert.Equal(0, result.UnsignedFiles);
        Assert.Equal(0, result.MissingTitleKeys);
        Assert.True(XboxHddWriter.HasBackup(destination.Path));

        using XboxHddImage image = XboxHddImage.Open(destination.Path);
        XboxHddPartition partition = image.FindPartition("E")!;
        byte[] writtenSave = image.ReadFile(partition, "\\UDATA\\4d530053\\000000000001\\save.dat");
        XboxHmacKey destinationTitleKey = DeriveTitleKey(SignatureKey);
        XboxHmacKey destinationHd = XboxHmacKey.FromKey(destinationHdKey);
        byte[] roaming = destinationTitleKey.Compute(writtenSave.AsSpan(20));
        Assert.Equal(destinationHd.Compute(roaming), writtenSave.AsSpan(0, 20).ToArray());
        Assert.Equal(
            "TitleName=Test Game",
            Encoding.ASCII.GetString(image.ReadFile(partition, "\\UDATA\\4d530053\\TitleMeta.xbx")));
        byte[] contentMeta = image.ReadFile(partition, "\\TDATA\\4d530053\\ContentMeta.xbx");
        Assert.True(VerifyContentMeta(contentMeta, destinationHd));
    }

    [Fact]
    public void ImportFromXemu_CopiesBothTreesAndResignsThem()
    {
        using var sourceHdd = new XboxHddTestImage(_directory, "xemu.qcow2", qcow2: true);
        using var destinationHdd = new XboxHddTestImage(_directory, "xgrid.qcow2", qcow2: true);
        byte[] sourceHdKey = Enumerable.Range(1, 16).Select(index => (byte)index).ToArray();
        byte[] sourceMac = [0x00, 0x50, 0xF2, 0xC5, 0x81, 0x30];
        byte[] destinationHdKey = Enumerable.Range(0x41, 16).Select(index => (byte)index).ToArray();
        byte[] destinationMac = [0x00, 0x50, 0xF2, 0x12, 0xC2, 0xEB];
        string sourceEeprom = WriteBytes("xemu-eeprom.bin", XboxEeprom.Create(sourceHdKey, sourceMac));
        string destinationEeprom = WriteBytes("xgrid-eeprom.bin", XboxEeprom.Create(destinationHdKey, destinationMac));

        XboxHmacKey sourceTitleKey = DeriveTitleKey(SignatureKey);
        XboxHmacKey sourceHd = XboxHmacKey.FromKey(sourceHdKey);
        byte[] save = SignedSave(sourceTitleKey, sourceHd);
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
        var catalog = new XboxTitleKeyCatalog();
        Assert.True(catalog.AddFromExecutable(BuildXbe(TitleId, SignatureKey)));

        XboxSaveImportResult result = XboxSaveImporter.ImportFromXemu(
            config,
            destinationHdd.Path,
            new XboxSaveImportOptions
            {
                DestinationEepromPath = destinationEeprom,
                TitleKeys = catalog,
            });

        Assert.Equal(2, result.FilesImported);
        Assert.Equal(1, result.TitlesImported);
        Assert.Equal(1, result.SignaturesResigned);
        Assert.Equal(1, result.ContentMetaResigned);
        Assert.Equal(0, result.UnsignedFiles);

        using XboxHddImage image = XboxHddImage.Open(destinationHdd.Path);
        XboxHddPartition partition = image.FindPartition("E")!;
        byte[] writtenSave = image.ReadFile(partition, "\\UDATA\\4d530053\\000000000001\\save.dat");
        XboxHmacKey destinationTitleKey = DeriveTitleKey(SignatureKey);
        XboxHmacKey destinationHd = XboxHmacKey.FromKey(destinationHdKey);
        byte[] roaming = destinationTitleKey.Compute(writtenSave.AsSpan(20));
        Assert.Equal(destinationHd.Compute(roaming), writtenSave.AsSpan(0, 20).ToArray());
        Assert.True(VerifyContentMeta(
            image.ReadFile(partition, "\\TDATA\\4d530053\\ContentMeta.xbx"),
            destinationHd));

        using XboxHddImage sourceCheck = XboxHddImage.Open(sourceHdd.Path);
        XboxHddPartition sourcePartition = sourceCheck.FindPartition("E")!;
        Assert.Equal(
            save,
            sourceCheck.ReadFile(sourcePartition, "\\UDATA\\4d530053\\000000000001\\save.dat"));
    }

    [Fact]
    public void ImportContentFromFolder_CopiesSubfolderAndResignsMetadata()
    {
        using var destination = new XboxHddTestImage(_directory, "content.qcow2", qcow2: true);
        byte[] destinationHdKey = Enumerable.Range(0x31, 16).Select(index => (byte)index).ToArray();
        string destinationEeprom = WriteBytes(
            "content-eeprom.bin",
            XboxEeprom.Create(destinationHdKey, [0x00, 0x50, 0xF2, 0x01, 0x02, 0x03]));
        string source = Path.Combine(_directory, "downloads", "4d530053", "$u");
        Directory.CreateDirectory(source);
        File.WriteAllBytes(Path.Combine(source, "update.bin"), Enumerable.Range(0, 500).Select(i => (byte)i).ToArray());
        File.WriteAllBytes(
            Path.Combine(source, "ContentMeta.xbx"),
            SignedContentMeta(0xAAAA_BBBB_CCCC_DDDDUL, Enumerable.Range(0x51, 16).Select(i => (byte)i).ToArray()));

        XboxContentImportResult result = XboxSaveImporter.ImportContentFromFolder(
            source,
            destination.Path,
            new XboxContentImportOptions
            {
                DestinationEepromPath = destinationEeprom,
                Limits = new XboxHddLimits(16 * 1024 * 1024, 128 * 1024 * 1024, 1024),
            });

        Assert.Equal(2, result.FilesImported);
        Assert.Equal(1, result.TitlesImported);
        Assert.Equal(1, result.ContentMetaResigned);

        using XboxHddImage image = XboxHddImage.Open(destination.Path);
        XboxHddPartition partition = image.FindPartition("E")!;
        Assert.Equal(
            500,
            image.ReadFile(partition, "\\TDATA\\4d530053\\$u\\update.bin").Length);
        Assert.True(VerifyContentMeta(
            image.ReadFile(partition, "\\TDATA\\4d530053\\$u\\ContentMeta.xbx"),
            XboxHmacKey.FromKey(destinationHdKey)));
    }

    [Fact]
    public void ImportContentFromSingleDownloadFolder_UsesMetadataTitleAndContentFolder()
    {
        using var destination = new XboxHddTestImage(_directory, "single.qcow2", qcow2: true);
        byte[] destinationHdKey = Enumerable.Range(0x61, 16).Select(index => (byte)index).ToArray();
        string destinationEeprom = WriteBytes(
            "single-eeprom.bin",
            XboxEeprom.Create(destinationHdKey, [0x00, 0x50, 0xF2, 0x04, 0x05, 0x06]));
        string source = Path.Combine(_directory, "downloads", "my-download");
        Directory.CreateDirectory(source);
        File.WriteAllBytes(Path.Combine(source, "data.bin"), [1, 2, 3, 4]);
        File.WriteAllBytes(
            Path.Combine(source, "ContentMeta.xbx"),
            SignedContentMeta(TitleId, Enumerable.Range(0x71, 16).Select(i => (byte)i).ToArray()));

        XboxContentImportResult result = XboxSaveImporter.ImportContentFromFolder(
            source,
            destination.Path,
            new XboxContentImportOptions
            {
                DestinationEepromPath = destinationEeprom,
            });

        Assert.Equal(2, result.FilesImported);
        Assert.Equal(1, result.TitlesImported);
        using XboxHddImage image = XboxHddImage.Open(destination.Path);
        XboxHddPartition partition = image.FindPartition("E")!;
        Assert.Equal(
            [1, 2, 3, 4],
            image.ReadFile(partition, "\\TDATA\\4d530053\\$c\\my-download\\data.bin"));
        Assert.True(VerifyContentMeta(
            image.ReadFile(partition, "\\TDATA\\4d530053\\$c\\my-download\\ContentMeta.xbx"),
            XboxHmacKey.FromKey(destinationHdKey)));
    }

    [Fact]
    public void ContentConflict_RollsBackAndLeavesImageUnchanged()
    {
        using var destination = new XboxHddTestImage(_directory, "conflict.qcow2", qcow2: true);
        byte[] destinationHdKey = Enumerable.Range(0x71, 16).Select(index => (byte)index).ToArray();
        string destinationEeprom = WriteBytes(
            "conflict-eeprom.bin",
            XboxEeprom.Create(destinationHdKey, [0x00, 0x50, 0xF2, 0x07, 0x08, 0x09]));
        SeedFile(destination.Path, "\\TDATA\\4d530053\\$u", "update.bin", Encoding.ASCII.GetBytes("old"));
        byte[] before = File.ReadAllBytes(destination.Path);

        string source = Path.Combine(_directory, "conflict-downloads", "4d530053", "$u");
        Directory.CreateDirectory(source);
        File.WriteAllBytes(Path.Combine(source, "update.bin"), Encoding.ASCII.GetBytes("new"));
        File.WriteAllBytes(
            Path.Combine(source, "ContentMeta.xbx"),
            SignedContentMeta(TitleId, destinationHdKey));

        IOException error = Assert.Throws<IOException>(() => XboxSaveImporter.ImportContentFromFolder(
            source,
            destination.Path,
            new XboxContentImportOptions
            {
                DestinationEepromPath = destinationEeprom,
                OverwriteExisting = false,
            }));
        Assert.Contains("already exists", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(destination.Path));
        Assert.False(XboxHddWriter.HasBackup(destination.Path));
        Assert.False(Directory.EnumerateFiles(_directory, "*.xgrid-hdd-edit-*.tmp").Any());

        using XboxHddImage image = XboxHddImage.Open(destination.Path);
        XboxHddPartition partition = image.FindPartition("E")!;
        Assert.Equal(
            "old",
            Encoding.ASCII.GetString(image.ReadFile(partition, "\\TDATA\\4d530053\\$u\\update.bin")));
        Assert.DoesNotContain(
            image.ListDirectory(partition, "\\TDATA\\4d530053\\$u"),
            entry => entry.Name.Equals("ContentMeta.xbx", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MissingTitleKey_CopiesSaveUnchangedAndStillResignsContentMeta()
    {
        using var destination = new XboxHddTestImage(_directory, "missing-key.qcow2", qcow2: true);
        byte[] sourceHdKey = Enumerable.Range(1, 16).Select(index => (byte)index).ToArray();
        byte[] destinationHdKey = Enumerable.Range(0x41, 16).Select(index => (byte)index).ToArray();
        string sourceEeprom = WriteBytes(
            "missing-source-eeprom.bin",
            XboxEeprom.Create(sourceHdKey, [0x00, 0x50, 0xF2, 0x10, 0x11, 0x12]));
        string destinationEeprom = WriteBytes(
            "missing-dest-eeprom.bin",
            XboxEeprom.Create(destinationHdKey, [0x00, 0x50, 0xF2, 0x13, 0x14, 0x15]));
        string source = Path.Combine(_directory, "missing-saves");
        Directory.CreateDirectory(Path.Combine(source, "UDATA", "4d530053", "0001"));
        Directory.CreateDirectory(Path.Combine(source, "TDATA", "4d530053"));
        File.Copy(sourceEeprom, Path.Combine(source, "eeprom.bin"));
        byte[] save = SignedSave(
            DeriveTitleKey(SignatureKey),
            XboxHmacKey.FromKey(sourceHdKey));
        File.WriteAllBytes(Path.Combine(source, "UDATA", "4d530053", "0001", "save.dat"), save);
        File.WriteAllBytes(
            Path.Combine(source, "TDATA", "4d530053", "ContentMeta.xbx"),
            SignedContentMeta(TitleId, sourceHdKey));

        XboxSaveImportResult result = XboxSaveImporter.ImportSavesFromFolder(
            source,
            destination.Path,
            new XboxSaveImportOptions
            {
                DestinationEepromPath = destinationEeprom,
                TitleKeys = new XboxTitleKeyCatalog(),
            });

        Assert.Equal(1, result.MissingTitleKeys);
        Assert.Equal(1, result.ContentMetaResigned);
        Assert.Equal(0, result.SignaturesResigned);
        using XboxHddImage image = XboxHddImage.Open(destination.Path);
        XboxHddPartition partition = image.FindPartition("E")!;
        Assert.Equal(save, image.ReadFile(partition, "\\UDATA\\4d530053\\0001\\save.dat"));
        Assert.True(VerifyContentMeta(
            image.ReadFile(partition, "\\TDATA\\4d530053\\ContentMeta.xbx"),
            XboxHmacKey.FromKey(destinationHdKey)));
    }

    [Fact]
    public void TitleKeyCatalogResolvesAlternateTitleIds()
    {
        byte[] alternateKey = Enumerable.Range(0x81, 16).Select(index => (byte)index).ToArray();
        byte[] xbe = BuildXbe(0x4D530100, SignatureKey, (0x4D530200, alternateKey));
        var catalog = new XboxTitleKeyCatalog();
        Assert.True(catalog.AddFromExecutable(xbe));
        Assert.True(catalog.TryGetSignatureKey(0x4D530200, out byte[] found));
        Assert.Equal(alternateKey, found);
        Assert.True(catalog.TryGetSignatureKey(0x4D530100, out byte[] primary));
        Assert.Equal(SignatureKey, primary);
    }

    private static XboxHmacKey DeriveTitleKey(byte[] signatureKey)
    {
        byte[] digest = XboxKnownKeys.RetailCertificate.Compute(signatureKey);
        return XboxHmacKey.FromKey(digest.AsSpan(0, 16));
    }

    private static byte[] SignedSave(XboxHmacKey titleKey, XboxHmacKey hdKey)
    {
        byte[] data = new byte[256];
        for (int i = 20; i < data.Length; i++)
        {
            data[i] = (byte)((i * 7) + 3);
        }

        byte[] roaming = titleKey.Compute(data.AsSpan(20));
        byte[] locked = hdKey.Compute(roaming);
        locked.CopyTo(data, 0);
        return data;
    }

    private static byte[] SignedContentMeta(ulong seed, byte[] hdKey)
    {
        byte[] data = new byte[0x40];
        for (int i = 0x14; i < data.Length; i++)
        {
            data[i] = (byte)(((i * 13) + (int)(seed & 0xFF)) & 0xFF);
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

    private static byte[] BuildXbe(
        uint titleId,
        byte[] signatureKey,
        params (uint TitleId, byte[] Key)[] alternates)
    {
        byte[] image = new byte[0x800];
        BinaryPrimitives.WriteUInt32LittleEndian(image, 0x48454258u);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x104, 4), 0x00010000u);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x118, 4), 0x00010200u);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x208, 4), titleId);
        signatureKey.CopyTo(image, 0x2C0);
        for (int i = 0; i < alternates.Length && i < 16; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x25C + (i * 4), 4), alternates[i].TitleId);
            alternates[i].Key.CopyTo(image, 0x2D0 + (i * 16));
        }

        return image;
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

    private string WriteBytes(string name, byte[] data)
    {
        string path = Path.Combine(_directory, name);
        File.WriteAllBytes(path, data);
        return path;
    }
}
