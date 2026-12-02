using CommunityToolkit.Mvvm.ComponentModel;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>
/// Text for the prompt shown after repeated unexpected core exits. The dialog
/// lets the user choose the conservative renderer/audio path or clear the crash
/// marker and start normally.
/// </summary>
public sealed class SafeModeViewModel : ObservableObject
{
    /// <summary>Creates the prompt text.</summary>
    /// <param name="lastLaunchSummary">Description of the last failed launch, or null.</param>
    public SafeModeViewModel(string? lastLaunchSummary)
    {
        Detail = string.IsNullOrWhiteSpace(lastLaunchSummary)
            ? string.Empty
            : "The last launch was: " + lastLaunchSummary;
        HasDetail = Detail.Length > 0;
    }

    /// <summary>Gets the window title.</summary>
    public string WindowTitle { get; } = "Start XGrid safely";

    /// <summary>Gets the heading.</summary>
    public string Heading { get; } = "XGrid did not shut down cleanly twice";

    /// <summary>Gets the explanation.</summary>
    public string Body { get; } =
        "The last launches ended unexpectedly. Safe mode uses the OpenGL renderer and null audio so a graphics or audio driver cannot prevent the console from starting.";

    /// <summary>Gets the last-launch detail, or an empty string.</summary>
    public string Detail { get; }

    /// <summary>Gets a value indicating whether <see cref="Detail"/> should be shown.</summary>
    public bool HasDetail { get; }

    /// <summary>Gets the safe-mode button label.</summary>
    public string SafeModeLabel { get; } = "Start in safe mode";

    /// <summary>Gets the normal button label.</summary>
    public string NormalLabel { get; } = "Start normally";

    /// <summary>Gets the note below the buttons.</summary>
    public string Note { get; } =
        "Start normally clears the crash marker. Safe mode lasts for this launch only; a clean stop resets the count.";
}
