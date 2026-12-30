using System;
using System.IO;

namespace XGrid.Core.Xemu;

/// <summary>
/// Locates the XGrid core executable and its default firmware images. The
/// packaged layout puts the core beside the application
/// (<c>core/xgrid/XGridCore.exe</c>); the development layout keeps the built
/// core under <c>core/dist</c> and a prebuilt core under <c>data/xemu</c>.
/// Legacy xemu-named paths are still accepted so an older package starts.
/// </summary>
public static class XemuPaths
{
    /// <summary>Environment variable that overrides the core executable path.</summary>
    public const string CorePathVariable = "XGRID_CORE";

    /// <summary>Environment variable that overrides the secondary Core2 executable path.</summary>
    public const string SecondaryCorePathVariable = "XGRID_CORE2";

    /// <summary>Legacy environment variable kept as a fallback for older scripts.</summary>
    public const string LegacyCorePathVariable = "XGRID_XEMU_CORE";

    /// <summary>Relative path of the packaged XGrid core.</summary>
    public static string PackagedCoreRelativePath
    {
        get { return Path.Combine("core", "xgrid", CoreExecutableName); }
    }

    /// <summary>Relative path of the packaged secondary Core2.</summary>
    public static string PackagedSecondaryCoreRelativePath
    {
        get { return Path.Combine("core", "xgrid2", SecondaryCoreExecutableName); }
    }

    /// <summary>Relative path of the core built from the tracked <c>core/</c> tree.</summary>
    public static string BuiltCoreRelativePath
    {
        get { return Path.Combine("core", "dist", CoreExecutableName); }
    }

    /// <summary>Relative path of the secondary Core2 built from the tracked tree.</summary>
    public static string BuiltSecondaryCoreRelativePath
    {
        get { return Path.Combine("core", "dist", "xgrid2", SecondaryCoreExecutableName); }
    }

    /// <summary>Relative path of the development core (repository layout).</summary>
    public static string DevelopmentCoreRelativePath
    {
        get { return Path.Combine("data", "xemu", CoreExecutableName); }
    }

    private static string CoreExecutableName => OperatingSystem.IsWindows() ? "XGridCore.exe" : "XGridCore";

    private static string SecondaryCoreExecutableName => OperatingSystem.IsWindows() ? "XGridCore2.exe" : "XGridCore2";

    private static string LegacyCoreExecutableName => OperatingSystem.IsWindows() ? "xemu.exe" : "xemu";

    private static string LegacyPackagedCoreRelativePath
    {
        get { return Path.Combine("core", "xemu", LegacyCoreExecutableName); }
    }

    private static string LegacyBuiltCoreRelativePath
    {
        get { return Path.Combine("core", "dist", LegacyCoreExecutableName); }
    }

    private static string LegacyDevelopmentCoreRelativePath
    {
        get { return Path.Combine("data", "xemu", LegacyCoreExecutableName); }
    }

    /// <summary>
    /// Returns the core executable to launch: the explicit path when it exists,
    /// then the environment override, then the packaged path, then the
    /// development path found by walking up from the application and the
    /// current directory.
    /// </summary>
    /// <param name="explicitPath">A path the user configured, or null.</param>
    /// <returns>The absolute path, or null when no core was found.</returns>
    public static string? FindCore(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath))
        {
            return Path.GetFullPath(explicitPath);
        }

        string? fromEnvironment = FindEnvironmentCore();
        if (fromEnvironment is not null)
        {
            return fromEnvironment;
        }

        string packaged = Path.Combine(AppContext.BaseDirectory, PackagedCoreRelativePath);
        if (File.Exists(packaged))
        {
            return Path.GetFullPath(packaged);
        }

        string legacyPackaged = Path.Combine(AppContext.BaseDirectory, LegacyPackagedCoreRelativePath);
        if (File.Exists(legacyPackaged))
        {
            return Path.GetFullPath(legacyPackaged);
        }

        // The maintained core is built from the tracked core/ tree; prefer it
        // over the prebuilt reference so a development run exercises the tree
        // the solution actually edits.
        string? built = FindFirstUpwards(BuiltCoreRelativePath, LegacyBuiltCoreRelativePath);
        if (built is not null)
        {
            return built;
        }

        return FindFirstUpwards(DevelopmentCoreRelativePath, LegacyDevelopmentCoreRelativePath);
    }

    /// <summary>
    /// Returns the secondary Core2 executable to launch: the explicit path
    /// when it exists, then the <c>XGRID_CORE2</c> override, then the packaged
    /// <c>core/xgrid2/XGridCore2.exe</c> layout, then the build output under
    /// <c>core/dist/xgrid2</c> found by walking up from the application and the
    /// current directory.
    /// </summary>
    /// <param name="explicitPath">A Core2 path the user configured, or null.</param>
    /// <returns>The absolute path, or null when no secondary core was found.</returns>
    public static string? FindSecondaryCore(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath))
        {
            return Path.GetFullPath(explicitPath);
        }

        string? fromEnvironment = FindEnvironmentPath(SecondaryCorePathVariable);
        if (fromEnvironment is not null)
        {
            return fromEnvironment;
        }

        string packaged = Path.Combine(AppContext.BaseDirectory, PackagedSecondaryCoreRelativePath);
        if (File.Exists(packaged))
        {
            return Path.GetFullPath(packaged);
        }

        return FindFirstUpwards(BuiltSecondaryCoreRelativePath);
    }

    /// <summary>
    /// Resolves the core selected by the settings: the primary core, the
    /// secondary Core2, or an explicit binary path. The legacy <c>auto</c>
    /// selection uses an explicit path when one is configured and the primary
    /// core otherwise, preserving settings written before the selector existed.
    /// </summary>
    /// <param name="explicitPath">Configured explicit binary path, or null/empty.</param>
    /// <param name="selection">
    /// <c>primary</c>, <c>secondary</c>, <c>explicit</c>, or legacy <c>auto</c>.
    /// </param>
    /// <returns>The absolute core executable path, or null when it is missing.</returns>
    public static string? ResolveCore(string? explicitPath, string? selection)
    {
        string normalized = (selection ?? string.Empty).Trim().ToLowerInvariant();
        if (string.Equals(normalized, "secondary", StringComparison.Ordinal))
        {
            return FindSecondaryCore();
        }

        if (string.Equals(normalized, "primary", StringComparison.Ordinal))
        {
            return FindCore();
        }

        if (string.Equals(normalized, "explicit", StringComparison.Ordinal))
        {
            return !string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath)
                ? Path.GetFullPath(explicitPath)
                : null;
        }

        // Empty/auto: keep the pre-selector behavior.
        return FindCore(explicitPath);
    }

    /// <summary>
    /// Returns the directory that holds the development firmware images
    /// (<c>data/xemu</c> with the MCPX ROM, flash ROM, EEPROM and HDD), or null.
    /// </summary>
    /// <param name="corePath">Optional known core path; its directory wins.</param>
    /// <returns>The absolute directory, or null.</returns>
    public static string? FindFirmwareDirectory(string? corePath = null)
    {
        if (!string.IsNullOrWhiteSpace(corePath))
        {
            string? directory = Path.GetDirectoryName(Path.GetFullPath(corePath));
            if (directory is not null && File.Exists(Path.Combine(directory, "mcpx_1.0.bin")))
            {
                return directory;
            }
        }

        return FindUpwards(AppContext.BaseDirectory, Path.Combine("data", "xemu"))
               ?? FindUpwards(Environment.CurrentDirectory, Path.Combine("data", "xemu"));
    }

    private static string? FindEnvironmentCore()
    {
        return FindEnvironmentPath(CorePathVariable) ?? FindEnvironmentPath(LegacyCorePathVariable);
    }

    private static string? FindEnvironmentPath(string variable)
    {
        string? value = Environment.GetEnvironmentVariable(variable);
        if (!string.IsNullOrWhiteSpace(value) && File.Exists(value))
        {
            return Path.GetFullPath(value);
        }

        return null;
    }

    private static string? FindFirstUpwards(params string[] relativePaths)
    {
        foreach (string relativePath in relativePaths)
        {
            string? found = FindUpwards(AppContext.BaseDirectory, relativePath)
                            ?? FindUpwards(Environment.CurrentDirectory, relativePath);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static string? FindUpwards(string? start, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(start))
        {
            return null;
        }

        var directory = new DirectoryInfo(Path.GetFullPath(start));
        while (directory is not null)
        {
            string candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }

            directory = directory.Parent;
        }

        return null;
    }
}
