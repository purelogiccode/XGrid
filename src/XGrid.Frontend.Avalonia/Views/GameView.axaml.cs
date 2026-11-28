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

        // Only Windows has a native child-window embedding implementation. On
        // other hosts the core opens its own SDL window and the view explains
        // where the picture is; it must never construct a Win32 surface.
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
            window.ToggleFullscreen();
        }
    }
}
