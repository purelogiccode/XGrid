using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Serilog;

namespace XGrid.Core.Xemu;

/// <summary>
/// What one emulator build can do, read from the <c>xgrid-core.json</c>
/// manifest that <c>scripts/build-native-xemu.ps1</c> writes beside the core.
/// The shell offers only the renderers a build can actually start; a core
/// without a manifest reports nothing (<c>null</c>), and the shell then leaves
/// the configured choice alone.
/// </summary>
public sealed class CoreCapabilities
{
    /// <summary>File name of the manifest beside the core executable.</summary>
    public const string FileName = "xgrid-core.json";

    /// <summary>Manifest core id for the xemu-lineage primary core.</summary>
    public const string CoreXGrid = "xgrid";

    /// <summary>Manifest core id for the xbased secondary core.</summary>
    public const string CoreXBased = "xbased";

    /// <summary>Renderer key the manifest and the shell share for OpenGL.</summary>
    public const string RendererOpenGl = "OPENGL";

    /// <summary>Renderer key for the Vulkan backend.</summary>
    public const string RendererVulkan = "VULKAN";

    /// <summary>Renderer key for the headless null backend.</summary>
    public const string RendererNull = "NULL";

    /// <summary>Renderer key that selects Vulkan when the build has it.</summary>
    public const string RendererAuto = "AUTO";

    private CoreCapabilities(
        string core,
        string version,
        string build,
        IReadOnlyList<string> renderers,
        IReadOnlyList<string> audioDrivers,
        IReadOnlyList<string> features)
    {
        Core = core;
        Version = version;
        Build = build;
        Renderers = renderers;
        AudioDrivers = audioDrivers;
        Features = features;
        SupportsVulkan = renderers.Contains(RendererVulkan, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Gets the core id the manifest describes (<c>xgrid</c> or <c>xbased</c>).</summary>
    public string Core { get; }

    /// <summary>Gets the emulator version the manifest describes.</summary>
    public string Version { get; }

    /// <summary>Gets the source commit the core was built from, or an empty string.</summary>
    public string Build { get; }

    /// <summary>Gets the renderer keys the build compiled in.</summary>
    public IReadOnlyList<string> Renderers { get; }

    /// <summary>Gets the audio driver keys the build registered.</summary>
    public IReadOnlyList<string> AudioDrivers { get; }

    /// <summary>Gets the feature keys the build reports.</summary>
    public IReadOnlyList<string> Features { get; }

    /// <summary>Gets a value indicating whether the manifest describes the xbased secondary core.</summary>
    public bool IsXBased => string.Equals(Core, CoreXBased, StringComparison.OrdinalIgnoreCase);

    /// <summary>Gets a value indicating whether the build has the Vulkan renderer.</summary>
    public bool SupportsVulkan { get; }

    /// <summary>
    /// Gets a value indicating whether the core can run without a game window.
    /// The primary xgrid core keeps full compatibility; Core2 needs its
    /// manifest to list <c>headless</c> before headless and scripted runs use it.
    /// </summary>
    public bool SupportsHeadless => !IsXBased || HasFeature("headless");

    /// <summary>
    /// Returns the user-facing reason a headless or scripted run cannot use a
    /// core, or null when the core supports it.
    /// </summary>
    /// <param name="capabilities">Core manifest capabilities, or null when unknown.</param>
    /// <returns>A clear unsupported-core message, or null.</returns>
    public static string? DescribeHeadlessUnsupported(CoreCapabilities? capabilities)
    {
        return capabilities is { SupportsHeadless: false }
            ? "The secondary xbased core (Core2) does not support headless, benchmark or scripted runs yet. Select the primary core, or run Core2 with its Console2 window."
            : null;
    }

    /// <summary>
    /// Returns the user-facing reason a headless or scripted run cannot use the
    /// core at a path, or null when the core supports it.
    /// </summary>
    /// <param name="corePath">Core executable path, or null.</param>
    /// <returns>A clear unsupported-core message, or null.</returns>
    public static string? DescribeHeadlessUnsupported(string? corePath)
    {
        return DescribeHeadlessUnsupported(Read(corePath));
    }

    /// <summary>Returns whether the build lists one renderer key.</summary>
    /// <param name="renderer">Renderer key, such as <c>VULKAN</c>.</param>
    /// <returns><see langword="true"/> when the key is listed.</returns>
    public bool Has(string renderer)
    {
        return Renderers.Contains(renderer, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Returns whether the manifest reports one feature key.</summary>
    /// <param name="feature">Feature key, such as <c>save-states</c>.</param>
    /// <returns><see langword="true"/> when the key is listed.</returns>
    public bool HasFeature(string feature)
    {
        return Features.Contains(feature, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Reads the manifest beside a core executable.
    /// </summary>
    /// <param name="corePath">Core executable path, or null.</param>
    /// <returns>The capabilities, or null when there is no readable manifest.</returns>
    public static CoreCapabilities? Read(string? corePath)
    {
        if (string.IsNullOrWhiteSpace(corePath))
        {
            return null;
        }

        return ReadFromDirectory(Path.GetDirectoryName(Path.GetFullPath(corePath)));
    }

    /// <summary>
    /// Reads the manifest from a directory.
    /// </summary>
    /// <param name="directory">Directory that holds the core, or null.</param>
    /// <returns>The capabilities, or null when there is no readable manifest.</returns>
    public static CoreCapabilities? ReadFromDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return null;
        }

        string path = Path.Combine(directory, FileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string core = root.TryGetProperty("core", out JsonElement coreElement)
                && coreElement.ValueKind == JsonValueKind.String
                    ? coreElement.GetString()?.Trim().ToLowerInvariant() ?? string.Empty
                    : string.Empty;
            if (core.Length == 0)
            {
                core = CoreXGrid;
            }

            string version = root.TryGetProperty("version", out JsonElement versionElement)
                && versionElement.ValueKind == JsonValueKind.String
                    ? versionElement.GetString() ?? string.Empty
                    : string.Empty;
            string build = root.TryGetProperty("build", out JsonElement buildElement)
                && buildElement.ValueKind == JsonValueKind.String
                    ? buildElement.GetString() ?? string.Empty
                    : string.Empty;

            var renderers = new List<string>();
            if (root.TryGetProperty("renderers", out JsonElement rendererElement)
                && rendererElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement entry in rendererElement.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { Length: > 0 } key)
                    {
                        renderers.Add(key.ToUpperInvariant());
                    }
                }
            }

            var audioDrivers = new List<string>();
            if (root.TryGetProperty("audioDrivers", out JsonElement audioElement)
                && audioElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement entry in audioElement.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { Length: > 0 } key)
                    {
                        audioDrivers.Add(key.ToLowerInvariant());
                    }
                }
            }

            var features = new List<string>();
            if (root.TryGetProperty("features", out JsonElement featureElement)
                && featureElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement entry in featureElement.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.String
                        && entry.GetString()?.Trim() is { Length: > 0 } feature)
                    {
                        features.Add(feature.ToLowerInvariant());
                    }
                }
            }

            return new CoreCapabilities(core, version, build, renderers, audioDrivers, features);
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            // A malformed manifest must never stop the shell from starting; it
            // means "this build does not report anything", the same as no file.
            Log.Debug(exception, "The core manifest could not be read");
            return null;
        }
    }
}
