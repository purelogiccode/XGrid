using System;
using System.Collections.Generic;
using System.Linq;
using XGrid.Input;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>Shared option lists for the input settings and per-title input editor.</summary>
internal static class InputChoices
{
    /// <summary>Gets the mouse stick choices.</summary>
    public static IReadOnlyList<KeyedOption> MouseStickOptions { get; } =
    [
        new KeyedOption("off", "Off"),
        new KeyedOption("left", "Left stick"),
        new KeyedOption("right", "Right stick"),
    ];

    /// <summary>Gets the mouse button choices for one action, starting with None.</summary>
    public static IReadOnlyList<KeyedOption> MouseButtonOptions { get; } =
    [
        new KeyedOption(string.Empty, "None"),
        .. MouseButtons.All.Select(button => new KeyedOption(button.ToString(), MouseButtons.DisplayName(button))),
    ];

    /// <summary>Selects the option matching a stored mouse stick value.</summary>
    /// <param name="value">Stored mouse stick key.</param>
    public static KeyedOption SelectMouseStick(string? value)
    {
        string key = MouseStickTargets.TryParse(value, out MouseStickTarget target)
            ? MouseStickTargets.Key(target)
            : MouseStickTargets.Key(MouseStickTarget.Off);
        return MouseStickOptions.FirstOrDefault(option => string.Equals(option.Key, key, StringComparison.Ordinal))
               ?? MouseStickOptions[0];
    }
}
