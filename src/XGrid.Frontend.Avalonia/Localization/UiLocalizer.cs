using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using XGrid.Localization;

namespace XGrid.Frontend.Avalonia.Localization;

/// <summary>
/// Applies the selected locale to Avalonia controls without replacing the
/// English literals in every view.
/// </summary>
/// <remarks>
/// The English catalog records each source string, so this pass can translate
/// static labels, menus, headers, placeholders and tooltips by looking them up.
/// Data-bound properties are skipped: their values belong to the view model and
/// must not be frozen by a local set. The original value is remembered per
/// control and property, so switching back to English or to another locale
/// retranslates the same source text.
/// </remarks>
internal static class UiLocalizer
{
    private static readonly ConditionalWeakTable<AvaloniaObject, Dictionary<AvaloniaProperty, LocalizedValue>>
        Originals = new();

    private static readonly List<WeakReference<Control>> LoadedControls = [];

    /// <summary>Translates one control's own presentation properties.</summary>
    /// <param name="control">Control that just loaded or needs refreshing.</param>
    internal static void ApplySelf(Control control)
    {
        ArgumentNullException.ThrowIfNull(control);
        LoadedControls.Add(new WeakReference<Control>(control));
        LocalizeControl(control);
    }

    /// <summary>
    /// Retranslates every control seen since startup, including controls inside
    /// popups that are not part of a window's logical tree.
    /// </summary>
    internal static void RefreshAll()
    {
        var alive = new List<Control>(LoadedControls.Count);
        var seen = new HashSet<Control>(ReferenceEqualityComparer.Instance);
        foreach (WeakReference<Control> reference in LoadedControls)
        {
            if (reference.TryGetTarget(out Control? control) && seen.Add(control))
            {
                alive.Add(control);
                LocalizeControl(control);
            }
        }

        LoadedControls.Clear();
        foreach (Control control in alive)
        {
            LoadedControls.Add(new WeakReference<Control>(control));
        }
    }

    private static void LocalizeControl(Control control)
    {
        switch (control)
        {
            case Window window:
                SetText(window, Window.TitleProperty, window.Title, value => window.Title = value);
                break;
            case TextBlock textBlock:
                SetText(textBlock, TextBlock.TextProperty, textBlock.Text, value => textBlock.Text = value);
                break;
            case TextBox textBox:
                SetText(
                    textBox,
                    TextBox.PlaceholderTextProperty,
                    textBox.PlaceholderText,
                    value => textBox.PlaceholderText = value);
                break;
        }

        if (control is ContentControl contentControl)
        {
            SetObjectText(
                contentControl,
                ContentControl.ContentProperty,
                contentControl.Content,
                value => contentControl.Content = value);
        }

        if (control is HeaderedContentControl headeredContent)
        {
            SetObjectText(
                headeredContent,
                HeaderedContentControl.HeaderProperty,
                headeredContent.Header,
                value => headeredContent.Header = value);
        }

        if (control is HeaderedItemsControl headeredItems)
        {
            SetObjectText(
                headeredItems,
                HeaderedItemsControl.HeaderProperty,
                headeredItems.Header,
                value => headeredItems.Header = value);
        }

        if (ToolTip.GetTip(control) is string tip)
        {
            string translated = Translate(control, ToolTip.TipProperty, tip);
            if (!string.Equals(translated, tip, StringComparison.Ordinal))
            {
                ToolTip.SetTip(control, translated);
            }
        }
    }

    private static void SetText(
        AvaloniaObject target,
        AvaloniaProperty<string?> property,
        string? current,
        Action<string> setter)
    {
        if (string.IsNullOrEmpty(current)
            || BindingOperations.GetBindingExpressionBase(target, property) is not null)
        {
            return;
        }

        string translated = Translate(target, property, current);
        if (!string.Equals(translated, current, StringComparison.Ordinal))
        {
            setter(translated);
        }
    }

    private static void SetObjectText(
        AvaloniaObject target,
        AvaloniaProperty property,
        object? current,
        Action<object> setter)
    {
        if (current is not string text
            || text.Length == 0
            || BindingOperations.GetBindingExpressionBase(target, property) is not null)
        {
            return;
        }

        string translated = Translate(target, property, text);
        if (!string.Equals(translated, text, StringComparison.Ordinal))
        {
            setter(translated);
        }
    }

    private static string Translate(AvaloniaObject target, AvaloniaProperty property, string current)
    {
        if (!Originals.TryGetValue(target, out Dictionary<AvaloniaProperty, LocalizedValue>? values))
        {
            values = [];
            Originals.Add(target, values);
        }

        if (!values.TryGetValue(property, out LocalizedValue? value))
        {
            value = new LocalizedValue(current);
            values.Add(property, value);
        }
        else if (!string.Equals(current, value.Original, StringComparison.Ordinal)
                 && !string.Equals(current, value.Applied, StringComparison.Ordinal))
        {
            // Code replaced the text after the previous pass; treat the new text
            // as the source instead of overwriting it forever.
            value.Original = current;
        }

        value.Applied = Localizer.TranslateText(value.Original);
        return value.Applied;
    }

    private sealed class LocalizedValue
    {
        internal LocalizedValue(string original)
        {
            Original = original;
            Applied = original;
        }

        internal string Original { get; set; }

        internal string Applied { get; set; }
    }
}
