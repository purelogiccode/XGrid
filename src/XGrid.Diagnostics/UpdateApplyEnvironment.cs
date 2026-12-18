using System;
using System.IO;

namespace XGrid.Diagnostics;

/// <summary>The host operating system an update package is applied on.</summary>
public enum UpdateHostPlatform
{
    /// <summary>Windows.</summary>
    Windows,

    /// <summary>Linux.</summary>
    Linux,

    /// <summary>macOS.</summary>
    MacOs,
}

/// <summary>
/// Describes where the running application lives and how it was installed. The
/// apply service uses this to choose the package strategy and to refuse a
/// checkout, a read-only install or a development build.
/// </summary>
public sealed record UpdateApplyEnvironment
{
    /// <summary>Gets the running product version.</summary>
    public string RunningVersion { get; init; } = "0.0.0";

    /// <summary>Gets the host operating system used for package selection.</summary>
    public UpdateHostPlatform Platform { get; init; } = DetectHostPlatform();

    /// <summary>Gets the runtime identifier, when known.</summary>
    public string? Rid { get; init; }

    /// <summary>Gets the installed application folder, when the install is a folder.</summary>
    public string? InstallDirectory { get; init; }

    /// <summary>Gets the installed AppImage path, when the application runs from an AppImage.</summary>
    public string? InstallFile { get; init; }

    /// <summary>Gets the installed <c>XGrid.app</c> bundle path on macOS.</summary>
    public string? MacApplicationPath { get; init; }

    /// <summary>Gets the shell data folder that must never be replaced by an update.</summary>
    public string? DataDirectory { get; init; }

    /// <summary>Gets the frontend executable to launch after a successful update.</summary>
    public string? FrontendExecutablePath { get; init; }

    /// <summary>Gets the <c>XGrid.Cli</c> executable that can run the apply helper.</summary>
    public string? HelperExecutablePath { get; init; }

    /// <summary>Gets a value indicating whether the application runs from a git checkout.</summary>
    public bool DevelopmentCheckout { get; init; }

    /// <summary>Gets a value indicating whether the user explicitly consented to a portable archive update.</summary>
    public bool PortableConsent { get; init; }

    /// <summary>
    /// Gets an explicit writability result, or <see langword="null"/> to probe
    /// the install target when an update is applied.
    /// </summary>
    public bool? IsWritable { get; init; }

    /// <summary>Gets the host platform for the running process.</summary>
    /// <returns>The detected platform.</returns>
    public static UpdateHostPlatform DetectHostPlatform()
    {
        if (OperatingSystem.IsWindows())
        {
            return UpdateHostPlatform.Windows;
        }

        return OperatingSystem.IsMacOS() ? UpdateHostPlatform.MacOs : UpdateHostPlatform.Linux;
    }

    /// <summary>Detects the install layout of the running shell or CLI.</summary>
    /// <param name="runningVersion">The running product version.</param>
    /// <param name="portableConsent">Whether the user consented to replacing a portable folder.</param>
    /// <returns>The detected environment.</returns>
    public static UpdateApplyEnvironment Detect(
        string runningVersion,
        bool portableConsent = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runningVersion);
        UpdateHostPlatform platform = DetectHostPlatform();
        string appBase = TrimDirectory(AppContext.BaseDirectory);
        string? macApplication = platform == UpdateHostPlatform.MacOs
            ? FindMacApplicationBundle(appBase)
            : null;
        string? appImage = null;
        string installDirectory = appBase;
        if (platform == UpdateHostPlatform.Linux)
        {
            string? appImageValue = Environment.GetEnvironmentVariable("APPIMAGE");
            if (!string.IsNullOrWhiteSpace(appImageValue))
            {
                appImage = Path.GetFullPath(appImageValue);
                installDirectory = Path.GetDirectoryName(appImage) ?? appBase;
            }
        }
        else if (platform == UpdateHostPlatform.MacOs && macApplication is not null)
        {
            installDirectory = appBase;
        }

        string frontendName = platform == UpdateHostPlatform.Windows ? "XGrid.exe" : "XGrid";
        string cliName = platform == UpdateHostPlatform.Windows ? "XGrid.Cli.exe" : "XGrid.Cli";
        string? frontendPath = appImage
            ?? (macApplication is not null
                ? Path.Combine(macApplication, "Contents", "MacOS", "XGrid")
                : Path.Combine(appBase, frontendName));
        if (!File.Exists(frontendPath))
        {
            frontendPath = null;
        }

        string? processPath = Environment.ProcessPath;
        string? helperPath = null;
        string candidateCli = Path.Combine(appBase, cliName);
        if (File.Exists(candidateCli))
        {
            helperPath = candidateCli;
        }
        else if (processPath is not null
                 && string.Equals(Path.GetFileName(processPath), cliName, StringComparison.OrdinalIgnoreCase))
        {
            helperPath = processPath;
        }

        return new UpdateApplyEnvironment
        {
            RunningVersion = runningVersion,
            Platform = platform,
            Rid = GitHubUpdateDownloader.SelectTargetRid(),
            InstallDirectory = installDirectory,
            InstallFile = appImage,
            MacApplicationPath = macApplication,
            DataDirectory = ResolveDataDirectory(),
            FrontendExecutablePath = frontendPath,
            HelperExecutablePath = helperPath,
            DevelopmentCheckout = IsGitCheckout(installDirectory),
            PortableConsent = portableConsent,
        };
    }

    /// <summary>Resolves the shell data folder using the same rules as the shell.</summary>
    /// <returns>The data folder path.</returns>
    public static string ResolveDataDirectory()
    {
        string? overrideDirectory = Environment.GetEnvironmentVariable("XGRID_FRONTEND_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(overrideDirectory))
        {
            return Path.GetFullPath(overrideDirectory);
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

    /// <summary>Returns whether a folder is inside a git working tree.</summary>
    /// <param name="directory">The folder to inspect.</param>
    /// <returns><see langword="true"/> when a parent directory holds a <c>.git</c> entry.</returns>
    public static bool IsGitCheckout(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return false;
        }

        try
        {
            DirectoryInfo? current = new(Path.GetFullPath(directory));
            while (current is not null)
            {
                string git = Path.Combine(current.FullName, ".git");
                if (Directory.Exists(git) || File.Exists(git))
                {
                    return true;
                }

                current = current.Parent;
            }
        }
        catch (Exception exception) when (exception is ArgumentException
                                              or IOException
                                              or NotSupportedException
                                              or UnauthorizedAccessException)
        {
            return false;
        }

        return false;
    }

    private static string TrimDirectory(string path)
    {
        string full = Path.GetFullPath(path);
        return Path.TrimEndingDirectorySeparator(full);
    }

    private static string? FindMacApplicationBundle(string appBase)
    {
        string? current = appBase;
        while (!string.IsNullOrEmpty(current))
        {
            if (current.EndsWith(".app", StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(current))
            {
                return current;
            }

            current = Path.GetDirectoryName(current);
        }

        return null;
    }
}
