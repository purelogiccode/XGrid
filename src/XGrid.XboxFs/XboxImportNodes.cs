using System;
using System.Collections.Generic;
using System.IO;

namespace XGrid.XboxFs;

/// <summary>
/// A read-only file or directory tree node imported from a host folder or an
/// existing Xbox FATX volume.
/// </summary>
internal abstract class XboxImportNode
{
    protected XboxImportNode(string name, bool isDirectory, long size)
    {
        Name = name;
        IsDirectory = isDirectory;
        Size = size;
    }

    public string Name { get; }

    public bool IsDirectory { get; }

    public long Size { get; }

    public virtual IReadOnlyList<XboxImportNode> GetChildren()
    {
        throw new InvalidOperationException("Only directories have children.");
    }

    public virtual Stream OpenRead()
    {
        throw new InvalidOperationException("Only files can be opened.");
    }
}

internal sealed class XboxHostDirectoryNode : XboxImportNode
{
    private readonly DirectoryInfo _directory;
    private IReadOnlyList<XboxImportNode>? _children;

    public XboxHostDirectoryNode(string path, string name)
        : base(name, isDirectory: true, size: 0)
    {
        _directory = new DirectoryInfo(path);
        if (!_directory.Exists)
        {
            throw new DirectoryNotFoundException($"The folder '{path}' was not found.");
        }

        if (_directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new IOException("Symbolic links and junctions cannot be imported into a hard-disk image.");
        }
    }

    public override IReadOnlyList<XboxImportNode> GetChildren()
    {
        if (_children is not null)
        {
            return _children;
        }

        var children = new List<XboxImportNode>();
        foreach (FileSystemInfo entry in _directory.EnumerateFileSystemInfos())
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new IOException("Symbolic links and junctions cannot be imported into a hard-disk image.");
            }

            if (entry is DirectoryInfo subdirectory)
            {
                children.Add(new XboxHostDirectoryNode(subdirectory.FullName, subdirectory.Name));
            }
            else if (entry is FileInfo file)
            {
                children.Add(new XboxHostFileNode(file));
            }
        }

        children.Sort(static (left, right) =>
            StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
        _children = children;
        return _children;
    }
}

internal sealed class XboxHostFileNode : XboxImportNode
{
    private readonly string _path;

    public XboxHostFileNode(FileInfo file)
        : base(file.Name, isDirectory: false, size: file.Length)
    {
        XboxHddWriter.ValidateImportName(file.Name);
        _path = file.FullName;
    }

    public override Stream OpenRead()
    {
        return new FileStream(
            _path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            128 * 1024,
            FileOptions.SequentialScan);
    }
}

internal sealed class XboxFatxDirectoryNode : XboxImportNode
{
    private readonly FatxFileSystem _volume;
    private readonly string _path;
    private IReadOnlyList<XboxImportNode>? _children;

    public XboxFatxDirectoryNode(FatxFileSystem volume, string path, string name)
        : base(name, isDirectory: true, size: 0)
    {
        _volume = volume;
        _path = path;
    }

    public override IReadOnlyList<XboxImportNode> GetChildren()
    {
        if (_children is not null)
        {
            return _children;
        }

        var children = new List<XboxImportNode>();
        foreach (FatxFileSystem.Entry entry in _volume.ListDirectory(_path))
        {
            string childPath = XboxFatxDirectoryNode.CombinePath(_path, entry.Name);
            children.Add(entry.IsDirectory
                ? new XboxFatxDirectoryNode(_volume, childPath, entry.Name)
                : new XboxFatxFileNode(_volume, entry, childPath));
        }

        children.Sort(static (left, right) =>
            StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
        _children = children;
        return _children;
    }

    internal static string CombinePath(string directoryPath, string name)
    {
        return string.Equals(directoryPath, "\\", StringComparison.Ordinal)
            ? "\\" + name
            : directoryPath + "\\" + name;
    }
}

internal sealed class XboxFatxFileNode : XboxImportNode
{
    private readonly FatxFileSystem _volume;
    private readonly FatxFileSystem.Entry _entry;

    public XboxFatxFileNode(FatxFileSystem volume, FatxFileSystem.Entry entry, string path)
        : base(entry.Name, isDirectory: false, size: entry.Size)
    {
        _volume = volume;
        _entry = entry;
        Path = path;
    }

    public string Path { get; }

    public override Stream OpenRead()
    {
        return _volume.OpenFile(_entry);
    }
}
