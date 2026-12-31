using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using XGrid.Core.Xemu;
using Xunit;

namespace XGrid.Core.Tests;

/// <summary>
/// Exercises the shell's separate-process hosting against a protocol-faithful
/// Core2 fake core: launch arguments, playback, input sink, screenshots, save
/// states, memory cards, statistics, errors, crash reporting, restart and
/// lifetime-job cleanup.
/// </summary>
public sealed class Core2ShellIntegrationTests : IDisposable
{
    private readonly string _root;

    public Core2ShellIntegrationTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "xgrid-core2-shell-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(_root);
    }

    [Fact]
    public async Task Core2Session_LaunchesControlsCapturesAndRestarts()
    {
        using var environment = new EnvironmentScope(
            ("XGRID_FAKE_IGNORE_STOP", null),
            ("XGRID_FAKE_EXIT_AFTER_MS", null),
            ("XGRID_FAKE_EXIT_CODE", null),
            ("XGRID_FAKE_REFUSE_COMMAND", null),
            ("XGRID_FAKE_ERROR_TEXT", null));
        var launch = CreateLaunch("first");
        using var session = new XemuCoreSession();
        Task<XemuCoreStoppedEventArgs> stopped = NextStop(session);

        session.Start(launch);
        WaitForControlPort(launch);
        Assert.True(session.IsRunning);
        Assert.True(session.HasInputSink);
        Assert.True(File.Exists(Path.Combine(launch.WorkingDirectory, "xgrid.log")));

        Assert.True(session.Playback!.TrySetPaused(true, out string problem));
        Assert.Empty(problem);
        Assert.True(session.Playback.TryStepFrame(out problem));
        Assert.Empty(problem);
        Assert.True(session.Playback.TrySetSpeed(4, out problem));
        Assert.Empty(problem);
        Assert.Equal(4, session.Playback.SpeedMultiplier);

        session.SetPad(0, 0x1000u, 100, 200, 300, 400, 1000, 2000);
        session.WritePadButtons(1, 2);
        Assert.True(session.TryRequestScreenshot());

        Assert.True(session.TryGetExtendedCoreStatistics(out ExtendedCoreStatistics stats));
        Assert.Equal(0x4D530004u, stats.TitleId);
        Assert.Equal(123ul, stats.FrameCount);
        Assert.Equal(64u * 1024u * 1024u, stats.VramBytes);
        Assert.Equal(60u, stats.FrameRate);
        Assert.Equal(12u, stats.InputLatencySamples);
        Assert.Equal(0.25, stats.InputLatencyP50Milliseconds, 3);
        Assert.Equal(0.9, stats.InputLatencyP99Milliseconds, 3);

        ISaveStateService saveStates = session.SaveStates!;
        Assert.True(saveStates.TryRefresh(out problem));
        Assert.Empty(problem);
        Assert.True(saveStates.TrySave("xgrid-slot-1", out problem));
        Assert.Empty(problem);
        Assert.Equal(XemuSaveStateStatus.Completed, saveStates.Status);
        Assert.Contains(saveStates.Names, item => string.Equals(item, "xgrid-slot-1", StringComparison.Ordinal));
        SaveStateSnapshot snapshot = Assert.Single(Assert.IsAssignableFrom<IEnumerable<SaveStateSnapshot>>(
            ((ISaveStateDetails)saveStates).Snapshots));
        Assert.Equal("xgrid-slot-1", snapshot.Name);
        Assert.Equal(1024L * 1024L, snapshot.VmStateBytes);
        Assert.True(saveStates.TryLoad("xgrid-slot-1", out problem));
        Assert.Empty(problem);
        Assert.True(saveStates.TryDelete("xgrid-slot-1", out problem));
        Assert.Empty(problem);
        Assert.False(saveStates.TryLoad("xgrid-slot-1", out problem));
        Assert.NotEmpty(problem);

        ICoreMemoryCards cards = session.MemoryCards!;
        string card = Path.Combine(_root, "player1-a.img");
        Assert.True(cards.TryAttach(1, 1, card, out problem));
        Assert.Empty(problem);
        Assert.True(cards.IsAttached(1, 1));
        Assert.Equal(card, cards.GetPath(1, 1));
        Assert.Equal(XemuMemoryCardStatus.Completed, cards.Status);
        Assert.True(cards.TryDetach(1, 1, out problem));
        Assert.Empty(problem);
        Assert.False(cards.IsAttached(1, 1));
        Assert.Equal(string.Empty, cards.GetPath(1, 1));

        WaitForText(Path.Combine(launch.WorkingDirectory, "xgrid.log"), "fake-core-args: --data-dir");
        WaitForText(Path.Combine(launch.WorkingDirectory, "xgrid.log"), "ram=128");
        WaitForText(
            Path.Combine(launch.WorkingDirectory, "xgrid.log"),
            "fake-core-env: input=" + launch.InputSinkName);

        session.Stop();
        XemuCoreStoppedEventArgs firstStop = await stopped.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.False(firstStop.Faulted);
        Assert.Equal(0, firstStop.ExitCode);
        Assert.False(session.IsRunning);
        Thread.Sleep(100);

        XemuLaunchSettings secondLaunch = CreateLaunch("second");
        stopped = NextStop(session);
        session.Start(secondLaunch);
        WaitForControlPort(secondLaunch);
        Assert.True(session.IsRunning);
        Assert.True(session.Playback!.TrySetPaused(false, out problem));
        Assert.Empty(problem);
        Assert.True(session.Playback.TrySetSpeed(2, out problem));
        Assert.Empty(problem);
        Assert.Equal(2, session.Playback.SpeedMultiplier);
        session.Stop();
        XemuCoreStoppedEventArgs secondStop = await stopped.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.False(secondStop.Faulted);
        Assert.Equal(0, secondStop.ExitCode);
    }

    [Fact]
    public async Task Core2Session_ReportsAFaultWithTheCoreLogAndRestarts()
    {
        Task<XemuCoreStoppedEventArgs> stopped;
        using var session = new XemuCoreSession();
        using (new EnvironmentScope(
            ("XGRID_FAKE_EXIT_AFTER_MS", "250"),
            ("XGRID_FAKE_EXIT_CODE", "42"),
            ("XGRID_FAKE_IGNORE_STOP", null)))
        {
            var launch = CreateLaunch("crash");
            stopped = NextStop(session);
            session.Start(launch);
            WaitForControlPort(launch);
            Assert.True(session.IsRunning);
            XemuCoreStoppedEventArgs crash = await stopped.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.True(crash.Faulted);
            Assert.Equal(42, crash.ExitCode);
            Assert.Contains("code 42", crash.Message, StringComparison.Ordinal);
            Assert.Contains("fake core crash: scheduled abort", crash.LogTail, StringComparison.Ordinal);
            Assert.False(session.IsRunning);
        }

        Thread.Sleep(100);
        var restarted = CreateLaunch("after-crash");
        stopped = NextStop(session);
        session.Start(restarted);
        WaitForControlPort(restarted);
        Assert.True(session.IsRunning);
        Assert.True(session.Playback!.TrySetPaused(true, out string problem));
        Assert.Empty(problem);
        session.Stop();
        XemuCoreStoppedEventArgs restartedStop = await stopped.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.False(restartedStop.Faulted);
        Assert.Equal(0, restartedStop.ExitCode);
    }

    [Fact]
    public async Task Core2Session_SurfacesRefusedAndMissingSaveStateErrors()
    {
        using var environment = new EnvironmentScope(
            ("XGRID_FAKE_REFUSE_COMMAND", "SNAPSHOT SAVE"),
            ("XGRID_FAKE_ERROR_TEXT", "The memory card is full."),
            ("XGRID_FAKE_IGNORE_STOP", null),
            ("XGRID_FAKE_EXIT_AFTER_MS", null));
        var launch = CreateLaunch("refused");
        using var session = new XemuCoreSession();
        Task<XemuCoreStoppedEventArgs> stopped = NextStop(session);
        session.Start(launch);
        WaitForControlPort(launch);

        ISaveStateService saveStates = session.SaveStates!;
        Assert.False(saveStates.TrySave("xgrid-slot-1", out string problem));
        Assert.Contains("memory card is full", problem, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("The memory card is full.", saveStates.Error);
        Assert.False(saveStates.TryLoad("missing", out problem));
        Assert.NotEmpty(problem);

        session.Stop();
        XemuCoreStoppedEventArgs stop = await stopped.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.False(stop.Faulted);
    }

    [Fact]
    public async Task Core2Launch_PassesMemoryUnitArguments()
    {
        using var environment = new EnvironmentScope(
            ("XGRID_FAKE_IGNORE_STOP", null),
            ("XGRID_FAKE_EXIT_AFTER_MS", null),
            ("XGRID_FAKE_REFUSE_COMMAND", null));
        string card = Path.Combine(_root, "player1-b.img");
        File.WriteAllBytes(card, [0]);
        XemuLaunchSettings launch = CreateLaunch("memory-units") with
        {
            MemoryCards =
            [
                string.Empty, card, string.Empty, string.Empty,
                string.Empty, string.Empty, string.Empty, string.Empty,
            ],
            MemoryUnitsSupported = true,
        };
        using var session = new XemuCoreSession();
        Task<XemuCoreStoppedEventArgs> stopped = NextStop(session);
        session.Start(launch);
        WaitForControlPort(launch);
        WaitForText(
            Path.Combine(launch.WorkingDirectory, "xgrid.log"),
            "--mu 0:1:" + card);
        session.Stop();
        XemuCoreStoppedEventArgs stop = await stopped.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.False(stop.Faulted);
        Assert.Equal(0, stop.ExitCode);
    }

    [Fact]
    public async Task Core2Launch_PassesDashboardArgumentsWithoutADisc()
    {
        using var environment = new EnvironmentScope(
            ("XGRID_FAKE_IGNORE_STOP", null),
            ("XGRID_FAKE_EXIT_AFTER_MS", null),
            ("XGRID_FAKE_EXIT_CODE", null),
            ("XGRID_FAKE_REFUSE_COMMAND", null),
            ("XGRID_FAKE_ERROR_TEXT", null));
        XemuLaunchSettings launch = CreateLaunch("dashboard") with
        {
            DvdPath = string.Empty,
            DashboardSupported = true,
        };
        using var session = new XemuCoreSession();
        Task<XemuCoreStoppedEventArgs> stopped = NextStop(session);
        session.Start(launch);
        WaitForControlPort(launch);
        WaitForText(
            Path.Combine(launch.WorkingDirectory, "xgrid.log"),
            "--dashboard none");
        session.Stop();
        XemuCoreStoppedEventArgs stop = await stopped.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.False(stop.Faulted);
        Assert.Equal(0, stop.ExitCode);
    }

    [Fact]
    public void Core2Process_StopTimeoutKillsACoreThatIgnoresStop()
    {
        using var environment = new EnvironmentScope(
            ("XGRID_FAKE_IGNORE_STOP", "1"),
            ("XGRID_FAKE_EXIT_AFTER_MS", null),
            ("XGRID_FAKE_REFUSE_COMMAND", null));
        var launch = CreateLaunch("ignores-stop");
        using var core = new XemuCoreProcess(launch);
        core.Start();
        WaitForControlPort(launch);
        Assert.True(core.IsRunning);

        Assert.True(core.Stop(TimeSpan.FromMilliseconds(300)));
        Assert.False(core.IsRunning);
        Assert.NotEqual(0, core.ExitCode);
        Assert.True(core.Uptime > TimeSpan.Zero);
    }

    [Fact]
    public void CoreProcessJob_KillsTheChildWhenTheShellHandleCloses()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var environment = new EnvironmentScope(("XGRID_FAKE_SLEEP_MS", "30000"));
        var startInfo = new ProcessStartInfo
        {
            FileName = FakeCorePath(),
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        using var process = Process.Start(startInfo);
        Assert.NotNull(process);
        try
        {
            CoreProcessJob? job = CoreProcessJob.TryAssign(process);
            Assert.NotNull(job);
            job.Dispose();
            Assert.True(process.WaitForExit(5000));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                _ = process.WaitForExit(5000);
            }
        }
    }

    private static Task<XemuCoreStoppedEventArgs> NextStop(XemuCoreSession session)
    {
        var stopped = new TaskCompletionSource<XemuCoreStoppedEventArgs>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        session.Stopped += (_, args) => stopped.TrySetResult(args);
        return stopped.Task;
    }

    private static void WaitForControlPort(XemuLaunchSettings launch)
    {
        WaitForFile(Path.Combine(launch.WorkingDirectory, "xgrid-control.port"), TimeSpan.FromSeconds(8));
    }

    private static void WaitForFile(string path, TimeSpan timeout)
    {
        long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (Environment.TickCount64 < deadline)
        {
            if (File.Exists(path) && new FileInfo(path).Length > 0)
            {
                return;
            }

            Thread.Sleep(25);
        }

        Assert.Fail("The fake Core2 control port did not appear: " + path);
    }

    private static void WaitForText(string path, string expected)
    {
        long deadline = Environment.TickCount64 + 5000;
        while (Environment.TickCount64 < deadline)
        {
            if (File.Exists(path) && File.ReadAllText(path).Contains(expected, StringComparison.Ordinal))
            {
                return;
            }

            Thread.Sleep(25);
        }

        Assert.Fail($"The core log did not contain '{expected}': {path}");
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

    private XemuLaunchSettings CreateLaunch(string name)
    {
        string workingDirectory = Path.Combine(_root, name);
        _ = Directory.CreateDirectory(workingDirectory);
        string disc = Path.Combine(_root, "game.iso");
        if (!File.Exists(disc))
        {
            File.WriteAllBytes(disc, [0]);
        }

        return new XemuLaunchSettings
        {
            CoreFlavor = XemuLaunchSettings.CoreFlavorXBased,
            CorePath = FakeCorePath(),
            WorkingDirectory = workingDirectory,
            DvdPath = disc,
            DisplaySinkName = "fake-core-display",
            DisplaySinkCountersOnly = true,
            InputSinkName = XemuInputSink.CreateName(),
            WindowWidth = 640,
            WindowHeight = 480,
            RamMb = 128,
            AudioBackend = AudioBackends.None,
        };
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A failed test can leave a killed process briefly holding the folder.
        }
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
}
