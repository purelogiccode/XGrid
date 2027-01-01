using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services.Patches;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the signed patch-catalog trust boundary: manifest and patch
/// signatures, SHA-256 checks, per-title selection, recommended settings,
/// conflicts with user patches and undo state.
/// </summary>
public sealed class PatchCatalogTests : IDisposable
{
    private const string DefaultPatchJson = """
        {
          "titleId": "4D530002",
          "version": "1.2.3.4",
          "name": "Example widescreen fix",
          "author": "Patch Author",
          "description": "Widescreen and 60 fps fix",
          "notes": "Retail NTSC-U disc",
          "order": 10,
          "writes": [
            { "address": "0x00100000", "bytes": "90 90" }
          ]
        }
        """;

    private const string DefaultRecommendedSettingsJson = """
        {
          "renderer": "VULKAN",
          "graphics": {
            "surfaceScale": 2,
            "aspectRatio": "16x9"
          }
        }
        """;

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-patch-catalog-" + Guid.NewGuid().ToString("N"));

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    private string PublicKeyPem => _key.ExportSubjectPublicKeyInfoPem();

    [Fact]
    public void Load_VerifiesTheManifestAndPatchAndReadsMetadata()
    {
        WriteSignedCatalog();

        PatchCatalogLoadResult result = PatchCatalogStore.Load(
            PatchCatalogStore.Directory(_directory),
            PublicKeyPem);

        Assert.Empty(result.Errors);
        Assert.True(result.Catalog.HasManifest);
        Assert.Equal("2026.12.18", result.Catalog.CatalogVersion);
        Assert.NotNull(result.Catalog.PublishedUtc);
        PatchCatalogEntry entry = Assert.Single(result.Catalog.Entries);
        Assert.Equal("halo-widescreen", entry.Id);
        Assert.Equal(0x4D530002u, entry.TitleId);
        Assert.Equal(0x01020304u, entry.Version);
        Assert.Equal("Halo: Combat Evolved", entry.DisplayTitle);
        Assert.Equal("XGrid community", entry.Author);
        Assert.Equal("CC0-1.0", entry.License);
        Assert.Contains("NTSC-U", entry.CompatibilityNotes, StringComparison.Ordinal);
        Assert.NotNull(entry.RecommendedSettings?.Graphics);
        Assert.Equal(GraphicsSettings.RendererVulkan, entry.RecommendedSettings!.Graphics!.Renderer);
        Assert.Equal(2, entry.RecommendedSettings.Graphics.SurfaceScale);
        Assert.Equal("16x9", entry.RecommendedSettings.Graphics.AspectRatio);
        PatchCatalogPatch patch = Assert.Single(entry.Patches);
        Assert.Equal("patches/halo-widescreen.json", patch.File);
        Assert.Equal(64, patch.Sha256.Length);
        Assert.Equal("Example widescreen fix", patch.Patch.Name);
        Assert.Equal("4D530002:halo-widescreen", patch.Patch.CatalogEntryKey);
        Assert.True(patch.Patch.IsCatalogPatch);
    }

    [Fact]
    public void Load_RejectsABadManifestSignature()
    {
        WriteSignedCatalog(badManifestSignature: true);

        PatchCatalogLoadResult result = PatchCatalogStore.Load(
            PatchCatalogStore.Directory(_directory),
            PublicKeyPem);

        Assert.False(result.Catalog.HasManifest);
        Assert.Empty(result.Catalog.Entries);
        Assert.Contains(result.Errors, error => error.Contains("signature", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Load_RejectsAnUnsignedManifest()
    {
        WriteSignedCatalog(writeSignature: false);

        PatchCatalogLoadResult result = PatchCatalogStore.Load(
            PatchCatalogStore.Directory(_directory),
            PublicKeyPem);

        Assert.False(result.Catalog.HasManifest);
        Assert.Empty(result.Catalog.Entries);
        Assert.Contains(result.Errors, error => error.Contains("signed", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Load_RejectsAMismatchedPatchSha256()
    {
        WriteSignedCatalog(patchHashOverride: new string('0', 64));

        PatchCatalogLoadResult result = PatchCatalogStore.Load(
            PatchCatalogStore.Directory(_directory),
            PublicKeyPem);

        Assert.True(result.Catalog.HasManifest);
        Assert.Empty(result.Catalog.Entries);
        Assert.Contains(result.Errors, error => error.Contains("SHA-256", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Load_RejectsATamperedPatchFile()
    {
        WriteSignedCatalog(tamperPatchAfterSigning: true);

        PatchCatalogLoadResult result = PatchCatalogStore.Load(
            PatchCatalogStore.Directory(_directory),
            PublicKeyPem);

        Assert.Empty(result.Catalog.Entries);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void Load_RejectsAnInvalidPatchSignature()
    {
        WriteSignedCatalog(badPatchSignature: true);

        PatchCatalogLoadResult result = PatchCatalogStore.Load(
            PatchCatalogStore.Directory(_directory),
            PublicKeyPem);

        Assert.Empty(result.Catalog.Entries);
        Assert.Contains(result.Errors, error => error.Contains("signature", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Load_RejectsAnUnsignedPatch()
    {
        WriteSignedCatalog(signPatch: false);

        PatchCatalogLoadResult result = PatchCatalogStore.Load(
            PatchCatalogStore.Directory(_directory),
            PublicKeyPem);

        Assert.Empty(result.Catalog.Entries);
        Assert.Contains(result.Errors, error => error.Contains("signature", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Load_RejectsPatchPathsOutsideTheCatalogFolder()
    {
        WriteSignedCatalog(relativeFile: "../outside-patch.json");

        PatchCatalogLoadResult result = PatchCatalogStore.Load(
            PatchCatalogStore.Directory(_directory),
            PublicKeyPem);

        Assert.Empty(result.Catalog.Entries);
        Assert.Contains(result.Errors, error => error.Contains("relative path", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Load_RejectsAnUnversionedPatchForAVersionedEntry()
    {
        WriteSignedCatalog(patchJson: DefaultPatchJson.Replace(
            "\"version\": \"1.2.3.4\",",
            string.Empty,
            StringComparison.Ordinal));

        PatchCatalogLoadResult result = PatchCatalogStore.Load(
            PatchCatalogStore.Directory(_directory),
            PublicKeyPem);

        Assert.Empty(result.Catalog.Entries);
        Assert.Contains(
            result.Errors,
            error => error.Contains("patch version does not match", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Load_UnknownTitleOrVersionDoesNotMatchKnownEntry()
    {
        WriteSignedCatalog();
        PatchCatalog catalog = PatchCatalogStore.Load(
            PatchCatalogStore.Directory(_directory),
            PublicKeyPem).Catalog;

        Assert.Single(PatchCatalogManager.SelectForTitle(catalog, 0x4D530002u, 0x01020304u));
        Assert.Empty(PatchCatalogManager.SelectForTitle(catalog, 0x12345678u, 0x01020304u));
        Assert.Empty(PatchCatalogManager.SelectForTitle(catalog, 0x4D530002u, 0x02000000u));
    }

    [Fact]
    public void OfflineStart_WithoutCatalog_KeepsUserPatchesFirstClass()
    {
        string patchesDirectory = TitlePatchStore.Directory(_directory);
        Directory.CreateDirectory(patchesDirectory);
        File.WriteAllText(
            Path.Combine(patchesDirectory, "user.json"),
            """
            {
              "titleId": "4D530002",
              "writes": [{ "address": "0x00100000", "bytes": "01" }]
            }
            """,
            new UTF8Encoding(false));

        var catalogManager = new PatchCatalogManager(_directory, PublicKeyPem);
        PatchCatalog catalog = catalogManager.LoadCatalog(out IReadOnlyList<string> catalogErrors);
        var patchManager = new TitlePatchManager(_directory, PublicKeyPem);
        IReadOnlyList<TitlePatch> patches = patchManager.LoadAll(out IReadOnlyList<string> patchErrors);

        Assert.Empty(catalogErrors);
        Assert.False(catalog.HasManifest);
        Assert.Empty(catalog.Entries);
        Assert.Empty(patchErrors);
        TitlePatch userPatch = Assert.Single(patches);
        Assert.Equal("user.json", userPatch.FileName);
        Assert.False(userPatch.IsCatalogPatch);
    }

    [Fact]
    public void Enable_AppliesRecommendedSettingsThroughThePatchEngine_AndUndoRestoresThem()
    {
        WriteSignedCatalog();
        var manager = new PatchCatalogManager(_directory, PublicKeyPem);
        PatchCatalog catalog = manager.LoadCatalog(out IReadOnlyList<string> catalogErrors);
        Assert.Empty(catalogErrors);
        PatchCatalogEntry entry = Assert.Single(catalog.Entries);

        string titleKey = EmulatorSettings.TitleIdKey(entry.TitleId);
        var settings = new EmulatorSettings();
        settings.TitleOverrides[titleKey] = new TitleOverride
        {
            RamMb = 128,
            Graphics = new TitleGraphicsOverride
            {
                Renderer = GraphicsSettings.RendererOpenGl,
            },
        };
        EmulatorSettings saved = settings.Clone();

        bool enabled = manager.TryEnable(
            entry,
            settings,
            updated =>
            {
                saved = updated;
                return true;
            },
            out EmulatorSettings updatedSettings,
            out string problem);

        Assert.True(enabled, problem);
        Assert.Same(updatedSettings, saved);
        TitleOverride effective = saved.TitleOverrides[titleKey];
        Assert.Equal(128, effective.RamMb);
        Assert.Equal(GraphicsSettings.RendererOpenGl, effective.Graphics?.Renderer);
        Assert.Equal(2, effective.Graphics?.SurfaceScale);
        Assert.Equal("16x9", effective.Graphics?.AspectRatio);
        Assert.Null(settings.TitleOverrides[titleKey].Graphics?.SurfaceScale);

        PatchCatalogAppliedEntry record = Assert.Single(manager.LoadApplied(out _));
        Assert.Equal(entry.Key, record.EntryKey);
        Assert.Contains("Vulkan", record.AppliedSummary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("patches/halo-widescreen.json", record.Patches, StringComparer.Ordinal);
        Assert.NotNull(record.PreviousOverride);

        var patchManager = new TitlePatchManager(_directory, PublicKeyPem);
        IReadOnlyList<TitlePatch> allPatches = patchManager.LoadAll(out IReadOnlyList<string> patchErrors);
        Assert.Empty(patchErrors);
        TitlePatch catalogPatch = Assert.Single(allPatches);
        Assert.True(catalogPatch.IsCatalogPatch);
        Assert.Equal("halo-widescreen", catalogPatch.CatalogEntryId);
        var memory = new RecordingMemory();
        TitlePatchApplyResult apply = patchManager.Apply(memory, allPatches);
        Assert.True(apply.Succeeded);
        Assert.Equal(1, apply.Applied);
        Assert.Equal(0x00100000u, memory.Writes[0].Address);
        Assert.Equal(new byte[] { 0x90, 0x90 }, memory.Writes[0].Bytes);

        bool disabled = manager.TryDisable(
            entry,
            saved,
            restored =>
            {
                saved = restored;
                return true;
            },
            out EmulatorSettings restoredSettings,
            out string disabledProblem);

        Assert.True(disabled, disabledProblem);
        Assert.Same(restoredSettings, saved);
        TitleOverride restored = saved.TitleOverrides[titleKey];
        Assert.Equal(128, restored.RamMb);
        Assert.Equal(GraphicsSettings.RendererOpenGl, restored.Graphics?.Renderer);
        Assert.Null(restored.Graphics?.SurfaceScale);
        Assert.Null(restored.Graphics?.AspectRatio);
        Assert.Empty(manager.LoadApplied(out _));
        Assert.Empty(manager.LoadEnabledPatches(out _));
        Assert.Empty(patchManager.LoadAll(out _));
    }

    [Fact]
    public void Enable_MergesRecommendedCoreOverride()
    {
        WriteSignedCatalog(recommendedSettingsJson: """{ "core": "xbased" }""");
        var manager = new PatchCatalogManager(_directory, PublicKeyPem);
        PatchCatalogEntry entry = Assert.Single(manager.LoadCatalog(out _).Entries);
        EmulatorSettings settings = new();

        Assert.True(manager.TryEnable(
            entry,
            settings,
            updated =>
            {
                settings = updated;
                return true;
            },
            out _,
            out string problem), problem);

        string titleKey = EmulatorSettings.TitleIdKey(entry.TitleId);
        Assert.Equal(CoreCapabilities.CoreXBased, settings.TitleOverrides[titleKey].Core);
    }

    [Fact]
    public void Enable_MergesRecommendedShaderPresetAndPreservesExplicitDefaults()
    {
        WriteSignedCatalog(recommendedSettingsJson: """
            {
              "graphics": {
                "surfaceScale": 2,
                "shaderPreset": "crt/crt-lottes.slangp",
                "shaderPresetParams": "hardScan=-8"
              }
            }
            """);
        var manager = new PatchCatalogManager(_directory, PublicKeyPem);
        PatchCatalogEntry entry = Assert.Single(manager.LoadCatalog(out _).Entries);
        string titleKey = EmulatorSettings.TitleIdKey(entry.TitleId);
        var settings = new EmulatorSettings();
        settings.TitleOverrides[titleKey] = new TitleOverride
        {
            Graphics = new TitleGraphicsOverride
            {
                ShaderPresetParams = string.Empty,
            },
        };

        bool enabled = manager.TryEnable(
            entry,
            settings,
            updated =>
            {
                settings = updated;
                return true;
            },
            out _,
            out string problem);

        Assert.True(enabled, problem);
        TitleGraphicsOverride graphics = Assert.IsType<TitleGraphicsOverride>(
            settings.TitleOverrides[titleKey].Graphics);
        Assert.Equal(2, graphics.SurfaceScale);
        Assert.Equal("crt/crt-lottes.slangp", graphics.ShaderPreset);
        Assert.Equal(string.Empty, graphics.ShaderPresetParams);
    }

    [Fact]
    public void Enable_MergesRecommendedVideoFlagsAndPreservesExplicitValues()
    {
        WriteSignedCatalog(recommendedSettingsJson: """
            {
              "videoFlags": {
                "aspect": "widescreen",
                "hdtv480p": true
              }
            }
            """);
        var manager = new PatchCatalogManager(_directory, PublicKeyPem);
        PatchCatalogEntry entry = Assert.Single(manager.LoadCatalog(out _).Entries);
        string titleKey = EmulatorSettings.TitleIdKey(entry.TitleId);
        var settings = new EmulatorSettings();
        settings.TitleOverrides[titleKey] = new TitleOverride
        {
            VideoFlags = new TitleVideoFlagsOverride
            {
                Hdtv480p = false,
                Hdtv720p = true,
            },
        };

        bool enabled = manager.TryEnable(
            entry,
            settings,
            updated =>
            {
                settings = updated;
                return true;
            },
            out _,
            out string problem);

        Assert.True(enabled, problem);
        TitleVideoFlagsOverride videoFlags = Assert.IsType<TitleVideoFlagsOverride>(
            settings.TitleOverrides[titleKey].VideoFlags);
        Assert.Equal(EepromSettings.VideoAspectWidescreen, videoFlags.Aspect);
        Assert.False(videoFlags.Hdtv480p);
        Assert.True(videoFlags.Hdtv720p);
    }

    [Fact]
    public void Enable_RemovesTheOverrideWhenThePreviousTitleInheritedEverything()
    {
        WriteSignedCatalog();
        var manager = new PatchCatalogManager(_directory, PublicKeyPem);
        PatchCatalogEntry entry = Assert.Single(manager.LoadCatalog(out _).Entries);
        string titleKey = EmulatorSettings.TitleIdKey(entry.TitleId);
        EmulatorSettings saved = new();

        Assert.True(manager.TryEnable(
            entry,
            saved,
            updated =>
            {
                saved = updated;
                return true;
            },
            out _,
            out string problem), problem);
        Assert.True(saved.TitleOverrides.ContainsKey(titleKey));

        Assert.True(manager.TryDisable(
            entry,
            saved,
            restored =>
            {
                saved = restored;
                return true;
            },
            out _,
            out string disabledProblem), disabledProblem);
        Assert.False(saved.TitleOverrides.ContainsKey(titleKey));
    }

    [Fact]
    public void Enable_PatchConflictWithAUserPatchSkipsBothUntilOneIsDisabled()
    {
        WriteSignedCatalog(patchJson: """
            {
              "titleId": "4D530002",
              "version": "1.2.3.4",
              "name": "Catalog fix",
              "writes": [{ "address": "0x00100000", "bytes": "01" }]
            }
            """);
        string patchesDirectory = TitlePatchStore.Directory(_directory);
        Directory.CreateDirectory(patchesDirectory);
        File.WriteAllText(
            Path.Combine(patchesDirectory, "user.json"),
            """
            {
              "titleId": "4D530002",
              "version": "1.2.3.4",
              "name": "User fix",
              "writes": [{ "address": "0x00100000", "bytes": "02" }]
            }
            """,
            new UTF8Encoding(false));
        var manager = new PatchCatalogManager(_directory, PublicKeyPem);
        PatchCatalogEntry entry = Assert.Single(manager.LoadCatalog(out _).Entries);
        EmulatorSettings settings = new();
        Assert.True(manager.TryEnable(
            entry,
            settings,
            updated =>
            {
                settings = updated;
                return true;
            },
            out _,
            out string enableProblem), enableProblem);

        var patchManager = new TitlePatchManager(_directory, PublicKeyPem);
        IReadOnlyList<TitlePatch> patches = patchManager.LoadAll(out IReadOnlyList<string> errors);
        Assert.Empty(errors);
        Assert.Equal(2, patches.Count);
        Assert.All(patches, patch => Assert.True(patch.HasConflicts));
        IReadOnlyList<TitlePatch> applicable = patchManager.Applicable(patches, out IReadOnlyList<TitlePatch> skipped);
        Assert.Empty(applicable);
        Assert.Equal(2, skipped.Count);
        var memory = new RecordingMemory();
        TitlePatchApplyResult result = patchManager.Apply(memory, patches);
        Assert.True(result.Succeeded);
        Assert.Equal(0, result.Applied);
        Assert.Empty(memory.Writes);

        TitlePatch userPatch = patches.Single(patch => !patch.IsCatalogPatch);
        Assert.True(patchManager.SetEnabled(userPatch, false, out string toggleProblem), toggleProblem);
        IReadOnlyList<TitlePatch> reloaded = patchManager.LoadAll(out _);
        IReadOnlyList<TitlePatch> after = patchManager.Applicable(reloaded, out IReadOnlyList<TitlePatch> skippedAfter);
        TitlePatch catalogPatch = Assert.Single(after);
        Assert.True(catalogPatch.IsCatalogPatch);
        Assert.Single(skippedAfter);
        Assert.True(patchManager.Apply(memory, reloaded).Succeeded);
        Assert.Equal(new byte[] { 0x01 }, Assert.Single(memory.Writes).Bytes);
    }

    [Fact]
    public void Enable_WhenTheSignedCatalogChanges_DoesNotApplyTheNewEntrySilently()
    {
        WriteSignedCatalog();
        var manager = new PatchCatalogManager(_directory, PublicKeyPem);
        PatchCatalogEntry oldEntry = Assert.Single(manager.LoadCatalog(out _).Entries);
        EmulatorSettings settings = new();
        Assert.True(manager.TryEnable(
            oldEntry,
            settings,
            updated =>
            {
                settings = updated;
                return true;
            },
            out _,
            out string problem), problem);

        WriteSignedCatalog(
            recommendedSettingsJson: """
                {
                  "renderer": "OPENGL",
                  "graphics": { "surfaceScale": 3 }
                }
                """);

        IReadOnlyList<TitlePatch> patches = manager.LoadEnabledPatches(out IReadOnlyList<string> errors);
        Assert.Empty(patches);
        Assert.Contains(errors, error => error.Contains("changed since it was enabled", StringComparison.OrdinalIgnoreCase));

        PatchCatalogEntry newEntry = Assert.Single(manager.LoadCatalog(out _).Entries);
        Assert.False(string.Equals(
            oldEntry.EntryFingerprint,
            newEntry.EntryFingerprint,
            StringComparison.Ordinal));
        Assert.False(manager.TryEnable(
            oldEntry,
            settings,
            _ => true,
            out _,
            out string staleProblem));
        Assert.Contains("changed", staleProblem, StringComparison.OrdinalIgnoreCase);

        EmulatorSettings updated = settings;
        Assert.True(manager.TryEnable(
            newEntry,
            updated,
            value =>
            {
                updated = value;
                return true;
            },
            out _,
            out string reenableProblem), reenableProblem);
        TitleOverride current = updated.TitleOverrides[EmulatorSettings.TitleIdKey(newEntry.TitleId)];
        Assert.Equal(GraphicsSettings.RendererOpenGl, current.Graphics?.Renderer);
        Assert.Equal(3, current.Graphics?.SurfaceScale);
    }

    [Fact]
    public void Enable_WhenSettingsSaveFails_DoesNotRecordTheEntry()
    {
        WriteSignedCatalog();
        var manager = new PatchCatalogManager(_directory, PublicKeyPem);
        PatchCatalogEntry entry = Assert.Single(manager.LoadCatalog(out _).Entries);

        bool enabled = manager.TryEnable(
            entry,
            new EmulatorSettings(),
            _ => false,
            out _,
            out string problem);

        Assert.False(enabled);
        Assert.NotEmpty(problem);
        Assert.Empty(manager.LoadApplied(out _));
        Assert.Empty(manager.LoadEnabledPatches(out _));
    }

    [Fact]
    public void Enable_WhenTheStateFileIsMalformed_RefusesWithoutMutatingSettings()
    {
        WriteSignedCatalog();
        var manager = new PatchCatalogManager(_directory, PublicKeyPem);
        PatchCatalogEntry entry = Assert.Single(manager.LoadCatalog(out _).Entries);
        string stateDirectory = Path.Combine(_directory, "xemu");
        Directory.CreateDirectory(stateDirectory);
        File.WriteAllText(manager.StateFilePath, "{ broken json");

        bool enabled = manager.TryEnable(
            entry,
            new EmulatorSettings(),
            _ => true,
            out _,
            out string problem);

        Assert.False(enabled);
        Assert.NotEmpty(problem);
        Assert.Equal("{ broken json", File.ReadAllText(manager.StateFilePath));
    }

    private void WriteSignedCatalog(
        string patchJson = DefaultPatchJson,
        string? recommendedSettingsJson = DefaultRecommendedSettingsJson,
        string titleId = "4D530002",
        string version = "1.2.3.4",
        string entryId = "halo-widescreen",
        string relativeFile = "patches/halo-widescreen.json",
        string? patchHashOverride = null,
        bool writeSignature = true,
        bool signPatch = true,
        bool badPatchSignature = false,
        bool badManifestSignature = false,
        bool tamperPatchAfterSigning = false)
    {
        string catalogDirectory = PatchCatalogStore.Directory(_directory);
        Directory.CreateDirectory(catalogDirectory);
        string patchPath = Path.Combine(
            catalogDirectory,
            relativeFile.Replace('/', Path.DirectorySeparatorChar));
        byte[] patchBytes = Encoding.UTF8.GetBytes(patchJson);
        bool safePath = !Path.IsPathRooted(relativeFile)
                        && !relativeFile.Split('/', '\\').Contains("..", StringComparer.Ordinal);
        if (safePath)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(patchPath)!);
            File.WriteAllBytes(patchPath, patchBytes);
        }

        string sha256 = patchHashOverride ?? Convert.ToHexStringLower(SHA256.HashData(patchBytes));
        string patchSignature = badPatchSignature
            ? Convert.ToBase64String(new byte[64])
            : signPatch
                ? Sign(patchBytes)
                : string.Empty;
        var entry = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = entryId,
            ["titleId"] = titleId,
            ["version"] = version,
            ["title"] = "Halo: Combat Evolved",
            ["author"] = "XGrid community",
            ["license"] = "CC0-1.0",
            ["compatibilityNotes"] = "NTSC-U retail disc; keep a backup before applying.",
            ["patches"] = new[]
            {
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["file"] = relativeFile,
                    ["sha256"] = sha256,
                    ["signature"] = patchSignature,
                },
            },
        };
        if (recommendedSettingsJson is not null)
        {
            entry["recommendedSettings"] = JsonSerializer.Deserialize<JsonElement>(recommendedSettingsJson);
        }

        var manifest = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["schema"] = PatchCatalogStore.CurrentSchema,
            ["catalogVersion"] = "2026.12.18",
            ["publishedUtc"] = "2026-12-18T00:00:00Z",
            ["entries"] = new[] { entry },
        };
        byte[] manifestBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest));
        string manifestPath = Path.Combine(catalogDirectory, PatchCatalogStore.ManifestFileName);
        File.WriteAllBytes(manifestPath, manifestBytes);
        string signaturePath = manifestPath + PatchCatalogStore.SignatureSuffix;
        if (writeSignature)
        {
            string manifestSignature = badManifestSignature
                ? Convert.ToBase64String(new byte[64])
                : Sign(manifestBytes);
            File.WriteAllText(signaturePath, manifestSignature, new UTF8Encoding(false));
        }
        else if (File.Exists(signaturePath))
        {
            File.Delete(signaturePath);
        }

        if (tamperPatchAfterSigning && safePath)
        {
            File.AppendAllText(patchPath, "\n", new UTF8Encoding(false));
        }
    }

    private string Sign(byte[] data)
    {
        return Convert.ToBase64String(_key.SignData(data, HashAlgorithmName.SHA256));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _key.Dispose();
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    private sealed class RecordingMemory : ICoreMemory
    {
        public uint RamSize => 64u * 1024 * 1024;

        public List<(uint Address, byte[] Bytes)> Writes { get; } = [];

        public bool TryRead(uint address, byte[] destination, out string problem)
        {
            throw new NotSupportedException();
        }

        public bool TryWrite(uint address, ReadOnlySpan<byte> data, out string problem)
        {
            Writes.Add((address, data.ToArray()));
            problem = string.Empty;
            return true;
        }

        public bool TryHash(uint address, uint size, out uint hash, out string problem)
        {
            throw new NotSupportedException();
        }
    }
}
