using System;
using Xunit;

namespace XGrid.Diagnostics.Tests;

/// <summary>Pins the required report sections and their hard limits.</summary>
public sealed class BugReportTextEdgeTests
{
    [Fact]
    public void CreateRequest_WhitespaceErrorUsesAPlaceholder()
    {
        var options = new DiagnosticsOptions { Version = "1.0.0" };

        BugReportRequest request = BugReportText.CreateRequest("   ", null, options);

        Assert.Contains("Error message: (no message)", request.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateRequest_UsesTheProvidedSnapshot()
    {
        var options = new DiagnosticsOptions { Version = "1.0.0" };
        var snapshot = new EnvironmentSnapshot
        {
            ApplicationName = "XGrid.Custom",
            ApplicationVersion = "9.9.9",
            PlatformVersion = "Windows 11",
            BaseDirectory = "/custom/",
        };

        BugReportRequest request = BugReportText.CreateRequest("warning", null, options, snapshot);

        Assert.Contains("Application Name: XGrid.Custom", request.Message, StringComparison.Ordinal);
        Assert.Contains("Application Version: 9.9.9", request.Message, StringComparison.Ordinal);
        Assert.Contains("Windows, Linux or MacOsX Version: Windows 11", request.Message, StringComparison.Ordinal);
        Assert.Contains("Base Directory: /custom/", request.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateRequest_IncludesExceptionSourceAndType()
    {
        var exception = new InvalidOperationException("wheel");
        var options = new DiagnosticsOptions { Version = "1.0.0" };

        BugReportRequest request = BugReportText.CreateRequest("failed", exception, options);

        Assert.Contains("Type: System.InvalidOperationException", request.Message, StringComparison.Ordinal);
        Assert.Contains("Message: wheel", request.Message, StringComparison.Ordinal);
        Assert.Contains("Source:", request.Message, StringComparison.Ordinal);
        Assert.Contains("StackTrace:", request.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateRequest_TruncatesTheSeparateStackTraceField()
    {
        var exception = new InvalidOperationException(new string('x', BugReportText.MaxStackTraceLength * 2));
        var options = new DiagnosticsOptions { Version = "1.0.0" };

        BugReportRequest request = BugReportText.CreateRequest("failed", exception, options);

        Assert.NotNull(request.StackTrace);
        Assert.InRange(request.StackTrace.Length, 1, BugReportText.MaxStackTraceLength);
        Assert.EndsWith("...", request.StackTrace, StringComparison.Ordinal);
    }

    [Fact]
    public void ServiceLimits_MatchThePublishedContract()
    {
        Assert.Equal(4000, BugReportText.MaxMessageLength);
        Assert.Equal(8000, BugReportText.MaxStackTraceLength);
    }

    [Fact]
    public void CreateRequest_RejectsMissingOptions()
    {
        Assert.Throws<ArgumentNullException>(() => BugReportText.CreateRequest("message", null, null!));
    }
}
