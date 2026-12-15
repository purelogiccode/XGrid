using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Serilog;

namespace XGrid.Frontend.Avalonia.Views;

/// <summary>
/// Shows a copy-ready launch command when an integration cannot write its own
/// shortcut file (for example Steam is running or its userdata folder is absent).
/// </summary>
public partial class LaunchCommandWindow : Window
{
    /// <summary>Creates the dialog. Required by the XAML loader.</summary>
    public LaunchCommandWindow()
    {
        InitializeComponent();
    }

    private LaunchCommandWindow(string prompt, string hint, string command)
        : this()
    {
        PromptText.Text = prompt;
        HintText.Text = hint;
        CommandBox.Text = command;
    }

    /// <summary>Shows the manual launch-command fallback dialog.</summary>
    /// <param name="owner">Owner window.</param>
    /// <param name="prompt">One-line explanation of why the fallback opened.</param>
    /// <param name="hint">How to use the command.</param>
    /// <param name="command">Copy-ready command line.</param>
    public static async Task ShowAsync(Window owner, string prompt, string hint, string command)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        try
        {
            var dialog = new LaunchCommandWindow(prompt, hint, command);
            await dialog.ShowDialog(owner).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Error(exception, "The launch-command fallback dialog failed.");
            throw;
        }
    }

    private async void OnCopy(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetValueAsync(DataFormat.Text, CommandBox.Text ?? string.Empty).ConfigureAwait(true);
        }
    }

    private void OnClose(object? sender, RoutedEventArgs e)
    {
        Close();
    }
}
