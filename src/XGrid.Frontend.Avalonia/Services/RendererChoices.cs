using System;
using System.Collections.Generic;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;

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

        if (capabilities.IsXBased)
        {
            var xbasedKeys = new List<string> { CoreCapabilities.RendererAuto };
            if (capabilities.SupportsVulkan)
            {
                xbasedKeys.Add(CoreCapabilities.RendererVulkan);
            }

            return xbasedKeys;
        }

        var keys = new List<string> { CoreCapabilities.RendererAuto, CoreCapabilities.RendererOpenGl };
        if (capabilities.SupportsVulkan)
        {
            keys.Add(CoreCapabilities.RendererVulkan);
        }

        keys.Add(CoreCapabilities.RendererNull);
        return keys;
    }

    /// <summary>
    /// Returns the renderer keys for the core that would launch a title,
    /// honoring a per-title Core override or the global selection when
    /// inherited.
    /// </summary>
    /// <param name="settings">Saved global settings.</param>
    /// <param name="perTitleCore">Per-title Core id, or null/empty to inherit.</param>
    /// <returns>The renderer keys the resolved core reports.</returns>
    public static IReadOnlyList<string> KeysForSelection(EmulatorSettings settings, string? perTitleCore)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string selection = NullSafe.Text(perTitleCore).Trim().ToLowerInvariant() switch
        {
            CoreCapabilities.CoreXBased => EmulatorSettings.CoreSelectionSecondary,
            CoreCapabilities.CoreXGrid => EmulatorSettings.CoreSelectionPrimary,
            _ => settings.CoreSelection,
        };
        CoreCapabilities? capabilities = CoreCapabilities.Read(
            XemuPaths.ResolveCore(settings.XemuCorePath, selection));
        return Keys(capabilities);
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

    /// <summary>
    /// Returns the user-facing notice for a resolved renderer, or null when
    /// the requested renderer is used as configured.
    /// </summary>
    /// <param name="requested">Configured renderer key.</param>
    /// <param name="effective">Renderer the launch plan resolved to.</param>
    /// <param name="capabilities">Core capabilities, or null when unknown.</param>
    /// <param name="state">Last Vulkan launch state, or null when unknown.</param>
    /// <returns>The notice text, or null when no fallback occurred.</returns>
    public static string? ResolutionNotice(string requested, string effective,
                                            CoreCapabilities? capabilities,
                                            RendererState? state)
    {
        if (string.Equals(requested, effective, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (string.Equals(requested, CoreCapabilities.RendererAuto,
                          StringComparison.OrdinalIgnoreCase))
        {
            if (capabilities?.SupportsVulkan == true && state?.VulkanFailed == true)
            {
                string reason = string.IsNullOrWhiteSpace(state.Reason)
                    ? "the device did not open"
                    : state.Reason;
                return "Auto uses OpenGL because the last Vulkan launch failed: "
                    + reason
                    + " Select Vulkan to try it again.";
            }

            if (capabilities is null)
            {
                return "Auto uses OpenGL because this emulator does not report renderer support.";
            }

            return capabilities.SupportsVulkan
                ? "Auto uses OpenGL because Vulkan could not be selected."
                : "Auto uses OpenGL because this emulator build has no Vulkan renderer.";
        }

        return requested + " is not available in this emulator build; using "
            + effective + ".";
    }

    /// <summary>
    /// Returns whether a renderer resolution notice is a warning rather than
    /// an informational explanation of the normal Auto choice.
    /// </summary>
    /// <param name="requested">Configured renderer key.</param>
    /// <param name="capabilities">Core capabilities, or null when unknown.</param>
    /// <param name="state">Last Vulkan launch state, or null when unknown.</param>
    /// <returns>True when the fallback deserves warning severity.</returns>
    public static bool IsResolutionWarning(string requested,
                                           CoreCapabilities? capabilities,
                                           RendererState? state)
    {
        if (!string.Equals(requested, CoreCapabilities.RendererAuto,
                           StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return capabilities?.SupportsVulkan == true && state?.VulkanFailed == true;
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

        if (capabilities.IsXBased)
        {
            return "The secondary xbased core renders with Vulkan.";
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
