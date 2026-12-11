using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Serilog;

namespace XGrid.Frontend.Avalonia.Views;

/// <summary>
/// A small modal text prompt for library titles, notes and collection names.
/// The dialog returns null on cancel and an empty string when the user clears
/// the value, so callers can distinguish "keep the old value" from "reset".
/// </summary>
public partial class TextPromptWindow : Window
{
    /// <summary>Creates the dialog. Required by the XAML loader.</summary>
    public TextPromptWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            ValueBox.Focus();
            ValueBox.SelectAll();
        };
    }

    private TextPromptWindow(
        string title,
        string prompt,
        string? initial,
        bool multiline,
        string? hint)
        : this()
    {
        Title = title;
        PromptText.Text = prompt;
        ValueBox.Text = initial ?? string.Empty;
        if (multiline)
        {
            ValueBox.AcceptsReturn = true;
            ValueBox.TextWrapping = TextWrapping.Wrap;
            ValueBox.MinHeight = 120;
        }

        if (!string.IsNullOrWhiteSpace(hint))
        {
            HintText.Text = hint;
            HintText.IsVisible = true;
        }
    }

    /// <summary>Gets the confirmed value, or null when the dialog was cancelled.</summary>
    public string? Value { get; private set; }

    /// <summary>Shows the dialog and returns the entered value.</summary>
    /// <param name="owner">Owner window.</param>
    /// <param name="title">Dialog title.</param>
    /// <param name="prompt">Field label.</param>
    /// <param name="initial">Initial value.</param>
    /// <param name="multiline">True for a notes-style multi-line editor.</param>
    /// <param name="hint">Optional supporting text.</param>
    /// <returns>The value, or null when cancelled.</returns>
    public static async Task<string?> ShowAsync(
        Window owner,
        string title,
        string prompt,
        string? initial,
        bool multiline = false,
        string? hint = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        try
        {
            var dialog = new TextPromptWindow(title, prompt, initial, multiline, hint);
            await dialog.ShowDialog(owner).ConfigureAwait(true);
            return dialog.Value;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Error(exception, "The library text prompt failed.");
            throw;
        }
    }

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        Value = ValueBox.Text?.Trim() ?? string.Empty;
        Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e)
    {
        Value = null;
        Close();
    }
}
