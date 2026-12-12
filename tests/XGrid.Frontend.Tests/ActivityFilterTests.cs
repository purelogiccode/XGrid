using System;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the Activity page's severity and category matching rule.</summary>
public sealed class ActivityFilterTests
{
    private static readonly LogEntry Info = new(
        DateTimeOffset.Now,
        LogLevel.Info,
        "core started",
        LogCategory.Core);

    private static readonly LogEntry Warning = new(
        DateTimeOffset.Now,
        LogLevel.Warning,
        "display fallback",
        LogCategory.Display);

    [Fact]
    public void NoFilter_MatchesEveryEntry()
    {
        Assert.True(ActivityFilter.Matches(Info, null, null));
        Assert.True(ActivityFilter.Matches(Warning, null, null));
    }

    [Fact]
    public void LevelFilter_KeepsOnlyThatSeverity()
    {
        Assert.True(ActivityFilter.Matches(Warning, LogLevel.Warning, null));
        Assert.False(ActivityFilter.Matches(Info, LogLevel.Warning, null));
    }

    [Fact]
    public void CategoryFilter_KeepsOnlyThatSource()
    {
        Assert.True(ActivityFilter.Matches(Info, null, LogCategory.Core));
        Assert.False(ActivityFilter.Matches(Warning, null, LogCategory.Core));
    }

    [Fact]
    public void BothFilters_MustMatch()
    {
        Assert.True(ActivityFilter.Matches(Warning, LogLevel.Warning, LogCategory.Display));
        Assert.False(ActivityFilter.Matches(Warning, LogLevel.Error, LogCategory.Display));
        Assert.False(ActivityFilter.Matches(Warning, LogLevel.Warning, LogCategory.Core));
    }

    [Fact]
    public void EntryCarriesItsCategoryLabel()
    {
        Assert.Equal("Core", Info.CategoryText);
        Assert.Equal("Display", Warning.CategoryText);
        Assert.Equal(LogCategory.Core, Info.Category);
    }
}
