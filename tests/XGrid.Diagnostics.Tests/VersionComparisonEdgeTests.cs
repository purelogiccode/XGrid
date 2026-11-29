using System;
using Xunit;

namespace XGrid.Diagnostics.Tests;

/// <summary>Pins tag parsing and comparison edge cases used by the update check.</summary>
public sealed class VersionComparisonEdgeTests
{
    [Theory]
    [InlineData("1", "1.0.0.0")]
    [InlineData("v1.2", "1.2.0.0")]
    [InlineData(" V1.2.3 ", "1.2.3.0")]
    [InlineData("1.2.3.4", "1.2.3.4")]
    [InlineData("1.2.3-beta.1", "1.2.3.0")]
    [InlineData("1.2.3+build.5", "1.2.3.0")]
    [InlineData("1.2.3-beta+build", "1.2.3.0")]
    public void TryParse_AcceptsCommonTags(string text, string expected)
    {
        Assert.True(VersionComparison.TryParse(text, out Version? version));
        Assert.Equal(new Version(expected), version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("v")]
    [InlineData("1.2.3.4.5")]
    [InlineData("-1.2.3")]
    [InlineData("1..3")]
    [InlineData("1.2.3.4x")]
    [InlineData("99999999999999999999.1")]
    public void TryParse_RejectsMalformedTags(string? text)
    {
        Assert.False(VersionComparison.TryParse(text, out Version? version));
        Assert.Null(version);
    }

    [Theory]
    [InlineData("1.2.4", "1.2.3", true)]
    [InlineData("v2.0.0", "1.9.9", true)]
    [InlineData("1.2.3", "1.2.3", false)]
    [InlineData("1.2.2", "1.2.3", false)]
    [InlineData("2.0", "2.0.0.0", false)]
    [InlineData("1.2.3", null, false)]
    [InlineData(null, "1.2.3", false)]
    public void IsNewer_ComparesOnlyValidVersions(string? candidate, string? current, bool expected)
    {
        Assert.Equal(expected, VersionComparison.IsNewer(candidate, current));
    }
}
