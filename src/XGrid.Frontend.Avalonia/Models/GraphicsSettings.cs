using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>Graphics options written into the xemu core configuration.</summary>
/// <remarks>
/// xemu has OpenGL, Vulkan, Direct3D 11 and a null renderer. Direct3D 11 is a
/// development-only Windows backend; the shell only offers it when the core
/// manifest lists it, and release cores are built without it.
/// </remarks>
public sealed class GraphicsSettings
{
    /// <summary>Renderer key for the OpenGL backend.</summary>
    public const string RendererOpenGl = "OPENGL";

    /// <summary>Renderer key for the Vulkan backend.</summary>
    public const string RendererVulkan = "VULKAN";

    /// <summary>Renderer key for the headless null backend.</summary>
    public const string RendererNull = "NULL";

    /// <summary>Renderer key that selects Vulkan when the build has it.</summary>
    public const string RendererAuto = "AUTO";

    /// <summary>Presentation mode key that follows the VSync toggle.</summary>
    public const string PresentModeAuto = "auto";

    /// <summary>Presentation mode key for FIFO (VSync).</summary>
    public const string PresentModeVsync = "vsync";

    /// <summary>Presentation mode key for mailbox.</summary>
    public const string PresentModeMailbox = "mailbox";

    /// <summary>Presentation mode key for immediate presentation.</summary>
    public const string PresentModeImmediate = "immediate";

    /// <summary>Presentation mode key that asks for variable refresh.</summary>
    public const string PresentModeVrr = "vrr";

    /// <summary>Texture filtering key for linear sampling.</summary>
    public const string FilterLinear = "linear";

    /// <summary>Texture filtering key for nearest sampling.</summary>
    public const string FilterNearest = "nearest";

    /// <summary>Gets or sets the core renderer (<c>AUTO</c>, <c>OPENGL</c>, <c>VULKAN</c> or <c>NULL</c>).</summary>
    public string Renderer { get; set; } = RendererOpenGl;

    /// <summary>Gets or sets the Vulkan presentation mode.</summary>
    public string PresentMode { get; set; } = PresentModeAuto;

    /// <summary>
    /// Gets or sets the exact Vulkan physical device name to prefer, or an
    /// empty string to use the first compatible device.
    /// </summary>
    public string PreferredVulkanDevice { get; set; } = string.Empty;

    /// <summary>HDR format key for 10-bit BT.2020 PQ output.</summary>
    public const string HdrFormatHdr10 = "hdr10";

    /// <summary>HDR format key for 16-bit float linear scRGB output.</summary>
    public const string HdrFormatScRgb = "scrg";

    /// <summary>Gets or sets a value indicating whether Vulkan HDR output is requested.</summary>
    public bool Hdr { get; set; }

    /// <summary>Gets or sets the HDR output format (<c>hdr10</c> or <c>scrg</c>).</summary>
    public string HdrFormat { get; set; } = HdrFormatHdr10;

    /// <summary>Gets or sets the HDR paper-white level in nits.</summary>
    public int HdrPaperWhiteNits { get; set; } = HdrPaperWhiteAuto;

    /// <summary>Gets the paper-white sentinel that follows the desktop SDR white level.</summary>
    public const int HdrPaperWhiteAuto = 0;

    /// <summary>Gets or sets the HDR peak-white level in nits.</summary>
    public int HdrPeakNits { get; set; } = 1000;

    /// <summary>HDR tone-map key that clips highlights at the peak level.</summary>
    public const string ToneMapClip = "clip";

    /// <summary>HDR tone-map key that rolls highlights off below the peak level.</summary>
    public const string ToneMapSoft = "soft";

    /// <summary>Gets or sets the HDR tone-map (<c>clip</c> or <c>soft</c>).</summary>
    public string HdrToneMap { get; set; } = ToneMapClip;

    /// <summary>Gets or sets the internal surface scale (1-8).</summary>
    public int SurfaceScale { get; set; } = 1;

    /// <summary>Lowest colour adjustment percentage accepted by the core.</summary>
    public const int ColorAdjustMin = -100;

    /// <summary>Highest colour adjustment percentage accepted by the core.</summary>
    public const int ColorAdjustMax = 100;

    /// <summary>Lowest display gamma percentage accepted by the core.</summary>
    public const int GammaMin = 50;

    /// <summary>Highest display gamma percentage accepted by the core.</summary>
    public const int GammaMax = 300;

    /// <summary>Lowest overscan percentage accepted by the core (underscan border).</summary>
    public const int OverscanMin = -20;

    /// <summary>Highest overscan crop percentage accepted by the core.</summary>
    public const int OverscanMax = 20;

    /// <summary>Highest horizontal per-edge crop in console pixels.</summary>
    public const int CropHorizontalMax = 96;

    /// <summary>Highest vertical per-edge crop in console pixels.</summary>
    public const int CropVerticalMax = 72;

    /// <summary>Highest host-forced anisotropic filtering sample count.</summary>
    public const int AnisotropyMax = 16;

    /// <summary>Highest downsampling factor (console resolution times it).</summary>
    public const int DownsampleMax = 4;

    /// <summary>Longest shader preset path in UTF-8 bytes.</summary>
    public const int ShaderPresetMaxBytes = 511;

    /// <summary>Longest shader preset parameter list in UTF-8 bytes.</summary>
    public const int ShaderPresetParamsMaxBytes = 4095;

    /// <summary>Gets the relative paths of the presets bundled with the core.</summary>
    public static IReadOnlyList<string> BundledShaderPresets { get; } =
    [
        "crt/crt-guest-advanced.slangp",
        "crt/crt-lottes.slangp",
        "crt/crt-geom.slangp",
        "subframe-bfi/crt-beam-simulator.slangp",
        "signal/ntsc-composite.slangp",
        "signal/ntsc-svideo.slangp",
        "signal/ntsc-rf.slangp",
        "signal/pal-composite.slangp",
    ];

    /// <summary>Gets or sets the final-blit brightness percentage (-100 to 100).</summary>
    public int Brightness { get; set; }

    /// <summary>Gets or sets the final-blit contrast percentage (-100 to 100).</summary>
    public int Contrast { get; set; }

    /// <summary>Gets or sets the final-blit saturation percentage (-100 to 100).</summary>
    public int Saturation { get; set; }

    /// <summary>Gets or sets the display gamma percentage (50 to 300; 100 is neutral).</summary>
    public int Gamma { get; set; } = 100;

    /// <summary>
    /// Gets or sets a value indicating whether the core magnifies the picture
    /// by whole multiples of its aspect-corrected size.
    /// </summary>
    public bool IntegerScale { get; set; }

    /// <summary>Gets or sets the signed overscan percentage (-20 to 20).</summary>
    public int Overscan { get; set; }

    /// <summary>Gets or sets the left crop in console pixels (0 to 96).</summary>
    public int CropLeft { get; set; }

    /// <summary>Gets or sets the right crop in console pixels (0 to 96).</summary>
    public int CropRight { get; set; }

    /// <summary>Gets or sets the top crop in console pixels (0 to 72).</summary>
    public int CropTop { get; set; }

    /// <summary>Gets or sets the bottom crop in console pixels (0 to 72).</summary>
    public int CropBottom { get; set; }

    /// <summary>
    /// Gets or sets host-forced anisotropic filtering: 0 keeps the guest's
    /// request, or 2, 4, 8, 16 raises mipmapped linear textures.
    /// </summary>
    public int Anisotropy { get; set; }

    /// <summary>Gets or sets a value indicating whether presentation FXAA runs.</summary>
    public bool Fxaa { get; set; }

    /// <summary>Gets or sets the downsampling target: 0 off, or 1, 2 or 4.</summary>
    public int Downsample { get; set; }

    /// <summary>
    /// Gets or sets the Vulkan shader preset path (.slangp). Empty uses the
    /// selected built-in filter; relative paths resolve beside the core.
    /// </summary>
    public string ShaderPreset { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets an explicit librashader runtime library path, or an empty
    /// string to search beside the core and on the platform library path.
    /// </summary>
    public string ShaderRuntimePath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the Vulkan shader preset tuning text: semicolon-separated
    /// "name=value" pairs matching the preset's declared parameters.
    /// </summary>
    public string ShaderPresetParams { get; set; } = string.Empty;

    /// <summary>Gets or sets the core texture filtering (<c>linear</c> or <c>nearest</c>).</summary>
    public string Filtering { get; set; } = FilterLinear;

    /// <summary>Gets or sets the core window startup size key.</summary>
    public string StartupSize { get; set; } = "640x480";

    /// <summary>Gets or sets a value indicating whether the core waits for vertical sync.</summary>
    public bool VSync { get; set; }

    /// <summary>
    /// Frame-rate limit sentinel that follows the active display refresh and
    /// re-resolves when the display or fullscreen mode changes.
    /// </summary>
    public const int FrameRateLimitAuto = -1;

    /// <summary>
    /// Gets or sets the presented frame-rate limit. -1 is Auto (follow the
    /// active display refresh) and is the default for new settings; 0 is
    /// explicitly unlimited; 1..1000 caps how often the core presents the
    /// latest guest frame. The guest keeps its own clock, so this is a
    /// presentation setting, not a speed setting.
    /// </summary>
    public int FrameRateLimit { get; set; } = FrameRateLimitAuto;

    /// <summary>
    /// Gets or sets a value indicating whether the core drops missed
    /// presentation deadlines instead of presenting them in a burst.
    /// </summary>
    public bool FrameSkip { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the core starts fullscreen.</summary>
    public bool FullscreenOnStartup { get; set; }

    /// <summary>Gets or sets a value indicating whether fullscreen is exclusive.</summary>
    public bool FullscreenExclusive { get; set; }

    /// <summary>Gets or sets the aspect-ratio mode (<c>native</c>, <c>auto</c>, <c>4x3</c>, <c>16x9</c>).</summary>
    public string AspectRatio { get; set; } = "auto";

    /// <summary>Gets or sets the fit mode (<c>center</c>, <c>scale</c>, <c>stretch</c>).</summary>
    public string Fit { get; set; } = "scale";

    /// <summary>Gets or sets the reported AV pack.</summary>
    public string AvPack { get; set; } = "hdtv";

    /// <summary>Creates an independent copy of these settings.</summary>
    public GraphicsSettings Clone()
    {
        return new GraphicsSettings
        {
            Renderer = Renderer,
            PresentMode = PresentMode,
            PreferredVulkanDevice = PreferredVulkanDevice,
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
            ShaderRuntimePath = ShaderRuntimePath,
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

    /// <summary>Repairs values loaded from disk.</summary>
    public void Normalize()
    {
        Renderer = NullSafe.Text(Renderer).ToUpperInvariant() switch
        {
            RendererAuto => RendererAuto,
            RendererVulkan => RendererVulkan,
            RendererNull => RendererNull,
            _ => RendererOpenGl,
        };
        PresentMode = NullSafe.Text(PresentMode).ToLowerInvariant() switch
        {
            PresentModeVsync => PresentModeVsync,
            PresentModeMailbox => PresentModeMailbox,
            PresentModeImmediate => PresentModeImmediate,
            PresentModeVrr => PresentModeVrr,
            _ => PresentModeAuto,
        };
        HdrFormat = string.Equals(HdrFormat, HdrFormatScRgb, StringComparison.OrdinalIgnoreCase)
            ? HdrFormatScRgb
            : HdrFormatHdr10;
        HdrPaperWhiteNits = Math.Clamp(HdrPaperWhiteNits, HdrPaperWhiteAuto, 1000);
        HdrPeakNits = Math.Clamp(HdrPeakNits, 400, 4000);
        HdrPeakNits = Math.Max(HdrPeakNits, HdrPaperWhiteNits);
        HdrToneMap = string.Equals(HdrToneMap, ToneMapSoft, StringComparison.OrdinalIgnoreCase)
            ? ToneMapSoft
            : ToneMapClip;
        SurfaceScale = Math.Clamp(SurfaceScale, 1, 8);
        Brightness = Math.Clamp(Brightness, ColorAdjustMin, ColorAdjustMax);
        Contrast = Math.Clamp(Contrast, ColorAdjustMin, ColorAdjustMax);
        Saturation = Math.Clamp(Saturation, ColorAdjustMin, ColorAdjustMax);
        Gamma = Math.Clamp(Gamma, GammaMin, GammaMax);
        Overscan = Math.Clamp(Overscan, OverscanMin, OverscanMax);
        CropLeft = Math.Clamp(CropLeft, 0, CropHorizontalMax);
        CropRight = Math.Clamp(CropRight, 0, CropHorizontalMax);
        CropTop = Math.Clamp(CropTop, 0, CropVerticalMax);
        CropBottom = Math.Clamp(CropBottom, 0, CropVerticalMax);
        Anisotropy = AnisotropyOptions.Contains(Anisotropy) ? Anisotropy : 0;
        Downsample = DownsampleOptions.Contains(Downsample) ? Downsample : 0;
        ShaderPreset = LimitUtf8(NullSafe.Text(ShaderPreset).Trim(), ShaderPresetMaxBytes);
        ShaderPresetParams = LimitUtf8(
            NullSafe.Text(ShaderPresetParams).Trim(),
            ShaderPresetParamsMaxBytes);
        PreferredVulkanDevice = SanitizeSingleLine(PreferredVulkanDevice);
        ShaderRuntimePath = SanitizeSingleLine(ShaderRuntimePath);
        Filtering = string.Equals(Filtering, FilterNearest, StringComparison.OrdinalIgnoreCase)
            ? FilterNearest
            : FilterLinear;
        FrameRateLimit = FrameRateLimits.Contains(FrameRateLimit) ? FrameRateLimit : FrameRateLimitAuto;
        StartupSize = StartupSizes.Contains(StartupSize, StringComparer.Ordinal) ? StartupSize : "640x480";
        AspectRatio = NullSafe.Text(AspectRatio).ToLowerInvariant() switch
        {
            "native" => "native",
            "4x3" => "4x3",
            "16x9" => "16x9",
            _ => "auto",
        };
        Fit = NullSafe.Text(Fit).ToLowerInvariant() switch
        {
            "center" => "center",
            "stretch" => "stretch",
            _ => "scale",
        };
        AvPack = AvPacks.Contains(AvPack, StringComparer.Ordinal) ? AvPack : "hdtv";
    }

    /// <summary>
    /// Gets the presented frame-rate limits the shell offers. -1 is Auto (the
    /// active display refresh and the default for new settings); 0 is
    /// explicitly Unlimited; 60 is a fixed-rate choice.
    /// </summary>
    public static IReadOnlyList<int> FrameRateLimits { get; } =
        [FrameRateLimitAuto, 0, 30, 60, 90, 120, 144, 240];

    /// <summary>Gets the selectable host anisotropic filtering multipliers.</summary>
    public static IReadOnlyList<int> AnisotropyOptions { get; } = [0, 2, 4, 8, 16];

    /// <summary>Gets the selectable downsampling factors (0 off).</summary>
    public static IReadOnlyList<int> DownsampleOptions { get; } = [0, 1, 2, 4];

    /// <summary>Gets the startup-size keys xemu accepts.</summary>
    public static IReadOnlyList<string> StartupSizes { get; } =
    [
        "last_used",
        "640x480",
        "720x480",
        "1280x720",
        "1280x800",
        "1280x960",
        "1920x1080",
        "2560x1440",
        "2560x1600",
        "2560x1920",
        "3840x2160",
    ];

    /// <summary>Gets the AV pack keys xemu accepts.</summary>
    public static IReadOnlyList<string> AvPacks { get; } =
    [
        "hdtv",
        "composite",
        "svideo",
        "scart",
        "vga",
        "rfu",
        "none",
    ];

    private static string SanitizeSingleLine(string? value)
    {
        string text = NullSafe.Text(value).Trim();
        return text.AsSpan().IndexOfAny(['\0', '\r', '\n']) >= 0 ? string.Empty : text;
    }

    private static string LimitUtf8(string value, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(value) <= maxBytes)
        {
            return value;
        }

        var builder = new StringBuilder(value.Length);
        int bytes = 0;
        foreach (Rune rune in value.EnumerateRunes())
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
}
