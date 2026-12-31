using System;
using System.IO;
using System.Threading;
using Avalonia.Threading;
using XGrid.Core.Xemu;
using XGrid.Diagnostics;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.ViewModels;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the shell's fallback for cores without live disc control: Next disc
/// stops the running Core2 process and starts it again with the next playlist
/// image instead of leaving the playlist stuck on disc one.
/// </summary>
[Collection("FrontendDataDirectory")]
public sealed class Core2PlaylistShellTests : IDisposable
{
    private readonly AvaloniaHeadlessFixture _headless;
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-core2-playlist-" + Guid.NewGuid().ToString("N"));
    private readonly string? _previousDataDirectory;

    public Core2PlaylistShellTests(AvaloniaHeadlessFixture headless)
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
        CopyFakeCore(coreDirectory);
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input"]}""");

        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        saved.XemuCorePath = Path.Combine(
            coreDirectory,
            OperatingSystem.IsWindows() ? "XGrid.FakeCore.exe" : "XGrid.FakeCore");
        saved.LibraryHoverPreviews = false;
        saved.ResumeStateOnStart = true;
        saved.SaveStateOnExit = true;
        store.Save(saved);
        Environment.SetEnvironmentVariable("XGRID_FRONTEND_DATA_DIR", _directory);
    }

    [Fact]
    public void NextDisc_RestartsWithTheNextPlaylistImage_WithoutLiveDiscControl()
    {
        string discOne = Path.Combine(_directory, "trilogy (Disc 1).iso");
        string discTwo = Path.Combine(_directory, "trilogy (Disc 2).iso");
        File.WriteAllBytes(discOne, [1, 2, 3]);
        File.WriteAllBytes(discTwo, [4, 5, 6]);
        string playlistPath = Path.Combine(_directory, "trilogy.m3u");
        File.WriteAllLines(
            playlistPath,
            ["trilogy (Disc 1).iso", "trilogy (Disc 2).iso"]);
        GameEntry playlist = Assert.IsType<GameEntry>(GameEntry.FromFile(
            playlistPath,
            resolveTitleId: false));
        Assert.Equal(2, playlist.DiscCount);

        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                shell.StartGameCommand.Execute(playlist);
                WaitForDisc(
                    portPath,
                    logPath,
                    discOne,
                    "The fake Core2 did not accept the first playlist disc.");

                Assert.True(shell.IsRunning);
                Assert.True(shell.History.HasActiveSession);
                Assert.Equal("Disc 1 of 2", shell.PlaylistDiscText);
                Assert.True(shell.IsPlaylistRunning);
                Assert.False(shell.HasDiscChange);
                Assert.True(shell.CanAdvanceDisc);
                Assert.Equal(
                    "Restart the core with the next disc from the running playlist",
                    shell.NextDiscHint);

                shell.NextDiscCommand.Execute(null);
                WaitForDisc(
                    portPath,
                    logPath,
                    discTwo,
                    "The shell did not restart Core2 with the second playlist disc.");

                Assert.True(shell.IsRunning);
                Assert.Equal("Disc 2 of 2", shell.PlaylistDiscText);
                Assert.False(shell.HasDiscChange);
                Assert.False(shell.CanAdvanceDisc);
                string log = ReadTextOrDefault(logPath);
                Assert.Contains("fake-core-args:", log, StringComparison.Ordinal);
                Assert.Contains(discTwo, log, StringComparison.Ordinal);
                Assert.DoesNotContain(discOne, log, StringComparison.Ordinal);
                Assert.Equal("Running", shell.StatusText);
                Assert.Contains("Disc 2 of 2", shell.StatusDetail, StringComparison.Ordinal);
                Assert.True(shell.History.HasActiveSession);

                shell.StopSessionCommand.Execute(null);
                WaitForStop(shell, "The fake Core2 did not stop.");
                Assert.False(shell.History.HasActiveSession);
                Assert.Single(shell.History.Sessions);
                return true;
            }
            finally
            {
                shell.Dispose();
            }
        });
    }

    [Fact]
    public void NextDisc_InsertsLiveDiscChange_WhenTheManifestListsDiscSwap()
    {
        File.WriteAllText(
            Path.Combine(_directory, "cores", CoreCapabilities.FileName),
            """{"core":"xbased","version":"1.4.10","build":"abc123","renderers":["VULKAN"],"audioDrivers":["sdl"],"features":["playback","present","input","disc-swap"]}""");
        string discOne = Path.Combine(_directory, "trilogy (Disc 1).iso");
        string discTwo = Path.Combine(_directory, "trilogy (Disc 2).iso");
        File.WriteAllBytes(discOne, [1, 2, 3]);
        File.WriteAllBytes(discTwo, [4, 5, 6]);
        string playlistPath = Path.Combine(_directory, "trilogy.m3u");
        File.WriteAllLines(
            playlistPath,
            ["trilogy (Disc 1).iso", "trilogy (Disc 2).iso"]);
        GameEntry playlist = Assert.IsType<GameEntry>(GameEntry.FromFile(
            playlistPath,
            resolveTitleId: false));

        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                shell.StartGameCommand.Execute(playlist);
                WaitForDisc(
                    portPath,
                    logPath,
                    discOne,
                    "The fake Core2 did not accept the first playlist disc.");

                Assert.True(shell.IsRunning);
                Assert.True(shell.HasDiscChange);
                Assert.Equal("Insert the next disc from the running playlist", shell.NextDiscHint);
                Assert.True(shell.CanAdvanceDisc);

                shell.NextDiscCommand.Execute(null);
                WaitForLog(
                    portPath,
                    logPath,
                    "fake-core-disc-load: " + discTwo,
                    "The shell did not insert the second playlist disc live.");

                Assert.True(shell.IsRunning);
                Assert.Equal("Disc 2 of 2", shell.PlaylistDiscText);
                Assert.Contains("Disc 2 of 2", shell.StatusDetail, StringComparison.Ordinal);
                Assert.False(shell.CanAdvanceDisc);
                string log = ReadTextOrDefault(logPath);
                Assert.Equal(1, CountOccurrences(log, "fake-core-args:"));
                Assert.Contains("fake-core-disc-load: " + discTwo, log, StringComparison.Ordinal);
                Assert.DoesNotContain("fake-core-disc-load: " + discOne, log, StringComparison.Ordinal);
                Assert.True(shell.History.HasActiveSession);

                shell.StopSessionCommand.Execute(null);
                WaitForStop(shell, "The fake Core2 did not stop.");
                return true;
            }
            finally
            {
                shell.Dispose();
            }
        });
    }

    [Fact]
    public void AutomaticNextDiscPrompt_FollowsTheCoreDiscRequest()
    {
        string discOne = Path.Combine(_directory, "trilogy (Disc 1).iso");
        string discTwo = Path.Combine(_directory, "trilogy (Disc 2).iso");
        File.WriteAllBytes(discOne, [1, 2, 3]);
        File.WriteAllBytes(discTwo, [4, 5, 6]);
        string playlistPath = Path.Combine(_directory, "trilogy.m3u");
        File.WriteAllLines(
            playlistPath,
            ["trilogy (Disc 1).iso", "trilogy (Disc 2).iso"]);
        GameEntry playlist = Assert.IsType<GameEntry>(GameEntry.FromFile(
            playlistPath,
            resolveTitleId: false));

        string? previousEvent = Environment.GetEnvironmentVariable("XGRID_FAKE_EVENT_CODE");
        Environment.SetEnvironmentVariable("XGRID_FAKE_EVENT_CODE", "18");
        try
        {
            _headless.Run(() =>
            {
                var shell = new MainWindowViewModel();
                try
                {
                    string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                    string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                    shell.StartGameCommand.Execute(playlist);
                    WaitForDisc(
                        portPath,
                        logPath,
                        discOne,
                        "The fake Core2 did not accept the first playlist disc.");

                    WaitForPrompt(
                        shell,
                        "trilogy (Disc 2).iso",
                        "The shell did not show the next-disc prompt after the core disc request.");
                    Assert.Contains("Next disc", shell.ToastMessage, StringComparison.Ordinal);
                    Assert.True(shell.CanAdvanceDisc);
                    Assert.Equal("Disc 1 of 2", shell.PlaylistDiscText);

                    shell.StopSessionCommand.Execute(null);
                    WaitForStop(shell, "The fake Core2 did not stop.");
                    return true;
                }
                finally
                {
                    shell.Dispose();
                }
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable("XGRID_FAKE_EVENT_CODE", previousEvent);
        }
    }

    private static void WaitForLog(
        string portPath,
        string logPath,
        string expected,
        string message)
    {
        long deadline = Environment.TickCount64 + 15_000;
        while (Environment.TickCount64 < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            if (!string.IsNullOrEmpty(ReadTextOrDefault(portPath))
                && ReadTextOrDefault(logPath).Contains(expected, StringComparison.Ordinal))
            {
                return;
            }

            Thread.Sleep(20);
        }

        Assert.Fail(message + " Log: " + ReadTextOrDefault(logPath));
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private static void WaitForPrompt(MainWindowViewModel shell, string expected, string message)
    {
        long deadline = Environment.TickCount64 + 15_000;
        while (Environment.TickCount64 < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            if (shell.ToastMessage?.Contains(expected, StringComparison.Ordinal) == true)
            {
                return;
            }

            Thread.Sleep(20);
        }

        Assert.Fail(message + " Toast: " + (shell.ToastMessage ?? "<none>"));
    }

    private static string ReadTextOrDefault(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
        }
        catch (IOException)
        {
            return string.Empty;
        }
        catch (UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private static void WaitForDisc(string portPath, string logPath, string disc, string message)
    {
        long deadline = Environment.TickCount64 + 15_000;
        while (Environment.TickCount64 < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            if (!string.IsNullOrEmpty(ReadTextOrDefault(portPath))
                && ReadTextOrDefault(logPath).Contains(disc, StringComparison.Ordinal))
            {
                return;
            }

            Thread.Sleep(20);
        }

        Assert.Fail(message);
    }

    private static void WaitForStop(MainWindowViewModel shell, string message)
    {
        long deadline = Environment.TickCount64 + 15_000;
        while (Environment.TickCount64 < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            if (!shell.IsRunning)
            {
                return;
            }

            Thread.Sleep(20);
        }

        Assert.Fail(message);
    }

    private static void CopyFakeCore(string destination)
    {
        Directory.CreateDirectory(destination);
        string source = Path.GetDirectoryName(FakeCorePath())
            ?? throw new InvalidOperationException("Missing fake core folder.");
        foreach (string file in Directory.EnumerateFiles(source))
        {
            string name = Path.GetFileName(file);
            if (name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            File.Copy(file, Path.Combine(destination, name), overwrite: true);
        }
    }

    private static string FakeCorePath()
    {
        string baseDirectory = AppContext.BaseDirectory.TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var targetFramework = new DirectoryInfo(baseDirectory);
        DirectoryInfo configuration = targetFramework.Parent
            ?? throw new InvalidOperationException("Missing test configuration folder.");
        DirectoryInfo bin = configuration.Parent
            ?? throw new InvalidOperationException("Missing test bin folder.");
        DirectoryInfo project = bin.Parent
            ?? throw new InvalidOperationException("Missing test project folder.");
        DirectoryInfo tests = project.Parent
            ?? throw new InvalidOperationException("Missing tests folder.");
        DirectoryInfo repository = tests.Parent
            ?? throw new InvalidOperationException("Missing repository folder.");
        string fileName = OperatingSystem.IsWindows() ? "XGrid.FakeCore.exe" : "XGrid.FakeCore";
        string path = Path.Combine(
            repository.FullName,
            "tests",
            "XGrid.FakeCore",
            "bin",
            configuration.Name,
            targetFramework.Name,
            fileName);
        Assert.True(File.Exists(path), "The fake core was not built: " + path);
        return path;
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
            // A failed test can leave a killed process briefly holding the folder.
        }
    }
}
