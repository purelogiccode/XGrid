using System;
using System.IO;
using XGrid.Core.Xemu;
using Xunit;

namespace XGrid.Core.Tests;

/// <summary>
/// Pins the manifest the core build writes beside the emulator. The shell hides
/// renderers this file says are missing, so an unreadable manifest must read as
/// "unknown" instead of throwing.
/// </summary>
public sealed class CoreCapabilitiesTests : IDisposable
{
    private readonly string _directory;

    public CoreCapabilitiesTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "xgrid-core-capabilities-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void Read_ReportsTheRenderersTheBuildLists()
    {
        string core = Core();
        Manifest("""{"core":"xgrid","version":"0.8.139","build":"abc123","renderers":["OPENGL","NULL"]}""");

        CoreCapabilities? capabilities = CoreCapabilities.Read(core);

        Assert.NotNull(capabilities);
        Assert.Equal(CoreCapabilities.CoreXGrid, capabilities.Core);
        Assert.False(capabilities.IsXBased);
        Assert.Equal("0.8.139", capabilities.Version);
        Assert.Equal("abc123", capabilities.Build);
        Assert.False(capabilities.SupportsVulkan);
        Assert.True(capabilities.Has(CoreCapabilities.RendererOpenGl));
        Assert.True(capabilities.Has(CoreCapabilities.RendererNull));
    }

    [Fact]
    public void Read_ReportsTheXBasedCoreAndFeatures()
    {
        string core = Core();
        Manifest("""{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","Input"]}""");

        CoreCapabilities? capabilities = CoreCapabilities.Read(core);

        Assert.NotNull(capabilities);
        Assert.Equal(CoreCapabilities.CoreXBased, capabilities.Core);
        Assert.True(capabilities.IsXBased);
        Assert.True(capabilities.SupportsVulkan);
        Assert.Equal(["playback", "present", "input"], capabilities.Features);
        Assert.True(capabilities.HasFeature("PLAYBACK"));
        Assert.False(capabilities.HasFeature("save-states"));
    }

    [Fact]
    public void HeadlessSupport_IsPrimaryByDefaultAndGatedForXBased()
    {
        CoreCapabilities primary = ManifestCapabilities(
            """{"core":"xgrid","version":"0.8.139","renderers":["OPENGL"]}""");
        CoreCapabilities core2 = ManifestCapabilities(
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback","present"]}""");
        CoreCapabilities core2WithHeadless = ManifestCapabilities(
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback","headless"]}""");

        Assert.True(primary.SupportsHeadless);
        Assert.Null(CoreCapabilities.DescribeHeadlessUnsupported(primary));
        Assert.False(core2.SupportsHeadless);
        string? unsupported = CoreCapabilities.DescribeHeadlessUnsupported(core2);
        Assert.NotNull(unsupported);
        Assert.Contains("secondary xbased core", unsupported, StringComparison.Ordinal);
        Assert.Contains("headless", unsupported, StringComparison.Ordinal);
        Assert.Contains("primary core", unsupported, StringComparison.Ordinal);
        Assert.True(core2WithHeadless.SupportsHeadless);
        Assert.Null(CoreCapabilities.DescribeHeadlessUnsupported(core2WithHeadless));
        Assert.Null(CoreCapabilities.DescribeHeadlessUnsupported((CoreCapabilities?)null));
        Assert.Null(CoreCapabilities.DescribeHeadlessUnsupported((string?)null));
    }

    [Fact]
    public void Read_WithoutABuildFieldReportsAnEmptyBuild()
    {
        Manifest("""{"version":"0.8.139","renderers":["OPENGL"]}""");

        CoreCapabilities? capabilities = CoreCapabilities.ReadFromDirectory(_directory);

        Assert.NotNull(capabilities);
        Assert.Equal(CoreCapabilities.CoreXGrid, capabilities.Core);
        Assert.Equal(string.Empty, capabilities.Build);
        Assert.Empty(capabilities.Features);
    }

    [Fact]
    public void Read_ReportsVulkanWhenTheBuildHasIt()
    {
        Manifest("""{"version":"0.8.139","renderers":["OPENGL","VULKAN","NULL"]}""");

        CoreCapabilities? capabilities = CoreCapabilities.ReadFromDirectory(_directory);

        Assert.NotNull(capabilities);
        Assert.True(capabilities.SupportsVulkan);
    }

    [Fact]
    public void Read_ReportsOnlyTheRenderersTheBuildLists()
    {
        Manifest("""{"version":"0.8.139","renderers":["OPENGL","VULKAN","NULL"]}""");

        CoreCapabilities? capabilities = CoreCapabilities.ReadFromDirectory(_directory);

        Assert.NotNull(capabilities);
        Assert.True(capabilities.Has(CoreCapabilities.RendererOpenGl));
        Assert.True(capabilities.SupportsVulkan);
        Assert.True(capabilities.Has(CoreCapabilities.RendererNull));
    }

    [Fact]
    public void Read_NormalizesLowercaseRendererKeys()
    {
        Manifest("""{"version":"0.8.139","renderers":["opengl","vulkan","null"]}""");

        CoreCapabilities? capabilities = CoreCapabilities.ReadFromDirectory(_directory);

        Assert.NotNull(capabilities);
        Assert.True(capabilities.SupportsVulkan);
        Assert.True(capabilities.Has(CoreCapabilities.RendererOpenGl));
    }

    [Fact]
    public void Read_WithoutAManifestReportsNothing()
    {
        Assert.Null(CoreCapabilities.ReadFromDirectory(_directory));
        Assert.Null(CoreCapabilities.Read(Path.Combine(_directory, "XGridCore.exe")));
        Assert.Null(CoreCapabilities.Read(null));
    }

    [Fact]
    public void Read_WithAMalformedManifestReportsNothing()
    {
        Manifest("{ this is not json");

        Assert.Null(CoreCapabilities.ReadFromDirectory(_directory));
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private string Core()
    {
        string path = Path.Combine(_directory, OperatingSystem.IsWindows() ? "XGridCore.exe" : "XGridCore");
        File.WriteAllBytes(path, []);
        return path;
    }

    private void Manifest(string json)
    {
        File.WriteAllText(Path.Combine(_directory, CoreCapabilities.FileName), json);
    }

    private CoreCapabilities ManifestCapabilities(string json)
    {
        Manifest(json);
        return CoreCapabilities.ReadFromDirectory(_directory)
               ?? throw new InvalidOperationException("The manifest did not parse.");
    }
}
