using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace XGrid.Testing.Tests;

public sealed class TestReportTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "xgrid-report-" + Guid.NewGuid().ToString("N"));

    public TestReportTests()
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
    public void CombineVerdict_PrefersRenderedThenDashboardThenBootThenBlack()
    {
        Assert.Equal("rendered", RenderTestBatchRunner.CombineVerdict(
        [
            Capture("dashboard"),
            Capture("rendered"),
        ]));
        Assert.Equal("dashboard", RenderTestBatchRunner.CombineVerdict(
        [
            Capture("boot"),
            Capture("dashboard"),
        ]));
        Assert.Equal("boot", RenderTestBatchRunner.CombineVerdict(
        [
            Capture("black"),
            Capture("boot"),
        ]));
        Assert.Equal("black", RenderTestBatchRunner.CombineVerdict(
        [
            Capture("unreadable"),
            Capture("black"),
        ]));
        Assert.Equal("no-capture", RenderTestBatchRunner.CombineVerdict([]));
    }

    [Fact]
    public void EvaluateAttempt_DistinguishesErrorsTimeoutsAndRenderResult()
    {
        var scenario = TestScenario.RenderSmoke;
        Assert.Equal("rendered", RenderTestBatchRunner.EvaluateAttempt(
            Attempt(completed: true, stop: "captures", captures: [Capture("rendered")]), scenario));
        Assert.Equal("black", RenderTestBatchRunner.EvaluateAttempt(
            Attempt(completed: true, stop: "captures", captures: [Capture("black")]), scenario));
        Assert.Equal("core-error", RenderTestBatchRunner.EvaluateAttempt(
            Attempt(completed: false, stop: "start-failed", error: "boom"), scenario));
        Assert.Equal("timeout", RenderTestBatchRunner.EvaluateAttempt(
            Attempt(completed: false, stop: "duration"), scenario));
        Assert.Equal("canceled", RenderTestBatchRunner.EvaluateAttempt(
            Attempt(completed: false, stop: "cancel", canceled: true), scenario));
        Assert.Equal("captured", RenderTestBatchRunner.EvaluateAttempt(
            Attempt(completed: true, stop: "captures", captured: 1), scenario with { RequireRendered = false }));
    }

    [Fact]
    public void ScenarioSettingsEqual_DetectsChangedScenarioSettings()
    {
        TestScenario scenario = TestScenario.GameplayProof;
        TestScenario changed = scenario with
        {
            Recording = scenario.Recording! with { DurationSeconds = 20 },
        };

        Assert.True(RenderTestBatchRunner.ScenarioSettingsEqual(scenario, scenario));
        Assert.False(RenderTestBatchRunner.ScenarioSettingsEqual(scenario, changed));
        Assert.False(RenderTestBatchRunner.ScenarioSettingsEqual(null, scenario));
    }

    [Fact]
    public void DashboardSignature_ChangesWithStoredProfileAndRam()
    {
        var firmware = new TestFirmwareFiles
        {
            CorePath = "core.exe",
            BiosPath = "bios.bin",
            McpxPath = "mcpx.bin",
            EepromPath = "eeprom.bin",
            HddPath = "hdd.qcow2",
        };
        var stored = new TestStoredSettings();
        string baseline = RenderTestBatchRunner.DashboardSignature(
            TestScenario.GameplayProof, stored, firmware, null);
        string moreRam = RenderTestBatchRunner.DashboardSignature(
            TestScenario.GameplayProof,
            new TestStoredSettings { RamMb = 128 },
            firmware,
            null);
        var region = new TestStoredSettings();
        region.Eeprom.Region = "japan";
        string japan = RenderTestBatchRunner.DashboardSignature(
            TestScenario.GameplayProof, region, firmware, null);

        Assert.NotEqual(baseline, moreRam, StringComparer.Ordinal);
        Assert.NotEqual(baseline, japan, StringComparer.Ordinal);
    }

    [Fact]
    public void DashboardHash_LooksUpBySecondsOrGuestFrame()
    {
        var baseline = new List<DashboardBaselineCapture>
        {
            new() { Label = "20s", AtSeconds = 20, HashValue = 0xAA },
            new() { Label = "600f", AtGuestFrame = 600, HashValue = 0xBB },
        };

        Assert.Equal(0xAAUL, RenderTestBatchRunner.FindDashboardHash(baseline, 20.0001, null));
        Assert.Equal(0xBBUL, RenderTestBatchRunner.FindDashboardHash(baseline, null, 600));
        Assert.Null(RenderTestBatchRunner.FindDashboardHash(baseline, 30, null));
    }

    [Fact]
    public void ReportStore_RoundTripsJsonAndHashes()
    {
        var report = new TestBatchReport
        {
            Core = "core.exe",
            Scenario = "render-smoke",
            Titles =
            [
                new TitleTestReport
                {
                    Slug = "halo",
                    Disc = @"D:\Games\Halo.iso",
                    FileName = "Halo.iso",
                    TitleId = 0x4D530004,
                    TitleName = "Halo",
                    Status = "rendered",
                    Passed = true,
                    Attempts =
                    [
                        new TestAttemptReport
                        {
                            Attempt = 1,
                            Kind = "primary",
                            Completed = true,
                            Stop = "captures",
                            Captures =
                            [
                                new TestCaptureReport
                                {
                                    Attempt = 1,
                                    Label = "20s",
                                    Path = "titles/halo/captures/20s.png",
                                    Captured = true,
                                    Status = "rendered",
                                    Hash = "0123456789abcdef",
                                    HashValue = 0x0123456789ABCDEFUL,
                                },
                            ],
                        },
                    ],
                },
            ],
        };
        string path = Path.Combine(_root, "report.json");
        TestReportStore.WriteJson(path, report);

        TestBatchReport? loaded = TestReportStore.TryLoad(path);

        Assert.NotNull(loaded);
        Assert.Equal("render-smoke", loaded.Scenario);
        Assert.Equal(0x4D530004u, loaded.Titles[0].TitleId);
        Assert.Equal("0123456789abcdef", loaded.Titles[0].Attempts[0].Captures[0].Hash);
        Assert.Equal(0x0123456789ABCDEFUL, loaded.Titles[0].Attempts[0].Captures[0].HashValue);
        Assert.Equal("4D530004", TestReportStore.FormatTitleId(0x4D530004));
        Assert.Equal("--------", TestReportStore.FormatTitleId(0));
    }

    [Fact]
    public void EvaluateAttempt_RequiresVerifiedRecordingForRecordingScenario()
    {
        TestScenario scenario = TestScenario.GameplayProof;

        TestAttemptReport verified = Attempt(completed: true, stop: "recording", captures: [Capture("rendered")]);
        verified.Recording = new TestRecordingReport { Started = true, Finalized = true, Verified = true };
        Assert.Equal("rendered", RenderTestBatchRunner.EvaluateAttempt(verified, scenario));

        TestAttemptReport missing = Attempt(completed: true, stop: "recording", captures: [Capture("rendered")]);
        Assert.Equal("recording-failed", RenderTestBatchRunner.EvaluateAttempt(missing, scenario));

        TestAttemptReport failed = Attempt(completed: true, stop: "recording", captures: [Capture("rendered")]);
        failed.Recording = new TestRecordingReport
        {
            Started = true,
            Verified = false,
            Error = "The core did not write a recording file.",
        };
        Assert.Equal("recording-failed", RenderTestBatchRunner.EvaluateAttempt(failed, scenario));

        TestAttemptReport startFailed = Attempt(
            completed: false,
            stop: "recording-failed",
            error: "The core refused the recording request.");
        Assert.Equal("recording-failed", RenderTestBatchRunner.EvaluateAttempt(startFailed, scenario));
    }

    [Fact]
    public void ReportStore_RoundTripsRecordingCoreAndYouTubeLink()
    {
        var report = new TestBatchReport
        {
            Core = "XGridCore2.exe",
            Scenario = "gameplay-proof",
            Totals = new BatchTotals { Total = 1, Passed = 1, Rendered = 1, Recorded = 1 },
            Titles =
            [
                new TitleTestReport
                {
                    Slug = "halo",
                    Disc = @"D:\Games\Halo.iso",
                    FileName = "Halo.iso",
                    TitleId = 0x4D530004,
                    TitleName = "Halo",
                    Status = "rendered",
                    Passed = true,
                    YouTubeUrl = "https://youtu.be/halo",
                    Attempts =
                    [
                        new TestAttemptReport
                        {
                            Attempt = 1,
                            Kind = "primary",
                            Completed = true,
                            Stop = "recording",
                            Recording = new TestRecordingReport
                            {
                                Path = "videos/halo.avi",
                                Format = "avi",
                                EncoderPreference = "auto",
                                Encoder = "mjpeg",
                                Core = "XGridCore2.exe",
                                CoreFlavor = "xbased",
                                CorePath = @"D:\core\XGridCore2.exe",
                                CoreVersion = "1.4.10",
                                Fps = 60,
                                Quality = 80,
                                Started = true,
                                Finalized = true,
                                Verified = true,
                                StartedAtSeconds = 18,
                                DurationSeconds = 27,
                                Bytes = 4096,
                            },
                        },
                    ],
                },
            ],
        };
        string path = Path.Combine(_root, "proof-report.json");
        TestReportStore.WriteJson(path, report);

        TestBatchReport? loaded = TestReportStore.TryLoad(path);

        Assert.NotNull(loaded);
        Assert.Equal(1, loaded.Totals.Recorded);
        TitleTestReport title = Assert.Single(loaded.Titles);
        Assert.Equal("https://youtu.be/halo", title.YouTubeUrl);
        TestRecordingReport recording = Assert.IsType<TestRecordingReport>(title.Attempts[0].Recording);
        Assert.Equal("videos/halo.avi", recording.Path);
        Assert.Equal("xbased", recording.CoreFlavor);
        Assert.Equal("XGridCore2.exe", recording.Core);
        Assert.Equal("1.4.10", recording.CoreVersion);
        Assert.True(recording.Verified);
    }

    [Fact]
    public void ProofTable_BuildsPlayableTableAndAppliesYouTubeLinks()
    {
        var report = new TestBatchReport
        {
            GeneratedUtc = "2027-01-01T00:00:00Z",
            Core = "core/XGridCore2.exe",
            Scenario = "gameplay-proof",
            Totals = new BatchTotals
            {
                Total = 2,
                Passed = 1,
                Failed = 1,
                Rendered = 1,
                NoRender = 1,
                Recorded = 1,
            },
            Titles =
            [
                new TitleTestReport
                {
                    Slug = "halo",
                    FileName = "Halo.iso",
                    TitleName = "Halo | CE",
                    TitleId = 0x4D530004,
                    Status = "rendered",
                    Passed = true,
                    Attempts =
                    [
                        new TestAttemptReport
                        {
                            Attempt = 1,
                            Kind = "primary",
                            Completed = true,
                            Stop = "recording",
                            Recording = new TestRecordingReport
                            {
                                Path = "videos/halo.avi",
                                Format = "avi",
                                Encoder = "mjpeg",
                                CoreFlavor = "xbased",
                                Core = "XGridCore2.exe",
                                CorePath = @"D:\core\XGridCore2.exe",
                                Fps = 60,
                                Quality = 80,
                                Started = true,
                                Finalized = true,
                                Verified = true,
                                StartedAtSeconds = 18,
                                DurationSeconds = 27,
                                Bytes = 4096,
                            },
                        },
                    ],
                },
                new TitleTestReport
                {
                    Slug = "black-game",
                    FileName = "Black.chd",
                    TitleName = "Black",
                    Status = "black",
                    Passed = false,
                },
            ],
        };
        var links = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["4D530004"] = "https://youtu.be/halo",
        };
        ProofTable.ApplyYouTubeLinks(report, links);

        Assert.Equal("https://youtu.be/halo", report.Titles[0].YouTubeUrl);
        string markdown = ProofTable.BuildMarkdown(report);

        Assert.Contains(
            "| 1 | Halo \\| CE | Halo.iso | 0x4D530004 | Playable | [halo.avi](videos/halo.avi) "
            + "| 27.0 s | mjpeg | Core2 (XGridCore2.exe) | [Watch](https://youtu.be/halo) |",
            markdown,
            StringComparison.Ordinal);
        Assert.Contains(
            "| 2 | Black | Black.chd | - | black | - | - | - | - | - |",
            markdown,
            StringComparison.Ordinal);
        Assert.Contains("2 titles: 1 playable, 1 not playable, 1 recorded", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void ProofTable_YouTubeTemplatePreservesLinksAndAddsNewSlugs()
    {
        string directory = Path.Combine(_root, "links");
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, ProofTable.YouTubeFileName),
            """{ "halo": "https://youtu.be/keep" }""");
        var report = new TestBatchReport
        {
            Titles =
            [
                RecordedTitle("halo"),
                RecordedTitle("new-game"),
                new TitleTestReport { Slug = "not-recorded", Status = "black" },
            ],
        };

        ProofTable.UpdateYouTubeTemplate(directory, report.Titles);
        Dictionary<string, string> links = ProofTable.LoadYouTubeLinks(directory);

        Assert.Equal("https://youtu.be/keep", links["halo"]);
        Assert.True(links.ContainsKey("new-game"));
        Assert.Equal(string.Empty, links["new-game"]);
        Assert.False(links.ContainsKey("not-recorded"));

        File.WriteAllText(Path.Combine(directory, ProofTable.YouTubeFileName), "{ broken");
        Assert.Empty(ProofTable.LoadYouTubeLinks(directory));
        ProofTable.UpdateYouTubeTemplate(directory, report.Titles);
        Assert.Equal(
            "{ broken",
            File.ReadAllText(Path.Combine(directory, ProofTable.YouTubeFileName)));
    }

    [Fact]
    public void ProofTable_ApplyYouTubeLinks_ClearsRemovedLinks()
    {
        var report = new TestBatchReport
        {
            Titles =
            [
                new TitleTestReport
                {
                    Slug = "halo",
                    FileName = "Halo.iso",
                    TitleId = 0x4D530004,
                    Status = "rendered",
                    Passed = true,
                    YouTubeUrl = "https://youtu.be/stale",
                },
            ],
        };

        ProofTable.ApplyYouTubeLinks(
            report,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

        Assert.Null(report.Titles[0].YouTubeUrl);
    }

    [Fact]
    public void YouTubeMetadata_BuildsDescriptionsWithCoreFpsVersionRenderAndResolution()
    {
        string directory = Path.Combine(_root, "youtube");
        Directory.CreateDirectory(directory);
        var report = new TestBatchReport
        {
            GeneratedUtc = "2027-01-01T00:00:00Z",
            XGridVersion = "0.10.1",
            Scenario = "gameplay-proof",
            ScenarioSettings = TestScenario.GameplayProof,
            Titles =
            [
                new TitleTestReport
                {
                    Slug = "halo",
                    Disc = @"D:\Games\Halo.iso",
                    FileName = "Halo.iso",
                    TitleName = "Halo",
                    TitleId = 0x4D530004,
                    Status = "rendered",
                    Passed = true,
                    Renderer = "OPENGL",
                    SurfaceScale = 1,
                    Filtering = "nearest",
                    PresentationFilter = "nearest",
                    Attempts =
                    [
                        new TestAttemptReport
                        {
                            Attempt = 1,
                            Completed = true,
                            Stop = "recording",
                            Fps = 1998.7,
                            Captures =
                            [
                                new TestCaptureReport
                                {
                                    Label = "200s",
                                    Captured = true,
                                    Status = "rendered",
                                    Width = 640,
                                    Height = 480,
                                    Path = "titles/halo/captures/200s.png",
                                },
                            ],
                            Recording = new TestRecordingReport
                            {
                                Path = "videos/halo.mp4",
                                Format = "mp4",
                                Encoder = "h264_nvenc",
                                Core = "XGridCore.exe",
                                CoreFlavor = "xgrid",
                                CorePath = @"D:\core\XGridCore.exe",
                                CoreVersion = "0.8.139",
                                Fps = 60,
                                DurationSeconds = 180,
                                MeasuredGuestFrames = 22212,
                                MeasuredFps = 123.4,
                                Verified = true,
                            },
                        },
                    ],
                },
            ],
        };

        YouTubeUploadMetadata.Write(directory, report);

        string manifestPath = Path.Combine(directory, YouTubeUploadMetadata.FileName);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifestPath));
        JsonElement root = document.RootElement;
        Assert.Equal("https://www.youtube.com/@purelogiccode", root.GetProperty("channelUrl").GetString());
        Assert.Equal("XGrid", root.GetProperty("playlistTitle").GetString());
        JsonElement video = Assert.Single(root.GetProperty("videos").EnumerateArray());
        Assert.Equal("Core 1", video.GetProperty("coreName").GetString());
        Assert.Equal("640x480", video.GetProperty("resolution").GetString());
        Assert.Equal("OPENGL", video.GetProperty("renderer").GetString());
        Assert.Equal(123.4, video.GetProperty("fps").GetDouble(), 3);
        Assert.Equal(1998.7, video.GetProperty("presentedFps").GetDouble(), 3);
        string description = video.GetProperty("description").GetString()!;
        Assert.Contains("Used core: Core 1 (XGridCore.exe, xemu 0.8.139)", description, StringComparison.Ordinal);
        Assert.Contains("Measured FPS: 123.4 fps", description, StringComparison.Ordinal);
        Assert.Contains("XGrid version: 0.10.1", description, StringComparison.Ordinal);
        Assert.Contains("Video render: OPENGL, 1x scale, nearest filtering, nearest presentation", description, StringComparison.Ordinal);
        Assert.Contains("Resolution: 640x480", description, StringComparison.Ordinal);
        Assert.Contains("Recording: 180.0 s, 60 fps target, h264_nvenc", description, StringComparison.Ordinal);
        Assert.Equal(
            description + Environment.NewLine,
            File.ReadAllText(Path.Combine(directory, YouTubeUploadMetadata.DescriptionsDirectoryName, "halo.txt")));
    }

    [Fact]
    public void HtmlReport_EmbedsRecordingVideoCoreAndYouTubeLink()
    {
        var report = new TestBatchReport
        {
            Scenario = "gameplay-proof",
            Titles =
            [
                new TitleTestReport
                {
                    Slug = "halo",
                    FileName = "Halo.iso",
                    TitleName = "Halo",
                    TitleId = 0x4D530004,
                    Status = "rendered",
                    Passed = true,
                    YouTubeUrl = "https://youtu.be/halo",
                    Attempts =
                    [
                        new TestAttemptReport
                        {
                            Attempt = 1,
                            Completed = true,
                            Stop = "recording",
                            Recording = new TestRecordingReport
                            {
                                Path = "videos/halo.avi",
                                Format = "avi",
                                Encoder = "mjpeg",
                                Core = "XGridCore2.exe",
                                CoreFlavor = "xbased",
                                CorePath = @"D:\core\XGridCore2.exe",
                                Fps = 60,
                                Quality = 80,
                                Started = true,
                                Finalized = true,
                                Verified = true,
                                StartedAtSeconds = 18,
                                DurationSeconds = 27,
                                Bytes = 4096,
                            },
                        },
                    ],
                },
            ],
        };
        string path = Path.Combine(_root, "proof-report.html");

        TestReportHtml.Write(path, report);
        string html = File.ReadAllText(path);

        Assert.Contains("XGrid render test report", html, StringComparison.Ordinal);
        Assert.Contains("\"path\": \"videos/halo.avi\"", html, StringComparison.Ordinal);
        Assert.Contains("\"coreFlavor\": \"xbased\"", html, StringComparison.Ordinal);
        Assert.Contains("\"youtubeUrl\": \"https://youtu.be/halo\"", html, StringComparison.Ordinal);
        Assert.Contains("video.controls = true", html, StringComparison.Ordinal);
        Assert.Contains("XGrid gameplay proof report", html, StringComparison.Ordinal);
    }

    private static TitleTestReport RecordedTitle(string slug)
    {
        return new TitleTestReport
        {
            Slug = slug,
            FileName = slug + ".chd",
            Status = "rendered",
            Passed = true,
            Attempts =
            [
                new TestAttemptReport
                {
                    Attempt = 1,
                    Completed = true,
                    Stop = "recording",
                    Recording = new TestRecordingReport
                    {
                        Path = "videos/" + slug + ".mp4",
                        Format = "mp4",
                        Encoder = "x264",
                        Core = "XGridCore.exe",
                        CoreFlavor = "xgrid",
                        CorePath = @"D:\core\XGridCore.exe",
                        Started = true,
                        Finalized = true,
                        Verified = true,
                    },
                },
            ],
        };
    }

    [Fact]
    public void HtmlReport_EmbedsJsonSafelyAndListsTitles()
    {
        var report = new TestBatchReport
        {
            Scenario = "render-smoke",
            Titles =
            [
                new TitleTestReport
                {
                    Slug = "halo",
                    FileName = "Halo.iso",
                    TitleName = "</script><script>alert(1)</script>",
                    TitleId = 0x4D530004,
                    Status = "rendered",
                    Passed = true,
                    Seconds = 31.2,
                    Attempts =
                    [
                        new TestAttemptReport
                        {
                            Attempt = 1,
                            Completed = true,
                            Captures =
                            [
                                new TestCaptureReport
                                {
                                    Label = "20s",
                                    Path = "titles/halo/captures/20s.png",
                                    Captured = true,
                                    Status = "rendered",
                                    Width = 1280,
                                    Height = 960,
                                    AverageLuma = 82.5,
                                },
                            ],
                        },
                    ],
                },
            ],
        };
        string path = Path.Combine(_root, "report.html");
        TestReportHtml.Write(path, report);
        string html = File.ReadAllText(path);

        Assert.Contains("XGrid render test report", html, StringComparison.Ordinal);
        Assert.Contains("titles/halo/captures/20s.png", html, StringComparison.Ordinal);
        Assert.DoesNotContain("</script><script>alert(1)</script>", html, StringComparison.Ordinal);
        Assert.Contains("\\u003C/script\\u003E", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TitleReport_JsonCamelCaseShapeIsStable()
    {
        var report = new TestBatchReport
        {
            Titles = [new TitleTestReport { Slug = "halo", Status = "black", Passed = false }],
        };
        string json = TestReportStore.ToJson(report);

        Assert.Contains("\"schemaVersion\": 1", json, StringComparison.Ordinal);
        Assert.Contains("\"titles\": [", json, StringComparison.Ordinal);
        Assert.Contains("\"status\": \"black\"", json, StringComparison.Ordinal);
        Assert.Contains("\"passed\": false", json, StringComparison.Ordinal);
    }

    private static TestCaptureReport Capture(string status)
    {
        return new TestCaptureReport { Status = status, Captured = true };
    }

    private static TestAttemptReport Attempt(
        bool completed,
        string stop,
        IEnumerable<TestCaptureReport>? captures = null,
        string? error = null,
        bool canceled = false,
        int captured = -1)
    {
        var list = captures?.ToList() ?? [];
        return new TestAttemptReport
        {
            Attempt = 1,
            Kind = "primary",
            Completed = completed,
            Stop = stop,
            Error = error,
            Canceled = canceled,
            CapturesExpected = 1,
            CapturesCaptured = captured >= 0 ? captured : list.Count,
            Captures = list,
        };
    }
}
