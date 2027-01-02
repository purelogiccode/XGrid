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

    /// <summary>
    /// Describes every value set by a per-title delta, independent of the
    /// current global defaults. Used by the signed patch catalog to list the
    /// recommended settings exactly as published.
    /// </summary>
    /// <param name="title">Per-title delta.</param>
    public static string DescribeDelta(TitleOverride title)
    {
        ArgumentNullException.ThrowIfNull(title);
        TitleOverride normalized = title.Clone();
        normalized.Normalize();
        var parts = new List<string>();
        void Add(string label, string value)
        {
            parts.Add(label + ": " + value);
        }

        if (normalized.Core is { } core)
        {
            Add("Core", CoreIdLabel(core));
        }

        if (normalized.RamMb is { } ram)
        {
            Add("Guest memory", RamLabel(ram));
        }

        if (normalized.CpuClock is { } cpuClock)
        {
            Add("CPU clock", XemuCpuClock.Label(cpuClock));
        }

        if (normalized.Filter is { } filter)
        {
            Add("Presentation filter", FilterLabel(filter));
        }

        if (normalized.Graphics is { } graphics)
        {
            if (graphics.Renderer is { } renderer)
            {
                Add("Renderer", RendererLabel(renderer));
            }

            if (graphics.PresentMode is { } presentMode)
            {
                Add("Presentation mode", PresentModeLabel(presentMode));
            }

            if (graphics.Hdr is { } hdr)
            {
                Add("HDR", BoolLabel(hdr));
            }

            if (graphics.HdrFormat is { } hdrFormat)
            {
                Add("HDR format", HdrFormatLabel(hdrFormat));
            }

            if (graphics.HdrPaperWhiteNits is { } paperWhite)
            {
                Add("HDR paper white", NitsLabel(paperWhite));
            }

            if (graphics.HdrPeakNits is { } peakNits)
            {
                Add("HDR peak white", NitsLabel(peakNits));
            }

            if (graphics.HdrToneMap is { } toneMap)
            {
                Add("HDR tone map", ToneMapLabel(toneMap));
            }

            if (graphics.SurfaceScale is { } surfaceScale)
            {
                Add("Surface scale", ScaleLabel(surfaceScale));
            }

            if (graphics.Brightness is { } brightness)
            {
                Add("Brightness", PercentLabel(brightness));
            }

            if (graphics.Contrast is { } contrast)
            {
                Add("Contrast", PercentLabel(contrast));
            }

            if (graphics.Saturation is { } saturation)
            {
                Add("Saturation", PercentLabel(saturation));
            }

            if (graphics.Gamma is { } gamma)
            {
                Add("Gamma", PercentLabel(gamma));
            }

            if (graphics.IntegerScale is { } integerScale)
            {
                Add("Integer scale", BoolLabel(integerScale));
            }

            if (graphics.Overscan is { } overscan)
            {
                Add("Overscan", PercentLabel(overscan));
            }

            if (graphics.CropLeft is { } cropLeft)
            {
                Add("Crop left", CropLabel(cropLeft));
            }

            if (graphics.CropRight is { } cropRight)
            {
                Add("Crop right", CropLabel(cropRight));
            }

            if (graphics.CropTop is { } cropTop)
            {
                Add("Crop top", CropLabel(cropTop));
            }

            if (graphics.CropBottom is { } cropBottom)
            {
                Add("Crop bottom", CropLabel(cropBottom));
            }

            if (graphics.Anisotropy is { } anisotropy)
            {
                Add("Anisotropic filtering", AnisotropyLabel(anisotropy));
            }

            if (graphics.Fxaa is { } fxaa)
            {
                Add("FXAA", BoolLabel(fxaa));
            }

            if (graphics.Downsample is { } downsample)
            {
                Add("Downsampling", DownsampleLabel(downsample));
            }

            if (graphics.ShaderPreset is { } shaderPreset)
            {
                Add("Shader preset", PresetLabel(shaderPreset));
            }

            if (graphics.ShaderPresetParams is { } shaderPresetParams)
            {
                Add("Shader preset parameters", PresetParamsLabel(shaderPresetParams));
            }

            if (graphics.Filtering is { } filtering)
            {
                Add("Texture filtering", FilteringLabel(filtering));
            }

            if (!string.IsNullOrWhiteSpace(graphics.StartupSize))
            {
                Add("Startup size", graphics.StartupSize);
            }

            if (graphics.VSync is { } vsync)
            {
                Add("VSync", BoolLabel(vsync));
            }

            if (graphics.FrameRateLimit is { } frameRate)
            {
                Add("Frame-rate limit", FrameRateLabel(frameRate));
            }

            if (graphics.FrameSkip is { } frameSkip)
            {
                Add("Frame skip", BoolLabel(frameSkip));
            }

            if (graphics.FullscreenOnStartup is { } fullscreen)
            {
                Add("Fullscreen on startup", BoolLabel(fullscreen));
            }

            if (graphics.FullscreenExclusive is { } exclusive)
            {
                Add("Exclusive fullscreen", BoolLabel(exclusive));
            }

            if (graphics.AspectRatio is { } aspect)
            {
                Add("Aspect ratio", AspectLabel(aspect));
            }

            if (graphics.Fit is { } fit)
            {
                Add("Fit", FitLabel(fit));
            }

            if (!string.IsNullOrWhiteSpace(graphics.AvPack))
            {
                Add("AV pack", graphics.AvPack);
            }
        }

        if (normalized.VideoFlags is { } videoFlags)
        {
            if (videoFlags.Aspect is { } aspect)
            {
                Add("Video aspect", EepromSettings.VideoAspectLabel(aspect));
            }

            if (videoFlags.Hdtv480p is { } hdtv480p)
            {
                Add("480p", BoolLabel(hdtv480p));
            }

            if (videoFlags.Hdtv720p is { } hdtv720p)
            {
                Add("720p", BoolLabel(hdtv720p));
            }

            if (videoFlags.Hdtv1080i is { } hdtv1080i)
            {
                Add("1080i", BoolLabel(hdtv1080i));
            }

            if (videoFlags.Pal60 is { } pal60)
            {
                Add("PAL-60", BoolLabel(pal60));
            }
        }

        if (normalized.Input is not null)
        {
            Add("Input profile", "Custom profile");
        }

        return string.Join(Environment.NewLine, parts);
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
                "Core",
                CoreLabel(global),
                CoreLabel(effective),
                !string.Equals(CoreKey(global), CoreKey(effective), StringComparison.Ordinal)),
            new(
                "Guest memory",
                RamLabel(global.RamMb),
                RamLabel(effective.RamMb),
                global.RamMb != effective.RamMb),
            new(
                "CPU clock",
                XemuCpuClock.Label(global.CpuClock),
                XemuCpuClock.Label(effective.CpuClock),
                !string.Equals(global.CpuClock, effective.CpuClock, StringComparison.Ordinal)),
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
                "Crop left",
                CropLabel(global.Graphics.CropLeft),
                CropLabel(effective.Graphics.CropLeft),
                global.Graphics.CropLeft != effective.Graphics.CropLeft),
            new(
                "Crop right",
                CropLabel(global.Graphics.CropRight),
                CropLabel(effective.Graphics.CropRight),
                global.Graphics.CropRight != effective.Graphics.CropRight),
            new(
                "Crop top",
                CropLabel(global.Graphics.CropTop),
                CropLabel(effective.Graphics.CropTop),
                global.Graphics.CropTop != effective.Graphics.CropTop),
            new(
                "Crop bottom",
                CropLabel(global.Graphics.CropBottom),
                CropLabel(effective.Graphics.CropBottom),
                global.Graphics.CropBottom != effective.Graphics.CropBottom),
            new(
                "Anisotropic filtering",
                AnisotropyLabel(global.Graphics.Anisotropy),
                AnisotropyLabel(effective.Graphics.Anisotropy),
                global.Graphics.Anisotropy != effective.Graphics.Anisotropy),
            new(
                "FXAA",
                BoolLabel(global.Graphics.Fxaa),
                BoolLabel(effective.Graphics.Fxaa),
                global.Graphics.Fxaa != effective.Graphics.Fxaa),
            new(
                "Downsampling",
                DownsampleLabel(global.Graphics.Downsample),
                DownsampleLabel(effective.Graphics.Downsample),
                global.Graphics.Downsample != effective.Graphics.Downsample),
            new(
                "Shader preset",
                PresetLabel(global.Graphics.ShaderPreset),
                PresetLabel(effective.Graphics.ShaderPreset),
                !string.Equals(
                    global.Graphics.ShaderPreset,
                    effective.Graphics.ShaderPreset,
                    StringComparison.Ordinal)),
            new(
                "Shader preset parameters",
                PresetParamsLabel(global.Graphics.ShaderPresetParams),
                PresetParamsLabel(effective.Graphics.ShaderPresetParams),
                !string.Equals(
                    global.Graphics.ShaderPresetParams,
                    effective.Graphics.ShaderPresetParams,
                    StringComparison.Ordinal)),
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
                "Video aspect",
                EepromSettings.VideoAspectLabel(global.Eeprom.VideoAspect),
                EepromSettings.VideoAspectLabel(effective.Eeprom.VideoAspect),
                !string.Equals(
                    global.Eeprom.VideoAspect,
                    effective.Eeprom.VideoAspect,
                    StringComparison.Ordinal)),
            new(
                "480p",
                EepromSettings.FlagLabel(global.Eeprom.Video480p),
                EepromSettings.FlagLabel(effective.Eeprom.Video480p),
                !string.Equals(
                    global.Eeprom.Video480p,
                    effective.Eeprom.Video480p,
                    StringComparison.Ordinal)),
            new(
                "720p",
                EepromSettings.FlagLabel(global.Eeprom.Video720p),
                EepromSettings.FlagLabel(effective.Eeprom.Video720p),
                !string.Equals(
                    global.Eeprom.Video720p,
                    effective.Eeprom.Video720p,
                    StringComparison.Ordinal)),
            new(
                "1080i",
                EepromSettings.FlagLabel(global.Eeprom.Video1080i),
                EepromSettings.FlagLabel(effective.Eeprom.Video1080i),
                !string.Equals(
                    global.Eeprom.Video1080i,
                    effective.Eeprom.Video1080i,
                    StringComparison.Ordinal)),
            new(
                "PAL-60",
                EepromSettings.FlagLabel(global.Eeprom.VideoPal60),
                EepromSettings.FlagLabel(effective.Eeprom.VideoPal60),
                !string.Equals(
                    global.Eeprom.VideoPal60,
                    effective.Eeprom.VideoPal60,
                    StringComparison.Ordinal)),
            new(
                "Input profile",
                "Global profile",
                normalized.Input is null ? "Global profile" : "Title profile",
                normalized.Input is not null),
        };
        return lines;
    }

    private static string CoreIdLabel(string core)
    {
        return string.Equals(core, CoreCapabilities.CoreXBased, StringComparison.Ordinal)
            ? EmulatorSettings.HleCoreLabel
            : EmulatorSettings.LleCoreLabel;
    }

    private static string CoreKey(EmulatorSettings settings)
    {
        if (string.Equals(settings.CoreSelection, EmulatorSettings.CoreSelectionSecondary, StringComparison.Ordinal))
        {
            return CoreCapabilities.CoreXBased;
        }

        if (string.Equals(settings.CoreSelection, EmulatorSettings.CoreSelectionExplicit, StringComparison.Ordinal))
        {
            return "explicit:" + settings.XemuCorePath;
        }

        if (string.Equals(settings.CoreSelection, EmulatorSettings.CoreSelectionAuto, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(settings.XemuCorePath))
        {
            return "explicit:" + settings.XemuCorePath;
        }

        return CoreCapabilities.CoreXGrid;
    }

    private static string CoreLabel(EmulatorSettings settings)
    {
        return EmulatorSettings.CoreSelectionLabel(settings.CoreSelection, settings.XemuCorePath);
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

    private static string CropLabel(int value)
    {
        return value.ToString(CultureInfo.InvariantCulture) + " px";
    }

    private static string AnisotropyLabel(int value)
    {
        return value == 0
            ? "Off (guest)"
            : value.ToString(CultureInfo.InvariantCulture) + "x";
    }

    private static string DownsampleLabel(int value)
    {
        return value == 0
            ? "Off"
            : value.ToString(CultureInfo.InvariantCulture) + "x";
    }

    private static string PresetLabel(string value)
    {
        return string.IsNullOrWhiteSpace(value) ? "Off" : value;
    }

    private static string PresetParamsLabel(string value)
    {
        return string.IsNullOrWhiteSpace(value) ? "Preset defaults" : value;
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
        if (value == GraphicsSettings.FrameRateLimitAuto)
        {
            return "Auto (display refresh)";
        }

        return value == 0
            ? "Unlimited"
            : value.ToString(CultureInfo.InvariantCulture) + " fps";
    }
}
