using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using XGrid.Frontend.Avalonia.ViewModels;

namespace XGrid.Frontend.Avalonia.Views;

/// <summary>
/// Read-only game information panel: identity, path, size, metadata, play time,
/// notes, cover provenance and the render smoke-test result.
/// </summary>
public partial class GameInfoWindow : Window
{
    /// <summary>Creates the dialog. Required by the XAML loader.</summary>
    public GameInfoWindow()
    {
        InitializeComponent();
    }

    /// <summary>Creates the panel for one library item.</summary>
    /// <param name="item">Game to inspect.</param>
    public GameInfoWindow(GameListItem item)
        : this()
    {
        ArgumentNullException.ThrowIfNull(item);
        DataContext = item;
        Title = "Game information - " + item.Title;
    }

    private void OnClose(object? sender, RoutedEventArgs e)
    {
        Close();
    }
}
