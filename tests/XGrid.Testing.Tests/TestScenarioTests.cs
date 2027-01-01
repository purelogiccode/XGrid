using System;
using System.IO;
using System.Linq;
using XGrid.Core.Xemu;
using Xunit;

namespace XGrid.Testing.Tests;

public sealed class TestScenarioTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "xgrid-scenario-" + Guid.NewGuid().ToString("N"));

    public TestScenarioTests()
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
    public void BuiltInRenderSmoke_HasPrimaryAndRetryCaptures()
    {
        TestScenario scenario = TestScenario.Load("render-smoke");

        Assert.Equal("render-smoke", scenario.Name);
        Assert.Equal("OPENGL", scenario.Renderer);
        Assert.Equal("nearest", scenario.Filtering);
        Assert.Equal("none", scenario.Audio);
        Assert.Equal(
            ["20s", "30s"],
            scenario.Captures.Select(static capture => capture.Label),
            StringComparer.Ordinal);
        Assert.Equal([45d, 60d], scenario.RetryCaptures.Select(static capture => capture.AtSeconds!.Value));
        Assert.True(scenario.RequireRendered);
        Assert.True(scenario.StopAfterLastCapture);
    }

    [Fact]
    public void BuiltInGameplayProof_RecordsVideoAndScriptsInputs()
    {
        TestScenario scenario = TestScenario.Load("gameplay-proof");

        Assert.Equal("gameplay-proof", scenario.Name);
        Assert.NotNull(scenario.Recording);
        Assert.Equal(18, scenario.Recording!.StartAtSeconds);
        Assert.Equal(180, scenario.Recording.DurationSeconds);
        Assert.Equal(60, scenario.Recording.Fps);
        Assert.Equal(80, scenario.Recording.Quality);
        Assert.Equal(RecordingEncoders.Auto, scenario.Recording.Encoder);
        Assert.Equal(["200s", "202s"], scenario.Captures.Select(static capture => capture.Label), StringComparer.Ordinal);
        Assert.NotEmpty(scenario.Presses);
        Assert.True(scenario.RequireRendered);
        Assert.True(scenario.StopAfterLastCapture);

        TestScenario validated = scenario.WithOverrides(new TestRunRequest());
        Assert.NotNull(validated.Recording);
    }

    [Fact]
    public void CustomJsonScenario_ParsesRecordingSectionAndOverrides()
    {
        string path = Path.Combine(_root, "record.json");
        File.WriteAllText(path, """
            {
              "name": "record-title",
              "maxSeconds": 60,
              "requireRendered": false,
              "captures": [ { "label": "end", "atSeconds": 50 } ],
              "recording": {
                "startAtSeconds": 10,
                "durationSeconds": 25,
                "fps": 30,
                "quality": 75,
                "encoder": "SOFTWARE"
              }
            }
            """);

        TestScenario scenario = TestScenario.Load(path);

        Assert.NotNull(scenario.Recording);
        Assert.Equal(10, scenario.Recording!.StartAtSeconds);
        Assert.Null(scenario.Recording.StartAtGuestFrame);
        Assert.Equal(25, scenario.Recording.DurationSeconds);
        Assert.Equal(30, scenario.Recording.Fps);
        Assert.Equal(75, scenario.Recording.Quality);
        Assert.Equal(RecordingEncoders.Software, scenario.Recording.Encoder);

        TestScenario overridden = scenario.WithOverrides(new TestRunRequest
        {
            RecordingStartSeconds = 5,
            RecordingDurationSeconds = 20,
            RecordingFps = 24,
            RecordingQuality = 50,
            RecordingEncoder = "NVENC",
        });

        Assert.NotNull(overridden.Recording);
        Assert.Equal(5, overridden.Recording!.StartAtSeconds);
        Assert.Null(overridden.Recording.StartAtGuestFrame);
        Assert.Equal(20, overridden.Recording.DurationSeconds);
        Assert.Equal(24, overridden.Recording.Fps);
        Assert.Equal(50, overridden.Recording.Quality);
        Assert.Equal(RecordingEncoders.Nvenc, overridden.Recording.Encoder);
    }

    [Fact]
    public void CustomJsonScenario_DisabledRecordingIsIgnored()
    {
        string path = Path.Combine(_root, "record-off.json");
        File.WriteAllText(path, """
            {
              "name": "no-record",
              "requireRendered": false,
              "captures": [ { "atSeconds": 10 } ],
              "recording": { "enabled": false, "startAtSeconds": 2 }
            }
            """);

        TestScenario scenario = TestScenario.Load(path);

        Assert.Null(scenario.Recording);
    }

    [Fact]
    public void CustomJsonScenario_ParsesRecordingGuestFrameStart()
    {
        string path = Path.Combine(_root, "record-frame.json");
        File.WriteAllText(path, """
            {
              "name": "frame-start",
              "maxSeconds": 30,
              "requireRendered": false,
              "captures": [ { "atSeconds": 20 } ],
              "recording": { "startAtGuestFrame": 600, "durationSeconds": 10 }
            }
            """);

        TestScenario scenario = TestScenario.Load(path);

        Assert.NotNull(scenario.Recording);
        Assert.Null(scenario.Recording!.StartAtSeconds);
        Assert.Equal(600, scenario.Recording.StartAtGuestFrame);
    }

    [Theory]
    [InlineData("""{ "maxSeconds": 60, "requireRendered": false, "captures": [ { "atSeconds": 10 } ], "recording": { "startAtSeconds": 5, "durationSeconds": 30, "fps": 0 } }""")]
    [InlineData("""{ "maxSeconds": 60, "requireRendered": false, "captures": [ { "atSeconds": 10 } ], "recording": { "startAtSeconds": 5, "durationSeconds": 30, "fps": 121 } }""")]
    [InlineData("""{ "maxSeconds": 60, "requireRendered": false, "captures": [ { "atSeconds": 10 } ], "recording": { "startAtSeconds": 5, "durationSeconds": 30, "quality": 0 } }""")]
    [InlineData("""{ "maxSeconds": 60, "requireRendered": false, "captures": [ { "atSeconds": 10 } ], "recording": { "startAtSeconds": 5, "durationSeconds": 30, "quality": 101 } }""")]
    [InlineData("""{ "maxSeconds": 60, "requireRendered": false, "captures": [ { "atSeconds": 10 } ], "recording": { "startAtSeconds": 5, "durationSeconds": 30, "encoder": "bogus" } }""")]
    [InlineData("""{ "maxSeconds": 60, "requireRendered": false, "captures": [ { "atSeconds": 10 } ], "recording": { "startAtSeconds": 5, "durationSeconds": 0.2 } }""")]
    [InlineData("""{ "maxSeconds": 60, "requireRendered": false, "captures": [ { "atSeconds": 10 } ], "recording": { "startAtSeconds": 5, "durationSeconds": 30, "startAtGuestFrame": 100 } }""")]
    [InlineData("""{ "maxSeconds": 60, "requireRendered": false, "captures": [ { "atSeconds": 10 } ], "recording": { "startAtSeconds": 40, "durationSeconds": 30 } }""")]
    [InlineData("""{ "maxSeconds": 60, "requireRendered": false, "captures": [ { "atSeconds": 10 } ], "recording": { "startAtGuestFrame": 0, "durationSeconds": 10 } }""")]
    [InlineData("""{ "maxSeconds": 20, "requireRendered": false, "captures": [ { "atSeconds": 10 } ], "recording": { "startAtGuestFrame": 100, "durationSeconds": 30 } }""")]
    public void InvalidRecordingScenario_IsRejected(string json)
    {
        string path = Path.Combine(_root, "bad-record-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, json);

        Assert.Throws<ScenarioException>(() => TestScenario.Load(path));
    }

    [Fact]
    public void RecordingOverrides_AreValidated()
    {
        Assert.Throws<ScenarioException>(() => TestScenario.GameplayProof.WithOverrides(
            new TestRunRequest { RecordingFps = 0 }));
        Assert.Throws<ScenarioException>(() => TestScenario.GameplayProof.WithOverrides(
            new TestRunRequest { RecordingQuality = 101 }));
        Assert.Throws<ScenarioException>(() => TestScenario.GameplayProof.WithOverrides(
            new TestRunRequest { RecordingEncoder = "bogus" }));
        Assert.Throws<ScenarioException>(() => TestScenario.GameplayProof.WithOverrides(
            new TestRunRequest { RecordingStartSeconds = 220, RecordingDurationSeconds = 30 }));
    }

    [Fact]
    public void CustomJsonScenario_ParsesCapturesPressesAndSettings()
    {
        string path = Path.Combine(_root, "custom.json");
        File.WriteAllText(path, """
            {
              "name": "custom-one",
              "renderer": "vulkan",
              "surfaceScale": 2,
              "filtering": "nearest",
              "presentationFilter": "bilinear",
              "audio": "none",
              "maxSeconds": 45,
              "requireRendered": false,
              "captures": [
                { "label": "title", "atSeconds": 12.5 },
                { "atGuestFrame": 600 }
              ],
              "presses": [
                { "button": "start", "atSeconds": 5, "holdMs": 200, "pad": 0 },
                { "button": "a+b", "atGuestFrame": 30 }
              ],
              "retryCaptures": [
                { "label": "late", "atSeconds": 40 }
              ]
            }
            """);

        TestScenario scenario = TestScenario.Load(path);

        Assert.Equal("custom-one", scenario.Name);
        Assert.Equal("vulkan", scenario.Renderer);
        Assert.Equal(2, scenario.SurfaceScale);
        Assert.Equal("bilinear", scenario.PresentationFilter);
        Assert.Equal(45, scenario.MaxSeconds);
        Assert.False(scenario.RequireRendered);
        Assert.Equal(2, scenario.Captures.Count);
        Assert.Equal("title", scenario.Captures[0].Label);
        Assert.Equal(12.5, scenario.Captures[0].AtSeconds);
        Assert.Equal("600f", scenario.Captures[1].Label);
        Assert.Equal(600, scenario.Captures[1].AtGuestFrame);
        Assert.Equal(2, scenario.Presses.Count);
        Assert.Equal(1u << 9, scenario.Presses[0].Buttons);
        Assert.Equal(200, scenario.Presses[0].HoldMilliseconds);
        Assert.Equal(0, scenario.Presses[0].Pad);
        Assert.Equal((1u << 0) | (1u << 1), scenario.Presses[1].Buttons);
        Assert.Equal("late", Assert.Single(scenario.RetryCaptures).Label);
    }

    [Theory]
    [InlineData("""{ "captures": [ {} ] }""")]
    [InlineData("""{ "captures": [ { "label": "x" } ] }""")]
    [InlineData("""{ "captures": [ { "atSeconds": 1, "atGuestFrame": 2 } ] }""")]
    [InlineData("""{ "captures": [ { "label": "x", "atSeconds": -1 } ] }""")]
    [InlineData("""{ "captures": [ { "label": "x", "atSeconds": 10 }, { "label": "x", "atSeconds": 20 } ] }""")]
    [InlineData("""{ "captures": [ { "atSeconds": 10 } ], "presses": [ { "button": "nope", "atSeconds": 1 } ] }""")]
    [InlineData("""{ "captures": [ { "atSeconds": 10 } ], "presses": [ { "button": "a", "atSeconds": 1, "holdMs": 0 } ] }""")]
    [InlineData("""{ "captures": [ { "atSeconds": 10 } ], "presses": [ { "button": "a", "atSeconds": 1, "pad": 9 } ] }""")]
    [InlineData("""{ "captures": [ { "atSeconds": 10 } ], "renderer": "D3D11" }""")]
    [InlineData("""{ "captures": [ { "atSeconds": 10 } ], "filtering": "trilinear" }""")]
    [InlineData("""{ "captures": [ { "atSeconds": 10 } ], "presentationFilter": "unknown" }""")]
    [InlineData("""{ "captures": [ { "atSeconds": 10 } ], "maxSeconds": 0 }""")]
    [InlineData("""{ "captures": [] }""")]
    public void InvalidScenario_IsRejected(string json)
    {
        string path = Path.Combine(_root, "bad-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, json);

        Assert.Throws<ScenarioException>(() => TestScenario.Load(path));
    }

    [Fact]
    public void MissingScenarioFile_IsRejected()
    {
        Assert.Throws<ScenarioException>(() => TestScenario.Load(Path.Combine(_root, "missing.json")));
    }

    [Fact]
    public void Overrides_AreAppliedAndValidated()
    {
        var request = new TestRunRequest
        {
            Renderer = "VULKAN",
            SurfaceScale = 3,
            Filtering = "linear",
            PresentationFilter = "fsr",
            AudioBackend = "wav",
            MaxSeconds = 90,
        };

        TestScenario scenario = TestScenario.RenderSmoke.WithOverrides(request);

        Assert.Equal("VULKAN", scenario.Renderer);
        Assert.Equal(3, scenario.SurfaceScale);
        Assert.Equal("linear", scenario.Filtering);
        Assert.Equal("fsr", scenario.PresentationFilter);
        Assert.Equal("wav", scenario.Audio);
        Assert.Equal(90, scenario.MaxSeconds);

        Assert.Throws<ScenarioException>(() => TestScenario.RenderSmoke.WithOverrides(new TestRunRequest { SurfaceScale = 9 }));
        Assert.Throws<ScenarioException>(() => TestScenario.RenderSmoke.WithOverrides(new TestRunRequest { MaxSeconds = 0 }));
        ScenarioException noRecording = Assert.Throws<ScenarioException>(
            () => TestScenario.Load("gameplay-proof").WithOverrides(new TestRunRequest { Renderer = "D3D11" }));
        Assert.Contains("renderer", noRecording.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("a", 1u << 0)]
    [InlineData("A+START", (1u << 0) | (1u << 9))]
    [InlineData("dleft,dright", (1u << 4) | (1u << 6))]
    [InlineData("leftthumb+rightthumb", (1u << 12) | (1u << 13))]
    [InlineData("lt", 1u << 30)]
    [InlineData("righttrigger", 1u << 31)]
    public void ButtonParser_UnderstandsNamesAndCombinations(string text, uint expected)
    {
        Assert.Equal(expected, XboxButtons.ParseOrZero(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a+nope")]
    [InlineData("space")]
    public void ButtonParser_RejectsUnknownNames(string text)
    {
        Assert.Equal(0u, XboxButtons.ParseOrZero(text));
    }
}
