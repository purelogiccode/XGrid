using System;
using System.Collections.Generic;
using Avalonia.Input;
using XGrid.Frontend.Avalonia.Models;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the configurable shell shortcut map, conflict detection and repair.</summary>
public sealed class ShortcutSettingsTests
{
    [Fact]
    public void Defaults_AreUniqueAndParseable()
    {
        var settings = new ShortcutSettings();

        var seen = new HashSet<Key>();
        foreach (ShortcutAction action in ShortcutSettings.Actions)
        {
            Assert.True(settings.TryGetKey(action, out Key key), action.ToString());
            Assert.True(seen.Add(key), "Duplicate default key for " + action);
        }

        Assert.True(settings.TryGetKey(ShortcutAction.QuickSave, out Key quickSave));
        Assert.Equal(Key.F6, quickSave);
        Assert.True(settings.TryGetKey(ShortcutAction.ToggleFastForward, out Key fastForward));
        Assert.Equal(Key.Space, fastForward);
    }

    [Fact]
    public void TrySetKey_DetectsConflictsWithoutChangingTheMap()
    {
        var settings = new ShortcutSettings();

        Assert.False(settings.TrySetKey(ShortcutAction.QuickSave, "P", out ShortcutAction? conflict));
        Assert.Equal(ShortcutAction.PauseToggle, conflict);
        Assert.Equal("F6", settings.GetKeyName(ShortcutAction.QuickSave));

        Assert.True(settings.TrySetKey(ShortcutAction.QuickSave, "F1", out conflict));
        Assert.Null(conflict);
        Assert.Equal("F1", settings.GetKeyName(ShortcutAction.QuickSave));
    }

    [Fact]
    public void TrySetKey_RejectsEscapeAndUnknownNames()
    {
        var settings = new ShortcutSettings();

        Assert.False(settings.TrySetKey(ShortcutAction.PauseToggle, "Escape", out _));
        Assert.False(settings.TrySetKey(ShortcutAction.PauseToggle, "NotAKey", out _));
        Assert.Equal("P", settings.GetKeyName(ShortcutAction.PauseToggle));
    }

    [Fact]
    public void Reset_SwapsWhenTheDefaultIsHeldByAnotherAction()
    {
        var custom = new ShortcutSettings();
        custom.Keys[ShortcutAction.PauseToggle.ToString()] = "F5";
        custom.Keys[ShortcutAction.PowerToggle.ToString()] = "P";

        custom.Reset(ShortcutAction.PowerToggle);

        Assert.Equal("F5", custom.GetKeyName(ShortcutAction.PowerToggle));
        Assert.Equal("P", custom.GetKeyName(ShortcutAction.PauseToggle));
        Assert.Null(custom.FindConflict(ShortcutAction.PowerToggle, "F5"));
    }

    [Fact]
    public void Normalize_RepairsMissingInvalidAndDuplicateEntries()
    {
        var settings = new ShortcutSettings
        {
            Keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [ShortcutAction.PowerToggle.ToString()] = "F5",
                [ShortcutAction.PauseToggle.ToString()] = "F5",
                [ShortcutAction.StepFrame.ToString()] = "not-a-key",
                [ShortcutAction.QuickSave.ToString()] = "Escape",
            },
        };

        settings.Normalize();

        Assert.Equal("F5", settings.GetKeyName(ShortcutAction.PowerToggle));
        Assert.Equal("P", settings.GetKeyName(ShortcutAction.PauseToggle));
        Assert.Equal("F10", settings.GetKeyName(ShortcutAction.StepFrame));
        Assert.Equal("F6", settings.GetKeyName(ShortcutAction.QuickSave));
        Assert.Equal("F7", settings.GetKeyName(ShortcutAction.QuickLoad));
        Assert.Equal("F8", settings.GetKeyName(ShortcutAction.SaveScreenshot));
        Assert.Equal("F9", settings.GetKeyName(ShortcutAction.ToggleRecording));
        Assert.Equal("F11", settings.GetKeyName(ShortcutAction.ToggleFullscreen));
        Assert.Equal("Space", settings.GetKeyName(ShortcutAction.ToggleFastForward));
    }

    [Fact]
    public void TryMatch_ResolvesBoundKeysAndIgnoresUnboundActions()
    {
        var settings = new ShortcutSettings();
        settings.Keys[ShortcutAction.SaveScreenshot.ToString()] = string.Empty;

        Assert.True(settings.TryMatch(Key.P, out ShortcutAction pause));
        Assert.Equal(ShortcutAction.PauseToggle, pause);
        Assert.False(settings.TryMatch(Key.F8, out _));
        Assert.False(settings.TryMatch(Key.Escape, out _));
    }

    [Fact]
    public void Clone_IsIndependentAndResetAllRestoresDefaults()
    {
        var settings = new ShortcutSettings();
        Assert.True(settings.TrySetKey(ShortcutAction.QuickSave, "F1", out _));
        ShortcutSettings copy = settings.Clone();
        copy.ResetAll();

        Assert.Equal("F1", settings.GetKeyName(ShortcutAction.QuickSave));
        Assert.Equal("F6", copy.GetKeyName(ShortcutAction.QuickSave));
    }
}
