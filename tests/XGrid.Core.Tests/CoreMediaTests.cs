using System;
using System.IO;
using XGrid.Core.Xemu;
using Xunit;

namespace XGrid.Core.Tests;

/// <summary>Pins the media probe and browse JSON returned by the core.</summary>
public sealed class CoreMediaTests : IDisposable
{
    private const string ProbeJson =
        "{\"version\":1,\"ok\":true,\"format\":\"iso\",\"streamSize\":7340032000,"
        + "\"partitionOffset\":1835008,\"leadingPartition\":true,\"titleId\":1263882244,"
        + "\"titleName\":\"Halo\",\"gameRegion\":1,\"certificateVersion\":1,"
        + "\"discNumber\":0,\"multiDisc\":false,\"allowedMedia\":2,"
        + "\"imageTimestamp\":287454020,\"imageSize\":65536}";

    private const string BrowseJson =
        "{\"version\":1,\"ok\":true,\"format\":\"iso\",\"fileSystem\":\"xdvdfs\","
        + "\"streamSize\":123456789,\"partitionOffset\":0,\"leadingPartition\":false,"
        + "\"count\":2,\"truncated\":false,\"entries\":["
        + "{\"name\":\"Media\",\"attributes\":16,\"size\":2048,\"start\":44,"
        + "\"directory\":true},"
        + "{\"name\":\"default.xbe\",\"attributes\":0,\"size\":4096,"
        + "\"start\":40,\"directory\":false}]}";

    private readonly string _root;

    /// <summary>Creates a private temporary folder for the host tests.</summary>
    public CoreMediaTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "xgrid-media-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder must not fail a test run.
        }
    }

    [Fact]
    public void MediaServiceHost_ReportsAMissingCore()
    {
        using var host = new MediaServiceHost(
            Path.Combine(_root, "missing-core.exe"),
            _root);

        Assert.False(host.TryStart(out string problem));
        Assert.Contains("not found", problem, StringComparison.OrdinalIgnoreCase);
        Assert.False(host.IsStarted);
    }

    [Fact]
    public void Probe_ParsesTheCoreIdentity()
    {
        Assert.True(
            CoreMediaInfo.TryParse(ProbeJson, out CoreMediaInfo? info, out string problem),
            problem);

        Assert.NotNull(info);
        Assert.True(info.Ok);
        Assert.Equal("iso", info.Format);
        Assert.Equal(7340032000ul, info.StreamSize);
        Assert.Equal(1835008u, info.PartitionOffset);
        Assert.True(info.LeadingPartition);
        Assert.Equal(1263882244u, info.TitleId);
        Assert.Equal("Halo", info.TitleName);
        Assert.Equal(1u, info.GameRegion);
        Assert.Equal(1u, info.CertificateVersion);
        Assert.Equal(0u, info.DiscNumber);
        Assert.False(info.MultiDisc);
        Assert.Equal(2u, info.AllowedMedia);
        Assert.Equal(287454020u, info.ImageTimestamp);
        Assert.Equal(65536u, info.ImageSize);
        Assert.Equal(string.Empty, info.Error);
    }

    [Fact]
    public void Probe_ParsesARejectedProbe()
    {
        Assert.True(
            CoreMediaInfo.TryParse(
                "{\"version\":1,\"ok\":false,\"error\":\"not a disc\"}",
                out CoreMediaInfo? info,
                out string problem),
            problem);

        Assert.NotNull(info);
        Assert.False(info.Ok);
        Assert.Equal("not a disc", info.Error);
    }

    [Fact]
    public void Probe_RejectsMalformedPayloads()
    {
        Assert.False(CoreMediaInfo.TryParse(string.Empty, out _, out string problem));
        Assert.NotEmpty(problem);
        Assert.False(CoreMediaInfo.TryParse("not json", out _, out problem));
        Assert.NotEmpty(problem);
        Assert.False(CoreMediaInfo.TryParse("{\"version\":1}", out _, out problem));
        Assert.NotEmpty(problem);
    }

    [Fact]
    public void Browse_ParsesTheDirectoryEntries()
    {
        Assert.True(
            CoreMediaListing.TryParse(BrowseJson, out CoreMediaListing? listing, out string problem),
            problem);

        Assert.NotNull(listing);
        Assert.True(listing.Ok);
        Assert.Equal("iso", listing.Format);
        Assert.Equal("xdvdfs", listing.FileSystem);
        Assert.Equal(123456789ul, listing.StreamSize);
        Assert.Equal(2u, listing.Count);
        Assert.False(listing.Truncated);
        Assert.Collection(
            listing.Entries,
            entry =>
            {
                Assert.Equal("Media", entry.Name);
                Assert.True(entry.Directory);
                Assert.Equal(44u, entry.Start);
                Assert.Equal(2048ul, entry.Size);
                Assert.Equal(16u, entry.Attributes);
            },
            entry =>
            {
                Assert.Equal("default.xbe", entry.Name);
                Assert.False(entry.Directory);
                Assert.Equal(40u, entry.Start);
                Assert.Equal(4096ul, entry.Size);
            });
    }
}
