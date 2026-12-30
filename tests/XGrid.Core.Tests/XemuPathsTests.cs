using System;
using System.IO;
using XGrid.Core.Xemu;
using Xunit;

namespace XGrid.Core.Tests;

/// <summary>Pins the core lookup order used by the shell.</summary>
public sealed class XemuPathsTests
{
    [Fact]
    public void BuiltCoreRelativePath_PointsAtTheTrackedTreeOutput()
    {
        string expected = Path.Combine(
            "core",
            "dist",
            OperatingSystem.IsWindows() ? "XGridCore.exe" : "XGridCore");

        Assert.Equal(expected, XemuPaths.BuiltCoreRelativePath);
    }

    [Fact]
    public void PackagedCoreRelativePath_UsesTheXGridLayout()
    {
        string expected = Path.Combine(
            "core",
            "xgrid",
            OperatingSystem.IsWindows() ? "XGridCore.exe" : "XGridCore");

        Assert.Equal(expected, XemuPaths.PackagedCoreRelativePath);
    }

    [Fact]
    public void SecondaryCorePaths_UseTheXGrid2Layout()
    {
        string executable = OperatingSystem.IsWindows() ? "XGridCore2.exe" : "XGridCore2";

        Assert.Equal("XGRID_CORE2", XemuPaths.SecondaryCorePathVariable);
        Assert.Equal(
            Path.Combine("core", "xgrid2", executable),
            XemuPaths.PackagedSecondaryCoreRelativePath);
        Assert.Equal(
            Path.Combine("core", "dist", "xgrid2", executable),
            XemuPaths.BuiltSecondaryCoreRelativePath);
    }

    [Fact]
    public void CorePathVariable_IsTheXGridName()
    {
        Assert.Equal("XGRID_CORE", XemuPaths.CorePathVariable);
        Assert.Equal("XGRID_XEMU_CORE", XemuPaths.LegacyCorePathVariable);
    }

    [Fact]
    public void FindCore_PrefersAnExplicitExistingPath()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "xgrid-xemu-paths",
            Guid.NewGuid().ToString("N"));
        string core = Path.Combine(directory, OperatingSystem.IsWindows() ? "XGridCore.exe" : "XGridCore");
        Directory.CreateDirectory(directory);
        File.WriteAllText(core, string.Empty);
        try
        {
            Assert.Equal(Path.GetFullPath(core), XemuPaths.FindCore(core));
        }
        finally
        {
            File.Delete(core);
            Directory.Delete(directory);
        }
    }

    [Fact]
    public void FindSecondaryCore_PrefersAnExplicitExistingPath()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "xgrid-xemu-paths",
            Guid.NewGuid().ToString("N"));
        string core = Path.Combine(directory, OperatingSystem.IsWindows() ? "XGridCore2.exe" : "XGridCore2");
        Directory.CreateDirectory(directory);
        File.WriteAllText(core, string.Empty);
        try
        {
            Assert.Equal(Path.GetFullPath(core), XemuPaths.FindSecondaryCore(core));
        }
        finally
        {
            File.Delete(core);
            Directory.Delete(directory);
        }
    }

    [Fact]
    public void ResolveCore_PrimaryIgnoresTheExplicitPath()
    {
        string directory = CreateCoreDirectory(out string explicitPath, out string coreName);
        try
        {
            Assert.Equal(
                XemuPaths.FindCore(),
                XemuPaths.ResolveCore(explicitPath, "primary"));
        }
        finally
        {
            CleanupCoreDirectory(directory, coreName);
        }
    }

    [Fact]
    public void ResolveCore_ExplicitRequiresAnExistingBinary()
    {
        string directory = CreateCoreDirectory(out string explicitPath, out string coreName);
        try
        {
            string missing = Path.Combine(directory, "missing", coreName);

            Assert.Equal(
                Path.GetFullPath(explicitPath),
                XemuPaths.ResolveCore(explicitPath, "explicit"));
            Assert.Equal(
                Path.GetFullPath(explicitPath),
                XemuPaths.ResolveCore(explicitPath, " EXPLICIT "));
            Assert.Null(XemuPaths.ResolveCore(missing, "explicit"));
            Assert.Null(XemuPaths.ResolveCore(null, "explicit"));
            Assert.Null(XemuPaths.ResolveCore(string.Empty, "explicit"));
        }
        finally
        {
            CleanupCoreDirectory(directory, coreName);
        }
    }

    [Fact]
    public void ResolveCore_AutoKeepsTheLegacyExplicitFallback()
    {
        string directory = CreateCoreDirectory(out string explicitPath, out string coreName);
        try
        {
            string missing = Path.Combine(directory, "missing", coreName);

            Assert.Equal(
                Path.GetFullPath(explicitPath),
                XemuPaths.ResolveCore(explicitPath, "auto"));
            Assert.Equal(
                Path.GetFullPath(explicitPath),
                XemuPaths.ResolveCore(explicitPath, null));
            Assert.Equal(XemuPaths.FindCore(), XemuPaths.ResolveCore(missing, "auto"));
        }
        finally
        {
            CleanupCoreDirectory(directory, coreName);
        }
    }

    [Fact]
    public void ResolveCore_SecondaryUsesTheSecondaryLookup()
    {
        string directory = CreateCoreDirectory(out string explicitPath, out string coreName);
        try
        {
            Assert.Equal(
                XemuPaths.FindSecondaryCore(),
                XemuPaths.ResolveCore(explicitPath, "secondary"));
        }
        finally
        {
            CleanupCoreDirectory(directory, coreName);
        }
    }

    private static string CreateCoreDirectory(out string corePath, out string coreName)
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "xgrid-xemu-paths",
            Guid.NewGuid().ToString("N"));
        coreName = OperatingSystem.IsWindows() ? "XGridCore.exe" : "XGridCore";
        corePath = Path.Combine(directory, coreName);
        Directory.CreateDirectory(directory);
        File.WriteAllText(corePath, string.Empty);
        return directory;
    }

    private static void CleanupCoreDirectory(string directory, string coreName)
    {
        string corePath = Path.Combine(directory, coreName);
        if (File.Exists(corePath))
        {
            File.Delete(corePath);
        }

        if (Directory.Exists(directory))
        {
            Directory.Delete(directory);
        }
    }
}
