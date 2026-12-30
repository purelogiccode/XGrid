using System.Text.Json;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the headless run report: the console form carries the numbers an
/// operator reads, and the JSON form keeps the same fields for automation.
/// </summary>
public sealed class HeadlessReportTests
{
    [Fact]
    public void ToText_RendersTheRunSummary()
    {
        HeadlessReport report = Sample();

        string text = report.ToText();

        Assert.Contains("core=D:\\core\\XGridCore.exe", text, System.StringComparison.Ordinal);
        Assert.Contains("disc=(dashboard)", text, System.StringComparison.Ordinal);
        Assert.Contains("renderer=OPENGL scale=2 filtering=nearest", text, System.StringComparison.Ordinal);
        Assert.Contains("size=1280x960", text, System.StringComparison.Ordinal);
        Assert.Contains("audio=none", text, System.StringComparison.Ordinal);
        Assert.Contains("frames=1800 seconds=30.00 firstFrame=1.50 fps=60.00 frameTime=16.67ms stop=duration exit=0", text, System.StringComparison.Ordinal);
        Assert.Contains("frameTimes p50=16.00ms p95=17.00ms p99=18.00ms onePercentLow=55fps late=2 maxLate=4.00ms", text, System.StringComparison.Ordinal);
        Assert.Contains("inputLatency samples=12 p50=0.25ms p95=0.60ms p99=0.90ms max=1.00ms", text, System.StringComparison.Ordinal);
        Assert.Contains("capture total=1.20ms readback=1.00ms encode=0.20ms", text, System.StringComparison.Ordinal);
        Assert.Contains("display=165 Hz", text, System.StringComparison.Ordinal);
        Assert.Contains("present=vrr hdr=HDR10", text, System.StringComparison.Ordinal);
        Assert.Contains("guestFrames=1799", text, System.StringComparison.Ordinal);
        Assert.Contains("screenshot=D:\\shots\\frame.png", text, System.StringComparison.Ordinal);
    }

    [Fact]
    public void ToJson_WritesCamelCaseFieldsForAutomation()
    {
        HeadlessReport report = Sample();

        using JsonDocument document = JsonDocument.Parse(report.ToJson());
        JsonElement root = document.RootElement;

        Assert.Equal("OPENGL", root.GetProperty("renderer").GetString());
        Assert.Equal(1800, root.GetProperty("frames").GetInt64());
        Assert.Equal(30.0, root.GetProperty("seconds").GetDouble(), 3);
        Assert.Equal(1.5, root.GetProperty("firstFrameSeconds").GetDouble(), 3);
        Assert.Equal(16.667, root.GetProperty("frameTimeMs").GetDouble(), 3);
        Assert.Equal("duration", root.GetProperty("stop").GetString());
        Assert.Equal(0, root.GetProperty("result").GetInt32());
        Assert.True(root.TryGetProperty("presentationFilter", out _));
        Assert.Equal(16.0, root.GetProperty("frameTimeP50Ms").GetDouble(), 3);
        Assert.Equal(17.0, root.GetProperty("frameTimeP95Ms").GetDouble(), 3);
        Assert.Equal(18.0, root.GetProperty("frameTimeP99Ms").GetDouble(), 3);
        Assert.Equal(55U, root.GetProperty("onePercentLowFps").GetUInt32());
        Assert.Equal(2U, root.GetProperty("presentLateCount").GetUInt32());
        Assert.Equal(4.0, root.GetProperty("presentLateMaxMs").GetDouble(), 3);
        Assert.Equal(12U, root.GetProperty("inputLatencySamples").GetUInt32());
        Assert.Equal(0.25, root.GetProperty("inputLatencyP50Ms").GetDouble(), 3);
        Assert.Equal(0.6, root.GetProperty("inputLatencyP95Ms").GetDouble(), 3);
        Assert.Equal(0.9, root.GetProperty("inputLatencyP99Ms").GetDouble(), 3);
        Assert.Equal(1.0, root.GetProperty("inputLatencyMaxMs").GetDouble(), 3);
        Assert.Equal(165U, root.GetProperty("displayHz").GetUInt32());
        Assert.Equal("vrr", root.GetProperty("presentationMode").GetString());
        Assert.Equal("HDR10", root.GetProperty("hdrMode").GetString());
        Assert.Equal(1.2, root.GetProperty("captureMs").GetDouble(), 3);
        Assert.Equal(1.0, root.GetProperty("readbackMs").GetDouble(), 3);
        Assert.Equal(0.2, root.GetProperty("encodeMs").GetDouble(), 3);
        Assert.Equal(1799UL, root.GetProperty("guestFrames").GetUInt64());
        Assert.Equal("D:\\shots\\frame.png", root.GetProperty("screenshot").GetString());
    }

    private static HeadlessReport Sample()
    {
        return new HeadlessReport
        {
            Core = "D:\\core\\XGridCore.exe",
            Renderer = "OPENGL",
            SurfaceScale = 2,
            Filtering = "nearest",
            PresentationFilter = "scanline",
            Width = 1280,
            Height = 960,
            Audio = "none",
            Frames = 1800,
            GuestFrames = 1799,
            Seconds = 30,
            FirstFrameSeconds = 1.5,
            Fps = 60,
            FrameTimeP50Ms = 16,
            FrameTimeP95Ms = 17,
            FrameTimeP99Ms = 18,
            OnePercentLowFps = 55,
            PresentLateCount = 2,
            PresentLateMaxMs = 4,
            InputLatencySamples = 12,
            InputLatencyP50Ms = 0.25,
            InputLatencyP95Ms = 0.6,
            InputLatencyP99Ms = 0.9,
            InputLatencyMaxMs = 1.0,
            CaptureMs = 1.2,
            ReadbackMs = 1.0,
            EncodeMs = 0.2,
            DisplayHz = 165,
            PresentationMode = "vrr",
            HdrMode = "HDR10",
            TextureUploads = 3,
            SurfaceDownloads = 4,
            SurfaceUploads = 5,
            SurfaceToTextureFallbacks = 1,
            ShaderGenerations = 2,
            Screenshot = "D:\\shots\\frame.png",
            Stop = "duration",
            ExitCode = 0,
            Result = 0,
        };
    }
}
