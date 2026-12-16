using System;
using System.Collections.Generic;
using Avalonia.Input;
using XGrid.Frontend.Avalonia.Services;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>Shell actions that can be bound to one keyboard shortcut.</summary>
public enum ShortcutAction
{
    /// <summary>Power the console on or off (default F5).</summary>
    PowerToggle,

    /// <summary>Pause or resume the console (default P).</summary>
    PauseToggle,

    /// <summary>Advance one frame while paused (default F10).</summary>
    StepFrame,

    /// <summary>Write the selected save-state slot (default F6).</summary>
    QuickSave,

    /// <summary>Restore the selected save-state slot (default F7).</summary>
    QuickLoad,

    /// <summary>Save a screenshot (default F8).</summary>
    SaveScreenshot,

    /// <summary>Start or stop core-side video recording (default F9).</summary>
    ToggleRecording,

    /// <summary>Toggle fullscreen on the game window or shell (default F11).</summary>
    ToggleFullscreen,

    /// <summary>Cycles fast-forward 4x -> 8x -> normal (default Space).</summary>
    ToggleFastForward,
}

/// <summary>
/// The configurable shell shortcut map. Each action stores one Avalonia key
/// name; <see cref="Normalize"/> repairs missing, invalid and conflicting
/// entries without ever leaving two actions on the same key.
/// </summary>
public sealed class ShortcutSettings
{
    /// <summary>The actions in display and matching order.</summary>
    public static IReadOnlyList<ShortcutAction> Actions { get; } =
    [
        ShortcutAction.PowerToggle,
        ShortcutAction.PauseToggle,
        ShortcutAction.StepFrame,
        ShortcutAction.QuickSave,
        ShortcutAction.QuickLoad,
        ShortcutAction.SaveScreenshot,
        ShortcutAction.ToggleRecording,
        ShortcutAction.ToggleFullscreen,
        ShortcutAction.ToggleFastForward,
    ];

    /// <summary>Gets or sets the action-name to key-name map.</summary>
    public Dictionary<string, string> Keys { get; set; } = CreateDefaults();

    /// <summary>Returns the shipped key name for one action.</summary>
    /// <param name="action">Shortcut action.</param>
    /// <returns>The default key name.</returns>
    public static string DefaultKeyName(ShortcutAction action)
    {
        return action switch
        {
            ShortcutAction.PowerToggle => "F5",
            ShortcutAction.PauseToggle => "P",
            ShortcutAction.StepFrame => "F10",
            ShortcutAction.QuickSave => "F6",
            ShortcutAction.QuickLoad => "F7",
            ShortcutAction.SaveScreenshot => "F8",
            ShortcutAction.ToggleRecording => "F9",
            ShortcutAction.ToggleFullscreen => "F11",
            ShortcutAction.ToggleFastForward => "Space",
            _ => string.Empty,
        };
    }

    /// <summary>Creates a fresh default shortcut map.</summary>
    /// <returns>The default map.</returns>
    public static Dictionary<string, string> CreateDefaults()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (ShortcutAction action in Actions)
        {
            map[action.ToString()] = DefaultKeyName(action);
        }

        return map;
    }

    /// <summary>Creates an independent copy of this map.</summary>
    /// <returns>The cloned settings.</returns>
    public ShortcutSettings Clone()
    {
        return new ShortcutSettings
        {
            Keys = new Dictionary<string, string>(Keys, StringComparer.OrdinalIgnoreCase),
        };
    }

    /// <summary>Repairs missing, invalid and conflicting entries.</summary>
    public void Normalize()
    {
        Dictionary<string, string> stored = NullSafe.Value(
            Keys,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var repaired = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (ShortcutAction action in Actions)
        {
            string name = action.ToString();
            string candidate = stored.TryGetValue(name, out string? value)
                ? NormalizeKeyName(value)
                : string.Empty;
            if (candidate.Length > 0 && used.Add(candidate))
            {
                repaired[name] = candidate;
                continue;
            }

            string fallback = NormalizeKeyName(DefaultKeyName(action));
            if (fallback.Length > 0 && used.Add(fallback))
            {
                repaired[name] = fallback;
            }
            else
            {
                // Every fallback conflicts only if the map was hand-edited into
                // an impossible state; leave the action unbound instead.
                repaired[name] = string.Empty;
            }
        }

        Keys = repaired;
    }

    /// <summary>Gets the stored key name for one action, or an empty string when unbound.</summary>
    /// <param name="action">Shortcut action.</param>
    /// <returns>The stored key name.</returns>
    public string GetKeyName(ShortcutAction action)
    {
        Dictionary<string, string> keys = NullSafe.Value(
            Keys,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        if (keys.TryGetValue(action.ToString(), out string? value) && value is { Length: > 0 })
        {
            return value;
        }

        return string.Empty;
    }

    /// <summary>Gets the parsed key for one action.</summary>
    /// <param name="action">Shortcut action.</param>
    /// <param name="key">Receives the parsed key.</param>
    /// <returns>True when the action has a valid key.</returns>
    public bool TryGetKey(ShortcutAction action, out Key key)
    {
        return KeyboardKeys.TryParse(GetKeyName(action), out key);
    }

    /// <summary>Finds another action already using a key.</summary>
    /// <param name="action">Action being changed.</param>
    /// <param name="keyName">Candidate key name.</param>
    /// <returns>The conflicting action, or null when the key is free.</returns>
    public ShortcutAction? FindConflict(ShortcutAction action, string keyName)
    {
        if (!KeyboardKeys.TryParse(keyName, out Key candidate) || candidate == Key.Escape)
        {
            return null;
        }

        foreach (ShortcutAction other in Actions)
        {
            if (other == action)
            {
                continue;
            }

            if (TryGetKey(other, out Key key) && key == candidate)
            {
                return other;
            }
        }

        return null;
    }

    /// <summary>Assigns a key to one action when it is valid and not already used.</summary>
    /// <param name="action">Action being changed.</param>
    /// <param name="keyName">Candidate key name.</param>
    /// <param name="conflict">Receives the conflicting action when the key is taken.</param>
    /// <returns>True when the map now binds the key to the action.</returns>
    public bool TrySetKey(ShortcutAction action, string keyName, out ShortcutAction? conflict)
    {
        conflict = FindConflict(action, keyName);
        if (conflict is not null)
        {
            return false;
        }

        string normalized = NormalizeKeyName(keyName);
        if (normalized.Length == 0)
        {
            return false;
        }

        Keys[action.ToString()] = normalized;
        return true;
    }

    /// <summary>Restores one action to its default key.</summary>
    /// <param name="action">Action to reset.</param>
    public void Reset(ShortcutAction action)
    {
        string fallback = DefaultKeyName(action);
        ShortcutAction? conflict = FindConflict(action, fallback);
        if (conflict is not null)
        {
            // Swap the two actions so the requested default is restored and no
            // duplicate is created.
            string oldName = GetKeyName(action);
            Keys[action.ToString()] = fallback;
            Keys[conflict.Value.ToString()] = oldName;
            return;
        }

        Keys[action.ToString()] = fallback;
    }

    /// <summary>Restores every action to its shipped default.</summary>
    public void ResetAll()
    {
        Keys = CreateDefaults();
    }

    /// <summary>Finds the action bound to a key.</summary>
    /// <param name="key">Pressed key.</param>
    /// <param name="action">Receives the matching action.</param>
    /// <returns>True when an action uses the key.</returns>
    public bool TryMatch(Key key, out ShortcutAction action)
    {
        foreach (ShortcutAction candidate in Actions)
        {
            if (TryGetKey(candidate, out Key bound) && bound == key)
            {
                action = candidate;
                return true;
            }
        }

        action = default;
        return false;
    }

    /// <summary>Returns true when the action is bound to the key.</summary>
    /// <param name="action">Shortcut action.</param>
    /// <param name="key">Pressed key.</param>
    /// <returns>True when the action uses the key.</returns>
    public bool Matches(ShortcutAction action, Key key)
    {
        return TryGetKey(action, out Key bound) && bound == key;
    }

    private static string NormalizeKeyName(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        return KeyboardKeys.TryParse(text, out Key key) && key != Key.Escape
            ? KeyboardKeys.Format(key)
            : string.Empty;
    }
}
