using System;
using System.Collections.Generic;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Formats the core id, manifest version, build and feature list for About,
/// Activity, session metadata and diagnostics exports.
/// </summary>
public static class CoreIdentity
{
    /// <summary>Returns the short user-facing name for a core.</summary>
    /// <param name="capabilities">Manifest capabilities, or null.</param>
    /// <param name="coreId">Known core id when no manifest is readable.</param>
    /// <returns><c>HLE (High Level Emulation Core)</c>, <c>LLE (Low Level Emulation Core)</c> or a manifest id.</returns>
    public static string Label(CoreCapabilities? capabilities, string? coreId = null)
    {
        if (capabilities?.IsXBased == true
            || string.Equals(coreId, CoreCapabilities.CoreXBased, StringComparison.OrdinalIgnoreCase))
        {
            return EmulatorSettings.HleCoreLabel;
        }

        if (capabilities is not null
            && !string.Equals(capabilities.Core, CoreCapabilities.CoreXGrid, StringComparison.OrdinalIgnoreCase))
        {
            return capabilities.Core;
        }

        if (capabilities is not null)
        {
            return EmulatorSettings.LleCoreLabel;
        }

        return string.IsNullOrWhiteSpace(coreId) ? "Core" : EmulatorSettings.LleCoreLabel;
    }

    /// <summary>Formats the core name, manifest version and build.</summary>
    /// <param name="capabilities">Manifest capabilities, or null.</param>
    /// <param name="coreId">Known core id when no manifest is readable.</param>
    /// <returns>A one-line identity such as <c>HLE (High Level Emulation Core) 1.4.10 (abc123)</c>.</returns>
    public static string Describe(CoreCapabilities? capabilities, string? coreId = null)
    {
        string label = Label(capabilities, coreId);
        if (capabilities is null)
        {
            return label + " (manifest not found)";
        }

        string version = capabilities.Version.Length > 0 ? " " + capabilities.Version : string.Empty;
        string build = capabilities.Build.Length > 0 ? " (" + capabilities.Build + ")" : string.Empty;
        return label + version + build;
    }

    /// <summary>Formats the manifest feature list for diagnostics.</summary>
    /// <param name="capabilities">Manifest capabilities, or null.</param>
    /// <returns>A readable feature list, or an explanation when absent.</returns>
    public static string Features(CoreCapabilities? capabilities)
    {
        if (capabilities is null)
        {
            return "manifest not found";
        }

        if (capabilities.Features.Count == 0)
        {
            return capabilities.IsXBased
                ? "none declared"
                : EmulatorSettings.LleCoreLabel + " defaults";
        }

        var list = new List<string>(capabilities.Features.Count);
        foreach (string feature in capabilities.Features)
        {
            list.Add(feature);
        }

        return string.Join(", ", list);
    }
}
