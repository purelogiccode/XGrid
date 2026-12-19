using System;
using System.IO;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.ViewModels;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the per-title shader-cache panel's live session diagnostics.</summary>
public sealed class TitleShaderCacheViewModelTests : IDisposable
{
    private readonly string _working =
        Path.Combine(Path.GetTempPath(), "xgrid-title-cache-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Refresh_ShowsRuntimeCacheCountersOnlyWhileThisTitleRuns()
    {
        _ = Directory.CreateDirectory(_working);
        var running = new RunningState();
        ExtendedCoreStatistics stats = new()
        {
            TitleId = 0x4D530002,
            ShaderCacheHits = 7,
            ShaderCacheMisses = 2,
            ShaderCacheEvictions = 1,
            ShaderCompileMicroseconds = 4500,
            PipelineCacheHits = 3,
            PipelineCacheMisses = 1,
            PipelineCacheEvictions = 4,
            PipelineCompileMicroseconds = 20000,
        };
        var viewModel = new TitleShaderCacheViewModel(
            0x4D530002,
            null,
            new ShaderCacheMaintenance(_working),
            () => running.Value,
            _ => { },
            () => stats);

        Assert.Contains("shader 7 hit / 2 miss / 4.5 ms", viewModel.RuntimeText, StringComparison.Ordinal);
        Assert.Contains("pipeline 3 hit / 1 miss / 20.0 ms", viewModel.RuntimeText, StringComparison.Ordinal);
        Assert.Contains("evictions 1 shader, 4 pipeline", viewModel.RuntimeText, StringComparison.Ordinal);

        stats.ShaderCacheHits = 8;
        viewModel.Refresh();
        Assert.Contains("shader 8 hit", viewModel.RuntimeText, StringComparison.Ordinal);

        running.Value = false;
        viewModel.Refresh();
        Assert.Equal("Not running this title.", viewModel.RuntimeText);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_working, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder must not fail a test run.
        }
    }

    private sealed class RunningState
    {
        internal bool Value { get; set; } = true;
    }
}
