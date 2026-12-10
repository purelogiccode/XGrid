using System;
using System.Text.Json;
using XGrid.Core.Xemu;
using Xunit;

namespace XGrid.Core.Tests;

/// <summary>Pins the core diagnostics payload used by bug reports.</summary>
public sealed class CoreDiagnosticsTests
{
    [Fact]
    public void Parse_ReadsIdentityGraphicsEventsAndCrashReport()
    {
        const string json = """
            {
              "version": 1,
              "coreVersion": "0.8.139",
              "coreCommit": "aa54c34c",
              "coreDate": "2026-10-01",
              "os": "Windows 11",
              "cpu": "Test CPU",
              "renderer": "VULKAN",
              "graphics": {
                "backend": "vulkan",
                "vendor": "0x10de",
                "device": "Test GPU",
                "version": "1.2.3"
              },
              "crashReport": "C:/data/xemu/dumps/xgrid-crash.json",
              "events": [
                { "level": 2, "code": 8, "subsystem": "core", "message": "boom" }
              ]
            }
            """;

        CoreDiagnostics diagnostics = CoreDiagnostics.Parse(json);

        Assert.Equal("0.8.139", diagnostics.CoreVersion);
        Assert.Equal("aa54c34c", diagnostics.CoreCommit);
        Assert.Equal("Windows 11", diagnostics.Os);
        Assert.Equal("Test CPU", diagnostics.Cpu);
        Assert.Equal("VULKAN", diagnostics.Renderer);
        Assert.Equal("vulkan", diagnostics.GraphicsBackend);
        Assert.Equal("0x10de", diagnostics.GraphicsVendor);
        Assert.Equal("Test GPU", diagnostics.GraphicsDevice);
        Assert.Equal("1.2.3", diagnostics.GraphicsVersion);
        Assert.Equal("C:/data/xemu/dumps/xgrid-crash.json", diagnostics.CrashReport);
        CoreDiagnosticsEvent entry = Assert.Single(diagnostics.Events);
        Assert.Equal(2u, entry.Level);
        Assert.Equal(8u, entry.Code);
        Assert.Equal("boom", entry.Message);
    }

    [Fact]
    public void Parse_ToleratesMissingOptionalFields()
    {
        CoreDiagnostics diagnostics = CoreDiagnostics.Parse(
            """{"coreVersion":"0.8.139","coreCommit":"abc","coreDate":"date"}""");

        Assert.Equal(string.Empty, diagnostics.Os);
        Assert.Equal(string.Empty, diagnostics.GraphicsDevice);
        Assert.Equal(string.Empty, diagnostics.CrashReport);
        Assert.Empty(diagnostics.Events);
    }

    [Fact]
    public void Parse_RejectsAPayloadWithoutBuildIdentity()
    {
        Assert.Throws<JsonException>(() => CoreDiagnostics.Parse("""{"os":"Windows"}"""));
        Assert.Throws<JsonException>(() => CoreDiagnostics.Parse("[]"));
    }

    [Fact]
    public void ToReportText_IncludesEveryUsefulLine()
    {
        CoreDiagnostics diagnostics = CoreDiagnostics.Parse(
            """
            {
              "coreVersion": "0.8.139",
              "coreCommit": "abc",
              "coreDate": "date",
              "os": "Windows",
              "cpu": "CPU",
              "renderer": "OPENGL",
              "graphics": { "backend": "opengl", "device": "GPU", "vendor": "vendor", "version": "4.6" },
              "crashReport": "dump.json",
              "events": [{ "level": 1, "code": 0, "subsystem": "renderer", "message": "warning" }]
            }
            """);

        string text = diagnostics.ToReportText();

        Assert.Contains("Core version: 0.8.139", text, StringComparison.Ordinal);
        Assert.Contains("Core commit: abc", text, StringComparison.Ordinal);
        Assert.Contains("Renderer: OPENGL", text, StringComparison.Ordinal);
        Assert.Contains("Graphics: opengl GPU vendor vendor driver 4.6", text, StringComparison.Ordinal);
        Assert.Contains("Crash report: dump.json", text, StringComparison.Ordinal);
        Assert.Contains("[1] renderer: warning", text, StringComparison.Ordinal);
    }
}
