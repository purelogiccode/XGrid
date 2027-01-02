using System;
using System.IO;
using System.Linq;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.ViewModels;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the global core selector, the per-title Core delta and the curated
/// recommendation hook. Suggestions must never silently override an explicit
/// user or per-title choice.
/// </summary>
public sealed class CoreSelectionTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "xgrid-core-selection-" + Guid.NewGuid().ToString("N"));

    public CoreSelectionTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Theory]
    [InlineData("primary", EmulatorSettings.CoreSelectionPrimary)]
    [InlineData(" PRIMARY ", EmulatorSettings.CoreSelectionPrimary)]
    [InlineData("secondary", EmulatorSettings.CoreSelectionSecondary)]
    [InlineData("Explicit", EmulatorSettings.CoreSelectionExplicit)]
    [InlineData("auto", EmulatorSettings.CoreSelectionAuto)]
    [InlineData("", EmulatorSettings.CoreSelectionAuto)]
    [InlineData(null, EmulatorSettings.CoreSelectionAuto)]
    [InlineData("bogus", EmulatorSettings.CoreSelectionAuto)]
    public void NormalizeRepairsTheCoreSelection(string? raw, string expected)
    {
        var settings = new EmulatorSettings { CoreSelection = raw! };

        settings.Normalize();

        Assert.Equal(expected, settings.CoreSelection);
    }

    [Fact]
    public void CloneCopiesTheCoreSelectionIndependently()
    {
        var settings = new EmulatorSettings
        {
            CoreSelection = EmulatorSettings.CoreSelectionSecondary,
            XemuCorePath = @"C:\cores\XGridCore2.exe",
        };

        EmulatorSettings copy = settings.Clone();
        copy.CoreSelection = EmulatorSettings.CoreSelectionPrimary;
        copy.XemuCorePath = @"C:\cores\other.exe";

        Assert.Equal(EmulatorSettings.CoreSelectionSecondary, settings.CoreSelection);
        Assert.Equal(@"C:\cores\XGridCore2.exe", settings.XemuCorePath);
    }

    [Fact]
    public void CoreSelectionLabelNamesEveryChoice()
    {
        Assert.Equal(
            "LLE (Low Level Emulation Core)",
            EmulatorSettings.CoreSelectionLabel(EmulatorSettings.CoreSelectionPrimary));
        Assert.Equal(
            "HLE (High Level Emulation Core)",
            EmulatorSettings.CoreSelectionLabel(EmulatorSettings.CoreSelectionSecondary));
        Assert.Equal(
            "Explicit (C:\\cores\\custom.exe)",
            EmulatorSettings.CoreSelectionLabel(
                EmulatorSettings.CoreSelectionExplicit,
                @"C:\cores\custom.exe"));
        Assert.Equal(
            "Explicit core (not set)",
            EmulatorSettings.CoreSelectionLabel(EmulatorSettings.CoreSelectionExplicit));
        Assert.Equal(
            "Explicit (C:\\cores\\legacy.exe)",
            EmulatorSettings.CoreSelectionLabel(
                EmulatorSettings.CoreSelectionAuto,
                @"C:\cores\legacy.exe"));
        Assert.Equal(
            "LLE (Low Level Emulation Core)",
            EmulatorSettings.CoreSelectionLabel(EmulatorSettings.CoreSelectionAuto));
    }

    [Theory]
    [InlineData(" XGRID ", "xgrid")]
    [InlineData("xbased", "xbased")]
    [InlineData("XBased", "xbased")]
    [InlineData("ps2", null)]
    [InlineData(null, null)]
    public void TitleOverrideNormalizeRepairsTheCore(string? raw, string? expected)
    {
        var title = new TitleOverride { Core = raw };

        title.Normalize();

        Assert.Equal(expected, title.Core);
    }

    [Fact]
    public void TitleOverrideCoreCountsAsAnOverrideAndDescribesItself()
    {
        var title = new TitleOverride { Core = "xbased", RamMb = 128 };

        Assert.False(title.IsEmpty);
        title.Normalize();
        Assert.Equal("HLE (High Level Emulation Core), 128 MB", title.Describe());
        Assert.Equal("LLE (Low Level Emulation Core)", new TitleOverride { Core = "xgrid" }.Describe());
    }

    [Fact]
    public void WithTitleOverrideAppliesThePerTitleCoreWithoutChangingTheGlobalChoice()
    {
        string image = Path.Combine(Path.GetTempPath(), "xgrid-games", "core-override.iso");
        var settings = new EmulatorSettings { CoreSelection = EmulatorSettings.CoreSelectionPrimary };
        settings.TitleOverrides[image] = new TitleOverride
        {
            Core = CoreCapabilities.CoreXBased,
            RamMb = 128,
        };

        EmulatorSettings effective = settings.WithTitleOverride(image);

        Assert.Equal(EmulatorSettings.CoreSelectionSecondary, effective.CoreSelection);
        Assert.Equal(128, effective.RamMb);
        Assert.Equal(EmulatorSettings.CoreSelectionPrimary, settings.CoreSelection);
    }

    [Fact]
    public void WithTitleOverrideIgnoresAnUnknownCoreAndKeepsTheGlobalChoice()
    {
        string image = Path.Combine(Path.GetTempPath(), "xgrid-games", "invalid-core.iso");
        var settings = new EmulatorSettings { CoreSelection = EmulatorSettings.CoreSelectionSecondary };
        settings.TitleOverrides[image] = new TitleOverride { Core = "ps2" };

        EmulatorSettings effective = settings.WithTitleOverride(image);

        Assert.Equal(EmulatorSettings.CoreSelectionSecondary, effective.CoreSelection);
    }

    [Fact]
    public void TitleOverrideDescriptionShowsTheCoreChange()
    {
        var global = new EmulatorSettings { CoreSelection = EmulatorSettings.CoreSelectionPrimary };
        var title = new TitleOverride { Core = CoreCapabilities.CoreXBased };

        string changes = TitleOverrideDescription.DescribeChanges(title, global);
        string effective = TitleOverrideDescription.DescribeEffective(title, global);
        string delta = TitleOverrideDescription.DescribeDelta(title);

        Assert.Contains(
            "Core: HLE (High Level Emulation Core) (global LLE (Low Level Emulation Core))",
            changes,
            StringComparison.Ordinal);
        Assert.Contains("Core: HLE (High Level Emulation Core) (title)", effective, StringComparison.Ordinal);
        Assert.Contains("Core: HLE (High Level Emulation Core)", delta, StringComparison.Ordinal);

        var globalSecondary = new EmulatorSettings { CoreSelection = EmulatorSettings.CoreSelectionSecondary };
        var primaryTitle = new TitleOverride { Core = CoreCapabilities.CoreXGrid };
        Assert.Contains(
            "Core: LLE (Low Level Emulation Core) (global HLE (High Level Emulation Core))",
            TitleOverrideDescription.DescribeChanges(primaryTitle, globalSecondary),
            StringComparison.Ordinal);
    }

    [Fact]
    public void AvailabilityDescribesMissingAndFoundCores()
    {
        Assert.Equal(
            "The HLE (High Level Emulation Core) binary (XGridCore2) was not found. Build it or choose another core.",
            CoreSelectionAvailability.Describe(
                null,
                EmulatorSettings.CoreSelectionSecondary,
                null));
        Assert.Equal(
            "The explicit core binary was not found. Choose an existing path in Settings.",
            CoreSelectionAvailability.Describe(
                null,
                EmulatorSettings.CoreSelectionExplicit,
                null));
        Assert.Equal(
            "The LLE (Low Level Emulation Core) binary (XGridCore) was not found.",
            CoreSelectionAvailability.Describe(
                null,
                EmulatorSettings.CoreSelectionPrimary,
                null));

        string directory = Path.Combine(_directory, "manifest");
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback"]}""");
        CoreCapabilities capabilities = Assert.IsType<CoreCapabilities>(
            CoreCapabilities.ReadFromDirectory(directory));
        string core = Path.Combine(directory, "XGridCore2.exe");

        string found = CoreSelectionAvailability.Describe(
            capabilities,
            EmulatorSettings.CoreSelectionSecondary,
            core);
        string withoutManifest = CoreSelectionAvailability.Describe(
            null,
            EmulatorSettings.CoreSelectionSecondary,
            core);

        Assert.Contains(
            "HLE (High Level Emulation Core) 1.4.10 (abc123)",
            found,
            StringComparison.Ordinal);
        Assert.Contains(Path.GetFullPath(core), found, StringComparison.Ordinal);
        Assert.Contains(
            "HLE (High Level Emulation Core) (manifest not found)",
            withoutManifest,
            StringComparison.Ordinal);
    }

    [Fact]
    public void RecommendationCatalogEntriesAreCompleteAndUnique()
    {
        Assert.All(CoreRecommendationCatalog.Entries, entry =>
        {
            Assert.NotEqual(0u, entry.TitleId);
            Assert.False(string.IsNullOrWhiteSpace(entry.Title));
            Assert.True(
                string.Equals(entry.Core, CoreCapabilities.CoreXGrid, StringComparison.Ordinal)
                || string.Equals(entry.Core, CoreCapabilities.CoreXBased, StringComparison.Ordinal));
            Assert.False(string.IsNullOrWhiteSpace(entry.Reason));
        });
        Assert.Equal(
            CoreRecommendationCatalog.Entries.Count,
            CoreRecommendationCatalog.Entries.Select(entry => entry.TitleId).Distinct().Count());
        Assert.Null(CoreRecommendationCatalog.Find(0));
        Assert.Null(CoreRecommendationCatalog.Find(0x4D530002u));
    }

    [Fact]
    public void RecommendationCatalogContainsTheVerifiedCore2Titles()
    {
        uint[] verified =
        [
            0x54540086u,
            0x545400A5u,
            0x4D53000Bu,
            0x4D53004Du,
            0x4D57000Du,
            0x534300FDu,
            0x56560011u,
            0x43430007u,
            0x5553001Du,
            0x41540003u,
            0xFFD00001u,
        ];

        foreach (uint titleId in verified)
        {
            CoreRecommendation? entry = CoreRecommendationCatalog.Find(titleId);
            Assert.NotNull(entry);
            Assert.True(entry.RecommendsSecondary);
            Assert.False(string.IsNullOrWhiteSpace(entry.Reason));
        }

        Assert.Contains(
            CoreRecommendationCatalog.Entries,
            entry => entry.TitleId == 0x4D57000Du);
        Assert.Contains(
            CoreRecommendationCatalog.Entries,
            entry => entry.TitleId == 0xFFD00001u);
    }

    [Fact]
    public void LibraryItemTooltipShowsTheCoreRecommendation()
    {
        string path = Path.Combine(_directory, "recommended.iso");
        File.WriteAllBytes(path, [0]);
        GameEntry game = Assert.IsType<GameEntry>(GameEntry.FromFile(path, resolveTitleId: false));
        game.SetTitleId(0x54540086u);
        using var covers = new CoverArtCache();
        var item = new GameListItem(game, static _ => { }, static _ => { }, covers);

        Assert.Contains("Recommended core: HLE (High Level Emulation Core)", item.Tip, StringComparison.Ordinal);
        Assert.Contains("Rockstar North logo", item.Tip, StringComparison.Ordinal);
    }

    [Fact]
    public void RecommendationLookupMatchesTheTitleId()
    {
        var sample = new CoreRecommendation(
            0x4D530002u,
            "Halo",
            CoreCapabilities.CoreXBased,
            "Verified on the secondary core.");
        CoreRecommendation[] entries = [sample];

        Assert.Same(sample, CoreRecommendationCatalog.Find(entries, 0x4D530002u));
        Assert.Null(CoreRecommendationCatalog.Find(entries, 0x4D530003u));
        Assert.Null(CoreRecommendationCatalog.Find(entries, 0));
        Assert.True(sample.RecommendsSecondary);
        Assert.Equal("HLE (High Level Emulation Core)", sample.CoreLabel);
    }

    [Fact]
    public void TitleTuningShowsTheRecommendationAsASuggestionOnly()
    {
        var sample = new CoreRecommendation(
            0x4D530002u,
            "Halo",
            CoreCapabilities.CoreXBased,
            "Verified on the secondary core.");
        var title = new TitleOverride();
        var global = new EmulatorSettings { CoreSelection = EmulatorSettings.CoreSelectionPrimary };
        var tuning = new TitleTuningViewModel(
            "Halo",
            "title:4D530002",
            title,
            global,
            ["VULKAN"],
            preview: null,
            pulse: null,
            recommendation: sample);

        Assert.True(tuning.HasRecommendation);
        Assert.Equal("Recommended core: HLE (High Level Emulation Core)", tuning.RecommendationHeading);
        Assert.Equal(sample.Reason, tuning.RecommendationText);
        Assert.Contains("still decides", tuning.RecommendationNote, StringComparison.OrdinalIgnoreCase);

        TitleFieldRow core = Assert.IsType<TitleFieldRow>(tuning.Graphics.Find("core"));
        Assert.Equal("Inherit (LLE (Low Level Emulation Core))", core.InheritLabel);
        Assert.False(core.IsOverridden);
        core.SelectedOption = core.Options.Single(option =>
            string.Equals(option.Key, CoreCapabilities.CoreXBased, StringComparison.Ordinal));

        TitleOverride built = tuning.Build();
        Assert.Equal(CoreCapabilities.CoreXBased, built.Core);

        tuning.ResetAllCommand.Execute(null);
        Assert.Null(tuning.Build().Core);
    }

    [Fact]
    public void TitleTuningAppliesTheRecommendedCoreOnlyWhenRequested()
    {
        var sample = new CoreRecommendation(
            0x4D530002u,
            "Halo",
            CoreCapabilities.CoreXBased,
            "Verified on the secondary core.");
        var title = new TitleOverride();
        var global = new EmulatorSettings { CoreSelection = EmulatorSettings.CoreSelectionPrimary };
        var tuning = new TitleTuningViewModel(
            "Halo",
            "title:4D530002",
            title,
            global,
            ["VULKAN"],
            preview: null,
            pulse: null,
            recommendation: sample);
        var without = new TitleTuningViewModel(
            "Halo",
            "title:4D530002",
            new TitleOverride(),
            global,
            ["VULKAN"],
            preview: null,
            pulse: null);

        Assert.Null(title.Core);
        Assert.True(tuning.ApplyRecommendedCoreCommand.CanExecute(null));
        Assert.False(without.ApplyRecommendedCoreCommand.CanExecute(null));

        tuning.ApplyRecommendedCoreCommand.Execute(null);

        Assert.Equal(CoreCapabilities.CoreXBased, title.Core);
        Assert.Equal(CoreCapabilities.CoreXBased, tuning.Build().Core);
    }

    [Fact]
    public void ChangingTheCoreUpdatesRendererChoicesAndDropsUnsupportedSelections()
    {
        var title = new TitleOverride
        {
            Graphics = new TitleGraphicsOverride { Renderer = GraphicsSettings.RendererOpenGl },
        };
        var global = new EmulatorSettings { CoreSelection = EmulatorSettings.CoreSelectionPrimary };
        var tuning = new TitleTuningViewModel(
            "Halo",
            "title:4D530002",
            title,
            global,
            [CoreCapabilities.RendererAuto, CoreCapabilities.RendererOpenGl, CoreCapabilities.RendererVulkan],
            preview: null,
            pulse: null,
            rendererKeysForCore: core =>
                string.Equals(core, CoreCapabilities.CoreXBased, StringComparison.Ordinal)
                    ? [CoreCapabilities.RendererAuto, CoreCapabilities.RendererVulkan]
                    : [CoreCapabilities.RendererAuto, CoreCapabilities.RendererOpenGl, CoreCapabilities.RendererVulkan]);

        TitleFieldRow core = Assert.IsType<TitleFieldRow>(tuning.Graphics.Find("core"));
        TitleFieldRow renderer = Assert.IsType<TitleFieldRow>(tuning.Graphics.Find("renderer"));
        Assert.Equal(GraphicsSettings.RendererOpenGl, title.Graphics!.Renderer);
        core.SelectedOption = core.Options.Single(option =>
            string.Equals(option.Key, CoreCapabilities.CoreXBased, StringComparison.Ordinal));

        Assert.Equal(
            [CoreCapabilities.RendererAuto, CoreCapabilities.RendererVulkan],
            renderer.Options.Where(option => option.Key.Length > 0).Select(option => option.Key).ToArray());
        Assert.Null(title.Graphics);

        renderer.SelectedOption = renderer.Options.Single(option =>
            string.Equals(option.Key, CoreCapabilities.RendererVulkan, StringComparison.Ordinal));
        Assert.Equal(GraphicsSettings.RendererVulkan, title.Graphics!.Renderer);
    }

    [Fact]
    public void ChangingThePerTitleCoreHidesUnsupportedRowsAndFiltersChoices()
    {
        File.WriteAllText(
            Path.Combine(_directory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback","present","input"]}""");
        CoreCapabilities xbased = CoreCapabilities.ReadFromDirectory(_directory)
            ?? throw new InvalidOperationException("The manifest did not parse.");
        CoreFeatureSet xbasedFeatures = CoreFeatureSet.For(xbased);
        var title = new TitleOverride
        {
            RamMb = 256,
            Filter = XemuPresentationFilter.Cas,
            Graphics = new TitleGraphicsOverride
            {
                Hdr = true,
                PresentMode = GraphicsSettings.PresentModeMailbox,
                FrameRateLimit = 60,
                FullscreenExclusive = true,
            },
        };
        var tuning = new TitleTuningViewModel(
            "Halo",
            "title:4D530002",
            title,
            new EmulatorSettings { CoreSelection = EmulatorSettings.CoreSelectionPrimary },
            [
                CoreCapabilities.RendererAuto,
                CoreCapabilities.RendererOpenGl,
                CoreCapabilities.RendererVulkan,
            ],
            preview: null,
            pulse: null,
            featuresForCore: core =>
                string.Equals(core, CoreCapabilities.CoreXBased, StringComparison.Ordinal)
                    ? xbasedFeatures
                    : CoreFeatureSet.Unknown);

        TitleFieldRow core = Assert.IsType<TitleFieldRow>(tuning.Graphics.Find("core"));
        TitleFieldRow limit = Assert.IsType<TitleFieldRow>(tuning.Graphics.Find("frame-rate-limit"));
        TitleFieldRow skip = Assert.IsType<TitleFieldRow>(tuning.Graphics.Find("frame-skip"));
        TitleFieldRow exclusive = Assert.IsType<TitleFieldRow>(tuning.Graphics.Find("exclusive-fullscreen"));
        TitleFieldRow hdr = Assert.IsType<TitleFieldRow>(tuning.Graphics.Find("hdr"));
        TitleFieldRow ram = Assert.IsType<TitleFieldRow>(tuning.Graphics.Find("ram"));
        TitleFieldRow filter = Assert.IsType<TitleFieldRow>(tuning.Graphics.Find("filter"));
        TitleFieldRow present = Assert.IsType<TitleFieldRow>(tuning.Graphics.Find("present-mode"));
        TitleFieldGroup hdrGroup = tuning.Graphics.Groups.Single(group =>
            string.Equals(group.Label, "HDR", StringComparison.Ordinal));

        Assert.True(limit.IsVisible);
        Assert.True(hdr.IsVisible);
        Assert.True(hdrGroup.IsVisible);

        core.SelectedOption = core.Options.Single(option =>
            string.Equals(option.Key, CoreCapabilities.CoreXBased, StringComparison.Ordinal));

        Assert.False(limit.IsVisible);
        Assert.False(skip.IsVisible);
        Assert.False(exclusive.IsVisible);
        Assert.False(hdr.IsVisible);
        Assert.False(hdrGroup.IsVisible);
        Assert.Equal(
            [string.Empty, "64", "128"],
            ram.Options.Select(option => option.Key).ToArray());
        Assert.Contains(
            filter.Options,
            option => string.Equals(option.Key, XemuPresentationFilter.Cas, StringComparison.Ordinal));
        Assert.Equal(
            [string.Empty, GraphicsSettings.PresentModeAuto, GraphicsSettings.PresentModeVsync],
            present.Options.Select(option => option.Key).ToArray());
        Assert.Null(title.RamMb);
        Assert.Equal(XemuPresentationFilter.Cas, title.Filter);
        Assert.Null(title.Graphics?.Hdr);
        Assert.Null(title.Graphics?.PresentMode);
        Assert.Null(title.Graphics?.FrameRateLimit);
        Assert.Null(title.Graphics?.FullscreenExclusive);

        core.SelectedOption = core.Options[0];
        Assert.True(limit.IsVisible);
        Assert.True(hdr.IsVisible);
        Assert.True(hdrGroup.IsVisible);
        Assert.Contains(
            ram.Options,
            option => string.Equals(option.Key, "256", StringComparison.Ordinal));
        Assert.Contains(
            filter.Options,
            option => string.Equals(option.Key, XemuPresentationFilter.Cas, StringComparison.Ordinal));
    }

    [Fact]
    public void ChangingThePerTitleCoreKeepsExclusiveFullscreenWhenTheManifestListsIt()
    {
        File.WriteAllText(
            Path.Combine(_directory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback","present","input","exclusive-fullscreen"]}""");
        CoreCapabilities xbased = CoreCapabilities.ReadFromDirectory(_directory)
            ?? throw new InvalidOperationException("The manifest did not parse.");
        CoreFeatureSet xbasedFeatures = CoreFeatureSet.For(xbased);
        var title = new TitleOverride
        {
            Graphics = new TitleGraphicsOverride { FullscreenExclusive = true },
        };
        var tuning = new TitleTuningViewModel(
            "Halo",
            "title:4D530002",
            title,
            new EmulatorSettings { CoreSelection = EmulatorSettings.CoreSelectionPrimary },
            [
                CoreCapabilities.RendererAuto,
                CoreCapabilities.RendererOpenGl,
                CoreCapabilities.RendererVulkan,
            ],
            preview: null,
            pulse: null,
            featuresForCore: core =>
                string.Equals(core, CoreCapabilities.CoreXBased, StringComparison.Ordinal)
                    ? xbasedFeatures
                    : CoreFeatureSet.Unknown);

        TitleFieldRow core = Assert.IsType<TitleFieldRow>(tuning.Graphics.Find("core"));
        TitleFieldRow exclusive = Assert.IsType<TitleFieldRow>(tuning.Graphics.Find("exclusive-fullscreen"));
        core.SelectedOption = core.Options.Single(option =>
            string.Equals(option.Key, CoreCapabilities.CoreXBased, StringComparison.Ordinal));

        Assert.True(exclusive.IsVisible);
        Assert.True(title.Graphics?.FullscreenExclusive);
    }

    [Fact]
    public void RecommendationDoesNotOverrideAnExplicitPerTitleCore()
    {
        var sample = new CoreRecommendation(
            0x4D530002u,
            "Halo",
            CoreCapabilities.CoreXBased,
            "Verified on the secondary core.");
        var title = new TitleOverride { Core = CoreCapabilities.CoreXGrid };
        var tuning = new TitleTuningViewModel(
            "Halo",
            "title:4D530002",
            title,
            new EmulatorSettings(),
            ["OPENGL", "VULKAN"],
            preview: null,
            pulse: null,
            recommendation: sample);

        TitleOverride built = tuning.Build();

        Assert.Equal(CoreCapabilities.CoreXGrid, built.Core);
        Assert.True(tuning.HasRecommendation);
    }

    [Fact]
    public void TitleOverrideRowSummaryIncludesTheCore()
    {
        var item = new TitleOverrideItem(
            "title:4D530002",
            new TitleOverride { Core = CoreCapabilities.CoreXBased },
            _ => { },
            ["VULKAN"],
            titleName: "Halo");

        Assert.Equal("HLE (High Level Emulation Core)", item.Summary);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
