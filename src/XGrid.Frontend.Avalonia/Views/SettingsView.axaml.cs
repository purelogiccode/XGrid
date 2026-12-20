using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using XGrid.Frontend.Avalonia.ViewModels;

namespace XGrid.Frontend.Avalonia.Views;

/// <summary>Emulator configuration.</summary>
public partial class SettingsView : UserControl
{
    /// <summary>Creates the settings view.</summary>
    public SettingsView()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AttachedToVisualTree += (_, _) => ScrollSelectedSectionToTop();
        PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty && IsVisible)
            {
                ScrollSelectedSectionToTop();
            }
        };
        SettingsTabs.SelectionChanged += (_, _) => ScrollSelectedSectionToTop();
    }

    private void ScrollSelectedSectionToTop()
    {
        if (SettingsTabs.SelectedItem is TabItem { Content: ScrollViewer scroll })
        {
            scroll.ScrollToHome();
        }
    }

    /// <summary>Focuses the active settings tab header for pad navigation.</summary>
    internal bool FocusDefaultPadTarget()
    {
        int index = SettingsTabs.SelectedIndex;
        if (index < 0 && SettingsTabs.ItemCount > 0)
        {
            index = 0;
            SettingsTabs.SelectedIndex = index;
        }

        if (index >= 0
            && SettingsTabs.ContainerFromIndex(index) is TabItem tab
            && ShellPadFocus.FocusElement(tab, NavigationMethod.Directional))
        {
            return true;
        }

        return ShellPadFocus.EnsureFocus(SettingsTabs) || ShellPadFocus.EnsureFocus(this);
    }

    /// <summary>Switches the settings tab with the shoulder buttons.</summary>
    /// <param name="delta">-1 for the previous tab, 1 for the next tab.</param>
    /// <returns>True when a tab was available.</returns>
    internal bool CyclePadSection(int delta)
    {
        int count = SettingsTabs.ItemCount;
        if (count <= 0)
        {
            return false;
        }

        int current = SettingsTabs.SelectedIndex < 0 ? 0 : SettingsTabs.SelectedIndex;
        int next = ((current + delta) % count + count) % count;
        SettingsTabs.SelectedIndex = next;
        return FocusDefaultPadTarget();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is SettingsViewModel viewModel && viewModel.CaptureKey(e.Key, e.PhysicalKey))
        {
            e.Handled = true;
        }
    }

    private async void OnCopyGdbCommand(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel viewModel
            && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetValueAsync(DataFormat.Text, viewModel.GdbCommand).ConfigureAwait(true);
        }
    }
}
