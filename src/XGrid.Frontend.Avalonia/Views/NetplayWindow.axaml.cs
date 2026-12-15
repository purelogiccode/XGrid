using System.Threading.Tasks;
using Avalonia.Controls;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.ViewModels;

namespace XGrid.Frontend.Avalonia.Views;

/// <summary>Modal host/join dialog for Xbox System Link network play.</summary>
public partial class NetplayWindow : Window
{
    private NetplayViewModel? _viewModel;

    /// <summary>Creates the dialog.</summary>
    public NetplayWindow()
    {
        InitializeComponent();
        Closing += OnClosing;
    }

    /// <summary>Shows the dialog and returns the room the shell should start.</summary>
    /// <param name="owner">Owner window.</param>
    /// <param name="game">Selected game.</param>
    /// <param name="settings">Saved lobby options.</param>
    /// <param name="kind">System Link or Chihiro cabinet link.</param>
    /// <param name="insigniaConfigured">True when the Insignia profile is selected in settings.</param>
    /// <returns>The launch setup, or null when the user cancelled.</returns>
    public static async Task<NetplayLaunchSetup?> ShowAsync(
        Window owner,
        GameEntry game,
        NetplaySettings settings,
        NetplayKind kind = NetplayKind.XboxSystemLink,
        bool insigniaConfigured = false)
    {
        var window = new NetplayWindow();
        var model = new NetplayViewModel(game, settings, window, kind, insigniaConfigured);
        window.Attach(model);
        return await window.ShowDialog<NetplayLaunchSetup?>(owner);
    }

    private void Attach(NetplayViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        viewModel.Completed += OnCompleted;
    }

    private void OnCompleted(object? sender, NetplayLaunchSetup? setup)
    {
        if (sender is NetplayViewModel viewModel)
        {
            viewModel.Completed -= OnCompleted;
        }

        Close(setup);
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        _viewModel?.CancelForClose();
    }
}
