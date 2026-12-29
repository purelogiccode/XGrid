using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace XGrid.Diagnostics;

/// <summary>The release channel a manifest belongs to.</summary>
public enum UpdateChannel
{
    /// <summary>The stable release channel.</summary>
    Stable,

    /// <summary>The opt-in beta release channel.</summary>
    Beta,
}

/// <summary>Maps update channels to the keys used in settings and manifests.</summary>
public static class UpdateChannels
{
    /// <summary>The stable channel key.</summary>
    public const string Stable = "stable";

    /// <summary>The beta channel key.</summary>
    public const string Beta = "beta";

    /// <summary>Parses a channel key.</summary>
    /// <param name="text">The persisted or published key.</param>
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

/// <summary>Maps package kinds to the keys used in a signed update manifest.</summary>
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
    /// <param name="text">The published key.</param>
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

    /// <summary>Gets the manifest key for a package kind.</summary>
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

/// <summary>One platform package described by a signed update manifest.</summary>
public sealed record UpdateManifestAsset
{
    /// <summary>Gets the runtime identifier, such as <c>win-x64</c>.</summary>
    public string Rid { get; init; } = string.Empty;

    /// <summary>Gets the HTTPS download URL.</summary>
    public string Url { get; init; } = string.Empty;

    /// <summary>Gets the published file size in bytes.</summary>
    public long Size { get; init; }

    /// <summary>Gets the lower-case SHA-256 of the package.</summary>
    public string Sha256 { get; init; } = string.Empty;

    /// <summary>Gets the package kind.</summary>
    public UpdatePackageKind InstallerKind { get; init; }

    /// <summary>Gets the base64 detached signature over the asset record.</summary>
    public string Signature { get; init; } = string.Empty;
}

/// <summary>The signed release manifest shared by the shell and the CLI.</summary>
public sealed record UpdateManifest
{
    /// <summary>The schema version written by this build.</summary>
    public const int CurrentSchema = 1;

    /// <summary>Gets the manifest schema version.</summary>
    public int Schema { get; init; } = CurrentSchema;

    /// <summary>Gets the release channel.</summary>
    public UpdateChannel Channel { get; init; }

    /// <summary>Gets the published product version.</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>Gets the release-notes page, when the release publishes one.</summary>
    public Uri? ReleaseNotesUrl { get; init; }

    /// <summary>Gets the publication time.</summary>
    public DateTimeOffset PublishedUtc { get; init; }

    /// <summary>Gets the oldest version that may update directly, when the release states one.</summary>
    public string? MinimumVersion { get; init; }

    /// <summary>Gets the package records, one per runtime identifier.</summary>
    public IReadOnlyList<UpdateManifestAsset> Assets { get; init; } = Array.Empty<UpdateManifestAsset>();

    /// <summary>Finds the package for a runtime identifier.</summary>
    /// <param name="rid">The runtime identifier.</param>
    /// <returns>The matching package, or <see langword="null"/>.</returns>
    public UpdateManifestAsset? FindAsset(string rid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rid);
        foreach (UpdateManifestAsset asset in Assets)
        {
            if (string.Equals(asset.Rid, rid, StringComparison.OrdinalIgnoreCase))
            {
                return asset;
            }
        }

        return null;
    }
}

/// <summary>The update signing keys embedded in the application.</summary>
public static class UpdateSigningKeys
{
    /// <summary>
    /// The public half of the current offline release key. Only a trusted
    /// release key can authorize an update; private keys are never part of the
    /// source tree.
    /// </summary>
    public const string PublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEV78afYS2sf1tiWfYsh5ByBZoVAqZ
        srlPVbYYw+6otdFcEe4fQFrAaSp87YAfKfQAB5C3BC33pyzMihgqLOW8rA==
        -----END PUBLIC KEY-----
        """;

    /// <summary>
    /// The public half of the previous offline release key, kept so manifests
    /// and patch catalogs signed before a key rotation still verify.
    /// </summary>
    public const string LegacyPublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEIxnFrj6NyC4udi9QXQkDJv3hkqjp
        J8zhEUWn7pQ9G76bE0qwu8lCsyXz9756BkOzzoQAQZWX9ZqcyqygGDtBfQ==
        -----END PUBLIC KEY-----
        """;

    /// <summary>Gets every embedded release key, current key first.</summary>
    public static IReadOnlyList<string> PublicKeyPems { get; } =
        [PublicKeyPem, LegacyPublicKeyPem];
}

/// <summary>Reads and verifies the signed update manifest.</summary>
public static class UpdateManifestCodec
{
    /// <summary>The largest manifest the updater accepts.</summary>
    public const int MaxManifestBytes = 1024 * 1024;

    private const string AssetDomain = "xgrid-update-asset-v1";

    /// <summary>
    /// Verifies the detached manifest signature, parses the manifest and
    /// verifies every per-package signature.
    /// </summary>
    /// <param name="json">The raw manifest bytes exactly as published.</param>
    /// <param name="signatureBase64">The detached signature, base64 encoded.</param>
    /// <param name="manifest">The verified manifest on success.</param>
    /// <param name="error">A readable failure reason on failure.</param>
    /// <returns><see langword="true"/> when the manifest is authentic and valid.</returns>
    public static bool TryRead(
        ReadOnlyMemory<byte> json,
        string signatureBase64,
        out UpdateManifest? manifest,
        out string error)
    {
        return TryRead(json, signatureBase64, UpdateSigningKeys.PublicKeyPems, out manifest, out error);
    }

    internal static bool TryRead(
        ReadOnlyMemory<byte> json,
        string signatureBase64,
        string publicKeyPem,
        out UpdateManifest? manifest,
        out string error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publicKeyPem);
        return TryRead(json, signatureBase64, [publicKeyPem], out manifest, out error);
    }

    internal static bool TryRead(
        ReadOnlyMemory<byte> json,
        string signatureBase64,
        IReadOnlyList<string> publicKeyPems,
        out UpdateManifest? manifest,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(publicKeyPems);
        manifest = null;
        error = string.Empty;
        if (json.IsEmpty || json.Length > MaxManifestBytes)
        {
            error = "The update manifest is empty or larger than the accepted size.";
            return false;
        }

        if (!TryDecodeSignature(signatureBase64, out byte[] signature))
        {
            error = "The update manifest signature is not valid base64.";
            return false;
        }

        string? verifierPem = null;
        foreach (string publicKeyPem in publicKeyPems)
        {
            if (!string.IsNullOrWhiteSpace(publicKeyPem)
                && TryVerify(json.Span, signature, publicKeyPem))
            {
                verifierPem = publicKeyPem;
                break;
            }
        }

        if (verifierPem is null)
        {
            error = "The update manifest signature does not match the release key.";
            return false;
        }

        try
        {
            UpdateManifest parsed = Parse(json);
            foreach (UpdateManifestAsset asset in parsed.Assets)
            {
                if (!TryDecodeSignature(asset.Signature, out byte[] assetSignature))
                {
                    error = $"The {asset.Rid} package signature is not valid base64.";
                    return false;
                }

                byte[] payload = Encoding.UTF8.GetBytes(CreateAssetSignaturePayload(asset));
                if (!TryVerify(payload, assetSignature, verifierPem))
                {
                    error = $"The {asset.Rid} package signature does not match the manifest.";
                    return false;
                }
            }

            manifest = parsed;
            return true;
        }
        catch (Exception exception) when (exception is JsonException
                                              or FormatException
                                              or InvalidOperationException
                                              or ArgumentException)
        {
            error = "The update manifest is malformed: " + exception.Message;
            return false;
        }
    }

    /// <summary>Builds the exact bytes a per-package signature covers.</summary>
    /// <param name="asset">The package record.</param>
    /// <returns>The canonical UTF-8 text.</returns>
    public static string CreateAssetSignaturePayload(UpdateManifestAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{AssetDomain}\n{asset.Rid}\n{asset.Url}\n{asset.Size}\n{asset.Sha256.ToLowerInvariant()}\n{UpdatePackageKinds.ToKey(asset.InstallerKind)}");
    }

    private static UpdateManifest Parse(ReadOnlyMemory<byte> json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("The root value is not an object.");
        }

        int schema = ReadRequiredInt(root, "schema");
        if (schema != UpdateManifest.CurrentSchema)
        {
            throw new InvalidOperationException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Schema {schema} is not supported; expected {UpdateManifest.CurrentSchema}."));
        }

        string channelText = ReadRequiredString(root, "channel");
        if (!UpdateChannels.TryParse(channelText, out UpdateChannel channel))
        {
            throw new InvalidOperationException("The channel is not stable or beta.");
        }

        string version = ReadRequiredString(root, "version");
        if (!VersionComparison.TryParse(version, out _))
        {
            throw new InvalidOperationException("The version is not a dotted product version.");
        }

        Uri? notes = null;
        string? notesText = ReadOptionalString(root, "releaseNotesUrl");
        if (!string.IsNullOrWhiteSpace(notesText))
        {
            if (!Uri.TryCreate(notesText, UriKind.Absolute, out notes)
                || !string.Equals(notes.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("releaseNotesUrl is not an HTTPS URL.");
            }
        }

        string publishedText = ReadRequiredString(root, "publishedUtc");
        if (!DateTimeOffset.TryParse(
                publishedText,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset published))
        {
            throw new InvalidOperationException("publishedUtc is not an ISO-8601 timestamp.");
        }

        string? minimum = ReadOptionalString(root, "minimumVersion");
        if (!string.IsNullOrWhiteSpace(minimum) && !VersionComparison.TryParse(minimum, out _))
        {
            throw new InvalidOperationException("minimumVersion is not a dotted product version.");
        }

        if (!root.TryGetProperty("assets", out JsonElement assets)
            || assets.ValueKind != JsonValueKind.Array
            || assets.GetArrayLength() == 0)
        {
            throw new InvalidOperationException("The manifest lists no packages.");
        }

        var list = new List<UpdateManifestAsset>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonElement item in assets.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException("A package record is not an object.");
            }

            string rid = ReadRequiredString(item, "rid");
            if (!IsRuntimeIdentifier(rid))
            {
                throw new InvalidOperationException($"The package RID '{rid}' is not supported.");
            }

            if (!seen.Add(rid))
            {
                throw new InvalidOperationException($"The manifest repeats the {rid} package.");
            }

            string url = ReadRequiredString(item, "url");
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
                || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"The {rid} download URL is not HTTPS.");
            }

            long size = ReadRequiredLong(item, "size");
            if (size <= 0)
            {
                throw new InvalidOperationException($"The {rid} package size is not positive.");
            }

            string sha256 = ReadRequiredString(item, "sha256");
            if (sha256.Length != 64 || !IsHex(sha256))
            {
                throw new InvalidOperationException($"The {rid} package SHA-256 is not valid.");
            }

            string kindText = ReadRequiredString(item, "installerKind");
            if (!UpdatePackageKinds.TryParse(kindText, out UpdatePackageKind kind))
            {
                throw new InvalidOperationException($"The {rid} package kind '{kindText}' is unknown.");
            }

            string signature = ReadRequiredString(item, "signature");
            list.Add(new UpdateManifestAsset
            {
                Rid = rid,
                Url = url,
                Size = size,
                Sha256 = sha256.ToLowerInvariant(),
                InstallerKind = kind,
                Signature = signature,
            });
        }

        return new UpdateManifest
        {
            Schema = schema,
            Channel = channel,
            Version = version.TrimStart('v', 'V'),
            ReleaseNotesUrl = notes,
            PublishedUtc = published,
            MinimumVersion = string.IsNullOrWhiteSpace(minimum) ? null : minimum,
            Assets = list,
        };
    }

    private static bool TryVerify(ReadOnlySpan<byte> data, byte[] signature, string publicKeyPem)
    {
        try
        {
            using ECDsa key = ECDsa.Create();
            key.ImportFromPem(publicKeyPem);
            return key.VerifyData(data, signature, HashAlgorithmName.SHA256);
        }
        catch (Exception exception) when (exception is CryptographicException
                                              or ArgumentException
                                              or FormatException)
        {
            return false;
        }
    }

    private static bool TryDecodeSignature(string signatureBase64, out byte[] signature)
    {
        signature = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(signatureBase64))
        {
            return false;
        }

        try
        {
            signature = Convert.FromBase64String(signatureBase64.Trim());
            return signature.Length is > 0 and <= 256;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool IsRuntimeIdentifier(string rid)
    {
        return rid.Length is > 0 and <= 32
               && (rid.StartsWith("win-", StringComparison.Ordinal)
                   || rid.StartsWith("linux-", StringComparison.Ordinal)
                   || rid.StartsWith("osx-", StringComparison.Ordinal))
               && rid.IndexOfAny(['/', '\\', ':', ' ']) < 0;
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

    private static string ReadRequiredString(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out JsonElement value)
            || value.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new InvalidOperationException($"The '{property}' value is missing.");
        }

        return value.GetString()!;
    }

    private static string? ReadOptionalString(JsonElement element, string property)
    {
        return element.TryGetProperty(property, out JsonElement value)
               && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static int ReadRequiredInt(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out JsonElement value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out int number))
        {
            throw new InvalidOperationException($"The '{property}' value is missing.");
        }

        return number;
    }

    private static long ReadRequiredLong(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out JsonElement value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt64(out long number))
        {
            throw new InvalidOperationException($"The '{property}' value is missing.");
        }

        return number;
    }
}
