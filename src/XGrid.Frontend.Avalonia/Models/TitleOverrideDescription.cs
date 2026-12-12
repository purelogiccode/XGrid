using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using XGrid.Core.Xemu;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>
/// Builds the human-readable effective/compare text for one per-title override.
/// The same lines feed the tuning window and its copy button.
/// </summary>
public static class TitleOverrideDescription
{
    private sealed record Line(string Label, string GlobalValue, string EffectiveValue, bool Changed);

    /// <summary>
    /// Describes the effective configuration and marks each value the title
    /// replaces. The title delta is normalized on a copy, so the persisted row
    /// is never changed by a preview.
    /// </summary>
    /// <param name="title">Per-title override.</param>
    /// <param name="global">Saved global configuration.</param>
    public static string DescribeEffective(TitleOverride title, EmulatorSettings global)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(global);
        var text = new StringBuilder();
        foreach (Line line in BuildLines(title, global))
        {
            text.Append(line.Label)
                .Append(": ")
                .Append(line.EffectiveValue);
            if (line.Changed)
            {
                text.Append(" (title)");
            }

            text.AppendLine();
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>
    /// Describes only the values this title changes, with the global value in
    /// parentheses. Returns a sentence when every field is inherited.
    /// </summary>
    /// <param name="title">Per-title override.</param>
    /// <param name="global">Saved global configuration.</param>
    public static string DescribeChanges(TitleOverride title, EmulatorSettings global)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(global);
        var text = new StringBuilder();
        foreach (Line line in BuildLines(title, global))
        {
            if (!line.Changed)
            {
                continue;
            }

            text.Append(line.Label)
                .Append(": ")
                .Append(line.EffectiveValue)
                .Append(" (global ")
                .Append(line.GlobalValue)
                .AppendLine(")");
        }

        return text.Length == 0
            ? "This title inherits every tunable setting from the global configuration."
            : text.ToString().TrimEnd();
    }

    private static List<Line> BuildLines(TitleOverride title, EmulatorSettings global)
    {
        TitleOverride normalized = title.Clone();
        normalized.Normalize();
        EmulatorSettings effective = global.Clone();
        normalized.ApplyTo(effective);
        effective.Normalize();

        var lines = new List<Line>
        {
            new(
                "Guest memory",
                RamLabel(global.RamMb),
                RamLabel(effective.RamMb),
                global.RamMb != effective.RamMb),
            new(
                "Renderer",
                RendererLabel(global.Graphics.Renderer),
                RendererLabel(effective.Graphics.Renderer),
                !string.Equals(global.Graphics.Renderer, effective.Graphics.Renderer, StringComparison.Ordinal)),
            new(
                "Presentation mode",
                PresentModeLabel(global.Graphics.PresentMode),
                PresentModeLabel(effective.Graphics.PresentMode),
                !string.Equals(global.Graphics.PresentMode, effective.Graphics.PresentMode, StringComparison.Ordinal)),
            new(
                "HDR",
                BoolLabel(global.Graphics.Hdr),
                BoolLabel(effective.Graphics.Hdr),
                global.Graphics.Hdr != effective.Graphics.Hdr),
            new(
                "HDR format",
                HdrFormatLabel(global.Graphics.HdrFormat),
                HdrFormatLabel(effective.Graphics.HdrFormat),
                !string.Equals(global.Graphics.HdrFormat, effective.Graphics.HdrFormat, StringComparison.Ordinal)),
            new(
                "HDR paper white",
                NitsLabel(global.Graphics.HdrPaperWhiteNits),
                NitsLabel(effective.Graphics.HdrPaperWhiteNits),
                global.Graphics.HdrPaperWhiteNits != effective.Graphics.HdrPaperWhiteNits),
            new(
                "HDR peak white",
                NitsLabel(global.Graphics.HdrPeakNits),
                NitsLabel(effective.Graphics.HdrPeakNits),
                global.Graphics.HdrPeakNits != effective.Graphics.HdrPeakNits),
            new(
                "HDR tone map",
                ToneMapLabel(global.Graphics.HdrToneMap),
                ToneMapLabel(effective.Graphics.HdrToneMap),
                !string.Equals(global.Graphics.HdrToneMap, effective.Graphics.HdrToneMap, StringComparison.Ordinal)),
            new(
                "Surface scale",
                ScaleLabel(global.Graphics.SurfaceScale),
                ScaleLabel(effective.Graphics.SurfaceScale),
                global.Graphics.SurfaceScale != effective.Graphics.SurfaceScale),
            new(
                "Brightness",
                PercentLabel(global.Graphics.Brightness),
                PercentLabel(effective.Graphics.Brightness),
                global.Graphics.Brightness != effective.Graphics.Brightness),
            new(
                "Contrast",
                PercentLabel(global.Graphics.Contrast),
                PercentLabel(effective.Graphics.Contrast),
                global.Graphics.Contrast != effective.Graphics.Contrast),
            new(
                "Saturation",
                PercentLabel(global.Graphics.Saturation),
                PercentLabel(effective.Graphics.Saturation),
                global.Graphics.Saturation != effective.Graphics.Saturation),
            new(
                "Gamma",
                PercentLabel(global.Graphics.Gamma),
                PercentLabel(effective.Graphics.Gamma),
                global.Graphics.Gamma != effective.Graphics.Gamma),
            new(
                "Integer scale",
                BoolLabel(global.Graphics.IntegerScale),
                BoolLabel(effective.Graphics.IntegerScale),
                global.Graphics.IntegerScale != effective.Graphics.IntegerScale),
            new(
                "Overscan",
                PercentLabel(global.Graphics.Overscan),
                PercentLabel(effective.Graphics.Overscan),
                global.Graphics.Overscan != effective.Graphics.Overscan),
            new(
                "Texture filtering",
                FilteringLabel(global.Graphics.Filtering),
                FilteringLabel(effective.Graphics.Filtering),
                !string.Equals(global.Graphics.Filtering, effective.Graphics.Filtering, StringComparison.Ordinal)),
            new(
                "Presentation filter",
                FilterLabel(global.Filter),
                FilterLabel(effective.Filter),
                !string.Equals(global.Filter, effective.Filter, StringComparison.Ordinal)),
            new(
                "Startup size",
                global.Graphics.StartupSize,
                effective.Graphics.StartupSize,
                !string.Equals(global.Graphics.StartupSize, effective.Graphics.StartupSize, StringComparison.Ordinal)),
            new(
                "VSync",
                BoolLabel(global.Graphics.VSync),
                BoolLabel(effective.Graphics.VSync),
                global.Graphics.VSync != effective.Graphics.VSync),
            new(
                "Frame-rate limit",
                FrameRateLabel(global.Graphics.FrameRateLimit),
                FrameRateLabel(effective.Graphics.FrameRateLimit),
                global.Graphics.FrameRateLimit != effective.Graphics.FrameRateLimit),
            new(
                "Frame skip",
                BoolLabel(global.Graphics.FrameSkip),
                BoolLabel(effective.Graphics.FrameSkip),
                global.Graphics.FrameSkip != effective.Graphics.FrameSkip),
            new(
                "Fullscreen on startup",
                BoolLabel(global.Graphics.FullscreenOnStartup),
                BoolLabel(effective.Graphics.FullscreenOnStartup),
                global.Graphics.FullscreenOnStartup != effective.Graphics.FullscreenOnStartup),
            new(
                "Exclusive fullscreen",
                BoolLabel(global.Graphics.FullscreenExclusive),
                BoolLabel(effective.Graphics.FullscreenExclusive),
                global.Graphics.FullscreenExclusive != effective.Graphics.FullscreenExclusive),
            new(
                "Aspect ratio",
                AspectLabel(global.Graphics.AspectRatio),
                AspectLabel(effective.Graphics.AspectRatio),
                !string.Equals(global.Graphics.AspectRatio, effective.Graphics.AspectRatio, StringComparison.Ordinal)),
            new(
                "Fit",
                FitLabel(global.Graphics.Fit),
                FitLabel(effective.Graphics.Fit),
                !string.Equals(global.Graphics.Fit, effective.Graphics.Fit, StringComparison.Ordinal)),
            new(
                "AV pack",
                global.Graphics.AvPack,
                effective.Graphics.AvPack,
                !string.Equals(global.Graphics.AvPack, effective.Graphics.AvPack, StringComparison.Ordinal)),
            new(
                "Input profile",
                "Global profile",
                normalized.Input is null ? "Global profile" : "Title profile",
                normalized.Input is not null),
        };
        return lines;
    }

    private static string RamLabel(int megabytes)
    {
        return megabytes.ToString(CultureInfo.InvariantCulture) + " MB";
    }

    private static string RendererLabel(string key)
    {
        return key switch
        {
            GraphicsSettings.RendererAuto => "Auto",
            GraphicsSettings.RendererOpenGl => "OpenGL",
            GraphicsSettings.RendererVulkan => "Vulkan",
            GraphicsSettings.RendererNull => "Null",
            _ => key,
        };
    }

    private static string PresentModeLabel(string key)
    {
        return key switch
        {
            GraphicsSettings.PresentModeAuto => "Auto",
            GraphicsSettings.PresentModeVsync => "VSync",
            GraphicsSettings.PresentModeMailbox => "Mailbox",
            GraphicsSettings.PresentModeImmediate => "Immediate",
            GraphicsSettings.PresentModeVrr => "Variable refresh",
            _ => key,
        };
    }

    private static string HdrFormatLabel(string key)
    {
        return string.Equals(key, GraphicsSettings.HdrFormatScRgb, StringComparison.Ordinal)
            ? "scRGB"
            : "HDR10";
    }

    private static string ToneMapLabel(string key)
    {
        return string.Equals(key, GraphicsSettings.ToneMapSoft, StringComparison.Ordinal)
            ? "Soft roll-off"
            : "Clip";
    }

    private static string FilteringLabel(string key)
    {
        return string.Equals(key, GraphicsSettings.FilterNearest, StringComparison.Ordinal)
            ? "Nearest"
            : "Linear";
    }

    private static string FilterLabel(string key)
    {
        foreach ((string candidate, string label) in XemuPresentationFilter.All)
        {
            if (string.Equals(candidate, key, StringComparison.Ordinal))
            {
                return label;
            }
        }

        return key;
    }

    private static string AspectLabel(string key)
    {
        return key switch
        {
            "native" => "Native",
            "4x3" => "4:3",
            "16x9" => "16:9",
            _ => "Auto",
        };
    }

    private static string FitLabel(string key)
    {
        return key switch
        {
            "center" => "Center",
            "stretch" => "Stretch",
            _ => "Scale",
        };
    }

    private static string BoolLabel(bool value)
    {
        return value ? "On" : "Off";
    }

    private static string PercentLabel(int value)
    {
        return value.ToString(CultureInfo.InvariantCulture) + "%";
    }

    private static string NitsLabel(int value)
    {
        return value == GraphicsSettings.HdrPaperWhiteAuto
            ? "Auto"
            : value.ToString(CultureInfo.InvariantCulture) + " nits";
    }

    private static string ScaleLabel(int value)
    {
        return value.ToString(CultureInfo.InvariantCulture) + "x";
    }

    private static string FrameRateLabel(int value)
    {
        return value == 0
            ? "Unlimited"
            : value.ToString(CultureInfo.InvariantCulture) + " fps";
    }
}
