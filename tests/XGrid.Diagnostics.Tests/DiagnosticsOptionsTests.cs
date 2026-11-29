using System;
using System.Collections.Generic;
using Xunit;

namespace XGrid.Diagnostics.Tests;

/// <summary>Groups tests that change process-wide XGRID_* environment variables.</summary>
[CollectionDefinition("DiagnosticsEnvironment", DisableParallelization = true)]
public sealed class DiagnosticsEnvironmentGroup
{
}

/// <summary>Pins the product defaults and every environment override.</summary>
[Collection("DiagnosticsEnvironment")]
public sealed class DiagnosticsOptionsTests
{
    private static readonly string[] Names =
    [
        "XGRID_DISABLE_BUG_REPORTS",
        "XGRID_DISABLE_STATISTICS",
        "XGRID_DISABLE_UPDATE_CHECK",
        "XGRID_BUGREPORT_API_KEY",
        "XGRID_STATS_API_KEY",
        "XGRID_GITHUB_TOKEN",
        "XGRID_LOG_DIRECTORY",
    ];

    [Fact]
    public void CreateDefault_UsesTheProductIdentity()
    {
        using var scope = new EnvironmentScope();

        DiagnosticsOptions options = DiagnosticsOptions.CreateDefault("1.2.3");

        Assert.Equal("1.2.3", options.Version);
        Assert.Equal("XGrid", options.ApplicationName);
        Assert.Equal("xgrid", options.ApplicationId);
        Assert.True(options.BugReportsEnabled);
        Assert.True(options.StatisticsEnabled);
        Assert.True(options.UpdateChecksEnabled);
        Assert.Equal(DiagnosticsOptions.DefaultBugReportApiKey, options.BugReportApiKey);
        Assert.Equal(DiagnosticsOptions.DefaultStatisticsApiKey, options.StatisticsApiKey);
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData("", false)]
    public void CreateDefault_DisablesEachService(string value, bool disabled)
    {
        using var scope = new EnvironmentScope(
            ("XGRID_DISABLE_BUG_REPORTS", value),
            ("XGRID_DISABLE_STATISTICS", value),
            ("XGRID_DISABLE_UPDATE_CHECK", value));

        DiagnosticsOptions options = DiagnosticsOptions.CreateDefault("1.0.0");

        Assert.Equal(!disabled, options.BugReportsEnabled);
        Assert.Equal(!disabled, options.StatisticsEnabled);
        Assert.Equal(!disabled, options.UpdateChecksEnabled);
    }

    [Fact]
    public void CreateDefault_UsesTrimmedCustomKeysAndPaths()
    {
        using var scope = new EnvironmentScope(
            ("XGRID_BUGREPORT_API_KEY", "  bug-key  "),
            ("XGRID_STATS_API_KEY", "  stats-key  "),
            ("XGRID_GITHUB_TOKEN", "  token  "),
            ("XGRID_LOG_DIRECTORY", "  C:\\logs  "));

        DiagnosticsOptions options = DiagnosticsOptions.CreateDefault("1.0.0");

        Assert.Equal("bug-key", options.BugReportApiKey);
        Assert.Equal("stats-key", options.StatisticsApiKey);
        Assert.Equal("token", options.GitHubToken);
        Assert.Equal("C:\\logs", options.LogDirectory);
    }

    [Fact]
    public void CreateDefault_BlankOverridesFallBack()
    {
        using var scope = new EnvironmentScope(
            ("XGRID_BUGREPORT_API_KEY", "   "),
            ("XGRID_STATS_API_KEY", "   "),
            ("XGRID_GITHUB_TOKEN", "   "),
            ("XGRID_LOG_DIRECTORY", "   "));

        DiagnosticsOptions options = DiagnosticsOptions.CreateDefault("1.0.0");

        Assert.Equal(DiagnosticsOptions.DefaultBugReportApiKey, options.BugReportApiKey);
        Assert.Equal(DiagnosticsOptions.DefaultStatisticsApiKey, options.StatisticsApiKey);
        Assert.Null(options.GitHubToken);
        Assert.Null(options.LogDirectory);
    }

    [Fact]
    public void CreateDefault_RejectsABlankVersion()
    {
        Assert.Throws<ArgumentException>(() => DiagnosticsOptions.CreateDefault(" "));
    }

    [Fact]
    public void Urls_FollowTheRepositoryAndProduct()
    {
        var options = new DiagnosticsOptions
        {
            RepositoryOwner = "owner",
            RepositoryName = "repo",
        };

        Assert.Equal("https://github.com/owner/repo", options.RepositoryUrl.AbsoluteUri);
        Assert.Equal(
            "https://api.github.com/repos/owner/repo/releases/latest",
            options.UpdateApiUrl.AbsoluteUri);
        Assert.Equal(
            "https://api.github.com/repos/owner/repo/tags",
            options.TagsApiUrl.AbsoluteUri);
        Assert.Equal(
            "https://www.purelogiccode.com/bugreport/api/send-bug-report",
            options.BugReportEndpoint.AbsoluteUri);
        Assert.Equal(
            "https://www.purelogiccode.com/ApplicationStats/stats",
            options.StatisticsEndpoint.AbsoluteUri);
    }

    private sealed class EnvironmentScope : IDisposable
    {
        private readonly Dictionary<string, string?> _previous = new(StringComparer.Ordinal);

        public EnvironmentScope(params (string Name, string? Value)[] values)
        {
            foreach (string name in Names)
            {
                _previous[name] = Environment.GetEnvironmentVariable(name);
                Environment.SetEnvironmentVariable(name, null);
            }

            foreach ((string name, string? value) in values)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }

        public void Dispose()
        {
            foreach (KeyValuePair<string, string?> pair in _previous)
            {
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            }
        }
    }
}
