using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace XGrid.Diagnostics;

/// <summary>The result of one helper process invocation.</summary>
internal sealed record UpdateProcessResult(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    bool TimedOut)
{
    /// <summary>Gets a value indicating whether the process was started and exited cleanly.</summary>
    public bool Succeeded => !TimedOut && ExitCode == 0;

    /// <summary>Gets the combined output for a readable failure message.</summary>
    public string CombinedOutput
    {
        get
        {
            string output = StandardOutput.Trim();
            string error = StandardError.Trim();
            if (output.Length == 0)
            {
                return error;
            }

            return error.Length == 0 ? output : output + Environment.NewLine + error;
        }
    }
}

/// <summary>Runs external platform tools and detached helpers for the updater.</summary>
internal interface IUpdateProcessRunner
{
    /// <summary>Runs one process to completion with a timeout.</summary>
    /// <param name="fileName">The executable path.</param>
    /// <param name="arguments">The arguments.</param>
    /// <param name="timeout">The maximum time to wait.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The process result.</returns>
    UpdateProcessResult Run(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);

    /// <summary>Starts one process without waiting for it.</summary>
    /// <param name="fileName">The executable path.</param>
    /// <param name="arguments">The arguments.</param>
    /// <param name="workingDirectory">The initial working directory.</param>
    /// <param name="error">A readable failure reason when the process did not start.</param>
    /// <returns><see langword="true"/> when the process started.</returns>
    bool TryStartDetached(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        out string? error);
}

/// <summary>The default process runner built on <see cref="Process"/>.</summary>
internal sealed class DefaultUpdateProcessRunner : IUpdateProcessRunner
{
    /// <inheritdoc />
    public UpdateProcessResult Run(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var info = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        try
        {
            using var process = new Process();
            process.StartInfo = info;
            if (!process.Start())
            {
                return new UpdateProcessResult(-1, string.Empty, "The process did not start.", false);
            }

            Task<string> output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
            int milliseconds = timeout <= TimeSpan.Zero
                ? Timeout.Infinite
                : (int)Math.Min(int.MaxValue, timeout.TotalMilliseconds);
            if (!process.WaitForExit(milliseconds))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // The process exited between the timeout and the kill.
                }

                return new UpdateProcessResult(-1, string.Empty, "The process timed out.", true);
            }

            process.WaitForExit();
            return new UpdateProcessResult(
                process.ExitCode,
                output.GetAwaiter().GetResult(),
                error.GetAwaiter().GetResult(),
                false);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception
                                              or InvalidOperationException
                                              or IOException
                                              or UnauthorizedAccessException)
        {
            return new UpdateProcessResult(-1, string.Empty, exception.Message, false);
        }
    }

    /// <inheritdoc />
    public bool TryStartDetached(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        out string? error)
    {
        try
        {
            var info = new ProcessStartInfo(fileName)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = workingDirectory,
            };
            foreach (string argument in arguments)
            {
                info.ArgumentList.Add(argument);
            }

            using Process? process = Process.Start(info);
            if (process is null)
            {
                error = "The helper process did not start.";
                return false;
            }

            error = null;
            return true;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception
                                              or InvalidOperationException
                                              or IOException)
        {
            error = exception.Message;
            return false;
        }
    }
}

/// <summary>Reads the details printed by <c>codesign -dv</c>.</summary>
internal sealed record MacCodeSignatureInfo(bool IsAdHoc, string? TeamIdentifier)
{
    /// <summary>Gets a value indicating whether a production identity signed the app.</summary>
    public bool IsProductionSigned =>
        !IsAdHoc && !string.IsNullOrWhiteSpace(TeamIdentifier)
        && !string.Equals(TeamIdentifier, "not set", StringComparison.OrdinalIgnoreCase);

    /// <summary>Parses the textual output of <c>codesign -dv --verbose=4</c>.</summary>
    /// <param name="output">The combined output.</param>
    /// <returns>The parsed details.</returns>
    public static MacCodeSignatureInfo Parse(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        bool adHoc = false;
        string? team = null;
        foreach (string raw in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = raw.Trim();
            if (line.StartsWith("Signature=", StringComparison.OrdinalIgnoreCase))
            {
                adHoc = string.Equals(line["Signature=".Length..].Trim(), "adhoc", StringComparison.OrdinalIgnoreCase);
            }
            else if (line.StartsWith("TeamIdentifier=", StringComparison.OrdinalIgnoreCase))
            {
                team = line["TeamIdentifier=".Length..].Trim();
            }
        }

        return new MacCodeSignatureInfo(adHoc, team);
    }
}

/// <summary>Checks that a macOS application is Developer ID signed and accepted by Gatekeeper.</summary>
internal static class MacUpdateVerifier
{
    /// <summary>
    /// Verifies the code signature, production identity and Gatekeeper
    /// assessment of a mounted or staged application bundle.
    /// </summary>
    /// <param name="appPath">The <c>XGrid.app</c> path.</param>
    /// <param name="runner">The process runner.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>Null when accepted, or a readable refusal reason.</returns>
    public static string? Verify(
        string appPath,
        IUpdateProcessRunner runner,
        CancellationToken cancellationToken)
    {
        UpdateProcessResult verify = runner.Run(
            "/usr/bin/codesign",
            ["--verify", "--deep", "--strict", "--verbose=2", appPath],
            TimeSpan.FromMinutes(2),
            cancellationToken);
        if (!verify.Succeeded)
        {
            return "The macOS application failed code-signature verification: "
                   + (verify.CombinedOutput.Length > 0 ? verify.CombinedOutput : "codesign rejected the bundle.");
        }

        UpdateProcessResult details = runner.Run(
            "/usr/bin/codesign",
            ["-dv", "--verbose=4", appPath],
            TimeSpan.FromMinutes(1),
            cancellationToken);
        if (!details.Succeeded)
        {
            return "The macOS application signature could not be inspected: " + details.CombinedOutput;
        }

        MacCodeSignatureInfo info = MacCodeSignatureInfo.Parse(details.StandardOutput + "\n" + details.StandardError);
        if (!info.IsProductionSigned)
        {
            return "This macOS build is ad-hoc signed or not notarized; XGrid only replaces it automatically after Developer ID signing and notarization.";
        }

        UpdateProcessResult assessment = runner.Run(
            "/usr/bin/spctl",
            ["--assess", "--type", "execute", "--verbose=2", appPath],
            TimeSpan.FromMinutes(1),
            cancellationToken);
        if (!assessment.Succeeded)
        {
            return "Gatekeeper did not accept the macOS application; it must be notarized before automatic installation.";
        }

        return null;
    }
}

/// <summary>File and bundle helpers shared by the update apply strategies.</summary>
internal static class UpdateFileSystem
{
    /// <summary>Copies a directory tree, optionally leaving one subtree out.</summary>
    /// <param name="source">The source folder.</param>
    /// <param name="destination">The destination folder.</param>
    /// <param name="excludedPath">An absolute path to omit from the copy, or null.</param>
    public static void CopyDirectory(string source, string destination, string? excludedPath = null)
    {
        string sourceRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        string excluded = excludedPath is null
            ? string.Empty
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(excludedPath));
        _ = Directory.CreateDirectory(destination);
        foreach (string directory in Directory.EnumerateDirectories(sourceRoot, "*", SearchOption.AllDirectories))
        {
            if (IsSameOrUnder(directory, excluded))
            {
                continue;
            }

            string relative = Path.GetRelativePath(sourceRoot, directory);
            _ = Directory.CreateDirectory(Path.Combine(destination, relative));
        }

        foreach (string file in Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories))
        {
            if (IsSameOrUnder(file, excluded))
            {
                continue;
            }

            string relative = Path.GetRelativePath(sourceRoot, file);
            string target = Path.Combine(destination, relative);
            string? parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent))
            {
                _ = Directory.CreateDirectory(parent);
            }

            CopyFile(file, target);
        }
    }

    /// <summary>Copies one file and preserves its Unix mode where applicable.</summary>
    /// <param name="source">The source file.</param>
    /// <param name="destination">The destination file.</param>
    public static void CopyFile(string source, string destination)
    {
        File.Copy(source, destination, overwrite: true);
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(destination, File.GetUnixFileMode(source));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The copied file still contains the payload; mode is best effort.
            }
        }
    }

    /// <summary>Makes a file executable on Unix.</summary>
    /// <param name="path">The file path.</param>
    public static void SetExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            UnixFileMode current = File.GetUnixFileMode(path);
            File.SetUnixFileMode(
                path,
                current
                | UnixFileMode.UserExecute
                | UnixFileMode.GroupExecute
                | UnixFileMode.OtherExecute);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Debug(exception, "Could not mark the update file executable: {Path}", path);
        }
    }

    /// <summary>Probes whether a directory allows creating and removing a file.</summary>
    /// <param name="directory">The folder to probe.</param>
    /// <returns><see langword="true"/> when the folder is writable.</returns>
    public static bool IsWritableDirectory(string directory)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                return false;
            }

            string probe = Path.Combine(directory, ".xgrid-write-probe-" + Guid.NewGuid().ToString("N"));
            using (File.Create(probe, 1, FileOptions.DeleteOnClose))
            {
                // The file is deleted when the handle closes.
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Deletes a directory tree, ignoring cleanup failures.</summary>
    /// <param name="path">The directory path.</param>
    public static void TryDeleteDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return;
        }

        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not remove the update directory {Path}", path);
        }
    }

    /// <summary>Deletes a file, ignoring cleanup failures.</summary>
    /// <param name="path">The file path.</param>
    public static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not remove the update file {Path}", path);
        }
    }

    /// <summary>Returns whether a path is the same as, or inside, a root path.</summary>
    /// <param name="path">The candidate path.</param>
    /// <param name="root">The root path.</param>
    /// <returns><see langword="true"/> when contained.</returns>
    public static bool IsSameOrUnder(string path, string root)
    {
        if (string.IsNullOrEmpty(root))
        {
            return false;
        }

        string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (string.Equals(fullPath, fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string prefix = fullRoot + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Reads a bundle's <c>VERSION</c> file.</summary>
    /// <param name="bundleDirectory">The extracted bundle directory.</param>
    /// <returns>The trimmed version, or null when missing.</returns>
    public static string? ReadBundleVersion(string bundleDirectory)
    {
        string path = Path.Combine(bundleDirectory, "VERSION");
        try
        {
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Returns the frontend executable name for a host platform.</summary>
    /// <param name="platform">The host platform.</param>
    /// <returns>The file name.</returns>
    public static string FrontendName(UpdateHostPlatform platform)
    {
        return platform == UpdateHostPlatform.Windows ? "XGrid.exe" : "XGrid";
    }

    /// <summary>Returns the CLI executable name for a host platform.</summary>
    /// <param name="platform">The host platform.</param>
    /// <returns>The file name.</returns>
    public static string CliName(UpdateHostPlatform platform)
    {
        return platform == UpdateHostPlatform.Windows ? "XGrid.Cli.exe" : "XGrid.Cli";
    }

    /// <summary>Returns the native core executable relative to an extracted bundle.</summary>
    /// <param name="platform">The host platform.</param>
    /// <returns>The relative path.</returns>
    public static string CoreRelativePath(UpdateHostPlatform platform)
    {
        return platform == UpdateHostPlatform.Windows
            ? Path.Combine("core", "xgrid", "XGridCore.exe")
            : Path.Combine("core", "xgrid", "XGridCore");
    }

    /// <summary>Validates that a directory holds a complete frontend+CLI+core bundle of a version.</summary>
    /// <param name="directory">The bundle directory.</param>
    /// <param name="platform">The host platform.</param>
    /// <param name="expectedVersion">The expected product version.</param>
    /// <returns>Null when valid, or a readable failure reason.</returns>
    public static string? ValidateBundle(
        string directory,
        UpdateHostPlatform platform,
        string expectedVersion)
    {
        foreach (string required in new[]
                 {
                     FrontendName(platform),
                     CliName(platform),
                     CoreRelativePath(platform),
                 })
        {
            if (!File.Exists(Path.Combine(directory, required)))
            {
                return $"The update package is missing {required}.";
            }
        }

        string? version = ReadBundleVersion(directory);
        if (version is null)
        {
            return "The update package has no VERSION file.";
        }

        if (!string.Equals(version, expectedVersion, StringComparison.OrdinalIgnoreCase))
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"The update package contains version {version}, expected {expectedVersion}.");
        }

        return null;
    }
}
