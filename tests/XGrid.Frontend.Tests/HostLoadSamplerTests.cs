using System;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the Activity header's host-load formatting.</summary>
public sealed class HostLoadSamplerTests
{
    [Fact]
    public void Describe_IncludesHostProcessThreadsAndMemory()
    {
        var sample = new HostLoadSample(42.4, 12.6, 96, 512L * 1024 * 1024);

        string text = sample.Describe();

        Assert.Contains("Host 42% CPU", text, StringComparison.Ordinal);
        Assert.Contains("XGrid 13%", text, StringComparison.Ordinal);
        Assert.Contains("96 threads", text, StringComparison.Ordinal);
        Assert.Contains("512 MB", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Describe_WithoutSystemCpu_KeepsTheProcessLine()
    {
        var sample = new HostLoadSample(null, 7.2, 0, 64L * 1024 * 1024);

        string text = sample.Describe();

        Assert.Contains("XGrid 7%", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Host", text, StringComparison.Ordinal);
        Assert.DoesNotContain("threads", text, StringComparison.Ordinal);
        Assert.Contains("64 MB", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Sample_ReturnsNullForTheBaselineAndThenAValue()
    {
        using var sampler = new HostLoadSampler();

        Assert.Null(sampler.Sample());

        System.Threading.Thread.Sleep(120);
        HostLoadSample? sample = sampler.Sample();

        Assert.NotNull(sample);
        Assert.InRange(sample.Value.ProcessCpuPercent, 0, 100);
        Assert.True(sample.Value.WorkingSetBytes > 0);
    }
}
