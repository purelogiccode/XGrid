using System;
using System.IO;
using System.Linq;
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
