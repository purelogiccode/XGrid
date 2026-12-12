using System;
using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using XGrid.Frontend.Avalonia.ViewModels;

namespace XGrid.Frontend.Avalonia.Views;

/// <summary>Activity log with a selectable, copyable text surface and auto-scroll.</summary>
public partial class LogsView : UserControl
{
    private LogsViewModel? _viewModel;

    /// <summary>Creates the activity view.</summary>
    public LogsView()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as LogsViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        base.OnDataContextChanged(e);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(LogsViewModel.LogText)
            or nameof(LogsViewModel.AutoScroll)))
        {
            return;
        }

        if (_viewModel is not { AutoScroll: true })
        {
            return;
        }

        Dispatcher.UIThread.Post(
            () => LogScroll.ScrollToEnd(LogTextBox),
            DispatcherPriority.Background);
    }

    private void OnSelectAllLog(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { IsEmpty: false })
        {
            return;
        }

        LogTextBox.Focus();
        LogTextBox.SelectAll();
    }

    private async void OnCopySelectedLog(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        string selected = LogTextBox.SelectedText;
        if (string.IsNullOrEmpty(selected))
        {
            _viewModel.Shell.ShowToast("Select one or more log lines first.");
            return;
        }

        await _viewModel.Shell.Dialogs.CopyTextAsync(selected);
        _viewModel.Shell.ShowToast("Selected log lines copied");
    }
}

/// <summary>Moves a read-only log text box to its newest line.</summary>
internal static class LogScroll
{
    /// <summary>Scrolls the text box's internal viewer to the final row.</summary>
    /// <param name="textBox">The log text box.</param>
    public static void ScrollToEnd(TextBox textBox)
    {
        textBox.ApplyTemplate();
        textBox.UpdateLayout();

        ScrollViewer? viewer = textBox.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (viewer is null)
        {
            return;
        }

        viewer.UpdateLayout();
        viewer.ScrollToEnd();
    }
}
