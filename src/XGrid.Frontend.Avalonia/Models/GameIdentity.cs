using System.Runtime.InteropServices;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>
/// XBE identity for one game image, supplied by the running core's media probe
/// so the shell does not have to open the container itself.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct GameIdentity
{
    /// <summary>Creates an identity from a core media probe.</summary>
    /// <param name="titleId">XBE certificate title id, or 0 when absent.</param>
    /// <param name="gameRegion">XBE certificate game-region mask.</param>
    /// <param name="version">XBE certificate version.</param>
    /// <param name="imageTimestamp">XBE header timestamp.</param>
    /// <param name="imageSize">XBE header image size in bytes.</param>
    public GameIdentity(
        uint titleId,
        uint gameRegion,
        uint version,
        uint imageTimestamp,
        uint imageSize)
    {
        TitleId = titleId;
        GameRegion = gameRegion;
        Version = version;
        ImageTimestamp = imageTimestamp;
        ImageSize = imageSize;
    }

    /// <summary>Gets the XBE certificate title id, or 0 when absent.</summary>
    public uint TitleId { get; }

    /// <summary>Gets the XBE certificate game-region mask.</summary>
    public uint GameRegion { get; }

    /// <summary>Gets the XBE certificate version.</summary>
    public uint Version { get; }

    /// <summary>Gets the XBE header timestamp.</summary>
    public uint ImageTimestamp { get; }

    /// <summary>Gets the XBE header image size in bytes.</summary>
    public uint ImageSize { get; }

    /// <summary>Gets a value indicating whether the certificate carries a title id.</summary>
    public bool HasTitleId => TitleId != 0;
}
