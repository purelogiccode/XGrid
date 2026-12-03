using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.ViewModels;

namespace XGrid.Frontend.Avalonia.Views;

/// <summary>Game view: the live picture, its header and the embedded core display.</summary>
public partial class GameView : UserControl
{
    private readonly XemuDisplayHost? _coreDisplay;

    /// <summary>Creates the view and wires the native core display.</summary>
    public GameView()
    {
        InitializeComponent();

        // Windows and Linux X11 reparent the core window into a native child.
        // Wayland and macOS keep the core in its own SDL window and the view
        // explains where the picture is; never construct a Win32 surface there.
        if (XemuWindowEmbedder.IsSupported)
        {
            _coreDisplay = new XemuDisplayHost();
            _coreDisplay.GeometryChanged += OnCoreDisplayGeometryChanged;
            _coreDisplay.GeometryLost += OnCoreDisplayGeometryLost;
            CoreDisplayContainer.Children.Add(_coreDisplay);
        }

        AttachedToVisualTree += (_, _) => _coreDisplay?.PublishGeometry();
        DataContextChanged += (_, _) => _coreDisplay?.PublishGeometry();
    }

    private void OnCoreDisplayGeometryChanged(object? sender, CoreDisplayGeometryEventArgs e)
    {
        // The view's DataContext is the game page; the shell is its parent.
        if (DataContext is GameViewModel { Shell: { } shell })
        {
            shell.AttachCoreDisplay(e.Handle, e.Width, e.Height);
        }
    }

    private void OnCoreDisplayGeometryLost(object? sender, EventArgs e)
    {
        if (DataContext is GameViewModel { Shell: { } shell })
        {
            shell.DetachCoreDisplay();
        }
    }

    private void OnFullscreenClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow window)
        {
            window.ToggleFullscreenForGame();
        }
    }
}
