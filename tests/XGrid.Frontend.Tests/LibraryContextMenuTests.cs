using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using XGrid.Diagnostics;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.ViewModels;
using XGrid.Frontend.Avalonia.Views;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the library card right-click menu against Avalonia's handled-event
/// routing: the card container selects itself and marks the press handled, yet
/// the view must still open the game menu with its Core and run-settings entries.
/// </summary>
[Collection("FrontendDataDirectory")]
public sealed class LibraryContextMenuTests : IDisposable
{
    private readonly AvaloniaHeadlessFixture _headless;
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-library-menu-" + Guid.NewGuid().ToString("N"));
    private readonly string? _previousDataDirectory;

    public LibraryContextMenuTests(AvaloniaHeadlessFixture headless)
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
        new SettingsStore(_directory).Save(new EmulatorSettings
        {
            LibraryHoverPreviews = false,
            LibraryGridView = true,
        });
        Environment.SetEnvironmentVariable("XGRID_FRONTEND_DATA_DIR", _directory);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RightClickingAGameCard_OpensTheGameMenuWithCoreAndRunSettings(bool gridView)
    {
        string image = Path.Combine(_directory, "Halo.iso");
        File.WriteAllBytes(image, [0]);
        GameEntry game = Assert.IsType<GameEntry>(GameEntry.FromFile(
            image,
            resolveTitleId: true,
            identity: new GameIdentity(0x4D530002u, 1, 0, 0, 0)));

        _headless.Run(() =>
        {
            using var shell = new MainWindowViewModel();
            shell.Library.IsGridView = gridView;
            using var covers = new CoverArtCache();
            var item = new GameListItem(game, static _ => { }, static _ => { }, covers);
            shell.Library.Games.Add(item);

            var view = new LibraryView { DataContext = shell.Library };
            var window = new Window
            {
                Width = 900,
                Height = 700,
                Content = view,
            };
            try
            {
                window.Show();
                string listName = gridView ? "GridLibraryList" : "ListLibraryList";
                ListBox list = view.FindControl<ListBox>(listName)!;
                list.IsVisible = true;
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();

                ListBoxItem container = Assert.IsType<ListBoxItem>(list.ContainerFromItem(item));
                Point? center = container.TranslatePoint(
                    new Point(container.Bounds.Width / 2, container.Bounds.Height / 2),
                    window);
                Assert.NotNull(center);

                window.MouseMove(center.Value);
                window.MouseDown(center.Value, MouseButton.Right);
                window.MouseUp(center.Value, MouseButton.Right);
                Dispatcher.UIThread.RunJobs();

                Assert.Same(item, shell.Library.SelectedGame);
                ContextMenu? menu = view.LastOpenedContextMenu;
                Assert.NotNull(menu);
                Assert.True(menu.IsOpen);

                MenuItem[] items = [.. menu.Items.OfType<MenuItem>()];
                MenuItem settings = Assert.Single(
                    items,
                    entry => string.Equals(entry.Header as string, "Game settings...", StringComparison.Ordinal));
                Assert.Same(shell.Library.OpenGameSettingsCommand, settings.Command);
                MenuItem core = Assert.Single(
                    items,
                    entry => string.Equals(entry.Header as string, "Core", StringComparison.Ordinal));
                Assert.Equal(3, core.Items.Count);

                MenuItem secondary = core.Items.OfType<MenuItem>().Single(entry =>
                    (entry.Header as string)?.Contains("HLE (High Level Emulation Core)", StringComparison.Ordinal) == true);
                Assert.Same(shell.Library.SetGameCoreOverrideCommand, secondary.Command);
                Assert.Equal("xbased", secondary.CommandParameter);
                Assert.Contains(
                    core.Items.OfType<MenuItem>(),
                    entry => (entry.Header as string)?.Contains(
                        "LLE (Low Level Emulation Core)",
                        StringComparison.Ordinal) == true);

                secondary.Command!.Execute(secondary.CommandParameter);
                Assert.Equal("xbased", shell.Library.GetSelectedCoreOverride());
                menu.Close();
            }
            finally
            {
                window.Close();
            }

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
