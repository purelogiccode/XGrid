using System;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Detects a Vulkan device-initialization failure so the shell can restart the
/// launch with OpenGL. A Vulkan launch has no GL context, so the fallback is a
/// new process launch.
/// </summary>
internal static class RendererFallback
{
    private static readonly string[] VulkanFailureMarkers =
    [
        "Failed to initialize Vulkan renderer",
        "Failed to create main window",
        "Failed to find GPUs with Vulkan support",
        "Failed to find a suitable GPU",
        "Failed to create instance",
        "Failed to create logical device",
        "Vulkan 1.1 or higher is required",
        "VK_KHR_surface",
        "VK_KHR_swapchain",
        "Device does not support required feature",
        "Device does not support required features",
        "required device extension not found",
        "required texture format not supported",
        "vk_result = -",
        "vk_result = -4",
        "VK_ERROR_DEVICE_LOST",
        "VK_ERROR_INCOMPATIBLE_DRIVER",
        "VK_ERROR_INITIALIZATION_FAILED",
    ];

    /// <summary>
    /// Returns true when a Vulkan launch failed before the device was usable
    /// and a restart with OpenGL is the recovery path.
    /// </summary>
    /// <param name="renderer">The renderer the failed launch asked for.</param>
    /// <param name="logTail">The final core log lines.</param>
    /// <param name="uptime">How long the failed core ran.</param>
    internal static bool ShouldRestartWithOpenGl(string? renderer, string? logTail,
                                                 TimeSpan uptime)
    {
        if (!string.Equals(renderer, GraphicsSettings.RendererVulkan,
                           StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        /*
         * Device creation is one of the first things a Vulkan launch does. An
         * early non-zero exit is the reliable signal on hosts where the core
         * log is not captured; the markers below cover a later, explicit
         * initialization failure when the log is available.
         */
        if (uptime < TimeSpan.FromSeconds(5))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(logTail))
        {
            return false;
        }

        foreach (string marker in VulkanFailureMarkers)
        {
            if (logTail.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
