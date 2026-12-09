using System;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the renderer restart decision for a failed Vulkan launch.</summary>
public sealed class RendererFallbackTests
{
    [Theory]
    [InlineData("Failed to initialize Vulkan renderer: Failed to find a suitable GPU")]
    [InlineData("Available physical devices:\nFailed to create logical device (-3)")]
    [InlineData("vk_result = -9 at ../hw/xbox/nv2a/pgraph/vk/buffer.c:32")]
    [InlineData("vk_result = -4 at ../hw/xbox/nv2a/pgraph/vk/command.c:106")]
    [InlineData("VK_ERROR_DEVICE_LOST")]
    [InlineData("VK_ERROR_INCOMPATIBLE_DRIVER")]
    [InlineData("Failed to create main window: Installed Vulkan doesn't implement the VK_KHR_surface extension")]
    public void ShouldRestartWithOpenGl_RecognizesVulkanStartupFailures(string tail)
    {
        Assert.True(RendererFallback.ShouldRestartWithOpenGl(
            GraphicsSettings.RendererVulkan, tail, TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void ShouldRestartWithOpenGl_TreatsAnEarlyVulkanExitAsADeviceFailure()
    {
        Assert.True(RendererFallback.ShouldRestartWithOpenGl(
            GraphicsSettings.RendererVulkan, string.Empty, TimeSpan.FromMilliseconds(700)));
    }

    [Fact]
    public void ShouldRestartWithOpenGl_IgnoresNonVulkanLaunches()
    {
        Assert.False(RendererFallback.ShouldRestartWithOpenGl(
            GraphicsSettings.RendererOpenGl,
            "Failed to initialize Vulkan renderer",
            TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void ShouldRestartWithOpenGl_IgnoresUnrelatedLateFaults()
    {
        Assert.False(RendererFallback.ShouldRestartWithOpenGl(
            GraphicsSettings.RendererVulkan,
            "The emulator exited unexpectedly",
            TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void ShouldRestartWithOpenGl_RequiresALogTailForALateFault()
    {
        Assert.False(RendererFallback.ShouldRestartWithOpenGl(
            GraphicsSettings.RendererVulkan, null, TimeSpan.FromMinutes(5)));
        Assert.False(RendererFallback.ShouldRestartWithOpenGl(
            GraphicsSettings.RendererVulkan, "   ", TimeSpan.FromMinutes(5)));
    }
}
