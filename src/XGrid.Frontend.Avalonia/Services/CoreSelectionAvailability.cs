using System;
using System.IO;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Formats the Settings availability line for the selected core and its
/// manifest. Kept pure so missing-file and manifest diagnostics are testable.
/// </summary>
public static class CoreSelectionAvailability
{
    /// <summary>Builds the availability text shown under the core selector.</summary>
    /// <param name="capabilities">Manifest read beside the resolved binary, or null.</param>
    /// <param name="selection">Selected key: primary, secondary, explicit or auto.</param>
    /// <param name="corePath">Resolved core path, or null when nothing was found.</param>
    /// <returns>A short diagnostic line, followed by the resolved path when found.</returns>
    public static string Describe(CoreCapabilities? capabilities, string? selection, string? corePath)
    {
        string normalized = (selection ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(corePath))
        {
            if (string.Equals(normalized, "secondary", StringComparison.Ordinal))
            {
                return "The " + EmulatorSettings.HleCoreLabel
                       + " binary (XGridCore2) was not found. Build it or choose another core.";
            }

            if (string.Equals(normalized, "explicit", StringComparison.Ordinal))
            {
                return "The explicit core binary was not found. Choose an existing path in Settings.";
            }

            return "The " + EmulatorSettings.LleCoreLabel + " binary (XGridCore) was not found.";
        }

        string kind;
        if (capabilities is null)
        {
            string selectedKind = string.Equals(normalized, "secondary", StringComparison.Ordinal)
                ? EmulatorSettings.HleCoreLabel
                : string.Equals(normalized, "explicit", StringComparison.Ordinal)
                    ? "Explicit core"
                    : EmulatorSettings.LleCoreLabel;
            kind = selectedKind + " (manifest not found)";
        }
        else if (capabilities.IsXBased)
        {
            kind = EmulatorSettings.HleCoreLabel;
        }
        else if (string.Equals(capabilities.Core, CoreCapabilities.CoreXGrid, StringComparison.Ordinal))
        {
            kind = EmulatorSettings.LleCoreLabel;
        }
        else
        {
            kind = capabilities.Core;
        }

        string version = capabilities is { Version.Length: > 0 } ? " " + capabilities.Version : string.Empty;
        string build = capabilities is { Build.Length: > 0 } ? " (" + capabilities.Build + ")" : string.Empty;
        return kind + version + build + Environment.NewLine + Path.GetFullPath(corePath);
    }
}
