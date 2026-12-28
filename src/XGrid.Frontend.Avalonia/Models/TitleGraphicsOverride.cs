using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>
/// Nullable graphics delta for one title. A null member inherits the global
/// <see cref="GraphicsSettings"/> value; a set member replaces it for that
/// launch only.
/// </summary>
/// <remarks>
/// The shape mirrors <see cref="GraphicsSettings"/> so a future global field is
/// easy to add here. Values are repaired by <see cref="Normalize"/> before they
/// are applied, and <see cref="ApplyTo"/> never writes a null member.
/// </remarks>
public sealed class TitleGraphicsOverride
{
    /// <summary>Gets or sets the per-title core renderer.</summary>
    public string? Renderer { get; set; }

    /// <summary>Gets or sets the per-title Vulkan presentation mode.</summary>
    public string? PresentMode { get; set; }

    /// <summary>Gets or sets a value indicating whether HDR output is requested.</summary>
    public bool? Hdr { get; set; }

    /// <summary>Gets or sets the per-title HDR output format.</summary>
    public string? HdrFormat { get; set; }

    /// <summary>Gets or sets the per-title HDR paper-white level in nits.</summary>
    public int? HdrPaperWhiteNits { get; set; }

    /// <summary>Gets or sets the per-title HDR peak-white level in nits.</summary>
    public int? HdrPeakNits { get; set; }

    /// <summary>Gets or sets the per-title HDR tone-map.</summary>
    public string? HdrToneMap { get; set; }

    /// <summary>Gets or sets the per-title internal surface scale (1-8).</summary>
    public int? SurfaceScale { get; set; }

    /// <summary>Gets or sets the per-title final-blit brightness percentage.</summary>
    public int? Brightness { get; set; }

    /// <summary>Gets or sets the per-title final-blit contrast percentage.</summary>
    public int? Contrast { get; set; }

    /// <summary>Gets or sets the per-title final-blit saturation percentage.</summary>
    public int? Saturation { get; set; }

    /// <summary>Gets or sets the per-title display gamma percentage.</summary>
    public int? Gamma { get; set; }

    /// <summary>Gets or sets a value indicating whether the picture uses integer scaling.</summary>
    public bool? IntegerScale { get; set; }

    /// <summary>Gets or sets the per-title signed overscan percentage (-20 to 20).</summary>
    public int? Overscan { get; set; }

    /// <summary>Gets or sets the per-title left crop in console pixels (0 to 96).</summary>
    public int? CropLeft { get; set; }

    /// <summary>Gets or sets the per-title right crop in console pixels (0 to 96).</summary>
    public int? CropRight { get; set; }

    /// <summary>Gets or sets the per-title top crop in console pixels (0 to 72).</summary>
    public int? CropTop { get; set; }

    /// <summary>Gets or sets the per-title bottom crop in console pixels (0 to 72).</summary>
    public int? CropBottom { get; set; }

    /// <summary>Gets or sets the per-title anisotropic filtering override.</summary>
    public int? Anisotropy { get; set; }

    /// <summary>Gets or sets whether presentation FXAA is enabled for this title.</summary>
    public bool? Fxaa { get; set; }

    /// <summary>Gets or sets the per-title downsampling target (0 off, 1, 2 or 4).</summary>
    public int? Downsample { get; set; }

    /// <summary>Gets or sets the per-title Vulkan shader preset path.</summary>
    public string? ShaderPreset { get; set; }

    /// <summary>Gets or sets the per-title Vulkan shader preset parameter list.</summary>
    public string? ShaderPresetParams { get; set; }

    /// <summary>Gets or sets the per-title core texture filtering.</summary>
    public string? Filtering { get; set; }

    /// <summary>Gets or sets the per-title core window startup size.</summary>
    public string? StartupSize { get; set; }

    /// <summary>Gets or sets a value indicating whether the core waits for vertical sync.</summary>
    public bool? VSync { get; set; }

    /// <summary>
    /// Gets or sets the per-title presented frame-rate limit; -1 is Auto, 0 is
    /// unlimited.
    /// </summary>
    public int? FrameRateLimit { get; set; }

    /// <summary>Gets or sets a value indicating whether missed presentation deadlines are dropped.</summary>
    public bool? FrameSkip { get; set; }

    /// <summary>Gets or sets a value indicating whether the core starts fullscreen.</summary>
    public bool? FullscreenOnStartup { get; set; }

    /// <summary>Gets or sets a value indicating whether fullscreen is exclusive.</summary>
    public bool? FullscreenExclusive { get; set; }

    /// <summary>Gets or sets the per-title aspect-ratio mode.</summary>
    public string? AspectRatio { get; set; }

    /// <summary>Gets or sets the per-title fit mode.</summary>
    public string? Fit { get; set; }

    /// <summary>Gets or sets the per-title reported AV pack.</summary>
    public string? AvPack { get; set; }

    /// <summary>Creates an independent copy of this delta.</summary>
    public TitleGraphicsOverride Clone()
    {
        return new TitleGraphicsOverride
        {
            Renderer = Renderer,
            PresentMode = PresentMode,
            Hdr = Hdr,
            HdrFormat = HdrFormat,
            HdrPaperWhiteNits = HdrPaperWhiteNits,
            HdrPeakNits = HdrPeakNits,
            HdrToneMap = HdrToneMap,
            SurfaceScale = SurfaceScale,
            Brightness = Brightness,
            Contrast = Contrast,
            Saturation = Saturation,
            Gamma = Gamma,
            IntegerScale = IntegerScale,
            Overscan = Overscan,
            CropLeft = CropLeft,
            CropRight = CropRight,
            CropTop = CropTop,
            CropBottom = CropBottom,
            Anisotropy = Anisotropy,
            Fxaa = Fxaa,
            Downsample = Downsample,
            ShaderPreset = ShaderPreset,
            ShaderPresetParams = ShaderPresetParams,
            Filtering = Filtering,
            StartupSize = StartupSize,
            VSync = VSync,
            FrameRateLimit = FrameRateLimit,
            FrameSkip = FrameSkip,
            FullscreenOnStartup = FullscreenOnStartup,
            FullscreenExclusive = FullscreenExclusive,
            AspectRatio = AspectRatio,
            Fit = Fit,
            AvPack = AvPack,
        };
    }

    /// <summary>Returns true when this delta carries no value at all.</summary>
    public bool IsEmpty =>
        Renderer is null
        && PresentMode is null
        && Hdr is null
        && HdrFormat is null
        && HdrPaperWhiteNits is null
        && HdrPeakNits is null
        && HdrToneMap is null
        && SurfaceScale is null
        && Brightness is null
        && Contrast is null
        && Saturation is null
        && Gamma is null
        && IntegerScale is null
        && Overscan is null
        && CropLeft is null
        && CropRight is null
        && CropTop is null
        && CropBottom is null
        && Anisotropy is null
        && Fxaa is null
        && Downsample is null
        && ShaderPreset is null
        && ShaderPresetParams is null
        && Filtering is null
        && StartupSize is null
        && VSync is null
        && FrameRateLimit is null
        && FrameSkip is null
        && FullscreenOnStartup is null
        && FullscreenExclusive is null
        && AspectRatio is null
        && Fit is null
        && AvPack is null;

    /// <summary>Drops values this build does not implement and clamps the rest.</summary>
    public void Normalize()
    {
        Renderer = NullSafe.Text(Renderer).Trim().ToUpperInvariant() switch
        {
            GraphicsSettings.RendererAuto => GraphicsSettings.RendererAuto,
            GraphicsSettings.RendererOpenGl => GraphicsSettings.RendererOpenGl,
            GraphicsSettings.RendererVulkan => GraphicsSettings.RendererVulkan,
            GraphicsSettings.RendererNull => GraphicsSettings.RendererNull,
            _ => null,
        };

        PresentMode = NullSafe.Text(PresentMode).Trim().ToLowerInvariant() switch
        {
            GraphicsSettings.PresentModeAuto => GraphicsSettings.PresentModeAuto,
            GraphicsSettings.PresentModeVsync => GraphicsSettings.PresentModeVsync,
            GraphicsSettings.PresentModeMailbox => GraphicsSettings.PresentModeMailbox,
            GraphicsSettings.PresentModeImmediate => GraphicsSettings.PresentModeImmediate,
            GraphicsSettings.PresentModeVrr => GraphicsSettings.PresentModeVrr,
            _ => null,
        };

        HdrFormat = NullSafe.Text(HdrFormat).Trim().ToLowerInvariant() switch
        {
            GraphicsSettings.HdrFormatHdr10 => GraphicsSettings.HdrFormatHdr10,
            GraphicsSettings.HdrFormatScRgb => GraphicsSettings.HdrFormatScRgb,
            _ => null,
        };

        HdrPaperWhiteNits = Clamp(HdrPaperWhiteNits, GraphicsSettings.HdrPaperWhiteAuto, 1000);
        HdrPeakNits = Clamp(HdrPeakNits, 400, 4000);
        if (HdrPaperWhiteNits is { } paper && HdrPeakNits is { } peak && peak < paper)
        {
            HdrPeakNits = paper;
        }

        HdrToneMap = NullSafe.Text(HdrToneMap).Trim().ToLowerInvariant() switch
        {
            GraphicsSettings.ToneMapClip => GraphicsSettings.ToneMapClip,
            GraphicsSettings.ToneMapSoft => GraphicsSettings.ToneMapSoft,
            _ => null,
        };

        SurfaceScale = Clamp(SurfaceScale, 1, 8);
        Brightness = Clamp(Brightness, GraphicsSettings.ColorAdjustMin, GraphicsSettings.ColorAdjustMax);
        Contrast = Clamp(Contrast, GraphicsSettings.ColorAdjustMin, GraphicsSettings.ColorAdjustMax);
        Saturation = Clamp(Saturation, GraphicsSettings.ColorAdjustMin, GraphicsSettings.ColorAdjustMax);
        Gamma = Clamp(Gamma, GraphicsSettings.GammaMin, GraphicsSettings.GammaMax);
        Overscan = Clamp(Overscan, GraphicsSettings.OverscanMin, GraphicsSettings.OverscanMax);
        CropLeft = Clamp(CropLeft, 0, GraphicsSettings.CropHorizontalMax);
        CropRight = Clamp(CropRight, 0, GraphicsSettings.CropHorizontalMax);
        CropTop = Clamp(CropTop, 0, GraphicsSettings.CropVerticalMax);
        CropBottom = Clamp(CropBottom, 0, GraphicsSettings.CropVerticalMax);
        Anisotropy = Anisotropy is { } anisotropy && GraphicsSettings.AnisotropyOptions.Contains(anisotropy)
            ? anisotropy
            : null;
        Downsample = Downsample is { } downsample && GraphicsSettings.DownsampleOptions.Contains(downsample)
            ? downsample
            : null;
        ShaderPreset = Limit(
            ShaderPreset,
            GraphicsSettings.ShaderPresetMaxBytes);
        ShaderPresetParams = Limit(
            ShaderPresetParams,
            GraphicsSettings.ShaderPresetParamsMaxBytes);

        Filtering = NullSafe.Text(Filtering).Trim().ToLowerInvariant() switch
        {
            GraphicsSettings.FilterLinear => GraphicsSettings.FilterLinear,
            GraphicsSettings.FilterNearest => GraphicsSettings.FilterNearest,
            _ => null,
        };

        StartupSize = Allowed(StartupSize, GraphicsSettings.StartupSizes);
        FrameRateLimit = FrameRateLimit is { } limit && GraphicsSettings.FrameRateLimits.Contains(limit)
            ? limit
            : null;

        AspectRatio = NullSafe.Text(AspectRatio).Trim().ToLowerInvariant() switch
        {
            "auto" => "auto",
            "native" => "native",
            "4x3" => "4x3",
            "16x9" => "16x9",
            _ => null,
        };

        Fit = NullSafe.Text(Fit).Trim().ToLowerInvariant() switch
        {
            "scale" => "scale",
            "center" => "center",
            "stretch" => "stretch",
            _ => null,
        };

        AvPack = Allowed(AvPack, GraphicsSettings.AvPacks);
    }

    /// <summary>Applies every set member to a target graphics configuration.</summary>
    /// <param name="target">Destination graphics settings.</param>
    public void ApplyTo(GraphicsSettings target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (Renderer is { } renderer)
        {
            target.Renderer = renderer;
        }

        if (PresentMode is { } presentMode)
        {
            target.PresentMode = presentMode;
        }

        if (Hdr is { } hdr)
        {
            target.Hdr = hdr;
        }

        if (HdrFormat is { } hdrFormat)
        {
            target.HdrFormat = hdrFormat;
        }

        if (HdrPaperWhiteNits is { } paperWhite)
        {
            target.HdrPaperWhiteNits = paperWhite;
        }

        if (HdrPeakNits is { } peak)
        {
            target.HdrPeakNits = peak;
        }

        if (HdrToneMap is { } toneMap)
        {
            target.HdrToneMap = toneMap;
        }

        if (SurfaceScale is { } surfaceScale)
        {
            target.SurfaceScale = surfaceScale;
        }

        if (Brightness is { } brightness)
        {
            target.Brightness = brightness;
        }

        if (Contrast is { } contrast)
        {
            target.Contrast = contrast;
        }

        if (Saturation is { } saturation)
        {
            target.Saturation = saturation;
        }

        if (Gamma is { } gamma)
        {
            target.Gamma = gamma;
        }

        if (IntegerScale is { } integerScale)
        {
            target.IntegerScale = integerScale;
        }

        if (Overscan is { } overscan)
        {
            target.Overscan = overscan;
        }

        if (CropLeft is { } cropLeft)
        {
            target.CropLeft = cropLeft;
        }

        if (CropRight is { } cropRight)
        {
            target.CropRight = cropRight;
        }

        if (CropTop is { } cropTop)
        {
            target.CropTop = cropTop;
        }

        if (CropBottom is { } cropBottom)
        {
            target.CropBottom = cropBottom;
        }

        if (Anisotropy is { } anisotropy)
        {
            target.Anisotropy = anisotropy;
        }

        if (Fxaa is { } fxaa)
        {
            target.Fxaa = fxaa;
        }

        if (Downsample is { } downsample)
        {
            target.Downsample = downsample;
        }

        if (ShaderPreset is { } shaderPreset)
        {
            target.ShaderPreset = shaderPreset;
        }

        if (ShaderPresetParams is { } shaderPresetParams)
        {
            target.ShaderPresetParams = shaderPresetParams;
        }

        if (Filtering is { } filtering)
        {
            target.Filtering = filtering;
        }

        if (StartupSize is { } startupSize)
        {
            target.StartupSize = startupSize;
        }

        if (VSync is { } vsync)
        {
            target.VSync = vsync;
        }

        if (FrameRateLimit is { } frameRateLimit)
        {
            target.FrameRateLimit = frameRateLimit;
        }

        if (FrameSkip is { } frameSkip)
        {
            target.FrameSkip = frameSkip;
        }

        if (FullscreenOnStartup is { } fullscreenOnStartup)
        {
            target.FullscreenOnStartup = fullscreenOnStartup;
        }

        if (FullscreenExclusive is { } fullscreenExclusive)
        {
            target.FullscreenExclusive = fullscreenExclusive;
        }

        if (AspectRatio is { } aspectRatio)
        {
            target.AspectRatio = aspectRatio;
        }

        if (Fit is { } fit)
        {
            target.Fit = fit;
        }

        if (AvPack is { } avPack)
        {
            target.AvPack = avPack;
        }
    }

    private static int? Clamp(int? value, int minimum, int maximum)
    {
        return value is { } number ? Math.Clamp(number, minimum, maximum) : null;
    }

    private static string? Limit(string? value, int maxBytes)
    {
        if (value is null)
        {
            return null;
        }

        string text = value.Trim();
        if (text.Length == 0)
        {
            return string.Empty;
        }

        if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        int bytes = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            int runeBytes = rune.Utf8SequenceLength;
            if (bytes + runeBytes > maxBytes)
            {
                break;
            }

            builder.Append(rune);
            bytes += runeBytes;
        }

        return builder.ToString();
    }

    private static string? Allowed(string? value, IReadOnlyList<string> allowed)
    {
        string trimmed = NullSafe.Text(value).Trim();
        foreach (string candidate in allowed)
        {
            if (string.Equals(candidate, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        return null;
    }
}
