using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Serilog;

namespace XGrid.Frontend.Avalonia.Views;

/// <summary>A small modal confirmation dialog for destructive library actions.</summary>
public partial class ConfirmWindow : Window
{
    /// <summary>Creates the dialog. Required by the XAML loader.</summary>
    public ConfirmWindow()
    {
        InitializeComponent();
    }

    private ConfirmWindow(string headline, string message, string confirmText)
        : this()
    {
        HeadlineText.Text = headline;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
    }

    /// <summary>Gets a value indicating whether the action was confirmed.</summary>
    public bool Confirmed { get; private set; }

    /// <summary>Shows the dialog and returns the user's choice.</summary>
    /// <param name="owner">Owner window.</param>
    /// <param name="headline">Short question.</param>
    /// <param name="message">Consequence text.</param>
    /// <param name="confirmText">Confirm button label.</param>
    /// <returns>True when the user confirmed.</returns>
    public static async Task<bool> ShowAsync(
        Window owner,
        string headline,
        string message,
        string confirmText)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(headline);
        try
        {
            var dialog = new ConfirmWindow(headline, message, confirmText);
            await dialog.ShowDialog(owner).ConfigureAwait(true);
            return dialog.Confirmed;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Error(exception, "The library confirmation dialog failed.");
            throw;
        }
    }

    private void OnConfirm(object? sender, RoutedEventArgs e)
    {
        Confirmed = true;
        Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e)
    {
        Confirmed = false;
        Close();
    }
}
