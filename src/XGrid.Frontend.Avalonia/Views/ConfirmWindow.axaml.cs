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

    /// <summary>Private constructor that fills the dialog text.</summary>
    /// <param name="headline">Short headline.</param>
    /// <param name="message">Message body.</param>
    /// <param name="confirmText">Confirm button label.</param>
    /// <param name="note">Optional footer note.</param>
    private ConfirmWindow(
        string headline,
        string message,
        string confirmText,
        string? note)
        : this()
    {
        HeadlineText.Text = headline;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
        if (!string.IsNullOrWhiteSpace(note))
        {
            NoteText.Text = note;
        }
    }

    /// <summary>Gets a value indicating whether the action was confirmed.</summary>
    public bool Confirmed { get; private set; }

    /// <summary>Shows the dialog and returns the user's choice.</summary>
    /// <param name="owner">Owner window.</param>
    /// <param name="headline">Short question.</param>
    /// <param name="message">Consequence text.</param>
    /// <param name="confirmText">Confirm button label.</param>
    /// <param name="note">Optional footer note replacing the library-state reminder.</param>
    /// <returns>True when the user confirmed.</returns>
    public static async Task<bool> ShowAsync(
        Window owner,
        string headline,
        string message,
        string confirmText,
        string? note = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(headline);
        try
        {
            var dialog = new ConfirmWindow(headline, message, confirmText, note);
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
