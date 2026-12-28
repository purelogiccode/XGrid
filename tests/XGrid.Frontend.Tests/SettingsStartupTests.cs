using System;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia.Headless;
using XGrid.Diagnostics;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.ViewModels;
using Xunit;
using XGridApp = XGrid.Frontend.Avalonia.App;

namespace XGrid.Frontend.Tests;

/// <summary>Hosts the Avalonia headless session for shell construction tests.</summary>
public sealed class AvaloniaHeadlessFixture : IDisposable
{
    private readonly HeadlessUnitTestSession _session = HeadlessUnitTestSession.StartNew(
        typeof(XGridApp));

    /// <summary>Runs one shell action on the headless UI thread.</summary>
    /// <typeparam name="T">Action result type.</typeparam>
    /// <param name="action">Action to run.</param>
    /// <returns>The action result.</returns>
    public T Run<T>(Func<T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return _session.Dispatch(action, CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _session.Dispose();
    }
}

/// <summary>Groups tests that override the process-wide frontend data folder.</summary>
[CollectionDefinition("FrontendDataDirectory", DisableParallelization = true)]
public sealed class FrontendDataDirectoryTestGroup : ICollectionFixture<AvaloniaHeadlessFixture>
{
}

/// <summary>Pins shell construction against persisted settings that change derived pages.</summary>
[Collection("FrontendDataDirectory")]
public sealed class SettingsStartupTests : IDisposable
{
    private readonly AvaloniaHeadlessFixture _headless;
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-settings-startup-" + Guid.NewGuid().ToString("N"));
    private readonly string? _previousDataDirectory;

    public SettingsStartupTests(AvaloniaHeadlessFixture headless)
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
        var store = new SettingsStore(_directory);
        store.Save(new EmulatorSettings { LibraryHoverPreviews = false });
        Environment.SetEnvironmentVariable("XGRID_FRONTEND_DATA_DIR", _directory);
    }

    [Fact]
    public void ConstructingTheShell_WithHoverPreviewsOff_DoesNotCrashAndKeepsTheSetting()
    {
        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();

            Assert.False(shell.Config.LibraryHoverPreviews);
            Assert.False(shell.Settings.LibraryHoverPreviews);
            Assert.False(shell.Library.HoverPreviews);
            return true;
        });
    }

    [Fact]
    public void MaximumPerformance_ResetsAnisotropyAndPresentationExtras()
    {
        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            SettingsViewModel settings = shell.Settings;
            settings.SelectedAnisotropy = settings.AnisotropyOptions.Single(
                option => string.Equals(option.Key, "16", StringComparison.Ordinal));
            settings.SelectedDownsample = settings.DownsampleOptions.Single(
                option => string.Equals(option.Key, "4", StringComparison.Ordinal));
            settings.GraphicsFxaa = true;
            settings.ShaderPreset = "crt/crt-lottes.slangp";
            settings.ShaderPresetParams = "hardScan=-8";

            settings.ApplyMaximumPerformanceCommand.Execute(null);

            Assert.Equal("0", settings.SelectedAnisotropy?.Key);
            Assert.Equal("0", settings.SelectedDownsample?.Key);
            Assert.False(settings.GraphicsFxaa);
            Assert.Equal(string.Empty, settings.ShaderPreset);
            Assert.Equal(string.Empty, settings.ShaderPresetParams);
            return true;
        });
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Environment.SetEnvironmentVariable("XGRID_FRONTEND_DATA_DIR", _previousDataDirectory);
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder must not fail a test run.
        }
    }
}
