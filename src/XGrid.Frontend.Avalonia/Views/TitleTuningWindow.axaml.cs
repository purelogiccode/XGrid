using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Serilog;
using XGrid.Frontend.Avalonia.ViewModels;

namespace XGrid.Frontend.Avalonia.Views;

/// <summary>
/// Modal per-title tuning surface. The settings page owns the draft; this
/// dialog edits a working copy and applies it only when the user confirms.
/// </summary>
public partial class TitleTuningWindow : Window
{
    private readonly DispatcherTimer _inputTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };

    /// <summary>Creates the dialog. Required by the XAML loader.</summary>
    public TitleTuningWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        TuningTabs.SelectionChanged += OnTabChanged;
        _inputTimer.Tick += (_, _) =>
        {
            if (DataContext is TitleTuningViewModel viewModel)
            {
                viewModel.RefreshInputTest();
            }
        };
        Opened += (_, _) =>
        {
            if (DataContext is TitleTuningViewModel viewModel)
            {
                viewModel.RefreshInputTest();
            }

            _inputTimer.Start();
        };
        Closed += (_, _) => _inputTimer.Stop();
    }

    /// <summary>Gets a value indicating whether the user applied the draft.</summary>
    public bool Confirmed { get; private set; }

    /// <summary>Shows the dialog and reports whether the user applied the changes.</summary>
    /// <param name="owner">Owner window.</param>
    /// <param name="viewModel">Per-title tuning state.</param>
    /// <returns>True when the user applied the edits.</returns>
    public static async Task<bool> ShowAsync(Window owner, TitleTuningViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(viewModel);
        try
        {
            var dialog = new TitleTuningWindow { DataContext = viewModel };
            await dialog.ShowDialog(owner).ConfigureAwait(true);
            return dialog.Confirmed;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Error(exception, "The per-title tuning dialog failed.");
            throw;
        }
    }

    private void OnApply(object? sender, RoutedEventArgs e)
    {
        Confirmed = true;
        Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e)
    {
        Confirmed = false;
        Close();
    }

    private async void OnCopyEffective(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TitleTuningViewModel viewModel
            || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        viewModel.RefreshSummary();
        await clipboard.SetValueAsync(DataFormat.Text, viewModel.CopyText).ConfigureAwait(true);
        CopyStatus.Text = "Copied.";
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is TitleTuningViewModel viewModel && viewModel.CaptureKey(e.Key))
        {
            e.Handled = true;
        }
    }

    private void OnTabChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (TuningTabs.SelectedIndex == 2 && DataContext is TitleTuningViewModel viewModel)
        {
            viewModel.RefreshSummary();
        }
    }
}
