using Avalonia.Controls;
using Avalonia.Interactivity;
using XGrid.Frontend.Avalonia.ViewModels;

namespace XGrid.Frontend.Avalonia.Views;

/// <summary>Asks whether to use the conservative safe-mode launch.</summary>
public partial class SafeModeWindow : Window
{
    /// <summary>Creates the window. Required by the XAML loader.</summary>
    public SafeModeWindow()
    {
        InitializeComponent();
    }

    /// <summary>Creates the window with its text.</summary>
    /// <param name="viewModel">Safe-mode prompt text.</param>
    public SafeModeWindow(SafeModeViewModel viewModel)
        : this()
    {
        DataContext = viewModel;
    }

    private void OnSafeMode(object? sender, RoutedEventArgs e)
    {
        Close(true);
    }

    private void OnNormal(object? sender, RoutedEventArgs e)
    {
        Close(false);
    }
}
