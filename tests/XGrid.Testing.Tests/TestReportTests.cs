using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
