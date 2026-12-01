using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Services.Patches;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the per-title patch file format, matching rules and write application.
/// The parser is intentionally strict: a typo must skip that file, never write
/// arbitrary bytes into the guest.
/// </summary>
public sealed class TitlePatchTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "xgrid-title-patches-" + Guid.NewGuid().ToString("N"));

    public TitlePatchTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Load_ReadsTitleVersionAndWrites()
    {
        WritePatch(
            "halo.json",
            """
            {
              "titleId": "4D530002",
              "version": "1.2.3.4",
              "name": "Halo test",
              "writes": [
                { "address": "0x00100000", "bytes": "90 90 90" },
                { "address": "0x00200000", "bytes": "EB,FE" }
              ]
            }
            """);

        TitlePatchLoadResult result = TitlePatchStore.Load(_directory);

        Assert.Empty(result.Errors);
        TitlePatch patch = Assert.Single(result.Patches);
        Assert.Equal(0x4D530002u, patch.TitleId);
        Assert.Equal(0x01020304u, patch.Version);
        Assert.Equal("Halo test", patch.Name);
        Assert.Equal(2, patch.Writes.Count);
        Assert.Equal(0x00100000u, patch.Writes[0].Address);
        Assert.Equal(new byte[] { 0x90, 0x90, 0x90 }, patch.Writes[0].Bytes);
        Assert.Equal(0x00200000u, patch.Writes[1].Address);
        Assert.Equal(new byte[] { 0xEB, 0xFE }, patch.Writes[1].Bytes);
    }

    [Fact]
    public void Load_AcceptsTheTitleKeyPrefixAndWildcardVersion()
    {
        WritePatch(
            "wildcard.json",
            """
            {
              "titleId": "title:4D530002",
              "version": "any",
              "writes": [
                { "address": "0x00100000", "bytes": "01" }
              ]
            }
            """);

        TitlePatchLoadResult result = TitlePatchStore.Load(_directory);

        TitlePatch patch = Assert.Single(result.Patches);
        Assert.Null(patch.Version);
        Assert.Equal("wildcard", patch.Name);
        Assert.True(patch.Matches(0x4D530002u, 0));
        Assert.True(patch.Matches(0x4D530002u, 0xDEADBEEF));
        Assert.False(patch.Matches(0x4D530003u, 0));
    }

    [Fact]
    public void Load_SkipsInvalidFilesAndKeepsValidOnes()
    {
        WritePatch(
            "good.json",
            """
            {
              "titleId": "4D530002",
              "writes": [{ "address": "0x1000", "bytes": "01" }]
            }
            """);
        WritePatch(
            "bad-title.json",
            """
            {
              "titleId": "not-hex",
              "writes": [{ "address": "0x1000", "bytes": "01" }]
            }
            """);
        WritePatch(
            "bad-bytes.json",
            """
            {
              "titleId": "4D530002",
              "writes": [{ "address": "0x1000", "bytes": "123" }]
            }
            """);
        WritePatch(
            "bad-version.json",
            """
            {
              "titleId": "4D530002",
              "version": "1.2.3.4.5",
              "writes": [{ "address": "0x1000", "bytes": "01" }]
            }
            """);

        TitlePatchLoadResult result = TitlePatchStore.Load(_directory);

        TitlePatch patch = Assert.Single(result.Patches);
        Assert.Equal("good", patch.Name);
        Assert.Equal(3, result.Errors.Count);
    }

    [Fact]
    public void Apply_WritesEveryEntryInOrder()
    {
        WritePatch(
            "apply.json",
            """
            {
              "titleId": "4D530002",
              "writes": [
                { "address": "0x00100000", "bytes": "01 02" },
                { "address": "0x00100010", "bytes": "03" }
              ]
            }
            """);
        TitlePatch patch = Assert.Single(TitlePatchStore.Load(_directory).Patches);
        var memory = new RecordingMemory();

        Assert.True(patch.Apply(memory, out string problem));
        Assert.Empty(problem);
        Assert.Equal(2, memory.Writes.Count);
        Assert.Equal(0x00100000u, memory.Writes[0].Address);
        Assert.Equal(new byte[] { 0x01, 0x02 }, memory.Writes[0].Bytes);
        Assert.Equal(0x00100010u, memory.Writes[1].Address);
        Assert.Equal(new byte[] { 0x03 }, memory.Writes[1].Bytes);
    }

    [Fact]
    public void Apply_StopsWhenTheCoreRejectsAWrite()
    {
        WritePatch(
            "reject.json",
            """
            {
              "titleId": "4D530002",
              "writes": [
                { "address": "0x00100000", "bytes": "01" },
                { "address": "0x00200000", "bytes": "02" }
              ]
            }
            """);
        TitlePatch patch = Assert.Single(TitlePatchStore.Load(_directory).Patches);
        var memory = new RecordingMemory { RejectAddress = 0x00200000 };

        Assert.False(patch.Apply(memory, out string problem));
        Assert.Contains("0x00200000", problem, StringComparison.Ordinal);
        Assert.Single(memory.Writes);
    }

    [Fact]
    public void Load_MissingFolderIsEmpty()
    {
        TitlePatchLoadResult result = TitlePatchStore.Load(Path.Combine(_directory, "missing"));

        Assert.Empty(result.Patches);
        Assert.Empty(result.Errors);
    }

    private void WritePatch(string name, string json)
    {
        File.WriteAllText(Path.Combine(_directory, name), json, new UTF8Encoding(false));
    }

    private sealed class RecordingMemory : ICoreMemory
    {
        public uint RamSize => 64u * 1024 * 1024;

        public uint RejectAddress { get; init; } = uint.MaxValue;

        public List<(uint Address, byte[] Bytes)> Writes { get; } = [];

        public bool TryRead(uint address, byte[] destination, out string problem)
        {
            throw new NotSupportedException();
        }

        public bool TryWrite(uint address, ReadOnlySpan<byte> data, out string problem)
        {
            if (address == RejectAddress)
            {
                problem = "the test memory rejects this address";
                return false;
            }

            Writes.Add((address, data.ToArray()));
            problem = string.Empty;
            return true;
        }

        public bool TryHash(uint address, uint size, out uint hash, out string problem)
        {
            throw new NotSupportedException();
        }
    }
}
