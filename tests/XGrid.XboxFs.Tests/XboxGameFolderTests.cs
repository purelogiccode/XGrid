using System;
using System.IO;
using Xunit;

namespace XGrid.XboxFs.Tests;

/// <summary>Pins extracted game folder detection and default.xbe resolution.</summary>
public sealed class XboxGameFolderTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "xgrid-folder-tests-" + Guid.NewGuid().ToString("N"));

    public XboxGameFolderTests()
    {
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void ResolvesACaseVariantDefaultExecutable()
    {
        string folder = Path.Combine(_root, "Game Folder");
        Directory.CreateDirectory(folder);
        string executable = Path.Combine(folder, "DEFAULT.XBE");
        File.WriteAllBytes(executable, [0]);

        Assert.True(XboxGameFolder.TryResolve(folder, out string resolvedFolder, out string resolvedExecutable));

        Assert.Equal(folder, resolvedFolder);
        Assert.Equal("DEFAULT.XBE", Path.GetFileName(resolvedExecutable), ignoreCase: true);
        Assert.True(File.Exists(resolvedExecutable));
    }

    [Fact]
    public void ResolvesTheDefaultExecutablePathToItsFolder()
    {
        string folder = Path.Combine(_root, "Executable Path Game");
        Directory.CreateDirectory(folder);
        string executable = Path.Combine(folder, "default.xbe");
        File.WriteAllBytes(executable, [0]);

        Assert.True(XboxGameFolder.TryResolve(executable, out string resolvedFolder, out string resolvedExecutable));

        Assert.Equal(folder, resolvedFolder);
        Assert.Equal(executable, resolvedExecutable, ignoreCase: true);
    }

    [Fact]
    public void RejectsFoldersWithoutARootDefaultExecutable()
    {
        string folder = Path.Combine(_root, "No Root Executable");
        string nested = Path.Combine(folder, "nested");
        Directory.CreateDirectory(nested);
        File.WriteAllBytes(Path.Combine(nested, "default.xbe"), [0]);
        File.WriteAllBytes(Path.Combine(folder, "other.xbe"), [0]);

        Assert.False(XboxGameFolder.TryResolve(folder, out _, out _));
        Assert.False(XboxGameFolder.TryResolve(Path.Combine(folder, "other.xbe"), out _, out _));
        Assert.False(XboxGameFolder.TryResolve(Path.Combine(_root, "missing"), out _, out _));
        Assert.False(XboxGameFolder.TryResolve(null, out _, out _));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder must not fail a test run.
        }
    }
}
