using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using XGrid.Diagnostics;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services.Patches;

/// <summary>
/// Loads and verifies the optional signed patch catalog in
/// <c>&lt;data&gt;/patches/catalog/</c>. The manifest signature lives beside it
/// in <c>catalog.json.sig</c>; every referenced patch file must match its
/// signed SHA-256 and detached signature before its JSON is parsed.
/// </summary>
internal static class PatchCatalogStore
{
    /// <summary>The signed manifest file name inside the catalog folder.</summary>
    public const string ManifestFileName = "catalog.json";

    /// <summary>The detached manifest signature suffix.</summary>
    public const string SignatureSuffix = ".sig";

    /// <summary>The manifest schema version this build understands.</summary>
    public const int CurrentSchema = 1;

    /// <summary>The largest manifest accepted.</summary>
    public const int MaxManifestBytes = 1024 * 1024;

    private const int MaxTextLength = 4096;
    private const int MaxShortTextLength = 256;
    private const int MaxRelativePathLength = 256;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Returns the catalog folder for a shell data folder.</summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    public static string Directory(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        return Path.Combine(TitlePatchStore.Directory(dataDirectory), "catalog");
    }

    /// <summary>Loads and verifies the catalog using the embedded release keys.</summary>
    /// <param name="directory">Catalog folder; a missing manifest is an offline, empty catalog.</param>
    public static PatchCatalogLoadResult Load(string directory)
    {
        return Load(directory, UpdateSigningKeys.PublicKeyPems);
    }

    /// <summary>Loads and verifies the catalog with one explicit public key.</summary>
    /// <param name="directory">Catalog folder.</param>
    /// <param name="publicKeyPem">PEM-encoded ECDSA P-256 public key.</param>
    internal static PatchCatalogLoadResult Load(string directory, string publicKeyPem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publicKeyPem);
        return Load(directory, [publicKeyPem]);
    }

    /// <summary>Loads and verifies the catalog with a set of trusted public keys.</summary>
    /// <param name="directory">Catalog folder.</param>
    /// <param name="publicKeyPems">PEM-encoded ECDSA P-256 public keys.</param>
    internal static PatchCatalogLoadResult Load(string directory, IReadOnlyList<string> publicKeyPems)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(publicKeyPems);
        if (publicKeyPems.Count == 0)
        {
            throw new ArgumentException("At least one verification key is required.", nameof(publicKeyPems));
        }

        string manifestPath = Path.Combine(directory, ManifestFileName);
        var errors = new List<string>();
        if (!File.Exists(manifestPath))
        {
            return new PatchCatalogLoadResult { Errors = errors };
        }

        try
        {
            if (new FileInfo(manifestPath).Length > MaxManifestBytes)
            {
                errors.Add("The patch catalog manifest is larger than the accepted 1 MiB limit.");
                return new PatchCatalogLoadResult { Errors = errors };
            }

            byte[] rawManifest = File.ReadAllBytes(manifestPath);
            string signaturePath = manifestPath + SignatureSuffix;
            if (!File.Exists(signaturePath))
            {
                errors.Add("The patch catalog manifest is not signed: catalog.json.sig is missing.");
                return new PatchCatalogLoadResult { Errors = errors };
            }

            string signature = File.ReadAllText(signaturePath);
            if (!TryVerifySignature(rawManifest, signature, publicKeyPems))
            {
                errors.Add("The patch catalog manifest signature does not match the release key.");
                return new PatchCatalogLoadResult { Errors = errors };
            }

            PatchCatalog? catalog = ParseManifest(rawManifest, directory, publicKeyPems, errors);
            return new PatchCatalogLoadResult { Catalog = catalog ?? PatchCatalog.Empty, Errors = errors };
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException
                                              or ArgumentException)
        {
            errors.Add("The patch catalog could not be read: " + exception.Message);
            return new PatchCatalogLoadResult { Errors = errors };
        }
    }

    private static PatchCatalog? ParseManifest(
        byte[] rawManifest,
        string directory,
        IReadOnlyList<string> publicKeyPems,
        List<string> errors)
    {
        string json = Encoding.UTF8.GetString(rawManifest);
        if (json.Length > 0 && json[0] == '\uFEFF')
        {
            json = json[1..];
        }

        ManifestDocument? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<ManifestDocument>(json, JsonOptions);
        }
        catch (JsonException exception)
        {
            errors.Add("The patch catalog manifest is malformed: " + exception.Message);
            return null;
        }

        if (manifest is null)
        {
            errors.Add("The patch catalog manifest is empty.");
            return null;
        }

        if (manifest.Schema != CurrentSchema)
        {
            errors.Add(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The patch catalog schema {manifest.Schema?.ToString(CultureInfo.InvariantCulture) ?? "(missing)"} is not supported; expected {CurrentSchema}."));
            return null;
        }

        string catalogVersion = Clean(manifest.CatalogVersion);
        if (catalogVersion.Length == 0 || catalogVersion.Length > 64)
        {
            errors.Add("The patch catalog manifest needs a 1-64 character catalogVersion.");
            return null;
        }

        DateTimeOffset? publishedUtc = null;
        if (!string.IsNullOrWhiteSpace(manifest.PublishedUtc))
        {
            if (!DateTimeOffset.TryParse(
                    manifest.PublishedUtc.Trim(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out DateTimeOffset parsedPublished))
            {
                errors.Add("The patch catalog publishedUtc is not an ISO-8601 timestamp.");
                return null;
            }

            publishedUtc = parsedPublished;
        }

        if (manifest.Entries is null)
        {
            errors.Add("The patch catalog manifest has no entries array.");
            return null;
        }

        string manifestHash = Convert.ToHexStringLower(SHA256.HashData(rawManifest));
        var entries = new List<PatchCatalogEntry>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < manifest.Entries.Count; index++)
        {
            EntryDocument? document = manifest.Entries[index];
            if (document is null)
            {
                errors.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Catalog entry {index + 1} is null and was skipped."));
                continue;
            }

            if (!TryBuildEntry(
                    document,
                    directory,
                    manifestHash,
                    publicKeyPems,
                    out PatchCatalogEntry? entry,
                    out IReadOnlyList<string> entryErrors))
            {
                errors.AddRange(entryErrors);
                continue;
            }

            if (entry is null || !seenKeys.Add(entry.Key))
            {
                errors.Add("A duplicate patch catalog entry was skipped: " + (entry?.Key ?? "(empty)") + ".");
                continue;
            }

            entries.Add(entry);
        }

        return new PatchCatalog
        {
            CatalogVersion = catalogVersion,
            PublishedUtc = publishedUtc,
            SourceDirectory = Path.GetFullPath(directory),
            Entries = entries,
        };
    }

    private static bool TryBuildEntry(
        EntryDocument document,
        string directory,
        string manifestHash,
        IReadOnlyList<string> publicKeyPems,
        out PatchCatalogEntry? entry,
        out IReadOnlyList<string> errors)
    {
        entry = null;
        var entryErrors = new List<string>();
        errors = entryErrors;

        string id = Clean(document.Id);
        string prefix = id.Length > 0 ? $"Catalog entry '{id}': " : "Catalog entry: ";
        void Fail(string message)
        {
            entryErrors.Add(prefix + message);
        }

        if (!IsSafeEntryId(id))
        {
            Fail("id must be 1-64 characters of letters, digits, '.', '_' or '-'.");
        }

        if (!TitlePatchStore.TryParseTitleId(document.TitleId, out uint titleId))
        {
            Fail("titleId must be an 8-digit hexadecimal XBE title id.");
        }

        if (!TitlePatchStore.TryParseVersion(document.Version, out uint? version, out string versionError))
        {
            Fail(versionError);
        }

        string author = Clean(document.Author);
        if (author.Length == 0 || author.Length > MaxShortTextLength)
        {
            Fail("author is required and must be at most 256 characters.");
        }

        string license = Clean(document.License);
        if (license.Length == 0 || license.Length > MaxShortTextLength)
        {
            Fail("license is required and must be at most 256 characters.");
        }

        string title = Clean(document.Title);
        string compatibilityNotes = Clean(document.CompatibilityNotes);
        if (title.Length > MaxShortTextLength)
        {
            Fail("title must be at most 256 characters.");
        }

        if (compatibilityNotes.Length > MaxTextLength)
        {
            Fail("compatibilityNotes must be at most 4096 characters.");
        }

        TitleOverride? recommendedSettings = null;
        if (document.RecommendedSettings is { } recommendedValue
            && recommendedValue.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
        {
            if (recommendedValue.ValueKind != JsonValueKind.Object)
            {
                Fail("recommendedSettings must be a JSON object.");
            }
            else
            {
                try
                {
                    recommendedSettings = JsonSerializer.Deserialize<TitleOverride>(
                        recommendedValue.GetRawText(),
                        JsonOptions);
                    if (recommendedSettings is not null)
                    {
                        recommendedSettings.Normalize();
                        if (recommendedSettings.IsEmpty)
                        {
                            recommendedSettings = null;
                            Fail("recommendedSettings contains no supported title settings.");
                        }
                    }
                }
                catch (JsonException exception)
                {
                    Fail("recommendedSettings is invalid: " + exception.Message);
                }
            }
        }

        var patches = new List<PatchCatalogPatch>();
        if (document.Patches is not null)
        {
            for (int index = 0; index < document.Patches.Count; index++)
            {
                PatchDocument? patchDocument = document.Patches[index];
                if (patchDocument is null)
                {
                    Fail($"patch {index + 1} is null.");
                    continue;
                }

                if (!TryLoadPatch(
                        patchDocument,
                        directory,
                        titleId,
                        version,
                        id,
                        publicKeyPems,
                        out PatchCatalogPatch? patch,
                        out string patchError))
                {
                    Fail($"patch {index + 1} was rejected: {patchError}");
                    continue;
                }

                if (patch is not null)
                {
                    patches.Add(patch);
                }
            }
        }

        if (document.Patches is not null && patches.Count != document.Patches.Count)
        {
            Fail("one or more patch files were rejected.");
        }

        if (recommendedSettings is null && patches.Count == 0)
        {
            Fail("an entry must supply at least one verified patch or recommended settings.");
        }

        if (entryErrors.Count > 0)
        {
            return false;
        }

        string entryKey = string.Create(CultureInfo.InvariantCulture, $"{titleId:X8}:{id}");
        string fingerprint = Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes($"{manifestHash}\n{entryKey}")));
        entry = new PatchCatalogEntry
        {
            Id = id,
            TitleId = titleId,
            Version = version,
            Title = title,
            Author = author,
            License = license,
            CompatibilityNotes = compatibilityNotes,
            RecommendedSettings = recommendedSettings,
            Patches = patches,
            EntryFingerprint = fingerprint,
        };
        return true;
    }

    private static bool TryLoadPatch(
        PatchDocument document,
        string directory,
        uint entryTitleId,
        uint? entryVersion,
        string entryId,
        IReadOnlyList<string> publicKeyPems,
        out PatchCatalogPatch? patch,
        out string error)
    {
        patch = null;
        error = string.Empty;

        if (!TryResolveRelativePath(directory, document.File, out string fullPath, out string relative))
        {
            error = "the patch file path must be a relative path inside the catalog folder.";
            return false;
        }

        string expectedSha = Clean(document.Sha256).ToLowerInvariant();
        if (!IsHexSha256(expectedSha))
        {
            error = "sha256 must be 64 hexadecimal digits.";
            return false;
        }

        string signature = Clean(document.Signature);
        if (signature.Length == 0)
        {
            error = "the patch has no detached signature.";
            return false;
        }

        try
        {
            if (!File.Exists(fullPath))
            {
                error = $"the patch file '{relative}' is missing.";
                return false;
            }

            if (HasReparsePoint(directory, relative))
            {
                error = $"the patch file '{relative}' must not traverse a link.";
                return false;
            }

            if (new FileInfo(fullPath).Length > TitlePatchStore.MaxDocumentBytes)
            {
                error = $"the patch file '{relative}' is larger than the accepted 2 MiB limit.";
                return false;
            }

            byte[] bytes = File.ReadAllBytes(fullPath);
            string actualSha = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
            {
                error = $"the SHA-256 for '{relative}' does not match the signed manifest.";
                return false;
            }

            if (!TryVerifySignature(bytes, signature, publicKeyPems))
            {
                error = $"the detached signature for '{relative}' does not match the release key.";
                return false;
            }

            string json = Encoding.UTF8.GetString(bytes);
            if (json.Length > 0 && json[0] == '\uFEFF')
            {
                json = json[1..];
            }

            string settingsKey = $"catalog:{entryTitleId:X8}:{entryId}:{relative}";
            if (!TitlePatchStore.TryParseText(
                    fullPath,
                    json,
                    settingsKey,
                    string.Create(CultureInfo.InvariantCulture, $"{entryTitleId:X8}:{entryId}"),
                    entryId,
                    out TitlePatch? parsed,
                    out string parseError)
                || parsed is null)
            {
                error = $"the patch JSON is invalid: {parseError}";
                return false;
            }

            if (parsed.TitleId != entryTitleId)
            {
                error = "the patch titleId does not match its catalog entry.";
                return false;
            }

            if (entryVersion is { } entryVersionValue
                && (parsed.Version is not { } patchVersion || entryVersionValue != patchVersion))
            {
                error = "the patch version does not match its catalog entry.";
                return false;
            }

            patch = new PatchCatalogPatch
            {
                File = relative,
                Sha256 = expectedSha,
                Patch = parsed,
            };
            return true;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException
                                              or ArgumentException)
        {
            error = "the patch file could not be read: " + exception.Message;
            return false;
        }
    }

    private static bool TryResolveRelativePath(
        string directory,
        string? path,
        out string fullPath,
        out string relative)
    {
        fullPath = string.Empty;
        relative = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string value = path.Trim().Replace('\\', '/');
        if (value.Length == 0
            || value.Length > MaxRelativePathLength
            || value.StartsWith('/')
            || value.Contains(':', StringComparison.Ordinal))
        {
            return false;
        }

        string[] parts = value.Split('/');
        foreach (string part in parts)
        {
            if (part.Length == 0 || part is "." or "..")
            {
                return false;
            }
        }

        string root = Path.GetFullPath(directory);
        string candidate = Path.GetFullPath(Path.Combine(root, value.Replace('/', Path.DirectorySeparatorChar)));
        string prefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!candidate.StartsWith(prefix, comparison))
        {
            return false;
        }

        fullPath = candidate;
        relative = value;
        return true;
    }

    private static bool HasReparsePoint(string root, string relative)
    {
        string current = Path.GetFullPath(root);
        foreach (string part in relative.Split('/'))
        {
            current = Path.Combine(current, part);
            if (!File.Exists(current) && !System.IO.Directory.Exists(current))
            {
                return false;
            }

            FileAttributes attributes = File.GetAttributes(current);
            if ((attributes & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryVerifySignature(
        byte[] data,
        string signatureText,
        IReadOnlyList<string> publicKeyPems)
    {
        byte[] signature;
        try
        {
            if (string.IsNullOrWhiteSpace(signatureText))
            {
                return false;
            }

            signature = Convert.FromBase64String(signatureText.Trim());
            if (signature.Length is 0 or > 256)
            {
                return false;
            }
        }
        catch (FormatException)
        {
            return false;
        }

        foreach (string publicKeyPem in publicKeyPems)
        {
            if (string.IsNullOrWhiteSpace(publicKeyPem))
            {
                continue;
            }

            try
            {
                using ECDsa key = ECDsa.Create();
                key.ImportFromPem(publicKeyPem);
                if (key.VerifyData(data, signature, HashAlgorithmName.SHA256))
                {
                    return true;
                }
            }
            catch (Exception exception) when (exception is CryptographicException
                                                  or ArgumentException
                                                  or FormatException)
            {
                // Try the next trusted release key.
            }
        }

        return false;
    }

    private static bool IsSafeEntryId(string id)
    {
        if (id.Length is < 1 or > 64)
        {
            return false;
        }

        foreach (char character in id)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsHexSha256(string value)
    {
        if (value.Length != 64)
        {
            return false;
        }

        foreach (char character in value)
        {
            if (!Uri.IsHexDigit(character))
            {
                return false;
            }
        }

        return true;
    }

    private static string Clean(string? text)
    {
        return string.IsNullOrWhiteSpace(text) ? string.Empty : text.Trim();
    }

    [SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Local", Justification = "DTO populated by JSON deserialization.")]
    private sealed class ManifestDocument
    {
        public int? Schema { get; set; }

        public string? CatalogVersion { get; set; }

        public string? PublishedUtc { get; set; }

        public List<EntryDocument?>? Entries { get; set; }
    }

    [SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Local", Justification = "DTO populated by JSON deserialization.")]
    [SuppressMessage("ReSharper", "CollectionNeverUpdated.Local", Justification = "DTO list populated by JSON deserialization.")]
    private sealed class EntryDocument
    {
        public string? Id { get; set; }

        public string? TitleId { get; set; }

        public string? Version { get; set; }

        public string? Title { get; set; }

        public string? Author { get; set; }

        public string? License { get; set; }

        public string? CompatibilityNotes { get; set; }

        public JsonElement? RecommendedSettings { get; set; }

        public List<PatchDocument?>? Patches { get; set; }
    }

    [SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Local", Justification = "DTO populated by JSON deserialization.")]
    private sealed class PatchDocument
    {
        public string? File { get; set; }

        public string? Sha256 { get; set; }

        public string? Signature { get; set; }
    }
}
