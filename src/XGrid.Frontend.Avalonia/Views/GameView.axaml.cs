using Avalonia.Controls;
using Avalonia.Interactivity;

namespace XGrid.Frontend.Avalonia.Views;

/// <summary>Game view: the game header and the separate-window hint.</summary>
public partial class GameView : UserControl
{
    /// <summary>Creates the view.</summary>
    public GameView()
    {
        InitializeComponent();
    }

    private void OnFullscreenClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow window)
        {
            window.ToggleFullscreenForGame();
        }
    }
}
