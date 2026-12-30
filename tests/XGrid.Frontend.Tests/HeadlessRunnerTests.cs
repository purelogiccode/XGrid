using System;
using System.IO;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the core gate before a headless session opens its sink or window.</summary>
[Collection("FrontendDataDirectory")]
public sealed class HeadlessRunnerTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-headless-runner-" + Guid.NewGuid().ToString("N"));
    private readonly string? _previousDataDirectory;

    public HeadlessRunnerTests()
    {
        _previousDataDirectory = Environment.GetEnvironmentVariable("XGRID_FRONTEND_DATA_DIR");
        Directory.CreateDirectory(_directory);
        Environment.SetEnvironmentVariable("XGRID_FRONTEND_DATA_DIR", _directory);
    }

    [Fact]
    public void Run_RejectsCore2BeforeStartingAHeadlessSession()
    {
        string coreDirectory = Path.Combine(_directory, "core2");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, []);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","renderers":["VULKAN"],"features":["playback"]}""");
        LaunchArguments options = LaunchArguments.Parse(
            ["--headless", "--seconds", "1", "--core", core]);
        Assert.False(options.HasErrors);

        int result = HeadlessRunner.Run(options);

        Assert.Equal(HeadlessRunner.ConfigurationError, result);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("XGRID_FRONTEND_DATA_DIR", _previousDataDirectory);
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
