using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using XGrid.Core.Xemu;

namespace XGrid.Testing;

/// <summary>The batch configuration is invalid and no test run was started.</summary>
public sealed class TestConfigurationException : Exception
{
    /// <summary>Creates the exception with a user-readable message.</summary>
    /// <param name="message">Reason the configuration was rejected.</param>
    public TestConfigurationException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and inner cause.</summary>
    /// <param name="message">Reason the configuration was rejected.</param>
    /// <param name="innerException">Underlying exception.</param>
    public TestConfigurationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates an exception with no additional message.</summary>
    public TestConfigurationException()
        : base("The test configuration is invalid.")
    {
    }
}

internal sealed class TestStoredSettings
{
    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public string BiosPath { get; set; } = string.Empty;

    public string McpxRomPath { get; set; } = string.Empty;

    public string EepromPath { get; set; } = string.Empty;

    public string HddPath { get; set; } = string.Empty;

    public string XemuCorePath { get; set; } = string.Empty;

    public int RamMb { get; set; } = 64;

    private StoredEeprom? _eeprom;

    public StoredEeprom Eeprom
    {
        get => _eeprom ??= new StoredEeprom();
        set => _eeprom = value;
    }

    public static string ResolveDataDirectory(string? explicitDirectory)
    {
        if (!string.IsNullOrWhiteSpace(explicitDirectory))
        {
            return Path.GetFullPath(explicitDirectory);
        }

        string? fromEnvironment = Environment.GetEnvironmentVariable("XGRID_FRONTEND_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return Path.GetFullPath(fromEnvironment);
        }

        if (OperatingSystem.IsMacOS())
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, "Library", "Application Support", "XGrid");
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "XGrid");
    }

    public static TestStoredSettings Load(string dataDirectory)
    {
        string path = Path.Combine(dataDirectory, "settings.json");
        if (!File.Exists(path))
        {
            return new TestStoredSettings();
        }

        try
        {
            TestStoredSettings loaded = JsonSerializer.Deserialize<TestStoredSettings>(
                                             File.ReadAllText(path),
                                             ReadOptions)
                                         ?? new TestStoredSettings();
            return loaded;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or JsonException
                                              or NotSupportedException)
        {
            return new TestStoredSettings();
        }
    }

    internal sealed class StoredEeprom
    {
        public string Region { get; set; } = "auto";

        public string Language { get; set; } = "auto";

        public string VideoStandard { get; set; } = "auto";
    }
}

internal sealed class TestFirmwareFiles
{
    public string CorePath { get; init; } = string.Empty;

    public string BiosPath { get; init; } = string.Empty;

    public string McpxPath { get; init; } = string.Empty;

    public string EepromPath { get; init; } = string.Empty;

    public string HddPath { get; init; } = string.Empty;

    public static TestFirmwareFiles Resolve(TestRunRequest request, TestStoredSettings stored)
    {
        string? core;
        if (!string.IsNullOrWhiteSpace(request.CorePath))
        {
            try
            {
                string explicitCore = Path.GetFullPath(request.CorePath.Trim());
                if (!File.Exists(explicitCore))
                {
                    throw new TestConfigurationException(
                        $"The emulator binary was not found: {explicitCore}");
                }

                core = explicitCore;
            }
            catch (Exception exception) when (exception is ArgumentException
                                                  or NotSupportedException
                                                  or PathTooLongException)
            {
                throw new TestConfigurationException(
                    "The emulator binary path is not valid: " + exception.Message,
                    exception);
            }
        }
        else
        {
            core = XemuPaths.FindCore(stored.XemuCorePath);
        }

        if (core is null)
        {
            throw new TestConfigurationException(
                "The emulator binary was not found. Pass --core or set Emulator binary in Settings.");
        }

        string? unsupportedCore = CoreCapabilities.DescribeHeadlessUnsupported(core);
        if (unsupportedCore is not null)
        {
            throw new TestConfigurationException(unsupportedCore);
        }

        string firmwareDirectory = XemuPaths.FindFirmwareDirectory(core) ?? string.Empty;
        return new TestFirmwareFiles
        {
            CorePath = core,
            BiosPath = ResolveFile(
                string.IsNullOrWhiteSpace(request.BiosPath) ? stored.BiosPath : request.BiosPath,
                firmwareDirectory,
                "Complex_4627.bin",
                "BIOS/flash ROM"),
            McpxPath = ResolveFile(
                string.IsNullOrWhiteSpace(request.McpxPath) ? stored.McpxRomPath : request.McpxPath,
                firmwareDirectory,
                "mcpx_1.0.bin",
                "MCPX boot ROM"),
            EepromPath = ResolveFile(
                string.IsNullOrWhiteSpace(request.EepromPath) ? stored.EepromPath : request.EepromPath,
                firmwareDirectory,
                "eeprom.bin",
                "EEPROM image"),
            HddPath = ResolveFile(
                string.IsNullOrWhiteSpace(request.HddPath) ? stored.HddPath : request.HddPath,
                firmwareDirectory,
                "xbox_hdd.qcow2",
                "hard-disk image"),
        };
    }

    private static string ResolveFile(string configured, string firmwareDirectory, string fileName, string label)
    {
        string candidate;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            candidate = configured.Trim();
        }
        else if (!string.IsNullOrWhiteSpace(firmwareDirectory))
        {
            candidate = Path.Combine(firmwareDirectory, fileName);
        }
        else
        {
            throw new TestConfigurationException(
                $"The {label} was not found. Pass it on the command line or set it in Settings.");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(candidate);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new TestConfigurationException($"The {label} path is not valid: {candidate}", exception);
        }

        if (!File.Exists(fullPath))
        {
            throw new TestConfigurationException($"The {label} was not found: {fullPath}");
        }

        return fullPath;
    }
}

internal sealed class TestMediaFile
{
    public string Slug { get; init; } = string.Empty;

    public string Path { get; init; } = string.Empty;

    public string FileName => System.IO.Path.GetFileName(Path);
}

internal static class TestMediaDiscovery
{
    private static readonly string[] Extensions = [".iso", ".xiso", ".chd", ".cci", ".zar"];

    public static List<TestMediaFile> Discover(TestRunRequest request)
    {
        var paths = new List<string>();
        foreach (string disc in request.Discs)
        {
            string path = ValidateExplicitPath(disc, "--disc");
            if (!IsSupported(path))
            {
                throw new TestConfigurationException(
                    $"Unsupported Xbox disc image extension: {path}. Supported: {string.Join(", ", Extensions)}");
            }

            paths.Add(path);
        }

        foreach (string list in request.Lists)
        {
            string listPath = ValidateExplicitPath(list, "--list");
            string directory = Path.GetDirectoryName(listPath) ?? Environment.CurrentDirectory;
            foreach (string raw in File.ReadLines(listPath))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#'))
                {
                    continue;
                }

                line = Environment.ExpandEnvironmentVariables(line);
                string candidate = Path.IsPathRooted(line)
                    ? line
                    : Path.GetFullPath(Path.Combine(directory, line));
                if (!File.Exists(candidate))
                {
                    throw new TestConfigurationException($"The list entry was not found: {candidate}");
                }

                if (!IsSupported(candidate))
                {
                    throw new TestConfigurationException(
                        $"Unsupported Xbox disc image extension in list: {candidate}");
                }

                paths.Add(candidate);
            }
        }

        foreach (string folder in request.Folders)
        {
            string root = ValidateFolder(folder);
            foreach (string path in EnumerateSupported(root))
            {
                paths.Add(path);
            }
        }

        var unique = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            string full;
            try
            {
                full = Path.GetFullPath(path);
            }
            catch (Exception exception) when (exception is ArgumentException
                                                  or NotSupportedException
                                                  or PathTooLongException)
            {
                throw new TestConfigurationException($"The disc path is not valid: {path}", exception);
            }

            if (seen.Add(full))
            {
                unique.Add(full);
            }
        }

        unique.Sort(StringComparer.OrdinalIgnoreCase);
        var usedSlugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<TestMediaFile>(unique.Count);
        foreach (string path in unique)
        {
            string baseSlug = SlugFor(Path.GetFileNameWithoutExtension(path));
            string slug = baseSlug;
            for (int suffix = 2; !usedSlugs.Add(slug); suffix++)
            {
                slug = baseSlug + "-" + suffix.ToString(CultureInfo.InvariantCulture);
            }

            result.Add(new TestMediaFile { Slug = slug, Path = path });
        }

        if (result.Count == 0)
        {
            throw new TestConfigurationException(
                "No supported Xbox disc images were found. Pass --disc, --folder or --list.");
        }

        return result;
    }

    internal static bool IsSupported(string path)
    {
        string extension = Path.GetExtension(path);
        return Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
    }

    private static string ValidateExplicitPath(string path, string switchName)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new TestConfigurationException($"{switchName} needs a file path.");
        }

        string full = Path.GetFullPath(path.Trim());
        if (!File.Exists(full))
        {
            throw new TestConfigurationException($"The file passed to {switchName} was not found: {full}");
        }

        return full;
    }

    private static string ValidateFolder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            throw new TestConfigurationException("--folder needs a directory path.");
        }

        string full = Path.GetFullPath(folder.Trim());
        if (!Directory.Exists(full))
        {
            throw new TestConfigurationException($"The folder was not found: {full}");
        }

        return full;
    }

    private static IEnumerable<string> EnumerateSupported(string root)
    {
        var pending = new Stack<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        pending.Push(root);
        while (pending.Count > 0)
        {
            string directory = pending.Pop();
            string canonical;
            try
            {
                canonical = Path.GetFullPath(directory);
            }
            catch (Exception exception) when (exception is ArgumentException
                                                  or IOException
                                                  or NotSupportedException
                                                  or PathTooLongException)
            {
                continue;
            }

            if (!visited.Add(canonical))
            {
                continue;
            }

            string[] files;
            try
            {
                files = Directory.GetFiles(directory);
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or DirectoryNotFoundException)
            {
                continue;
            }

            foreach (string file in files)
            {
                if (IsSupported(file))
                {
                    yield return file;
                }
            }

            string[] children;
            try
            {
                children = Directory.GetDirectories(directory);
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or DirectoryNotFoundException)
            {
                continue;
            }

            foreach (string child in children)
            {
                try
                {
                    FileAttributes attributes = File.GetAttributes(child);
                    if ((attributes & FileAttributes.ReparsePoint) != FileAttributes.None)
                    {
                        continue;
                    }
                }
                catch (Exception exception) when (exception is IOException
                                                      or UnauthorizedAccessException)
                {
                    continue;
                }

                pending.Push(child);
            }
        }
    }

    internal static string SlugFor(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char character in text)
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        string slug = builder.ToString().Trim('-');
        if (slug.Length == 0)
        {
            slug = "disc";
        }
        else if (slug.Length > 48)
        {
            slug = slug[..48].TrimEnd('-');
        }

        return slug;
    }
}

internal sealed class TestScratch : IDisposable
{
    private readonly bool _keep;
    private bool _disposed;

    private TestScratch(string directory, string workDirectory, string screenshotDirectory, string eepromPath, string hddPath, bool keep)
    {
        Directory = directory;
        WorkDirectory = workDirectory;
        ScreenshotDirectory = screenshotDirectory;
        EepromPath = eepromPath;
        HddPath = hddPath;
        _keep = keep;
    }

    public string Directory { get; }

    public string WorkDirectory { get; }

    public string ScreenshotDirectory { get; }

    public string EepromPath { get; }

    public string HddPath { get; }

    public static TestScratch Create(
        string scratchRoot,
        string label,
        string eepromSource,
        string hddSource,
        bool keep)
    {
        string labelHash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(label)))[..8].ToLowerInvariant();
        string directory = Path.Combine(
            scratchRoot,
            TestMediaDiscovery.SlugFor(label) + "-" + labelHash);
        string work = Path.Combine(directory, "xemu");
        string screenshots = Path.Combine(directory, "screenshots");
        try
        {
            if (System.IO.Directory.Exists(directory))
            {
                System.IO.Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or DirectoryNotFoundException)
        {
            // A stale scratch folder is best-effort; copies below overwrite its files.
        }

        System.IO.Directory.CreateDirectory(work);
        System.IO.Directory.CreateDirectory(screenshots);

        string eeprom = Path.Combine(directory, "eeprom.bin");
        File.Copy(eepromSource, eeprom, overwrite: true);
        string hddExtension = Path.GetExtension(hddSource);
        string hdd = Path.Combine(directory, "hdd" + hddExtension);
        File.Copy(hddSource, hdd, overwrite: true);
        return new TestScratch(directory, work, screenshots, eeprom, hdd, keep);
    }

    /// <summary>
    /// Creates a per-title scratch folder that reuses a shared HDD image instead
    /// of copying the (usually large) image for every title. The caller owns the
    /// shared image and must not delete it through <see cref="Dispose"/>.
    /// </summary>
    public static TestScratch CreateWithSharedHdd(
        string scratchRoot,
        string label,
        string eepromSource,
        string hddPath,
        bool keep)
    {
        string labelHash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(label)))[..8].ToLowerInvariant();
        string directory = Path.Combine(
            scratchRoot,
            TestMediaDiscovery.SlugFor(label) + "-" + labelHash);
        string work = Path.Combine(directory, "xemu");
        string screenshots = Path.Combine(directory, "screenshots");
        try
        {
            if (System.IO.Directory.Exists(directory))
            {
                System.IO.Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or DirectoryNotFoundException)
        {
            // A stale scratch folder is best-effort; files below overwrite it.
        }

        System.IO.Directory.CreateDirectory(work);
        System.IO.Directory.CreateDirectory(screenshots);

        string eeprom = Path.Combine(directory, "eeprom.bin");
        File.Copy(eepromSource, eeprom, overwrite: true);
        return new TestScratch(directory, work, screenshots, eeprom, hddPath, keep);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_keep)
        {
            return;
        }

        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or DirectoryNotFoundException)
        {
            // A locked crash dump or leftover temporary file must not fail the test.
        }
    }
}

internal static class TestLaunchPlanner
{
    public static XemuLaunchSettings Build(
        TestRunRequest request,
        TestStoredSettings stored,
        TestFirmwareFiles firmware,
        TestScratch scratch,
        TestScenario scenario,
        string? discPath,
        CoreMediaInfo? media,
        string shaderCacheDirectory)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(firmware);
        ArgumentNullException.ThrowIfNull(scratch);
        ArgumentNullException.ThrowIfNull(scenario);

        CoreCapabilities? capabilities = CoreCapabilities.Read(firmware.CorePath);
        string renderer = ResolveRenderer(scenario.Renderer, capabilities);
        TestStoredSettings.StoredEeprom eeprom = stored.Eeprom;
        string region = ResolveRegion(eeprom.Region, media?.GameRegion ?? 0);
        string language = NormalizeLanguage(eeprom.Language);
        string video = ResolveVideoStandard(eeprom.VideoStandard, region);
        bool hasPresses = scenario.Presses.Count > 0;
        string audio = string.IsNullOrWhiteSpace(scenario.Audio) ? "none" : scenario.Audio.Trim().ToLowerInvariant();
        int ram = stored.RamMb is 64 or 128 or 256 ? stored.RamMb : 64;
        if (capabilities?.IsXBased == true && ram == 256)
        {
            ram = 128;
        }

        return new XemuLaunchSettings
        {
            CorePath = firmware.CorePath,
            CoreFlavor = capabilities?.IsXBased == true
                ? XemuLaunchSettings.CoreFlavorXBased
                : XemuLaunchSettings.CoreFlavorXGrid,
            Machine = XemuLaunchSettings.MachineXbox,
            BootRomPath = firmware.McpxPath,
            FlashRomPath = firmware.BiosPath,
            EepromPath = scratch.EepromPath,
            EepromRegion = region,
            EepromLanguage = language,
            EepromVideoStandard = video,
            HddPath = scratch.HddPath,
            HddFormat = HddFormatFor(scratch.HddPath),
            SnapshotStorePath = Path.Combine(scratch.Directory, "xbox_snapshots.qcow2"),
            DvdPath = discPath ?? string.Empty,
            RamMb = ram,
            GdbEnabled = false,
            WindowWidth = 1280,
            WindowHeight = 960,
            Renderer = renderer,
            PresentMode = "auto",
            Hdr = false,
            SurfaceScale = scenario.SurfaceScale,
            Brightness = 0,
            Contrast = 0,
            Saturation = 0,
            Gamma = 100,
            IntegerScale = false,
            Overscan = 0,
            Filtering = scenario.Filtering.ToLowerInvariant(),
            StartupSize = scenario.StartupSize,
            VSync = false,
            FullscreenOnStartup = false,
            FullscreenExclusive = false,
            AspectRatio = "auto",
            Fit = "scale",
            AvPack = "hdtv",
            AudioDsp = true,
            AudioDspJit = false,
            Hrtf = true,
            VolumeLimit = 1.0,
            VoiceWorkers = 0,
            AudioBackend = audio,
            AudioDevice = string.IsNullOrWhiteSpace(scenario.AudioDevice) ? string.Empty : scenario.AudioDevice.Trim(),
            AudioLatencyMilliseconds = 50,
            AudioWavPath = string.Equals(audio, "wav", StringComparison.Ordinal)
                ? Path.Combine(scratch.WorkDirectory, "audio.wav")
                : string.Empty,
            SkipBootAnimation = true,
            ShowMenuBar = false,
            DisplaySinkName = XemuDisplaySink.CreateName(),
            DisplaySinkCountersOnly = true,
            InputSinkName = hasPresses && XemuInputSink.IsSupported
                ? XemuInputSink.CreateName()
                : string.Empty,
            InputAutoBind = true,
            ControllerKinds = XemuControllerKinds.Defaults(),
            PresentationFilter = XemuPresentationFilter.Normalize(scenario.PresentationFilter),
            FpsOverlay = false,
            DiagnosticOverlay = false,
            StatsOverlay = false,
            OverlayPosition = 0,
            OverlayScale = 0,
            OverlayOpacity = 75,
            OverlayDetail = 1,
            OverlayUpdateMilliseconds = 250,
            OverlayMargin = 12,
            HighPriorityCore = false,
            FrameRateLimit = 0,
            FrameSkip = false,
            WorkingDirectory = scratch.WorkDirectory,
            ScreenshotDirectory = scratch.ScreenshotDirectory,
            ShaderCacheDirectory = shaderCacheDirectory,
        };
    }

    internal static string ResolveRenderer(string renderer, CoreCapabilities? capabilities)
    {
        string key = renderer.Trim().ToUpperInvariant();
        if (string.Equals(key, CoreCapabilities.RendererAuto, StringComparison.Ordinal))
        {
            return capabilities?.SupportsVulkan == true
                ? CoreCapabilities.RendererVulkan
                : CoreCapabilities.RendererOpenGl;
        }

        if (string.Equals(key, CoreCapabilities.RendererNull, StringComparison.Ordinal))
        {
            return key;
        }

        if (capabilities is null)
        {
            return key;
        }

        if (!capabilities.Has(key))
        {
            throw new TestConfigurationException(
                $"The core does not support the requested renderer '{key}'.");
        }

        return key;
    }

    internal static string ResolveRegion(string? configured, uint gameRegion)
    {
        string region = string.IsNullOrWhiteSpace(configured) ? "auto" : configured.Trim();
        if (!string.Equals(region, "auto", StringComparison.Ordinal))
        {
            return region is "north_america" or "japan" or "europe" ? region : "auto";
        }

        if ((gameRegion & 0x00000001u) != 0)
        {
            return "north_america";
        }

        if ((gameRegion & 0x00000004u) != 0)
        {
            return "europe";
        }

        return (gameRegion & 0x00000002u) != 0 ? "japan" : "auto";
    }

    internal static string ResolveVideoStandard(string? configured, string region)
    {
        string video = string.IsNullOrWhiteSpace(configured) ? "auto" : configured.Trim();
        if (!string.Equals(video, "auto", StringComparison.Ordinal))
        {
            return video is "ntsc_m" or "ntsc_j" or "pal_i" or "pal_m" ? video : "auto";
        }

        return region switch
        {
            "japan" => "ntsc_j",
            "europe" => "pal_i",
            "north_america" => "ntsc_m",
            _ => "auto",
        };
    }

    private static string NormalizeLanguage(string? configured)
    {
        string language = string.IsNullOrWhiteSpace(configured) ? "auto" : configured.Trim();
        return language is "auto" or "english" or "japanese" or "german" or "french" or "spanish"
            or "italian" or "korean" or "chinese" or "portuguese"
            ? language
            : "auto";
    }

    private static string HddFormatFor(string path)
    {
        if (path.EndsWith(".qcow2", StringComparison.OrdinalIgnoreCase))
        {
            return "qcow2";
        }

        if (path.EndsWith(".raw", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".img", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
        {
            return "raw";
        }

        return "auto";
    }
}
