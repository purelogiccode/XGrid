using System.Collections.Generic;
using XGrid.Core.Xemu;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Turns a core's reported capabilities into the renderer choices the settings
/// page offers. A build without Vulkan must not offer it: selecting it only
/// makes the core log a fallback while the shell keeps claiming Vulkan.
/// </summary>
public static class RendererChoices
{
    /// <summary>Returns the renderer keys to offer, best first.</summary>
    /// <param name="capabilities">Core capabilities, or null when unknown.</param>
    /// <returns>The keys, always including OpenGL and the null renderer.</returns>
    public static IReadOnlyList<string> Keys(CoreCapabilities? capabilities)
    {
        if (capabilities is null)
        {
            // No manifest: the shell cannot prove anything is missing, so it
            // keeps offering what an older configuration may have selected.
            return [CoreCapabilities.RendererAuto, CoreCapabilities.RendererOpenGl, CoreCapabilities.RendererVulkan, CoreCapabilities.RendererNull];
        }

        var keys = new List<string> { CoreCapabilities.RendererAuto, CoreCapabilities.RendererOpenGl };
        if (capabilities.SupportsVulkan)
        {
            keys.Add(CoreCapabilities.RendererVulkan);
        }

        keys.Add(CoreCapabilities.RendererNull);
        return keys;
    }

    /// <summary>Returns the display label for a renderer key.</summary>
    /// <param name="key">Renderer key.</param>
    /// <returns>The label shown in the renderer list.</returns>
    public static string Label(string key)
    {
        return key switch
        {
            CoreCapabilities.RendererAuto => "Auto (Vulkan when available)",
            CoreCapabilities.RendererOpenGl => "OpenGL",
            CoreCapabilities.RendererVulkan => "Vulkan",
            CoreCapabilities.RendererNull => "Null (headless, no picture)",
            _ => key,
        };
    }

    /// <summary>Returns the hint under the renderer row.</summary>
    /// <param name="capabilities">Core capabilities, or null when unknown.</param>
    /// <param name="state">Last Vulkan launch state, or null when unknown.</param>
    /// <returns>The hint text.</returns>
    public static string Hint(CoreCapabilities? capabilities, RendererState? state = null)
    {
        if (capabilities is null)
        {
            return "This emulator does not report which renderers it has. Auto uses Vulkan when it starts; a failed device falls back to OpenGL.";
        }

        if (!capabilities.SupportsVulkan)
        {
            return "Auto uses OpenGL because this emulator build has no Vulkan renderer.";
        }

        if (state?.VulkanFailed == true)
        {
            string reason = string.IsNullOrWhiteSpace(state.Reason)
                ? "the device did not open"
                : state.Reason;
            return "Auto uses OpenGL because the last Vulkan launch failed: "
                + reason
                + " Select Vulkan to try it again.";
        }

        return "Auto uses Vulkan when this build has it. OpenGL and Vulkan are both built into this emulator.";
    }
}
