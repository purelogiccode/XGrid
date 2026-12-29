using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace XGrid.Diagnostics;

/// <summary>The kind of package a release publishes for one platform.</summary>
public enum UpdatePackageKind
{
    /// <summary>A Windows installer.</summary>
    Installer,

    /// <summary>A portable archive.</summary>
    Archive,

    /// <summary>A Linux AppImage.</summary>
    AppImage,

    /// <summary>A macOS disk image.</summary>
    DiskImage,
}

/// <summary>How far an update download has progressed.</summary>
public sealed record UpdateDownloadProgress(long BytesReceived, long TotalBytes)
{
    /// <summary>Gets the completed fraction, or zero when the total size is unknown.</summary>
    public double Fraction => TotalBytes > 0
        ? Math.Clamp((double)BytesReceived / TotalBytes, 0d, 1d)
        : 0d;
}

/// <summary>The outcome of downloading and verifying one release asset.</summary>
public sealed record UpdateDownloadResult
{
    /// <summary>Gets a value indicating whether the file was downloaded and matched its published SHA-256.</summary>
    public bool Succeeded => string.IsNullOrEmpty(Error);

    /// <summary>Gets the verified file path.</summary>
    public string FilePath { get; init; } = string.Empty;

    /// <summary>Gets the lower-case SHA-256 that was computed and verified.</summary>
    public string Sha256 { get; init; } = string.Empty;

    /// <summary>Gets the downloaded size in bytes.</summary>
    public long Bytes { get; init; }

    /// <summary>Gets the failure message, or null on success.</summary>
    public string? Error { get; init; }

    internal static UpdateDownloadResult Failure(string error)
    {
        return new UpdateDownloadResult { Error = error };
    }
}

/// <summary>
/// Downloads the release package for the running platform and verifies it
/// against the SHA-256 file published beside it. Nothing is executed or
/// installed here: the shell opens the verified file only after the user asks.
/// </summary>
public static class GitHubUpdateDownloader
{
    private const int CopyBufferBytes = 128 * 1024;
    private const int MaxChecksumBytes = 256 * 1024;
    private const long MaxPackageBytes = 8L * 1024 * 1024 * 1024;
    private static readonly TimeSpan DownloadAttemptTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ChecksumDownloadTimeout = TimeSpan.FromSeconds(60);

    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(20),
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
    })
    {
        // A release asset can be hundreds of megabytes. The caller owns the
        // overall deadline and cancels the token.
        Timeout = Timeout.InfiniteTimeSpan,
    };

    /// <summary>Gets the release RID for the running platform, or null when it is unsupported.</summary>
    /// <returns>A RID such as <c>win-x64</c>, or null.</returns>
    public static string? SelectTargetRid()
    {
        OSPlatform platform = OperatingSystem.IsWindows()
            ? OSPlatform.Windows
            : OperatingSystem.IsMacOS()
                ? OSPlatform.OSX
                : OperatingSystem.IsLinux()
                    ? OSPlatform.Linux
                    : default;
        return SelectTargetRid(platform, RuntimeInformation.OSArchitecture);
    }

    /// <summary>Gets the release RID for an explicit platform and architecture.</summary>
    /// <param name="platform">The operating system.</param>
    /// <param name="architecture">The process architecture.</param>
    /// <returns>A RID such as <c>linux-arm64</c>, or null when the release does not build it.</returns>
    public static string? SelectTargetRid(OSPlatform platform, Architecture architecture)
    {
        if (platform == OSPlatform.Windows)
        {
            return architecture switch
            {
                Architecture.X64 => "win-x64",
                Architecture.Arm64 => "win-arm64",
                _ => null,
            };
        }

        if (platform == OSPlatform.Linux)
        {
            return architecture switch
            {
                Architecture.X64 => "linux-x64",
                Architecture.Arm64 => "linux-arm64",
                _ => null,
            };
        }

        if (platform == OSPlatform.OSX)
        {
            return architecture == Architecture.Arm64 ? "osx-arm64" : null;
        }

        return null;
    }

    /// <summary>Selects the preferred package a release publishes for one RID.</summary>
    /// <param name="update">The release and its assets.</param>
    /// <param name="rid">The runtime identifier to select for.</param>
    /// <returns>The preferred asset, or null when the release has none for the RID.</returns>
    public static GitHubReleaseAsset? SelectAsset(GitHubUpdateInfo update, string rid)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentException.ThrowIfNullOrWhiteSpace(rid);

        foreach (string candidate in CandidateNames(rid))
        {
            foreach (GitHubReleaseAsset asset in update.Assets)
            {
                if (string.Equals(asset.Name, candidate, StringComparison.OrdinalIgnoreCase))
                {
                    return asset;
                }
            }
        }

        return null;
    }

    /// <summary>Classifies a release asset by its file name.</summary>
    /// <param name="fileName">The published file name.</param>
    /// <returns>The package kind.</returns>
    public static UpdatePackageKind GetPackageKind(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return UpdatePackageKind.Installer;
        }

        if (fileName.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase))
        {
            return UpdatePackageKind.DiskImage;
        }

        return fileName.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase)
            ? UpdatePackageKind.AppImage
            : UpdatePackageKind.Archive;
    }

    /// <summary>Gets the folder that receives downloads of one release.</summary>
    /// <param name="update">The release being downloaded.</param>
    /// <returns>A per-version folder under the local application data folder.</returns>
    public static string DefaultDownloadDirectory(GitHubUpdateInfo update)
    {
        ArgumentNullException.ThrowIfNull(update);
        return DefaultDownloadDirectory(update.LatestVersion.TrimStart('v', 'V'));
    }

    /// <summary>Gets the folder that receives downloads of one release version.</summary>
    /// <param name="version">The release version.</param>
    /// <returns>A per-version folder under the local application data folder.</returns>
    public static string DefaultDownloadDirectory(string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "XGrid",
            "updates",
            SafeDirectoryName(version));
    }

    /// <summary>Downloads and verifies the release package for a RID.</summary>
    /// <param name="update">The release and its assets.</param>
    /// <param name="rid">The runtime identifier to download for.</param>
    /// <param name="targetDirectory">The folder that receives the verified file.</param>
    /// <param name="options">The diagnostics options that carry the optional token.</param>
    /// <param name="progress">Optional byte progress.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The download result; inspect <see cref="UpdateDownloadResult.Error"/> for failures.</returns>
    public static Task<UpdateDownloadResult> DownloadAsync(
        GitHubUpdateInfo update,
        string rid,
        string targetDirectory,
        DiagnosticsOptions options,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        return DownloadAsync(update, rid, targetDirectory, options, Client, progress, cancellationToken);
    }

    internal static async Task<UpdateDownloadResult> DownloadAsync(
        GitHubUpdateInfo update,
        string rid,
        string targetDirectory,
        DiagnosticsOptions options,
        HttpClient client,
        IProgress<UpdateDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(rid);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDirectory);

        GitHubReleaseAsset? asset = SelectAsset(update, rid);
        if (asset is null)
        {
            return UpdateDownloadResult.Failure($"The release publishes no package for {rid}.");
        }

        GitHubReleaseAsset? checksums = FindChecksumAsset(update, rid);
        if (checksums is null)
        {
            return UpdateDownloadResult.Failure(
                $"The release publishes no SHA-256 file, so {asset.Name} cannot be verified.");
        }

        if (!IsSafeFileName(asset.Name))
        {
            return UpdateDownloadResult.Failure("The release asset name is not a plain file name.");
        }

        if (!string.Equals(asset.DownloadUrl.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal))
        {
            return UpdateDownloadResult.Failure("The release asset is not served over HTTPS.");
        }

        string filePath = Path.Combine(targetDirectory, asset.Name);
        string partialPath = filePath + ".part";
        string sha256;
        try
        {
            _ = Directory.CreateDirectory(targetDirectory);
            TryDelete(partialPath);
            sha256 = await DownloadToFileAsync(asset, options, client, partialPath, progress, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested && IsExpected(exception))
        {
            Log.Warning(exception, "The update download failed for {Asset}", asset.Name);
            TryDelete(partialPath);
            return UpdateDownloadResult.Failure("The download did not complete: " + exception.Message);
        }

        string checksumText;
        try
        {
            checksumText = await DownloadTextAsync(checksums, options, client, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested && IsExpected(exception))
        {
            Log.Warning(exception, "The update checksum download failed for {Asset}", checksums.Name);
            TryDelete(partialPath);
            return UpdateDownloadResult.Failure("The checksum file did not download: " + exception.Message);
        }

        string? expected = FindChecksum(checksumText, asset.Name);
        if (expected is null)
        {
            TryDelete(partialPath);
            return UpdateDownloadResult.Failure(
                $"The release checksum file has no entry for {asset.Name}.");
        }

        if (!string.Equals(expected, sha256, StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(partialPath);
            return UpdateDownloadResult.Failure(
                $"The downloaded {asset.Name} did not match the published SHA-256.");
        }

        long bytes = new FileInfo(partialPath).Length;
        if (asset.Size > 0 && bytes != asset.Size)
        {
            TryDelete(partialPath);
            return UpdateDownloadResult.Failure(
                $"The downloaded {asset.Name} has {bytes} bytes; the release publishes {asset.Size}.");
        }

        try
        {
            File.Move(partialPath, filePath, overwrite: true);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            Log.Warning(exception, "The verified update could not be moved to {Path}", filePath);
            TryDelete(partialPath);
            return UpdateDownloadResult.Failure(
                "The verified file could not be saved: " + exception.Message);
        }

        Log.Information(
            "Downloaded and verified {Asset} ({Bytes} bytes, SHA-256 {Sha256})",
            asset.Name,
            bytes,
            sha256);
        return new UpdateDownloadResult
        {
            FilePath = filePath,
            Sha256 = sha256,
            Bytes = bytes,
        };
    }

    /// <summary>
    /// Downloads one package to a temporary file and verifies its exact size and
    /// SHA-256 from a published checksum. Failed attempts delete the partial file and
    /// retry a bounded number of times.
    /// </summary>
    /// <param name="url">The HTTPS package URL.</param>
    /// <param name="fileName">The plain file name to save.</param>
    /// <param name="expectedSize">The expected size in bytes.</param>
    /// <param name="expectedSha256">The expected lower-case SHA-256.</param>
    /// <param name="targetDirectory">The folder that receives the verified file.</param>
    /// <param name="options">The diagnostics options that carry the optional token.</param>
    /// <param name="progress">Optional byte progress.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The download result; inspect <see cref="UpdateDownloadResult.Error"/> for failures.</returns>
    public static Task<UpdateDownloadResult> DownloadVerifiedAsync(
        Uri url,
        string fileName,
        long expectedSize,
        string expectedSha256,
        string targetDirectory,
        DiagnosticsOptions options,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        return DownloadVerifiedAsync(
            url,
            fileName,
            expectedSize,
            expectedSha256,
            targetDirectory,
            options,
            Client,
            progress,
            cancellationToken);
    }

    internal static async Task<UpdateDownloadResult> DownloadVerifiedAsync(
        Uri url,
        string fileName,
        long expectedSize,
        string expectedSha256,
        string targetDirectory,
        DiagnosticsOptions options,
        HttpClient client,
        IProgress<UpdateDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedSha256);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDirectory);
        if (!IsSafeFileName(fileName))
        {
            return UpdateDownloadResult.Failure("The release asset name is not a plain file name.");
        }

        if (!string.Equals(url.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal))
        {
            return UpdateDownloadResult.Failure("The release asset is not served over HTTPS.");
        }

        if (expectedSize <= 0)
        {
            return UpdateDownloadResult.Failure("The expected package size is not positive.");
        }

        if (expectedSize > MaxPackageBytes)
        {
            return UpdateDownloadResult.Failure("The expected package size exceeds the accepted limit.");
        }

        if (expectedSha256.Length != 64 || !IsHex(expectedSha256))
        {
            return UpdateDownloadResult.Failure("The expected package SHA-256 is not valid.");
        }

        string filePath = Path.Combine(targetDirectory, fileName);
        string partialPath = filePath + ".part";
        var asset = new GitHubReleaseAsset
        {
            Name = fileName,
            DownloadUrl = url,
            Size = expectedSize,
        };
        string expected = expectedSha256.ToLowerInvariant();
        Exception? lastError = null;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                _ = Directory.CreateDirectory(targetDirectory);
                TryDelete(partialPath);
                string actual = await DownloadToFileAsync(
                        asset,
                        options,
                        client,
                        partialPath,
                        progress,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        $"The downloaded {fileName} did not match the expected SHA-256.");
                }

                long bytes = new FileInfo(partialPath).Length;
                if (bytes != expectedSize)
                {
                    throw new InvalidDataException(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"The downloaded {fileName} has {bytes} bytes; the expected size is {expectedSize}."));
                }

                File.Move(partialPath, filePath, overwrite: true);
                Log.Information(
                    "Downloaded and verified {Asset} ({Bytes} bytes, SHA-256 {Sha256})",
                    fileName,
                    bytes,
                    actual);
                return new UpdateDownloadResult
                {
                    FilePath = filePath,
                    Sha256 = actual,
                    Bytes = bytes,
                };
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested
                                              && IsExpected(exception))
            {
                lastError = exception;
                TryDelete(partialPath);
                if (attempt < 3)
                {
                    Log.Warning(
                        exception,
                        "The update download attempt {Attempt} failed for {Asset}; retrying",
                        attempt,
                        fileName);
                    await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }

        Log.Warning(lastError, "The update download failed for {Asset}", fileName);
        return UpdateDownloadResult.Failure(
            "The download did not complete: " + (lastError?.Message ?? "unknown error"));
    }

    /// <summary>Reads the checksum for one file from a published checksum list.</summary>
    /// <param name="text">The checksum file contents.</param>
    /// <param name="fileName">The file to look up.</param>
    /// <returns>The lower-case SHA-256, or null when the file is not listed.</returns>
    internal static string? FindChecksum(string text, string fileName)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        foreach (string line in text.Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            string[] parts = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2)
            {
                continue;
            }

            string hash = parts[0];
            if (hash.Length != 64 || !IsHex(hash))
            {
                continue;
            }

            string name = parts[1].TrimStart('*');
            if (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase))
            {
                return hash.ToLowerInvariant();
            }
        }

        return null;
    }

    private static async Task<string> DownloadToFileAsync(
        GitHubReleaseAsset asset,
        DiagnosticsOptions options,
        HttpClient client,
        string path,
        IProgress<UpdateDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = CreateRequest(asset, options);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(DownloadAttemptTimeout);
        CancellationToken attemptToken = timeout.Token;
        using HttpResponseMessage response = await client
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attemptToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"HTTP {(int)response.StatusCode} for {asset.Name}"),
                inner: null,
                response.StatusCode);
        }

        long maxBytes = asset.Size > 0 ? asset.Size : MaxPackageBytes;
        if (maxBytes > MaxPackageBytes)
        {
            throw new InvalidDataException("The package is larger than the accepted limit.");
        }

        if (response.Content.Headers.ContentLength is { } declared && declared > maxBytes)
        {
            throw new InvalidDataException(
                $"The response announces {declared} bytes; at most {maxBytes} are accepted.");
        }

        long total = response.Content.Headers.ContentLength
                     ?? (asset.Size > 0 ? asset.Size : maxBytes);
        using Stream source = await response.Content
            .ReadAsStreamAsync(attemptToken)
            .ConfigureAwait(false);
        using var target = new FileStream(
            path,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            CopyBufferBytes,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[CopyBufferBytes];
        long received = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, attemptToken).ConfigureAwait(false)) > 0)
        {
            if (read > maxBytes - received)
            {
                throw new InvalidDataException(
                    $"The downloaded package exceeds the accepted size of {maxBytes} bytes.");
            }

            await target.WriteAsync(buffer.AsMemory(0, read), attemptToken).ConfigureAwait(false);
            hash.AppendData(buffer, 0, read);
            received += read;
            progress?.Report(new UpdateDownloadProgress(received, total));
        }

        await target.FlushAsync(attemptToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static async Task<string> DownloadTextAsync(
        GitHubReleaseAsset asset,
        DiagnosticsOptions options,
        HttpClient client,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = CreateRequest(asset, options);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ChecksumDownloadTimeout);
        CancellationToken attemptToken = timeout.Token;
        using HttpResponseMessage response = await client
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attemptToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"HTTP {(int)response.StatusCode} for {asset.Name}"),
                inner: null,
                response.StatusCode);
        }

        if (response.Content.Headers.ContentLength is { } declared && declared > MaxChecksumBytes)
        {
            throw new InvalidDataException("The checksum file is larger than expected.");
        }

        using Stream stream = await response.Content
            .ReadAsStreamAsync(attemptToken)
            .ConfigureAwait(false);
        using var memory = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, attemptToken).ConfigureAwait(false)) > 0)
        {
            if (read > MaxChecksumBytes - memory.Length)
            {
                throw new InvalidDataException("The checksum file is larger than expected.");
            }

            memory.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(memory.ToArray());
    }

    private static HttpRequestMessage CreateRequest(GitHubReleaseAsset asset, DiagnosticsOptions options)
    {
        // A token can only authorize the api.github.com asset URL; the public
        // browser URL is enough for the anonymous download.
        bool useApi = !string.IsNullOrWhiteSpace(options.GitHubToken)
            && asset.ApiUrl is not null
            && string.Equals(asset.ApiUrl.Host, "api.github.com", StringComparison.OrdinalIgnoreCase)
            && string.Equals(asset.ApiUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        Uri uri = useApi ? asset.ApiUrl! : asset.DownloadUrl;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Release assets must be served over HTTPS.");
        }

        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue(
            GitHubUpdateChecker.Sanitize(options.ApplicationName),
            GitHubUpdateChecker.Sanitize(options.Version)));
        if (useApi)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.GitHubToken);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
        }

        return request;
    }

    private static GitHubReleaseAsset? FindChecksumAsset(GitHubUpdateInfo update, string rid)
    {
        string[] candidates = [$"SHA256SUMS-{rid}.txt", "SHA256SUMS.txt"];
        foreach (string candidate in candidates)
        {
            foreach (GitHubReleaseAsset asset in update.Assets)
            {
                if (string.Equals(asset.Name, candidate, StringComparison.OrdinalIgnoreCase))
                {
                    return asset;
                }
            }
        }

        return null;
    }

    private static string[] CandidateNames(string rid)
    {
        return rid switch
        {
            // Prefer the portable archive on Windows: it updates without
            // running an installer and therefore works for unsigned releases.
            "win-x64" or "win-arm64" => [$"XGrid-{rid}.zip", $"XGrid-Setup-{rid}.exe"],
            "linux-x64" or "linux-arm64" => [$"XGrid-{rid}.AppImage", $"XGrid-{rid}.tar.gz"],
            "osx-arm64" => ["XGrid-osx-arm64.dmg", "XGrid-osx-arm64.tar.gz"],
            _ => [],
        };
    }

    private static bool IsSafeFileName(string name)
    {
        return name.Length > 0
               && name is not "." and not ".."
               && name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) < 0
               && string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal);
    }

    private static bool IsHex(string value)
    {
        foreach (char character in value)
        {
            if (!char.IsAsciiHexDigit(character))
            {
                return false;
            }
        }

        return true;
    }

    private static string SafeDirectoryName(string version)
    {
        string trimmed = version.Trim();
        if (trimmed.Length == 0)
        {
            return "update";
        }

        var builder = new StringBuilder(trimmed.Length);
        foreach (char character in trimmed)
        {
            builder.Append(char.IsLetterOrDigit(character) || character is '.' or '-' or '_'
                ? character
                : '-');
        }

        string result = builder.ToString().TrimEnd('.', ' ');
        return result.Length == 0 || result.Trim('.').Length == 0 ? "update" : result;
    }

    private static bool IsExpected(Exception exception)
    {
        return exception is HttpRequestException
            or IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or InvalidDataException
            or TaskCanceledException;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException exception)
        {
            Log.Debug(exception, "Could not remove the partial update file {Path}", path);
        }
        catch (UnauthorizedAccessException exception)
        {
            Log.Debug(exception, "Could not remove the partial update file {Path}", path);
        }
    }
}
