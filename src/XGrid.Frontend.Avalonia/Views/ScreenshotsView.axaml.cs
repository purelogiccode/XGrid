using System.ComponentModel;
using Avalonia.Controls;
using XGrid.Frontend.Avalonia.ViewModels;

namespace XGrid.Frontend.Avalonia.Views;

/// <summary>Browses the screenshot captures written to the data folder.</summary>
public partial class ScreenshotsView : UserControl
{
    /// <summary>Creates the screenshots view.</summary>
    public ScreenshotsView()
    {
        InitializeComponent();
    }

    private void OnScreenshotContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (sender is ContextMenu menu && menu.PlacementTarget?.DataContext is ScreenshotItem item)
        {
            menu.DataContext = item;
        }
    }
}
