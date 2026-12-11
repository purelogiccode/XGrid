using Avalonia.Input;
using XGrid.Frontend.Avalonia.ViewModels;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the library keyboard additions on top of native list navigation.</summary>
public sealed class LibraryKeyboardTests
{
    [Theory]
    [InlineData(Key.Enter, KeyModifiers.None, true)]
    [InlineData(Key.Enter, KeyModifiers.Shift, false)]
    [InlineData(Key.Enter, KeyModifiers.Control, false)]
    [InlineData(Key.Space, KeyModifiers.None, false)]
    public void IsLaunchKey_OnlyAcceptsPlainEnter(Key key, KeyModifiers modifiers, bool expected)
    {
        Assert.Equal(expected, LibraryKeyboard.IsLaunchKey(key, modifiers));
    }

    [Theory]
    [InlineData(Key.F10, KeyModifiers.Shift, true)]
    [InlineData(Key.F10, KeyModifiers.None, false)]
    [InlineData(Key.Apps, KeyModifiers.None, true)]
    [InlineData(Key.F10, KeyModifiers.Shift | KeyModifiers.Control, true)]
    [InlineData(Key.Escape, KeyModifiers.None, false)]
    public void OpensContextMenu_AcceptsShiftF10AndMenuKey(Key key, KeyModifiers modifiers, bool expected)
    {
        Assert.Equal(expected, LibraryKeyboard.OpensContextMenu(key, modifiers));
    }
}
