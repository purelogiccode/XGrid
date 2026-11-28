using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using XGrid.Frontend.Avalonia.ViewModels;

namespace XGrid.Frontend.Avalonia.Views;

/// <summary>Game library.</summary>
public partial class LibraryView : UserControl
{
    /// <summary>Creates the library view.</summary>
    public LibraryView()
    {
        InitializeComponent();
        Resources["LibraryCardWidth"] = 176d;
        Resources["LibraryCardImageHeight"] = Math.Round(176 * 1.36);
        Loaded += OnLoaded;
        GridLibraryList.AddHandler(ScrollViewer.ScrollChangedEvent, OnLibraryScrollChanged);
        ListLibraryList.AddHandler(ScrollViewer.ScrollChangedEvent, OnLibraryScrollChanged);
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (DataContext is LibraryViewModel viewModel)
        {
            ApplyIconSize(viewModel.IconSize);
        }
    }

    private void OnIconSizeValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        ApplyIconSize(e.NewValue);
    }

    private void ApplyIconSize(double value)
    {
        Resources["LibraryCardWidth"] = value;
        Resources["LibraryCardImageHeight"] = Math.Round(value * 1.36);
    }

    private void OnLibraryScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (DataContext is not LibraryViewModel viewModel)
        {
            return;
        }

        ScrollViewer? viewer = e.Source as ScrollViewer;
        if (viewer is null && sender is ListBox list)
        {
            viewer = list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        }

        if (viewer is not null)
        {
            viewModel.EnsureMoreItems(viewer.Offset.Y, viewer.Viewport.Height, viewer.Extent.Height);
        }
    }

    private void OnGameDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is LibraryViewModel viewModel)
        {
            viewModel.LaunchSelectedCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnGameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not LibraryViewModel viewModel)
        {
            return;
        }

        viewModel.LaunchSelectedCommand.Execute(null);
        e.Handled = true;
    }
}
