using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace XGrid.XboxFs.Tests;

public sealed class XboxHddFolderWriterTests : IDisposable
{
    private readonly string _directory;
    private readonly string _hdd;

    public XboxHddFolderWriterTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "xgrid-hdd-folder-writer-" + Guid.NewGuid().ToString("N"));
        _hdd = Path.Combine(_directory, "hdd");
        Directory.CreateDirectory(Path.Combine(_hdd, "Partition1", "UDATA", "4d530053"));
        Directory.CreateDirectory(Path.Combine(_hdd, "Partition2"));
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
    public void ListDirectory_SortsDirectoriesAndHidesMissingRoots()
    {
        File.WriteAllBytes(
            Path.Combine(_hdd, "Partition1", "UDATA", "4d530053", "save.dat"),
            [1, 2, 3]);
        Directory.CreateDirectory(Path.Combine(_hdd, "Partition1", "TDATA"));

        IReadOnlyList<XboxHddFolderEntry> root = XboxHddFolderWriter.ListDirectory(
            _hdd,
            XboxHddFolderWriter.GameDataPartition,
            "\\");
        Assert.Equal(
            ["TDATA", "UDATA"],
            root.Select(entry => entry.Name).ToArray());
        Assert.All(root, entry => Assert.True(entry.IsDirectory));

        IReadOnlyList<XboxHddFolderEntry> title = XboxHddFolderWriter.ListDirectory(
            _hdd,
            XboxHddFolderWriter.GameDataPartition,
            "\\udata\\4D530053");
        Assert.Single(title);
        Assert.Equal("save.dat", title[0].Name);
        Assert.False(title[0].IsDirectory);
        Assert.Equal(3, title[0].Size);

        Assert.Empty(XboxHddFolderWriter.ListDirectory(
            _hdd,
            XboxHddFolderWriter.SystemPartition,
            "\\"));
        Assert.Empty(XboxHddFolderWriter.ListDirectory(
            _hdd,
            "Partition1",
            "\\Missing"));
        Assert.Empty(XboxHddFolderWriter.ListDirectory(
            Path.Combine(_directory, "missing-hdd"),
            XboxHddFolderWriter.GameDataPartition,
            "\\"));
    }

    [Fact]
    public void ImportFile_VerifiesWritesRespectsConflictsAndOverwrites()
    {
        string source = Path.Combine(_directory, "source.bin");
        File.WriteAllBytes(source, [1, 2, 3, 4, 5]);

        XboxHddFolderWriter.ImportFile(
            _hdd,
            XboxHddFolderWriter.GameDataPartition,
            "\\UDATA\\4d530053",
            source,
            overwrite: false);
        string destination = Path.Combine(_hdd, "Partition1", "UDATA", "4d530053", "source.bin");
        Assert.Equal([1, 2, 3, 4, 5], File.ReadAllBytes(destination));

        File.WriteAllBytes(source, [9, 8]);
        IOException conflict = Assert.Throws<IOException>(() => XboxHddFolderWriter.ImportFile(
            _hdd,
            XboxHddFolderWriter.GameDataPartition,
            "\\UDATA\\4d530053",
            source,
            overwrite: false));
        Assert.Contains("already exists", conflict.Message, StringComparison.Ordinal);
        Assert.Equal([1, 2, 3, 4, 5], File.ReadAllBytes(destination));

        XboxHddFolderWriter.ImportFile(
            _hdd,
            XboxHddFolderWriter.GameDataPartition,
            "\\udata\\4d530053",
            source,
            overwrite: true);
        Assert.Equal([9, 8], File.ReadAllBytes(destination));
        Assert.Empty(Directory.EnumerateFileSystemEntries(
            Path.Combine(_hdd, "Partition1", "UDATA", "4d530053"),
            ".xgrid-*"));
    }

    [Fact]
    public void CreateRenameDeleteAndExport_WorkWithCaseInsensitiveNames()
    {
        XboxHddFolderWriter.CreateDirectory(
            _hdd,
            XboxHddFolderWriter.GameDataPartition,
            "\\",
            "TDATA");
        string folder = Path.Combine(_hdd, "Partition1", "TDATA");
        Assert.True(Directory.Exists(folder));

        IOException conflict = Assert.Throws<IOException>(() => XboxHddFolderWriter.CreateDirectory(
            _hdd,
            XboxHddFolderWriter.GameDataPartition,
            "\\",
            "tdata"));
        Assert.Contains("already exists", conflict.Message, StringComparison.Ordinal);

        string file = Path.Combine(folder, "save.dat");
        File.WriteAllBytes(file, [7, 8, 9]);
        XboxHddFolderWriter.Rename(
            _hdd,
            XboxHddFolderWriter.GameDataPartition,
            "\\TDATA",
            "SAVE.DAT",
            "profile.dat");
        Assert.False(File.Exists(file));
        string renamed = Path.Combine(folder, "profile.dat");
        Assert.Equal([7, 8, 9], File.ReadAllBytes(renamed));

        XboxHddFolderWriter.Rename(
            _hdd,
            XboxHddFolderWriter.GameDataPartition,
            "\\TDATA",
            "profile.dat",
            "PROFILE.DAT");
        Assert.Equal(
            ["PROFILE.DAT"],
            XboxHddFolderWriter.ListDirectory(
                    _hdd,
                    XboxHddFolderWriter.GameDataPartition,
                    "\\TDATA")
                .Select(entry => entry.Name)
                .ToArray());

        string export = Path.Combine(_directory, "exported.dat");
        XboxHddFolderWriter.ExportFile(
            _hdd,
            XboxHddFolderWriter.GameDataPartition,
            "\\TDATA\\profile.dat",
            export);
        Assert.Equal([7, 8, 9], File.ReadAllBytes(export));

        File.WriteAllBytes(export, [0]);
        XboxHddFolderWriter.ExportFile(
            _hdd,
            XboxHddFolderWriter.GameDataPartition,
            "\\tdata\\PROFILE.dat",
            export);
        Assert.Equal([7, 8, 9], File.ReadAllBytes(export));

        IOException nonEmpty = Assert.Throws<IOException>(() => XboxHddFolderWriter.Delete(
            _hdd,
            XboxHddFolderWriter.GameDataPartition,
            "\\",
            "TDATA",
            recursive: false));
        Assert.Contains("not empty", nonEmpty.Message, StringComparison.Ordinal);
        XboxHddFolderWriter.Delete(
            _hdd,
            XboxHddFolderWriter.GameDataPartition,
            "\\TDATA",
            "PROFILE.DAT",
            recursive: false);
        XboxHddFolderWriter.Delete(
            _hdd,
            XboxHddFolderWriter.GameDataPartition,
            "\\",
            "TDATA",
            recursive: false);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void Delete_RefusesNonEmptyFoldersAndTraversalPaths()
    {
        string nested = Path.Combine(_hdd, "Partition1", "UDATA", "4d530053", "save.dat");
        File.WriteAllBytes(nested, [1]);

        IOException nonEmpty = Assert.Throws<IOException>(() => XboxHddFolderWriter.Delete(
            _hdd,
            XboxHddFolderWriter.GameDataPartition,
            "\\",
            "UDATA",
            recursive: false));
        Assert.Contains("not empty", nonEmpty.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(nested));

        Assert.Throws<IOException>(() => XboxHddFolderWriter.ListDirectory(
            _hdd,
            XboxHddFolderWriter.GameDataPartition,
            "\\..\\outside"));
        Assert.Throws<IOException>(() => XboxHddFolderWriter.CreateDirectory(
            _hdd,
            XboxHddFolderWriter.GameDataPartition,
            "\\",
            ".."));
        Assert.Throws<ArgumentException>(() => XboxHddFolderWriter.ListDirectory(
            _hdd,
            "Partition3",
            "\\"));

        XboxHddFolderWriter.Delete(
            _hdd,
            XboxHddFolderWriter.GameDataPartition,
            "\\",
            "UDATA",
            recursive: true);
        Assert.False(Directory.Exists(Path.Combine(_hdd, "Partition1", "UDATA")));
    }
}
