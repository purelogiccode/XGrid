using Avalonia.Input;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>
/// Keyboard rules for the library list. Arrow, Home and End movement is left to
/// the Avalonia list control; this helper pins the keys the page adds: Enter to
/// launch and Shift+F10 or the Menu key to open the card context menu.
/// </summary>
public static class LibraryKeyboard
{
    /// <summary>Returns whether a key launches the selected game.</summary>
    /// <param name="key">Pressed key.</param>
    /// <param name="modifiers">Active modifiers.</param>
    /// <returns>True for plain Enter.</returns>
    public static bool IsLaunchKey(Key key, KeyModifiers modifiers)
    {
        return key == Key.Enter
               && (modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift))
               == KeyModifiers.None;
    }

    /// <summary>Returns whether a key opens the selected card's context menu.</summary>
    /// <param name="key">Pressed key.</param>
    /// <param name="modifiers">Active modifiers.</param>
    /// <returns>True for Shift+F10 or the dedicated Menu key.</returns>
    public static bool OpensContextMenu(Key key, KeyModifiers modifiers)
    {
        return key == Key.Apps
               || (key == Key.F10 && (modifiers & KeyModifiers.Shift) != KeyModifiers.None);
    }
}
