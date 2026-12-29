using System;
using System.Collections.Generic;

namespace XGrid.Input;

/// <summary>Which emulated stick the mouse moves, or off.</summary>
public enum MouseStickTarget
{
    /// <summary>The mouse does not move a stick.</summary>
    Off,

    /// <summary>Mouse motion pushes the left stick.</summary>
    Left,

    /// <summary>Mouse motion pushes the right stick.</summary>
    Right,
}

/// <summary>Static metadata and persistence keys for <see cref="MouseStickTarget"/>.</summary>
public static class MouseStickTargets
{
    /// <summary>Every target, in the order the settings UI lists them.</summary>
    public static IReadOnlyList<MouseStickTarget> All { get; } = Enum.GetValues<MouseStickTarget>();

    /// <summary>Returns the lower-case key stored in <c>settings.json</c>.</summary>
    /// <param name="target">Mouse stick target.</param>
    public static string Key(MouseStickTarget target)
    {
        return target switch
        {
            MouseStickTarget.Left => "left",
            MouseStickTarget.Right => "right",
            _ => "off",
        };
    }

    /// <summary>Returns a short display label for the target.</summary>
    /// <param name="target">Mouse stick target.</param>
    public static string DisplayName(MouseStickTarget target)
    {
        return target switch
        {
            MouseStickTarget.Left => "Left stick",
            MouseStickTarget.Right => "Right stick",
            _ => "Off",
        };
    }

    /// <summary>Parses a stored mouse stick key or enum name.</summary>
    /// <param name="name">Stored value.</param>
    /// <param name="target">Parsed target.</param>
    public static bool TryParse(string? name, out MouseStickTarget target)
    {
        target = MouseStickTarget.Off;
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        string value = name.Trim();
        if (string.Equals(value, "off", StringComparison.OrdinalIgnoreCase))
        {
            target = MouseStickTarget.Off;
            return true;
        }

        if (string.Equals(value, "left", StringComparison.OrdinalIgnoreCase))
        {
            target = MouseStickTarget.Left;
            return true;
        }

        if (string.Equals(value, "right", StringComparison.OrdinalIgnoreCase))
        {
            target = MouseStickTarget.Right;
            return true;
        }

        return false;
    }
}
