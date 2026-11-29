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
            // Direct3D 11 appeared with the Windows core, so it is not guessed.
            return [CoreCapabilities.RendererOpenGl, CoreCapabilities.RendererVulkan, CoreCapabilities.RendererNull];
        }

        var keys = new List<string>();
        if (capabilities.Has(CoreCapabilities.RendererDirect3D11))
        {
            keys.Add(CoreCapabilities.RendererDirect3D11);
        }
        keys.Add(CoreCapabilities.RendererOpenGl);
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
            CoreCapabilities.RendererOpenGl => "OpenGL",
            CoreCapabilities.RendererVulkan => "Vulkan",
            CoreCapabilities.RendererDirect3D11 => "Direct3D 11",
            CoreCapabilities.RendererNull => "Null (headless, no picture)",
            _ => key,
        };
    }

    /// <summary>Returns the hint under the renderer row.</summary>
    /// <param name="capabilities">Core capabilities, or null when unknown.</param>
    /// <returns>The hint text.</returns>
    public static string Hint(CoreCapabilities? capabilities)
    {
        if (capabilities is null)
        {
            return "This emulator does not report which renderers it has, so Vulkan is offered but may fall back to OpenGL.";
        }

        bool hasD3D11 = capabilities.Has(CoreCapabilities.RendererDirect3D11);
        if (hasD3D11 && capabilities.SupportsVulkan)
        {
            return "Direct3D 11, OpenGL and Vulkan are built into this emulator.";
        }

        if (hasD3D11)
        {
            return "Direct3D 11 and OpenGL are built into this emulator; it has no Vulkan renderer.";
        }

        if (capabilities.SupportsVulkan)
        {
            return "OpenGL and Vulkan are built into this emulator.";
        }

        return "This emulator build has no Vulkan renderer, so Vulkan is not offered.";
    }
}
