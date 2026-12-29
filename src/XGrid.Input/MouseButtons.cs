using System;
using System.Collections.Generic;

namespace XGrid.Input;

/// <summary>The host mouse buttons that can drive pad actions.</summary>
public enum MouseButton
{
    /// <summary>Left button.</summary>
    Left,

    /// <summary>Middle (wheel) button.</summary>
    Middle,

    /// <summary>Right button.</summary>
    Right,

    /// <summary>First extra button (X1).</summary>
    X1,

    /// <summary>Second extra button (X2).</summary>
    X2,
}

/// <summary>Bit mask of held mouse buttons; matches the core's shared-section layout.</summary>
[Flags]
public enum MouseButtonMask : uint
{
    /// <summary>No button held.</summary>
    None = 0,

    /// <summary>Left button.</summary>
    Left = 1u << 0,

    /// <summary>Middle (wheel) button.</summary>
    Middle = 1u << 1,

    /// <summary>Right button.</summary>
    Right = 1u << 2,

    /// <summary>First extra button (X1).</summary>
    X1 = 1u << 3,

    /// <summary>Second extra button (X2).</summary>
    X2 = 1u << 4,

    /// <summary>Every button the core forwards.</summary>
    All = Left | Middle | Right | X1 | X2,
}

/// <summary>Static metadata for <see cref="MouseButton"/>.</summary>
public static class MouseButtons
{
    /// <summary>Every button, in the order the settings UI lists them.</summary>
    public static IReadOnlyList<MouseButton> All { get; } = Enum.GetValues<MouseButton>();

    /// <summary>Returns the bit for a button.</summary>
    /// <param name="button">Mouse button.</param>
    public static MouseButtonMask Mask(MouseButton button)
    {
        return button switch
        {
            MouseButton.Left => MouseButtonMask.Left,
            MouseButton.Middle => MouseButtonMask.Middle,
            MouseButton.Right => MouseButtonMask.Right,
            MouseButton.X1 => MouseButtonMask.X1,
            _ => MouseButtonMask.X2,
        };
    }

    /// <summary>Returns a short display label for the button.</summary>
    /// <param name="button">Mouse button.</param>
    public static string DisplayName(MouseButton button)
    {
        return button switch
        {
            MouseButton.Left => "Left button",
            MouseButton.Middle => "Middle button",
            MouseButton.Right => "Right button",
            MouseButton.X1 => "Back button (X1)",
            _ => "Forward button (X2)",
        };
    }

    /// <summary>Parses a button name written by <see cref="Enum.ToString()"/>.</summary>
    /// <param name="name">Button name.</param>
    /// <param name="button">Parsed button.</param>
    public static bool TryParse(string? name, out MouseButton button)
    {
        button = default;
        return !string.IsNullOrWhiteSpace(name)
            && Enum.TryParse(name, ignoreCase: true, out button)
            && Enum.IsDefined(button);
    }
}
