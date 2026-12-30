using System;
using System.Collections.Generic;
using System.IO;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Services.Trainers;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins Xbox console trainer parsing, file discovery and per-title option
/// persistence used by the workbench and both core launch paths.
/// </summary>
public sealed class TrainerTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-trainers-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Parser_ParsesEtmAndXbtfMetadataAndBuildChecks()
    {
        byte[] etm = TrainerTestData.BuildEtm(
            buildTimes: [0x3E123456u]);
        Assert.True(
            XboxTrainerParser.TryParse(etm, xbtf: false, out XboxTrainer? parsedEtm, out string problem),
            problem);
        Assert.NotNull(parsedEtm);
        Assert.Equal("Test Trainer", parsedEtm.Name);
        Assert.False(parsedEtm.IsXbtf);
        Assert.Equal(["Infinite Health", "Max Ammo"], parsedEtm.Labels);
        Assert.Equal(
            new uint[] { TrainerTestData.DefaultTitleId, 0x11111111u, 0 },
            parsedEtm.TitleIds);
        Assert.True(parsedEtm.SupportsTitle(TrainerTestData.DefaultTitleId));
        Assert.False(parsedEtm.SupportsTitle(0));
        Assert.False(parsedEtm.SupportsTitle(0x12345678u));
        Assert.True(parsedEtm.ChecksBuild);
        Assert.Equal(0x3E123456u, Assert.Single(parsedEtm.BuildTimes));
        Assert.True(parsedEtm.MatchesBuild(0x3E123456u));
        Assert.False(parsedEtm.MatchesBuild(0x3E999999u));
        Assert.True(parsedEtm.MatchesBuild(0));

        byte[] xbtf = TrainerTestData.BuildXbtf();
        Assert.True(
            XboxTrainerParser.TryParse(xbtf, xbtf: true, out XboxTrainer? parsedXbtf, out problem),
            problem);
        Assert.NotNull(parsedXbtf);
        Assert.Equal("Test Trainer", parsedXbtf.Name);
        Assert.True(parsedXbtf.IsXbtf);
        Assert.Equal(["Infinite Health", "Max Ammo"], parsedXbtf.Labels);
        Assert.False(parsedXbtf.ChecksBuild);
        Assert.True(parsedXbtf.MatchesBuild(0x12345678u));

        byte[] damaged = TrainerTestData.BuildEtm();
        damaged[0x0E] = 0xFF;
        damaged[0x0F] = 0xFF;
        damaged[0x10] = 0xFF;
        damaged[0x11] = 0xFF;
        Assert.False(XboxTrainerParser.TryParse(damaged, xbtf: false, out _, out string damagedProblem));
        Assert.NotEmpty(damagedProblem);

        Assert.False(XboxTrainerParser.TryParse(new byte[0x20], xbtf: false, out _, out string shortProblem));
        Assert.NotEmpty(shortProblem);

        byte[] brokenXbtf = TrainerTestData.BuildXbtf();
        brokenXbtf[4 + 6] = (byte)'x';
        Assert.False(XboxTrainerParser.TryParse(brokenXbtf, xbtf: true, out _, out _));
    }

    [Fact]
    public void Catalog_ScansTitleFolderAndPersistsOnlyArmedOptions()
    {
        uint titleId = TrainerTestData.DefaultTitleId;
        var catalog = new TrainerCatalog(_directory);
        string titleDirectory = catalog.TitleDirectory(titleId);
        string valid = TrainerTestData.WriteEtm(titleDirectory, "alpha.etm", titleId);
        _ = TrainerTestData.WriteEtm(titleDirectory, "other.etm", 0x4D539999u);
        File.WriteAllBytes(Path.Combine(titleDirectory, "broken.etm"), [1, 2, 3]);
        string xbtf = Path.Combine(titleDirectory, "beta.xbtf");
        File.WriteAllBytes(xbtf, TrainerTestData.BuildXbtf(titleId));
        File.WriteAllText(Path.Combine(titleDirectory, "notes.txt"), "ignored");

        TrainerScanResult scan = catalog.ScanTitle(titleId);
        Assert.Collection(
            scan.Files,
            file => Assert.Equal("alpha.etm", file.FileName),
            file => Assert.Equal("beta.xbtf", file.FileName));
        Assert.Equal(2, scan.Problems.Count);
        Assert.Contains(scan.Problems, item => item.Contains("other.etm", StringComparison.Ordinal));
        Assert.Contains(scan.Problems, item => item.Contains("broken.etm", StringComparison.Ordinal));
        Assert.Equal("00", scan.States["alpha.etm"]);
        Assert.Equal("00", scan.States["beta.xbtf"]);

        var states = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["alpha.etm"] = "10",
            ["beta.xbtf"] = "00",
        };
        Assert.True(catalog.SaveSelections(titleId, states, out string problem), problem);
        string selectionFile = catalog.SelectionFile(titleId);
        Assert.True(File.Exists(selectionFile));
        string json = File.ReadAllText(selectionFile);
        Assert.Contains("\"titleId\": \"4D530004\"", json, StringComparison.Ordinal);
        Assert.Contains("\"file\": \"alpha.etm\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("beta.xbtf", json, StringComparison.Ordinal);

        TrainerScanResult reloaded = catalog.ScanTitle(titleId);
        Assert.Equal("10", reloaded.States["alpha.etm"]);
        Assert.Equal("00", reloaded.States["beta.xbtf"]);

        IReadOnlyList<XemuTrainerSelection> launch =
            TrainerCatalog.LoadSelectionsForLaunch(_directory, titleId);
        XemuTrainerSelection selection = Assert.Single(launch);
        Assert.Equal(valid, selection.Path);
        Assert.Equal("10", selection.States);

        Assert.True(
            catalog.SaveSelections(
                titleId,
                new Dictionary<string, string>(StringComparer.Ordinal),
                out problem),
            problem);
        Assert.False(File.Exists(selectionFile));
        Assert.Empty(TrainerCatalog.LoadSelectionsForLaunch(_directory, titleId));

        var tooMany = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int index = 0; index < TrainerCatalog.MaxActiveFiles + 1; index++)
        {
            tooMany[string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"trainer{index}.etm")] = "1";
        }

        Assert.False(catalog.SaveSelections(titleId, tooMany, out string limitProblem));
        Assert.Contains("At most 8", limitProblem, StringComparison.Ordinal);
    }

    [Fact]
    public void Catalog_RejectsSelectionFilesForOtherTitlesAndTraversalNames()
    {
        uint titleId = TrainerTestData.DefaultTitleId;
        var catalog = new TrainerCatalog(_directory);
        string titleDirectory = catalog.TitleDirectory(titleId);
        _ = TrainerTestData.WriteEtm(titleDirectory, "alpha.etm", titleId);
        File.WriteAllText(
            catalog.SelectionFile(titleId),
            """{"titleId":"4D539999","trainers":[{"file":"alpha.etm","states":"1"}]}""");

        TrainerScanResult scan = catalog.ScanTitle(titleId);
        Assert.False(scan.States["alpha.etm"].Contains('1'));
        Assert.Contains(scan.Problems, item => item.Contains("another title", StringComparison.Ordinal));
        Assert.Empty(TrainerCatalog.LoadSelectionsForLaunch(_directory, titleId));

        File.WriteAllText(
            catalog.SelectionFile(titleId),
            """{"titleId":"4D530004","trainers":[{"file":"../alpha.etm","states":"1"}]}""");
        Assert.True(catalog.ScanTitle(titleId).Problems.Count > 0);

        var invalid = new Dictionary<string, string>(StringComparer.Ordinal) { ["../escape.etm"] = "1" };
        Assert.False(catalog.SaveSelections(titleId, invalid, out string problem));
        Assert.Contains("invalid", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Catalog_NormalizesSavedStatesToCurrentOptionCount()
    {
        Assert.Equal("000", TrainerCatalog.NormalizeStates(null, 3));
        Assert.Equal("101", TrainerCatalog.NormalizeStates("101", 3));
        Assert.Equal("100", TrainerCatalog.NormalizeStates("1", 3));
        Assert.Equal("10", TrainerCatalog.NormalizeStates("101", 2));
        Assert.Equal("001", TrainerCatalog.NormalizeStates("0x1", 3));
        Assert.Equal(string.Empty, TrainerCatalog.NormalizeStates("1", 0));
    }
}
