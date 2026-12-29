using System;

namespace XGrid.Diagnostics;

/// <summary>The release channel the updater follows.</summary>
public enum UpdateChannel
{
    /// <summary>The stable release channel.</summary>
    Stable,

    /// <summary>The opt-in beta release channel.</summary>
    Beta,
}

/// <summary>Maps update channels to the keys used in settings and state.</summary>
public static class UpdateChannels
{
    /// <summary>The stable channel key.</summary>
    public const string Stable = "stable";

    /// <summary>The beta channel key.</summary>
    public const string Beta = "beta";

    /// <summary>Parses a channel key.</summary>
    /// <param name="text">The persisted key.</param>
    /// <param name="channel">The parsed channel.</param>
    /// <returns><see langword="true"/> when the key is known.</returns>
    public static bool TryParse(string? text, out UpdateChannel channel)
    {
        if (string.Equals(text, Stable, StringComparison.OrdinalIgnoreCase))
        {
            channel = UpdateChannel.Stable;
            return true;
        }

        if (string.Equals(text, Beta, StringComparison.OrdinalIgnoreCase))
        {
            channel = UpdateChannel.Beta;
            return true;
        }

        channel = UpdateChannel.Stable;
        return false;
    }

    /// <summary>Gets the persisted key for a channel.</summary>
    /// <param name="channel">The channel.</param>
    /// <returns><c>stable</c> or <c>beta</c>.</returns>
    public static string ToKey(UpdateChannel channel)
    {
        return channel == UpdateChannel.Beta ? Beta : Stable;
    }
}

/// <summary>Maps package kinds to the keys used in the update state.</summary>
public static class UpdatePackageKinds
{
    /// <summary>The installer key.</summary>
    public const string Installer = "installer";

    /// <summary>The portable archive key.</summary>
    public const string Archive = "archive";

    /// <summary>The Linux AppImage key.</summary>
    public const string AppImage = "appimage";

    /// <summary>The macOS disk-image key.</summary>
    public const string DiskImage = "dmg";

    /// <summary>Parses a package kind key.</summary>
    /// <param name="text">The persisted key.</param>
    /// <param name="kind">The parsed kind.</param>
    /// <returns><see langword="true"/> when the key is known.</returns>
    public static bool TryParse(string? text, out UpdatePackageKind kind)
    {
        if (string.Equals(text, Installer, StringComparison.OrdinalIgnoreCase))
        {
            kind = UpdatePackageKind.Installer;
            return true;
        }

        if (string.Equals(text, Archive, StringComparison.OrdinalIgnoreCase))
        {
            kind = UpdatePackageKind.Archive;
            return true;
        }

        if (string.Equals(text, AppImage, StringComparison.OrdinalIgnoreCase))
        {
            kind = UpdatePackageKind.AppImage;
            return true;
        }

        if (string.Equals(text, DiskImage, StringComparison.OrdinalIgnoreCase))
        {
            kind = UpdatePackageKind.DiskImage;
            return true;
        }

        kind = UpdatePackageKind.Archive;
        return false;
    }

    /// <summary>Gets the persisted key for a package kind.</summary>
    /// <param name="kind">The package kind.</param>
    /// <returns>The lower-case key.</returns>
    public static string ToKey(UpdatePackageKind kind)
    {
        return kind switch
        {
            UpdatePackageKind.Installer => Installer,
            UpdatePackageKind.AppImage => AppImage,
            UpdatePackageKind.DiskImage => DiskImage,
            _ => Archive,
        };
    }
}
