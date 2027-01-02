using System;
using System.IO;
using System.Text.Json.Nodes;
using XGrid.Core.Xemu;
using Xunit;

namespace XGrid.Testing.Tests;

public sealed class CoreSelectTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "xgrid-core-select-" + Guid.NewGuid().ToString("N"));

    public CoreSelectTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort cleanup.
        }
    }

    [Fact]
    public void Decide_SecondaryWinsWhenItsScoreClearsTheThreshold()
    {
        CoreSelectRunReport primary = Run(guestFps: 50);
        CoreSelectRunReport secondary = Run(guestFps: 60, core: CoreCapabilities.CoreXBased);

        CoreSelectDecision decision = CoreSelectDecider.Decide(primary, secondary, 2.0);

        Assert.Equal(CoreCapabilities.CoreXBased, decision.WinnerCore);
        Assert.Equal("secondary", decision.Status);
        Assert.Contains("Core2 wins", decision.Reason, StringComparison.Ordinal);
        Assert.Contains("20", decision.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Decide_KeepsPrimaryWhenTheGainIsWithinTheSwitchThreshold()
    {
        CoreSelectRunReport primary = Run(guestFps: 60);
        CoreSelectRunReport secondary = Run(guestFps: 61, core: CoreCapabilities.CoreXBased);

        CoreSelectDecision decision = CoreSelectDecider.Decide(primary, secondary, 2.0);

        Assert.Equal(CoreCapabilities.CoreXGrid, decision.WinnerCore);
        Assert.Equal("primary", decision.Status);
        Assert.Contains("Keeping primary", decision.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Decide_CadenceHitchesLowerTheScore()
    {
        CoreSelectRunReport primary = Run(guestFps: 60, p50Ms: 16.667, p99Ms: 16.667);
        CoreSelectRunReport secondary = Run(
            guestFps: 80,
            core: CoreCapabilities.CoreXBased,
            p50Ms: 16.667,
            p99Ms: 33.334);

        Assert.True(secondary.GuestFps > primary.GuestFps);
        Assert.True(secondary.HitchRatio > primary.HitchRatio);
        Assert.True(secondary.Score < primary.Score);

        CoreSelectDecision decision = CoreSelectDecider.Decide(primary, secondary, 2.0);

        Assert.Equal(CoreCapabilities.CoreXGrid, decision.WinnerCore);
        Assert.Equal("primary", decision.Status);
    }

    [Fact]
    public void Decide_ASmallerHitchCanStillLoseToAStableCore()
    {
        CoreSelectRunReport primary = Run(guestFps: 60, p50Ms: 16.667, p99Ms: 16.667);
        CoreSelectRunReport secondary = Run(
            guestFps: 70,
            core: CoreCapabilities.CoreXBased,
            p50Ms: 16.667,
            p99Ms: 24.0);

        Assert.True(primary.Score > secondary.Score);

        CoreSelectDecision decision = CoreSelectDecider.Decide(primary, secondary, 2.0);

        Assert.Equal(CoreCapabilities.CoreXGrid, decision.WinnerCore);
    }

    [Fact]
    public void Decide_AnInvalidRenderCannotWin()
    {
        CoreSelectRunReport primaryValid = Run(guestFps: 60);
        CoreSelectRunReport secondaryInvalid = Run(
            guestFps: 120,
            core: CoreCapabilities.CoreXBased,
            valid: false);

        CoreSelectDecision primaryDecision = CoreSelectDecider.Decide(primaryValid, secondaryInvalid, 2.0);
        Assert.Equal(CoreCapabilities.CoreXGrid, primaryDecision.WinnerCore);

        CoreSelectRunReport primaryInvalid = Run(guestFps: 120, valid: false);
        CoreSelectRunReport secondaryValid = Run(guestFps: 60, core: CoreCapabilities.CoreXBased);
        CoreSelectDecision secondaryDecision = CoreSelectDecider.Decide(primaryInvalid, secondaryValid, 2.0);
        Assert.Equal(CoreCapabilities.CoreXBased, secondaryDecision.WinnerCore);
        Assert.Equal("secondary", secondaryDecision.Status);

        CoreSelectRunReport secondInvalid = Run(guestFps: 20, core: CoreCapabilities.CoreXBased, valid: false);
        CoreSelectDecision unresolved = CoreSelectDecider.Decide(primaryInvalid, secondInvalid, 2.0);
        Assert.Null(unresolved.WinnerCore);
        Assert.Equal("unresolved", unresolved.Status);
        Assert.Contains("Neither core", unresolved.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Decide_DescribesAMissingSecondaryRun()
    {
        CoreSelectRunReport primary = Run(guestFps: 60);

        CoreSelectDecision decision = CoreSelectDecider.Decide(primary, null, 2.0);

        Assert.Equal(CoreCapabilities.CoreXGrid, decision.WinnerCore);
        Assert.Equal("primary", decision.Status);
        Assert.Contains("was not run", decision.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void ComputeHitchRatioAndScore_ClampThePenaltyAndNonPositiveFps()
    {
        Assert.Equal(0.0, CoreSelectDecider.ComputeHitchRatio(16, 16), 6);
        Assert.Equal(1.0, CoreSelectDecider.ComputeHitchRatio(16, 32), 6);
        Assert.Equal(0.0, CoreSelectDecider.ComputeHitchRatio(0, 32), 6);
        Assert.Equal(0.0, CoreSelectDecider.ComputeHitchRatio(16, 0), 6);
        Assert.Equal(60.0, CoreSelectDecider.ComputeScore(60, 0), 6);
        Assert.Equal(40.0, CoreSelectDecider.ComputeScore(60, 0.5), 6);
        Assert.Equal(30.0, CoreSelectDecider.ComputeScore(60, 1.0), 6);
        Assert.Equal(12.0, CoreSelectDecider.ComputeScore(60, 4.0), 6);
        Assert.Equal(0.0, CoreSelectDecider.ComputeScore(-10, 0), 6);
        Assert.Equal(0.0, CoreSelectDecider.ComputeScore(0, 0), 6);
    }

    [Fact]
    public void SettingsWriter_CreatesTheFileAndOverride()
    {
        string settings = Path.Combine(_root, "new", "settings.json");

        CoreSelectApplyResult result = CoreSelectSettingsWriter.Apply(
            settings,
            "title:4D530002",
            CoreCapabilities.CoreXBased,
            overwrite: false);

        Assert.Equal("applied", result.Status);
        Assert.Null(result.PreviousCore);
        Assert.Null(result.Error);
        Assert.True(File.Exists(settings));
        Assert.False(File.Exists(settings + ".tmp"));
        JsonNode root = JsonNode.Parse(File.ReadAllText(settings))!;
        Assert.Equal(
            CoreCapabilities.CoreXBased,
            root["TitleOverrides"]!["title:4D530002"]!["Core"]!.GetValue<string>());
    }

    [Fact]
    public void SettingsWriter_PreservesOtherFieldsAndExistingOverrides()
    {
        string settings = Path.Combine(_root, "settings.json");
        File.WriteAllText(settings, """
            {
              "SchemaVersion": 1,
              "CoreSelection": "primary",
              "Unknown": { "x": true },
              "TitleOverrides": {
                "title:4D530002": { "Core": "xgrid", "RamMb": 128 },
                "title:4D530003": { "Core": null, "Filter": "crt" }
              }
            }
            """);

        CoreSelectApplyResult kept = CoreSelectSettingsWriter.Apply(
            settings,
            "title:4D530002",
            CoreCapabilities.CoreXBased,
            overwrite: false);
        Assert.Equal("kept-existing", kept.Status);
        Assert.Equal(CoreCapabilities.CoreXGrid, kept.PreviousCore);
        JsonNode unchanged = JsonNode.Parse(File.ReadAllText(settings))!;
        Assert.Equal(
            CoreCapabilities.CoreXGrid,
            unchanged["TitleOverrides"]!["title:4D530002"]!["Core"]!.GetValue<string>());

        CoreSelectApplyResult applied = CoreSelectSettingsWriter.Apply(
            settings,
            "title:4D530002",
            CoreCapabilities.CoreXBased,
            overwrite: true);
        Assert.Equal("applied", applied.Status);
        Assert.Equal(CoreCapabilities.CoreXGrid, applied.PreviousCore);

        JsonNode root = JsonNode.Parse(File.ReadAllText(settings))!;
        Assert.Equal(1, root["SchemaVersion"]!.GetValue<int>());
        Assert.Equal("primary", root["CoreSelection"]!.GetValue<string>());
        Assert.True(root["Unknown"]!["x"]!.GetValue<bool>());
        Assert.Equal(128, root["TitleOverrides"]!["title:4D530002"]!["RamMb"]!.GetValue<int>());
        Assert.Equal(
            CoreCapabilities.CoreXBased,
            root["TitleOverrides"]!["title:4D530002"]!["Core"]!.GetValue<string>());
        Assert.Equal("crt", root["TitleOverrides"]!["title:4D530003"]!["Filter"]!.GetValue<string>());
        Assert.False(File.Exists(settings + ".tmp"));
    }

    [Fact]
    public void SettingsWriter_MatchesPropertyNamesCaseInsensitivelyAndKeepsCasing()
    {
        string settings = Path.Combine(_root, "case.json");
        File.WriteAllText(settings, """
            {
              "titleoverrides": {
                "TITLE:4D530002": { "core": "xgrid", "RamMb": 128 }
              }
            }
            """);

        CoreSelectApplyResult result = CoreSelectSettingsWriter.Apply(
            settings,
            "title:4D530002",
            CoreCapabilities.CoreXBased,
            overwrite: true);

        Assert.Equal("applied", result.Status);
        JsonNode root = JsonNode.Parse(File.ReadAllText(settings))!;
        Assert.NotNull(root["titleoverrides"]);
        Assert.Equal(
            CoreCapabilities.CoreXBased,
            root["titleoverrides"]!["TITLE:4D530002"]!["core"]!.GetValue<string>());
        Assert.Equal(128, root["titleoverrides"]!["TITLE:4D530002"]!["RamMb"]!.GetValue<int>());
    }

    [Fact]
    public void SettingsWriter_ReportsUnchangedAndReplacesNullCore()
    {
        string settings = Path.Combine(_root, "unchanged.json");
        File.WriteAllText(settings, """
            { "TitleOverrides": { "title:4D530002": { "Core": "xbased" } } }
            """);

        CoreSelectApplyResult unchanged = CoreSelectSettingsWriter.Apply(
            settings,
            "title:4D530002",
            CoreCapabilities.CoreXBased,
            overwrite: false);
        Assert.Equal("unchanged", unchanged.Status);
        Assert.Equal(CoreCapabilities.CoreXBased, unchanged.PreviousCore);

        File.WriteAllText(settings, """
            { "TitleOverrides": { "title:4D530002": { "Core": null } } }
            """);
        CoreSelectApplyResult replaced = CoreSelectSettingsWriter.Apply(
            settings,
            "title:4D530002",
            CoreCapabilities.CoreXGrid,
            overwrite: false);
        Assert.Equal("applied", replaced.Status);
        Assert.Null(replaced.PreviousCore);
        JsonNode root = JsonNode.Parse(File.ReadAllText(settings))!;
        Assert.Equal(
            CoreCapabilities.CoreXGrid,
            root["TitleOverrides"]!["title:4D530002"]!["Core"]!.GetValue<string>());
    }

    [Fact]
    public void SettingsWriter_CreatesAMissingOrNullTitleOverridesObject()
    {
        string settings = Path.Combine(_root, "null-overrides.json");
        File.WriteAllText(settings, """{ "TitleOverrides": null, "Other": 5 }""");

        CoreSelectApplyResult result = CoreSelectSettingsWriter.Apply(
            settings,
            "title:4D530002",
            CoreCapabilities.CoreXBased,
            overwrite: false);

        Assert.Equal("applied", result.Status);
        JsonNode root = JsonNode.Parse(File.ReadAllText(settings))!;
        Assert.Equal(5, root["Other"]!.GetValue<int>());
        Assert.Equal(
            CoreCapabilities.CoreXBased,
            root["TitleOverrides"]!["title:4D530002"]!["Core"]!.GetValue<string>());
    }

    [Fact]
    public void SettingsWriter_RefusesMalformedOrNonObjectFilesWithoutReplacingThem()
    {
        string settings = Path.Combine(_root, "bad.json");
        File.WriteAllText(settings, "{ not json");

        CoreSelectApplyResult malformed = CoreSelectSettingsWriter.Apply(
            settings,
            "title:4D530002",
            CoreCapabilities.CoreXGrid,
            overwrite: true);

        Assert.Equal("error", malformed.Status);
        Assert.False(string.IsNullOrWhiteSpace(malformed.Error));
        Assert.Equal("{ not json", File.ReadAllText(settings));
        Assert.False(File.Exists(settings + ".tmp"));

        File.WriteAllText(settings, "[]");
        CoreSelectApplyResult array = CoreSelectSettingsWriter.Apply(
            settings,
            "title:4D530002",
            CoreCapabilities.CoreXGrid,
            overwrite: true);
        Assert.Equal("error", array.Status);
        Assert.Equal("[]", File.ReadAllText(settings));
    }

    [Fact]
    public void SettingsWriter_RefusesANonObjectOverrideEntry()
    {
        string settings = Path.Combine(_root, "bad-entry.json");
        File.WriteAllText(settings, """{ "TitleOverrides": { "title:4D530002": 5 } }""");

        CoreSelectApplyResult result = CoreSelectSettingsWriter.Apply(
            settings,
            "title:4D530002",
            CoreCapabilities.CoreXGrid,
            overwrite: true);

        Assert.Equal("error", result.Status);
        Assert.Contains("not an object", result.Error, StringComparison.Ordinal);
        Assert.Equal(
            """{ "TitleOverrides": { "title:4D530002": 5 } }""",
            File.ReadAllText(settings));
    }

    [Fact]
    public void OverrideKey_UsesTheTitleIdKeyOrTheAbsolutePath()
    {
        Assert.Equal("title:4D530002", CoreSelectRunner.OverrideKey(0x4D530002u, "game.chd"));
        string path = Path.Combine(_root, "untitled.iso");
        Assert.Equal(Path.GetFullPath(path), CoreSelectRunner.OverrideKey(0, path));
    }

    [Fact]
    public void SettingsMatch_RequiresTheSameMeasurementAndCoreBuild()
    {
        CoreSelectBatchReport report = SampleReport();

        Assert.True(CoreSelectRunner.SettingsMatch(report, SampleReport()));
        Assert.False(CoreSelectRunner.SettingsMatch(null, SampleReport()));

        CoreSelectBatchReport fasterWindow = SampleReport();
        fasterWindow.MeasureSeconds = 30;
        Assert.False(CoreSelectRunner.SettingsMatch(report, fasterWindow));

        CoreSelectBatchReport newCore = SampleReport();
        newCore.PrimaryCoreBuild = "different";
        Assert.False(CoreSelectRunner.SettingsMatch(report, newCore));

        CoreSelectBatchReport newSecondary = SampleReport();
        newSecondary.SecondaryCore = "other.exe";
        Assert.False(CoreSelectRunner.SettingsMatch(report, newSecondary));
    }

    [Fact]
    public void ReportStore_RoundTripsTheComparison()
    {
        string path = Path.Combine(_root, "report.json");
        CoreSelectBatchReport report = SampleReport();
        report.Titles.Add(new CoreSelectTitleReport
        {
            Slug = "halo",
            Disc = @"D:\Games\Halo.iso",
            FileName = "Halo.iso",
            TitleId = 0x4D530002,
            TitleName = "Halo",
            OverrideKey = "title:4D530002",
            Status = "secondary",
            WinnerCore = CoreCapabilities.CoreXBased,
            Reason = "Core2 wins.",
            Primary = Run(guestFps: 50),
            Secondary = Run(guestFps: 60, core: CoreCapabilities.CoreXBased),
        });

        CoreSelectReportStore.WriteJson(path, report);
        CoreSelectBatchReport? loaded = CoreSelectReportStore.TryLoad(path);

        Assert.NotNull(loaded);
        Assert.Equal("XGridCore.exe", loaded.PrimaryCore);
        Assert.Equal("XGridCore2.exe", loaded.SecondaryCore);
        CoreSelectTitleReport title = Assert.Single(loaded.Titles);
        Assert.Equal("halo", title.Slug);
        Assert.Equal("secondary", title.Status);
        Assert.Equal(60, title.Secondary!.GuestFps);
        Assert.Equal("title:4D530002", title.OverrideKey);
    }

    private static CoreSelectRunReport Run(
        bool valid = true,
        double guestFps = 60,
        string core = CoreCapabilities.CoreXGrid,
        double p50Ms = 16.667,
        double p99Ms = 16.667,
        long presentedFrames = 1200,
        uint lateCount = 0)
    {
        double hitchRatio = CoreSelectDecider.ComputeHitchRatio(p50Ms, p99Ms);
        return new CoreSelectRunReport
        {
            Core = core,
            CorePath = core + ".exe",
            Valid = valid,
            Status = valid ? "valid" : "black",
            Completed = true,
            ExitCode = 0,
            PresentedFrames = presentedFrames,
            GuestFrames = (ulong)(guestFps * 20),
            GuestFps = guestFps,
            PresentedFps = presentedFrames / 20.0,
            PresentLateCount = lateCount,
            PresentedSamples = 300,
            PresentedP50Ms = p50Ms,
            PresentedP99Ms = p99Ms,
            HitchRatio = hitchRatio,
            Score = CoreSelectDecider.ComputeScore(guestFps, hitchRatio),
        };
    }

    private static CoreSelectBatchReport SampleReport()
    {
        return new CoreSelectBatchReport
        {
            XGridVersion = "0.10.1",
            Renderer = CoreCapabilities.RendererVulkan,
            SurfaceScale = 1,
            Filtering = "nearest",
            PresentationFilter = XemuPresentationFilter.Nearest,
            WarmupSeconds = 20,
            MeasureSeconds = 20,
            MinSecondaryGainPercent = 2.0,
            PrimaryCore = "XGridCore.exe",
            PrimaryCoreVersion = "0.8.139",
            PrimaryCoreBuild = "abc",
            SecondaryCore = "XGridCore2.exe",
            SecondaryCoreVersion = "1.4.10",
            SecondaryCoreBuild = "def",
            SettingsPath = "settings.json",
        };
    }
}
