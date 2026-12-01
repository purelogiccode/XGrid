using System;

namespace XGrid.Diagnostics;

/// <summary>A file that GitHub publishes beside a release.</summary>
public sealed record GitHubReleaseAsset
{
    /// <summary>Gets the file name published by the release.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Gets the browser download URL.</summary>
    public Uri DownloadUrl { get; init; } = new("https://github.com", UriKind.Absolute);

    /// <summary>Gets the API asset URL, used when a token must authorize the download.</summary>
    public Uri? ApiUrl { get; init; }

    /// <summary>Gets the published size in bytes, or zero when GitHub omits it.</summary>
    public long Size { get; init; }
}
