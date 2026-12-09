using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace XGrid.Core.Xemu;

/// <summary>One media identity returned by the core's <c>MEDIA PROBE</c> command.</summary>
/// <remarks>
/// The core opens the image with its private media reader; the shell never
/// mounts the container. A failed probe is a valid response with
/// <see cref="Ok"/> false and <see cref="Error"/> filled in.
/// </remarks>
public sealed class CoreMediaInfo
{
    /// <summary>Gets a value indicating whether the probe succeeded.</summary>
    public bool Ok { get; init; }

    /// <summary>Gets the container format key (<c>iso</c>, <c>xiso</c>, <c>chd</c>, <c>cci</c>, <c>zar</c>, <c>xbe</c> or <c>raw</c>).</summary>
    public string Format { get; init; } = string.Empty;

    /// <summary>Gets the size of the probed stream in bytes.</summary>
    public ulong StreamSize { get; init; }

    /// <summary>Gets the byte offset of the game partition in the container stream.</summary>
    public uint PartitionOffset { get; init; }

    /// <summary>Gets a value indicating whether a retail XGD lead-in precedes the game partition.</summary>
    public bool LeadingPartition { get; init; }

    /// <summary>Gets the XBE certificate title id, or 0 when absent.</summary>
    public uint TitleId { get; init; }

    /// <summary>Gets the XBE certificate title name, or an empty string.</summary>
    public string TitleName { get; init; } = string.Empty;

    /// <summary>Gets the XBE certificate game-region mask.</summary>
    public uint GameRegion { get; init; }

    /// <summary>Gets the XBE certificate version.</summary>
    public uint CertificateVersion { get; init; }

    /// <summary>Gets the XBE certificate disc number.</summary>
    public uint DiscNumber { get; init; }

    /// <summary>Gets a value indicating whether the certificate marks a multi-disc title.</summary>
    public bool MultiDisc { get; init; }

    /// <summary>Gets the XBE certificate allowed-media mask.</summary>
    public uint AllowedMedia { get; init; }

    /// <summary>Gets the XBE header timestamp.</summary>
    public uint ImageTimestamp { get; init; }

    /// <summary>Gets the XBE header image size in bytes.</summary>
    public uint ImageSize { get; init; }

    /// <summary>Gets the failure text for a rejected probe, or an empty string.</summary>
    public string Error { get; init; } = string.Empty;

    /// <summary>Parses one <c>MEDIA PROBE</c> JSON object.</summary>
    /// <param name="json">Response payload from the control channel.</param>
    /// <param name="info">Receives the probe result.</param>
    /// <param name="problem">Receives a transport/format problem when the payload cannot be read.</param>
    /// <returns>True when the payload is a well-formed probe response (including a rejected probe).</returns>
    public static bool TryParse(string json, out CoreMediaInfo? info, out string problem)
    {
        info = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            problem = "The core returned an empty media probe response.";
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("ok", out JsonElement okElement)
                || okElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                problem = "The core returned an unrecognized media probe response.";
                return false;
            }

            bool ok = okElement.GetBoolean();
            if (!ok)
            {
                info = new CoreMediaInfo
                {
                    Ok = false,
                    Error = ReadString(root, "error"),
                };
                problem = string.Empty;
                return true;
            }

            info = new CoreMediaInfo
            {
                Ok = true,
                Format = ReadString(root, "format"),
                StreamSize = ReadUInt64(root, "streamSize"),
                PartitionOffset = ReadUInt32(root, "partitionOffset"),
                LeadingPartition = ReadBoolean(root, "leadingPartition"),
                TitleId = ReadUInt32(root, "titleId"),
                TitleName = ReadString(root, "titleName"),
                GameRegion = ReadUInt32(root, "gameRegion"),
                CertificateVersion = ReadUInt32(root, "certificateVersion"),
                DiscNumber = ReadUInt32(root, "discNumber"),
                MultiDisc = ReadBoolean(root, "multiDisc"),
                AllowedMedia = ReadUInt32(root, "allowedMedia"),
                ImageTimestamp = ReadUInt32(root, "imageTimestamp"),
                ImageSize = ReadUInt32(root, "imageSize"),
            };
            problem = string.Empty;
            return true;
        }
        catch (JsonException)
        {
            problem = "The core returned invalid JSON for a media probe.";
            return false;
        }
    }

    private static string ReadString(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out JsonElement element)
               && element.ValueKind == JsonValueKind.String
            ? element.GetString() ?? string.Empty
            : string.Empty;
    }

    private static uint ReadUInt32(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out JsonElement element)
               && element.TryGetUInt32(out uint value)
            ? value
            : 0;
    }

    private static ulong ReadUInt64(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out JsonElement element)
               && element.TryGetUInt64(out ulong value)
            ? value
            : 0;
    }

    private static bool ReadBoolean(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out JsonElement element))
        {
            return false;
        }

        return element.ValueKind == JsonValueKind.True;
    }
}

/// <summary>One directory entry in a <c>MEDIA BROWSE</c> response.</summary>
public sealed class CoreMediaEntry
{
    /// <summary>Gets the entry name.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Gets the raw directory attribute byte.</summary>
    public uint Attributes { get; init; }

    /// <summary>Gets the entry size in bytes (a directory reports its table size).</summary>
    public ulong Size { get; init; }

    /// <summary>Gets the first data sector for XDVDFS, or the first cluster for FATX.</summary>
    public uint Start { get; init; }

    /// <summary>Gets a value indicating whether the entry is a directory.</summary>
    public bool Directory { get; init; }
}

/// <summary>One directory listing returned by the core's <c>MEDIA BROWSE</c> command.</summary>
[SuppressMessage("ReSharper", "UnusedMember.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
[SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
[SuppressMessage("ReSharper", "NotAccessedPositionalProperty.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
public sealed class CoreMediaListing
{
    /// <summary>Gets a value indicating whether the browse succeeded.</summary>
    public bool Ok { get; init; }

    /// <summary>Gets the container format key.</summary>
    public string Format { get; init; } = string.Empty;

    /// <summary>Gets the filesystem key (<c>xdvdfs</c> or <c>fatx</c>).</summary>
    public string FileSystem { get; init; } = string.Empty;

    /// <summary>Gets the size of the probed stream in bytes.</summary>
    public ulong StreamSize { get; init; }

    /// <summary>Gets the byte offset of the game partition in the container stream.</summary>
    public uint PartitionOffset { get; init; }

    /// <summary>Gets a value indicating whether a retail XGD lead-in precedes the game partition.</summary>
    public bool LeadingPartition { get; init; }

    /// <summary>Gets the number of entries in this listing.</summary>
    public uint Count { get; init; }

    /// <summary>Gets a value indicating whether the core capped the listing.</summary>
    public bool Truncated { get; init; }

    /// <summary>Gets the entries in directory order.</summary>
    public IReadOnlyList<CoreMediaEntry> Entries { get; init; } = [];

    /// <summary>Gets the failure text for a rejected browse, or an empty string.</summary>
    public string Error { get; init; } = string.Empty;

    /// <summary>Parses one <c>MEDIA BROWSE</c> JSON object.</summary>
    /// <param name="json">Response payload from the control channel.</param>
    /// <param name="listing">Receives the listing.</param>
    /// <param name="problem">Receives a transport/format problem when the payload cannot be read.</param>
    /// <returns>True when the payload is a well-formed browse response (including a rejected browse).</returns>
    public static bool TryParse(string json, out CoreMediaListing? listing, out string problem)
    {
        listing = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            problem = "The core returned an empty media browse response.";
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("ok", out JsonElement okElement)
                || okElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                problem = "The core returned an unrecognized media browse response.";
                return false;
            }

            bool ok = okElement.GetBoolean();
            if (!ok)
            {
                listing = new CoreMediaListing
                {
                    Ok = false,
                    Error = ReadString(root, "error"),
                };
                problem = string.Empty;
                return true;
            }

            var entries = new List<CoreMediaEntry>();
            if (root.TryGetProperty("entries", out JsonElement array)
                && array.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement entry in array.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    entries.Add(new CoreMediaEntry
                    {
                        Name = ReadString(entry, "name"),
                        Attributes = ReadUInt32(entry, "attributes"),
                        Size = ReadUInt64(entry, "size"),
                        Start = ReadUInt32(entry, "start"),
                        Directory = ReadBoolean(entry, "directory"),
                    });
                }
            }

            listing = new CoreMediaListing
            {
                Ok = true,
                Format = ReadString(root, "format"),
                FileSystem = ReadString(root, "fileSystem"),
                StreamSize = ReadUInt64(root, "streamSize"),
                PartitionOffset = ReadUInt32(root, "partitionOffset"),
                LeadingPartition = ReadBoolean(root, "leadingPartition"),
                Count = ReadUInt32(root, "count"),
                Truncated = ReadBoolean(root, "truncated"),
                Entries = entries,
            };
            problem = string.Empty;
            return true;
        }
        catch (JsonException)
        {
            problem = "The core returned invalid JSON for a media browse.";
            return false;
        }
    }

    private static string ReadString(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out JsonElement element)
               && element.ValueKind == JsonValueKind.String
            ? element.GetString() ?? string.Empty
            : string.Empty;
    }

    private static uint ReadUInt32(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out JsonElement element)
               && element.TryGetUInt32(out uint value)
            ? value
            : 0;
    }

    private static ulong ReadUInt64(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out JsonElement element)
               && element.TryGetUInt64(out ulong value)
            ? value
            : 0;
    }

    private static bool ReadBoolean(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out JsonElement element))
        {
            return false;
        }

        return element.ValueKind == JsonValueKind.True;
    }
}

/// <summary>Media identify and browse operations over the core control channel.</summary>
public interface ICoreMedia
{
    /// <summary>Identifies a disc image or loose executable through the core.</summary>
    /// <param name="path">Image path.</param>
    /// <param name="info">Receives the probe result.</param>
    /// <param name="problem">Receives why the probe could not be completed.</param>
    /// <returns>True when the core returned a successful probe.</returns>
    bool TryProbe(string path, out CoreMediaInfo? info, out string problem);

    /// <summary>Lists one directory of a disc or FATX memory-unit image.</summary>
    /// <param name="path">Image path.</param>
    /// <param name="indices">Directory indices from the previous listing; empty for the root.</param>
    /// <param name="listing">Receives the listing.</param>
    /// <param name="problem">Receives why the browse could not be completed.</param>
    /// <returns>True when the core returned a successful listing.</returns>
    bool TryBrowse(
        string path,
        IReadOnlyList<int> indices,
        out CoreMediaListing? listing,
        out string problem);
}

/// <summary>Media probe and browse over one core's control channel.</summary>
internal sealed class RemoteMedia : ICoreMedia
{
    private readonly CoreControlClient _client;

    /// <summary>Creates the service for one control channel.</summary>
    /// <param name="client">Connected or lazily connecting control client.</param>
    public RemoteMedia(CoreControlClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    /// <inheritdoc />
    public bool TryProbe(string path, out CoreMediaInfo? info, out string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ControlResponse response = _client.Send(
            "MEDIA PROBE " + CoreControlClient.Encode(path));
        if (!response.Ok)
        {
            info = null;
            problem = response.Problem;
            return false;
        }

        if (!TryDecodePayload(response.Payload, out string json, out problem))
        {
            info = null;
            return false;
        }

        if (!CoreMediaInfo.TryParse(json, out info, out problem))
        {
            return false;
        }

        if (info is { Ok: false })
        {
            problem = info.Error.Length != 0 ? info.Error : "The core rejected the media probe.";
            return false;
        }

        problem = string.Empty;
        return true;
    }

    /// <inheritdoc />
    public bool TryBrowse(
        string path,
        IReadOnlyList<int> indices,
        out CoreMediaListing? listing,
        out string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(indices);
        if (indices.Count > 4)
        {
            listing = null;
            problem = "A media browse accepts at most four directory indices.";
            return false;
        }

        var command = new System.Text.StringBuilder("MEDIA BROWSE ");
        command.Append(CoreControlClient.Encode(path));
        foreach (int index in indices)
        {
            if (index < 0)
            {
                listing = null;
                problem = "A media browse index cannot be negative.";
                return false;
            }

            command.Append(' ');
            command.Append(index.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        ControlResponse response = _client.Send(command.ToString());
        if (!response.Ok)
        {
            listing = null;
            problem = response.Problem;
            return false;
        }

        if (!TryDecodePayload(response.Payload, out string json, out problem))
        {
            listing = null;
            return false;
        }

        if (!CoreMediaListing.TryParse(json, out listing, out problem))
        {
            return false;
        }

        if (listing is { Ok: false })
        {
            problem = listing.Error.Length != 0 ? listing.Error : "The core rejected the media browse.";
            return false;
        }

        problem = string.Empty;
        return true;
    }

    private static bool TryDecodePayload(string payload, out string json, out string problem)
    {
        try
        {
            json = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(payload));
            problem = string.Empty;
            return true;
        }
        catch (FormatException)
        {
            json = string.Empty;
            problem = "The core returned an invalid base64 media response.";
            return false;
        }
    }
}
