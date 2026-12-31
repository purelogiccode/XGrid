using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
/// Pins the shell's live audio device switch on Core2: a device change while a
/// title runs is sent to the core and its SDL stream is rebuilt in place when
/// the manifest lists audio-reopen, while older manifests and failed reopens
/// keep the next-launch behavior.
/// </summary>
[Collection("FrontendDataDirectory")]
public sealed class Core2AudioShellTests : IDisposable
{
    private readonly AvaloniaHeadlessFixture _headless;
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-core2-audio-" + Guid.NewGuid().ToString("N"));
    private readonly string? _previousDataDirectory;
    private readonly string _disc;

    public Core2AudioShellTests(AvaloniaHeadlessFixture headless)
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
        WriteManifest(coreDirectory);

        _disc = Path.Combine(_directory, "Halo.iso");
        File.WriteAllBytes(_disc, [1, 2, 3]);

        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        saved.XemuCorePath = Path.Combine(
            coreDirectory,
            OperatingSystem.IsWindows() ? "XGrid.FakeCore.exe" : "XGrid.FakeCore");
        saved.LibraryHoverPreviews = false;
        saved.ResumeStateOnStart = false;
        saved.SaveStateOnExit = false;
        saved.Audio.Backend = AudioBackends.Sdl;
        saved.Audio.Device = string.Empty;
        store.Save(saved);
        Environment.SetEnvironmentVariable("XGRID_FRONTEND_DATA_DIR", _directory);
    }

    [Fact]
    public void LiveAudioDeviceChange_ReopensTheStream_WhenTheManifestListsAudioReopen()
    {
        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                StartGame(shell, portPath, logPath);

                EmulatorSettings next = shell.Config.Clone();
                next.Audio.Device = "USB Headset";
                Assert.True(shell.SaveSettings(next));

                WaitForLog(
                    portPath,
                    logPath,
                    "fake-core-audio: AUDIO REOPEN",
                    "The shell did not ask Core2 to reopen its audio stream.");
                WaitFor(
                    shell,
                    static value => value.LogEntries.Any(
                        entry => entry.Message.Contains("switched live", StringComparison.Ordinal)),
                    "The shell did not report the live audio device switch.");
                string log = ReadTextOrDefault(logPath);
                Assert.Contains("fake-core-audio: AUDIO DEVICE USB Headset", log, StringComparison.Ordinal);
                Assert.Contains("fake-core-audio: AUDIO BACKEND sdl", log, StringComparison.Ordinal);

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
    public void LiveAudioDeviceChange_ToSystemDefault_ReopensTheStream()
    {
        var store = new SettingsStore(_directory);
        EmulatorSettings saved = store.Load();
        saved.Audio.Device = "USB Headset";
        store.Save(saved);

        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                StartGame(shell, portPath, logPath);

                EmulatorSettings next = shell.Config.Clone();
                next.Audio.Device = string.Empty;
                Assert.True(shell.SaveSettings(next));

                WaitForLog(
                    portPath,
                    logPath,
                    "fake-core-audio: AUDIO REOPEN",
                    "The shell did not ask Core2 to reopen its audio stream on the system default.");
                WaitFor(
                    shell,
                    static value => value.LogEntries.Any(
                        entry => entry.Message.Contains("switched live", StringComparison.Ordinal)),
                    "The shell did not report the live audio device switch to the system default.");
                string[] audioLines = ReadTextOrDefault(logPath).Split(
                    ['\r', '\n'],
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                Assert.Contains("fake-core-audio: AUDIO DEVICE", audioLines, StringComparer.Ordinal);
                Assert.Contains("fake-core-audio: AUDIO REOPEN", audioLines, StringComparer.Ordinal);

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
    public void LiveAudioVolumeChange_AppliesToTheRunningCore_WhenManifestListsAudioVolume()
    {
        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                StartGame(shell, portPath, logPath);

                EmulatorSettings next = shell.Config.Clone();
                next.Audio.VolumeLimit = 0.5;
                Assert.True(shell.SaveSettings(next));

                WaitForLog(
                    portPath,
                    logPath,
                    "fake-core-audio: AUDIO VOLUME 0.5",
                    "The shell did not apply the audio volume to the running Core2.");
                Assert.DoesNotContain(
                    shell.LogEntries,
                    entry => entry.Message.Contains(
                        "audio volume applies on the next launch",
                        StringComparison.Ordinal));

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
    public void AudioVolumeChange_SkipsLiveApply_WithoutTheAudioVolumeFeature()
    {
        WriteManifest(
            Path.Combine(_directory, "cores"),
            "playback",
            "present",
            "input",
            "stats",
            "audio-device",
            "audio-reopen");
        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                StartGame(shell, portPath, logPath);

                EmulatorSettings next = shell.Config.Clone();
                next.Audio.VolumeLimit = 0.25;
                Assert.True(shell.SaveSettings(next));

                WaitFor(
                    shell,
                    static value => value.LogEntries.Any(
                        entry => entry.Message.Contains(
                            "audio volume applies on the next launch",
                            StringComparison.Ordinal)),
                    "The shell did not report the next-launch audio volume.");
                Assert.DoesNotContain("AUDIO VOLUME", ReadTextOrDefault(logPath), StringComparison.Ordinal);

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
    public void AudioDeviceChange_SkipsLiveReopen_WithoutTheAudioReopenFeature()
    {
        WriteManifest(
            Path.Combine(_directory, "cores"),
            "playback",
            "present",
            "input",
            "stats",
            "audio-device");
        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                StartGame(shell, portPath, logPath);

                EmulatorSettings next = shell.Config.Clone();
                next.Audio.Device = "USB Headset";
                Assert.True(shell.SaveSettings(next));

                WaitForLog(
                    portPath,
                    logPath,
                    "fake-core-audio: AUDIO DEVICE USB Headset",
                    "The shell did not send the audio device to Core2.");
                WaitFor(
                    shell,
                    static value => value.LogEntries.Any(
                        entry => entry.Message.Contains("apply on the next launch", StringComparison.Ordinal)),
                    "The shell did not report the next-launch audio change.");
                string log = ReadTextOrDefault(logPath);
                Assert.DoesNotContain("AUDIO REOPEN", log, StringComparison.Ordinal);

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
    public void LiveAudioDeviceChange_ReportsTheNextLaunchFallback_WhenReopenFails()
    {
        using var environment = new EnvironmentScope(("XGRID_FAKE_AUDIO_REOPEN", "-1"));
        _headless.Run(() =>
        {
            var shell = new MainWindowViewModel();
            try
            {
                string portPath = Path.Combine(_directory, "xemu", "xgrid-control.port");
                string logPath = Path.Combine(_directory, "xemu", "xgrid.log");
                StartGame(shell, portPath, logPath);

                EmulatorSettings next = shell.Config.Clone();
                next.Audio.Device = "USB Headset";
                Assert.True(shell.SaveSettings(next));

                WaitForLog(
                    portPath,
                    logPath,
                    "fake-core-audio: AUDIO REOPEN",
                    "The shell did not ask Core2 to reopen its audio stream.");
                WaitFor(
                    shell,
                    static value => value.LogEntries.Any(
                        entry => entry.Message.Contains("apply on the next launch", StringComparison.Ordinal)),
                    "The shell did not report the next-launch audio change.");
                Assert.DoesNotContain(
                    shell.LogEntries,
                    entry => entry.Message.Contains("switched live", StringComparison.Ordinal));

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

    private void StartGame(MainWindowViewModel shell, string portPath, string logPath)
    {
        GameEntry game = Assert.IsType<GameEntry>(GameEntry.FromFile(_disc, resolveTitleId: false));
        shell.StartGameCommand.Execute(game);
        WaitForLog(
            portPath,
            logPath,
            _disc,
            "The fake Core2 did not receive the game disc.");
        WaitFor(shell, static value => value.IsRunning, "The shell did not start the fake Core2.");
    }

    private static void WriteManifest(string coreDirectory, params string[] features)
    {
        string[] selected = features.Length > 0
            ? features
            :
            [
                "playback",
                "present",
                "input",
                "stats",
                "audio-device",
                "audio-reopen",
                "audio-volume",
            ];
        File.WriteAllText(
            Path.Combine(coreDirectory, CoreCapabilities.FileName),
            "{\"core\":\"xbased\",\"version\":\"1.4.10\",\"build\":\"abc123\","
            + "\"renderers\":[\"VULKAN\"],\"audioDrivers\":[\"sdl\"],\"features\":[\""
            + string.Join("\",\"", selected)
            + "\"]}");
    }

    private static void WaitFor(
        MainWindowViewModel shell,
        Func<MainWindowViewModel, bool> condition,
        string message)
    {
        long deadline = Environment.TickCount64 + 15_000;
        while (Environment.TickCount64 < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition(shell))
            {
                return;
            }

            Thread.Sleep(20);
        }

        Assert.Fail(message);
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

    private static string ReadTextOrDefault(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return string.Empty;
            }

            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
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

    private sealed class EnvironmentScope : IDisposable
    {
        private readonly List<(string Name, string? Value)> _previous = [];

        public EnvironmentScope(params (string Name, string? Value)[] variables)
        {
            foreach ((string name, string? value) in variables)
            {
                _previous.Add((name, Environment.GetEnvironmentVariable(name)));
                Environment.SetEnvironmentVariable(name, value);
            }
        }

        public void Dispose()
        {
            foreach ((string name, string? value) in _previous)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }

    /// <inheritdoc />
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
