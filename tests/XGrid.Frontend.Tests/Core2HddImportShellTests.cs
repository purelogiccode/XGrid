using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using XGrid.Core.Xemu;
using XGrid.Diagnostics;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.ViewModels;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the Core2 folder-backed Hard drive page: its import actions are enabled
/// for an xbased manifest and write into the shell's <c>xemu/hdd</c> folder.
/// </summary>
[Collection("FrontendDataDirectory")]
public sealed class Core2HddImportShellTests : IDisposable
{
    private readonly AvaloniaHeadlessFixture _headless;
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-core2-hdd-import-" + Guid.NewGuid().ToString("N"));
    private readonly string? _previousDataDirectory;

    public Core2HddImportShellTests(AvaloniaHeadlessFixture headless)
    {
        _headless = headless;
        AppDiagnostics.Initialize(new DiagnosticsOptions
        {
            LogDirectory = Path.Combine(Path.GetTempPath(), "xgrid-frontend-tests-logs"),
            BugReportsEnabled = false,
            StatisticsEnabled = false,
            UpdateChecksEnabled = false,
        });
        _previousDataDirectory = Environment.GetEnvironmentVariable("XGRID_FRONTEND_DATA_DIR");
        Directory.CreateDirectory(_directory);
        string coreDirectory = Path.Combine(_directory, "cores");
        Directory.CreateDirectory(coreDirectory);
        string core = Path.Combine(coreDirectory, "XGridCore2.exe");
        File.WriteAllBytes(core, [0]);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input"]}""");
        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        saved.XemuCorePath = core;
        saved.LibraryHoverPreviews = false;
        store.Save(saved);
        Environment.SetEnvironmentVariable("XGRID_FRONTEND_DATA_DIR", _directory);
    }

    [Fact]
    public void Core2HddPage_ImportsSavesAndDownloadsIntoTheFolderBackedDisk()
    {
        string sourceSaves = Path.Combine(_directory, "source-saves", "UDATA", "4d530053", "0001");
        Directory.CreateDirectory(sourceSaves);
        File.WriteAllBytes(Path.Combine(sourceSaves, "save.dat"), [1, 2, 3, 4]);
        string sourceDownloads = Path.Combine(_directory, "source-downloads", "4d530053", "$u");
        Directory.CreateDirectory(sourceDownloads);
        File.WriteAllBytes(Path.Combine(sourceDownloads, "update.bin"), [5, 6, 7, 8]);
        byte[] contentMeta = new byte[0x40];
        contentMeta[0x18] = 0x40;
        contentMeta[0x24] = 0x53;
        contentMeta[0x25] = 0x00;
        contentMeta[0x26] = 0x53;
        contentMeta[0x27] = 0x4D;
        File.WriteAllBytes(Path.Combine(sourceDownloads, "ContentMeta.xbx"), contentMeta);

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            HddManagerViewModel hdd = shell.Hdd;
            hdd.OnNavigatedTo();

            Assert.True(hdd.IsSecondaryCoreFolder);
            Assert.False(hdd.IsImageMode);
            Assert.Equal(Path.Combine(_directory, "xemu", "hdd"), hdd.Core2FolderPath);
            Assert.True(hdd.CanImport);
            Assert.True(hdd.ImportXemuSavesCommand.CanExecute(null));
            Assert.True(hdd.ImportSavesFolderCommand.CanExecute(null));
            Assert.True(hdd.ImportContentFolderCommand.CanExecute(null));
            Assert.Contains("eeprom.mac", hdd.Core2FolderSummary, StringComparison.Ordinal);

            Task<bool> saveImport = hdd.ImportSavesFolderFromPathAsync(Path.Combine(_directory, "source-saves"));
            WaitForTask(saveImport);
            Assert.True(saveImport.GetAwaiter().GetResult());
            Assert.Equal(
                [1, 2, 3, 4],
                File.ReadAllBytes(Path.Combine(
                    hdd.Core2FolderPath,
                    "Partition1",
                    "UDATA",
                    "4d530053",
                    "0001",
                    "save.dat")));
            Assert.True(File.Exists(Path.Combine(hdd.Core2FolderPath, "eeprom.mac")));

            Task<bool> downloadImport = hdd.ImportContentFolderFromPathAsync(
                Path.Combine(_directory, "source-downloads"));
            WaitForTask(downloadImport);
            Assert.True(downloadImport.GetAwaiter().GetResult());
            Assert.Equal(
                [5, 6, 7, 8],
                File.ReadAllBytes(Path.Combine(
                    hdd.Core2FolderPath,
                    "Partition1",
                    "TDATA",
                    "4d530053",
                    "$u",
                    "update.bin")));
            Assert.True(File.Exists(Path.Combine(
                hdd.Core2FolderPath,
                "Partition1",
                "TDATA",
                "4d530053",
                "$u",
                "ContentMeta.xbx")));
            return true;
        });
    }

    private static void WaitForTask(Task task)
    {
        long deadline = Environment.TickCount64 + 15_000;
        while (!task.IsCompleted && Environment.TickCount64 < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }

        Assert.True(task.IsCompleted, "The Core2 hard-disk import did not finish.");
        Dispatcher.UIThread.RunJobs();
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("XGRID_FRONTEND_DATA_DIR", _previousDataDirectory);
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A failed test must not fail cleanup.
        }
    }
}
