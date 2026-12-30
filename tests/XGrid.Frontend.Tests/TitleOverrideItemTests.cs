using System;
using System.Linq;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.ViewModels;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the settings row for a per-title override: the "inherit" entries map
/// to null members, persisted values survive the round trip, and the renderer
/// choices follow what the selected core reports.
/// </summary>
public sealed class TitleOverrideItemTests
{
    [Fact]
    public void InheritSelectionsMapToNullMembers()
    {
        var item = new TitleOverrideItem(
            "title:4D530002",
            new TitleOverride(),
            _ => { },
            ["OPENGL", "NULL"]);

        TitleOverride value = item.ToOverride();

        Assert.Null(value.RamMb);
        Assert.Null(value.Graphics);
        Assert.Null(value.Filter);
        Assert.True(value.IsEmpty);
    }

    [Fact]
    public void PersistedValuesRoundTripThroughTheRow()
    {
        var item = new TitleOverrideItem(
            @"C:\games\a.iso",
            new TitleOverride
            {
                RamMb = 128,
                CpuClock = XemuCpuClock.Stock,
                Renderer = GraphicsSettings.RendererVulkan,
                Filtering = GraphicsSettings.FilterNearest,
                Filter = "crt",
            },
            _ => { },
            ["OPENGL", "VULKAN", "NULL"]);

        TitleOverride value = item.ToOverride();

        Assert.Equal(128, value.RamMb);
        Assert.Equal(XemuCpuClock.Stock, value.CpuClock);
        Assert.NotNull(value.Graphics);
        Assert.Equal(GraphicsSettings.RendererVulkan, value.Graphics.Renderer);
        Assert.Equal(GraphicsSettings.FilterNearest, value.Graphics.Filtering);
        Assert.Equal("crt", value.Filter);
    }

    [Fact]
    public void Experimental256MbRoundTripsThroughTheRow()
    {
        var item = new TitleOverrideItem(
            @"C:\games\a.iso",
            new TitleOverride { RamMb = 256 },
            _ => { },
            ["OPENGL", "NULL"]);

        TitleOverride value = item.ToOverride();

        Assert.Equal(256, value.RamMb);
    }

    [Fact]
    public void ExpandedFieldsSurviveShortcutChangesAndLoadFrom()
    {
        var item = new TitleOverrideItem(
            @"C:\games\a.iso",
            new TitleOverride
            {
                Graphics = new TitleGraphicsOverride
                {
                    SurfaceScale = 4,
                    VSync = true,
                },
            },
            _ => { },
            ["OPENGL", "VULKAN", "NULL"]);

        item.SelectedRenderer = item.RendererOptions.First(
            option => string.Equals(option.Key, GraphicsSettings.RendererVulkan, StringComparison.Ordinal));

        TitleOverride value = item.ToOverride();
        Assert.NotNull(value.Graphics);
        Assert.Equal(GraphicsSettings.RendererVulkan, value.Graphics.Renderer);
        Assert.Equal(4, value.Graphics.SurfaceScale);
        Assert.True(value.Graphics.VSync);

        var tuned = new TitleOverride
        {
            RamMb = 128,
            Graphics = new TitleGraphicsOverride { SurfaceScale = 8 },
        };
        item.LoadFrom(tuned);

        Assert.Equal("128", item.SelectedRam.Key);
        Assert.Contains("128 MB", item.Summary, StringComparison.Ordinal);
        Assert.Contains("custom graphics", item.Summary, StringComparison.Ordinal);
        Assert.Equal(8, item.ToOverride().Graphics!.SurfaceScale);
    }

    [Fact]
    public void RendererOptionsFollowTheCoreBuild()
    {
        var item = new TitleOverrideItem(
            @"C:\games\a.iso",
            new TitleOverride(),
            _ => { },
            ["OPENGL", "NULL"]);

        Assert.Equal(
            ["", "OPENGL", "NULL"],
            item.RendererOptions.Select(option => option.Key),
            StringComparer.Ordinal);
        Assert.Equal(
            ["", "linear", "nearest"],
            item.FilteringOptions.Select(option => option.Key),
            StringComparer.Ordinal);
        Assert.Equal(
            ["", "nearest", "bilinear", "scanline", "crt", "sharp-bilinear", "crt-curved", "bicubic", "lanczos", "scale2x", "crt-slot", "crt-shadow", "cas", "fsr"],
            item.FilterOptions.Select(option => option.Key),
            StringComparer.Ordinal);
    }

    [Fact]
    public void AnUnknownPersistedValueFallsBackToInherit()
    {
        var item = new TitleOverrideItem(
            @"C:\games\a.iso",
            new TitleOverride { Renderer = GraphicsSettings.RendererVulkan },
            _ => { },
            ["OPENGL", "NULL"]);

        Assert.Equal(string.Empty, item.SelectedRenderer.Key);
        Assert.Null(item.ToOverride().Graphics);
    }
}
