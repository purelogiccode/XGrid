using System;
using System.IO;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins what the settings page offers for a given core build. A build without
/// Vulkan must not list it: selecting it only makes the core log a fallback
/// while the shell keeps claiming Vulkan.
/// </summary>
public sealed class RendererChoicesTests : IDisposable
{
    private readonly string _directory;

    public RendererChoicesTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "xgrid-renderer-choices-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void Keys_IncludeVulkanOnlyWhenTheBuildReportsIt()
    {
        CoreCapabilities without = Read("""{"renderers":["OPENGL","NULL"]}""");
        CoreCapabilities with = Read("""{"renderers":["OPENGL","VULKAN","NULL"]}""");

        Assert.Equal(
            [CoreCapabilities.RendererAuto, CoreCapabilities.RendererOpenGl, CoreCapabilities.RendererNull],
            RendererChoices.Keys(without));
        Assert.Equal(
            [CoreCapabilities.RendererAuto, CoreCapabilities.RendererOpenGl, CoreCapabilities.RendererVulkan, CoreCapabilities.RendererNull],
            RendererChoices.Keys(with));
    }

    [Fact]
    public void Keys_OfferOpenGlVulkanAndNull()
    {
        CoreCapabilities with = Read("""{"renderers":["OPENGL","VULKAN","NULL"]}""");
        CoreCapabilities without = Read("""{"renderers":["OPENGL","NULL"]}""");

        Assert.Equal(
            [CoreCapabilities.RendererAuto, CoreCapabilities.RendererOpenGl, CoreCapabilities.RendererVulkan, CoreCapabilities.RendererNull],
            RendererChoices.Keys(with));
        Assert.Equal(
            [CoreCapabilities.RendererAuto, CoreCapabilities.RendererOpenGl, CoreCapabilities.RendererNull],
            RendererChoices.Keys(without));
    }

    [Fact]
    public void Keys_ForTheXBasedCoreOfferOnlyVulkanAndAuto()
    {
        CoreCapabilities xbased = Read("""{"core":"xbased","renderers":["VULKAN"]}""");

        Assert.Equal(
            [CoreCapabilities.RendererAuto, CoreCapabilities.RendererVulkan],
            RendererChoices.Keys(xbased));
        Assert.Contains("Vulkan", RendererChoices.Hint(xbased), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void KeysForSelection_ReadsTheConfiguredCoreManifest()
    {
        File.WriteAllText(
            Path.Combine(_directory, CoreCapabilities.FileName),
            """{"core":"xbased","renderers":["VULKAN"]}""");
        string core = Path.Combine(_directory, "XGridCore2.exe");
        File.WriteAllBytes(core, []);
        var settings = new EmulatorSettings
        {
            CoreSelection = EmulatorSettings.CoreSelectionExplicit,
            XemuCorePath = core,
        };

        Assert.Equal(
            [CoreCapabilities.RendererAuto, CoreCapabilities.RendererVulkan],
            RendererChoices.KeysForSelection(settings, null));
        Assert.Equal(
            [CoreCapabilities.RendererAuto, CoreCapabilities.RendererVulkan],
            RendererChoices.KeysForSelection(settings, "unknown"));
    }

    [Fact]
    public void Keys_KeepVulkanWhenTheCoreDoesNotReport()
    {
        // No manifest: the shell cannot prove Vulkan is missing, so an older
        // configuration that selected it is not silently rewritten here.
        Assert.Contains(
            CoreCapabilities.RendererVulkan,
            RendererChoices.Keys(null),
            StringComparer.Ordinal);
    }

    [Fact]
    public void Hint_SaysWhyVulkanIsNotOffered()
    {
        CoreCapabilities without = Read("""{"renderers":["OPENGL","NULL"]}""");
        CoreCapabilities with = Read("""{"renderers":["OPENGL","VULKAN","NULL"]}""");

        Assert.Contains("no Vulkan", RendererChoices.Hint(without), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("no Vulkan", RendererChoices.Hint(with), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("falls back", RendererChoices.Hint(null), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "last Vulkan launch failed",
            RendererChoices.Hint(with, new RendererState(true, "device lost")),
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "device lost",
            RendererChoices.Hint(with, new RendererState(true, "device lost")),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ResolutionNotice_ExplainsOnlyRealFallbacks()
    {
        CoreCapabilities without = Read("""{"renderers":["OPENGL","NULL"]}""");
        CoreCapabilities with = Read("""{"renderers":["OPENGL","VULKAN","NULL"]}""");

        Assert.Null(RendererChoices.ResolutionNotice(
            CoreCapabilities.RendererOpenGl, CoreCapabilities.RendererOpenGl, without, null));
        Assert.Equal(
            "Auto uses OpenGL because this emulator build has no Vulkan renderer.",
            RendererChoices.ResolutionNotice(
                CoreCapabilities.RendererAuto, CoreCapabilities.RendererOpenGl, without, null));
        string failed = Assert.IsType<string>(RendererChoices.ResolutionNotice(
            CoreCapabilities.RendererAuto,
            CoreCapabilities.RendererOpenGl,
            with,
            new RendererState(true, "device lost")));
        Assert.Contains("last Vulkan launch failed", failed, StringComparison.Ordinal);
        Assert.Contains("device lost", failed, StringComparison.Ordinal);
        Assert.Equal(
            "VULKAN is not available in this emulator build; using OPENGL.",
            RendererChoices.ResolutionNotice(
                CoreCapabilities.RendererVulkan, CoreCapabilities.RendererOpenGl, without, null));
        Assert.Equal(
            "Auto uses OpenGL because this emulator does not report renderer support.",
            RendererChoices.ResolutionNotice(
                CoreCapabilities.RendererAuto, CoreCapabilities.RendererOpenGl, null, null));
        Assert.False(RendererChoices.IsResolutionWarning(
            CoreCapabilities.RendererAuto, without, null));
        Assert.True(RendererChoices.IsResolutionWarning(
            CoreCapabilities.RendererAuto, with, new RendererState(true, "device lost")));
        Assert.True(RendererChoices.IsResolutionWarning(
            CoreCapabilities.RendererVulkan, without, null));
    }

    [Fact]
    public void Label_NamesEveryKey()
    {
        Assert.Equal("Auto (Vulkan when available)", RendererChoices.Label(CoreCapabilities.RendererAuto));
        Assert.Equal("OpenGL", RendererChoices.Label(CoreCapabilities.RendererOpenGl));
        Assert.Equal("Vulkan", RendererChoices.Label(CoreCapabilities.RendererVulkan));
        Assert.Contains("headless", RendererChoices.Label(CoreCapabilities.RendererNull), StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private CoreCapabilities Read(string json)
    {
        File.WriteAllText(Path.Combine(_directory, CoreCapabilities.FileName), json);
        return CoreCapabilities.ReadFromDirectory(_directory)
               ?? throw new InvalidOperationException("the manifest did not parse");
    }
}
