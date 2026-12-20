using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace XGrid.Frontend.Avalonia.Views;

/// <summary>Cardinal focus movement direction.</summary>
internal enum ShellPadDirection
{
    /// <summary>Toward the top of the window.</summary>
    Up,

    /// <summary>Toward the bottom of the window.</summary>
    Down,

    /// <summary>Toward the left edge.</summary>
    Left,

    /// <summary>Toward the right edge.</summary>
    Right,
}

/// <summary>
/// Focus navigation, activation and dialog cancellation for the shell pad
/// handler. It works on Avalonia's focus manager and controls and never
/// touches keyboard or pointer events, so existing input paths are unchanged.
/// </summary>
internal static class ShellPadFocus
{
    /// <summary>Returns whether the root currently owns the focused element.</summary>
    /// <param name="root">Active window or page.</param>
    /// <param name="focused">Receives the focused element.</param>
    /// <returns>True when a visible enabled descendant is focused.</returns>
    internal static bool HasValidFocus(InputElement root, out IInputElement? focused)
    {
        focused = ManagerFor(root)?.GetFocusedElement();
        if (focused is null)
        {
            return false;
        }

        if (!ReferenceEquals(focused, root))
        {
            if (focused is Visual focusedVisual && root is Visual rootVisual)
            {
                if (!focusedVisual.GetSelfAndVisualAncestors().Contains(rootVisual))
                {
                    return false;
                }
            }
        }

        return IsUsable(focused);
    }

    /// <summary>Moves focus one cardinal step inside the root.</summary>
    /// <param name="root">Active window or page.</param>
    /// <param name="direction">Requested direction.</param>
    /// <returns>True when focus moved or a focused control consumed the input.</returns>
    internal static bool Move(InputElement root, ShellPadDirection direction)
    {
        IFocusManager? manager = ManagerFor(root);
        if (manager is null)
        {
            return false;
        }

        if (!HasValidFocus(root, out IInputElement? focused) || focused is null)
        {
            return EnsureFocus(root);
        }

        if (TryAdjustWithDirection(focused, direction))
        {
            return true;
        }

        ListBox? list = focused as ListBox;
        ListBoxItem? item = focused as ListBoxItem
                             ?? (focused is Visual currentVisual
                                 ? currentVisual.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()
                                 : null);
        if (list is null && item is not null)
        {
            list = item.GetVisualAncestors().OfType<ListBox>().FirstOrDefault();
        }

        if (list is not null && focused is ListBox)
        {
            return FocusListSelection(list, preferSelected: true);
        }

        if (list is not null && item is not null)
        {
            ListBoxItem? neighbor = FindListNeighbor(list, item, direction);
            if (neighbor is not null)
            {
                return FocusListItem(list, neighbor);
            }

            IInputElement? next = manager.FindNextElement(
                ToNavigationDirection(direction),
                new FindNextElementOptions
                {
                    FocusedElement = item,
                    SearchRoot = root,
                    IgnoreOcclusivity = true,
                });
            return FocusTarget(list, item, next);
        }

        IInputElement? candidate = manager.FindNextElement(
            ToNavigationDirection(direction),
            new FindNextElementOptions
            {
                FocusedElement = focused,
                SearchRoot = root,
                IgnoreOcclusivity = true,
            });
        if (candidate is null)
        {
            return false;
        }

        if (candidate is ListBoxItem candidateItem)
        {
            ListBox? candidateList = candidateItem.GetVisualAncestors().OfType<ListBox>().FirstOrDefault();
            if (candidateList is not null)
            {
                return FocusListItem(candidateList, candidateItem);
            }
        }

        if (candidate is Visual candidateVisual
            && candidateVisual.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault() is { } nested)
        {
            ListBox? nestedList = nested.GetVisualAncestors().OfType<ListBox>().FirstOrDefault();
            if (nestedList is not null)
            {
                return FocusListItem(nestedList, nested);
            }
        }

        if (candidate is ListBox targetList)
        {
            return FocusListSelection(targetList, preferSelected: true);
        }

        return FocusElement(candidate, NavigationMethod.Directional);
    }

    /// <summary>Focuses a preferred element or the first focusable control in the root.</summary>
    /// <param name="root">Window, panel or page to search.</param>
    /// <param name="preferred">Optional control to focus first.</param>
    /// <returns>True when focus moved.</returns>
    internal static bool EnsureFocus(InputElement root, IInputElement? preferred = null)
    {
        if (preferred is not null && FocusElement(preferred, NavigationMethod.Directional))
        {
            return true;
        }

        if (root is ListBox list)
        {
            return FocusListSelection(list, preferSelected: true);
        }

        IInputElement? first = FocusManager.FindFirstFocusableElement(root);
        if (first is not null && FocusElement(first, NavigationMethod.Directional))
        {
            return true;
        }

        return false;
    }

    /// <summary>Focuses a control with directional navigation so the focus ring is visible.</summary>
    /// <param name="element">Element to focus.</param>
    /// <param name="method">Navigation method recorded on the focus event.</param>
    /// <returns>True when the focus manager accepted the focus.</returns>
    internal static bool FocusElement(IInputElement element, NavigationMethod method)
    {
        if (!IsUsable(element))
        {
            return false;
        }

        IFocusManager? manager = element is InputElement input
            ? ManagerFor(input)
            : null;
        if (manager is null)
        {
            return false;
        }

        bool focused = manager.Focus(element, method);
        if (focused && element is Control control)
        {
            control.BringIntoView();
        }

        return focused;
    }

    /// <summary>Activates the focused control as the A button would.</summary>
    /// <param name="focused">Focused element.</param>
    /// <returns>True when the control handled activation.</returns>
    internal static bool Activate(IInputElement? focused)
    {
        if (focused is not Control control || !control.IsEffectivelyEnabled)
        {
            return false;
        }

        if (focused is RadioButton radio)
        {
            radio.IsChecked = true;
            return true;
        }

        if (focused is ToggleButton toggle)
        {
            if (toggle.Command is { } toggleCommand)
            {
                if (!toggleCommand.CanExecute(toggle.CommandParameter))
                {
                    return true;
                }

                toggleCommand.Execute(toggle.CommandParameter);
                return true;
            }

            toggle.IsChecked = !(toggle.IsChecked ?? false);
            return true;
        }

        if (focused is Button button)
        {
            if (button.Command is { } command)
            {
                if (command.CanExecute(button.CommandParameter))
                {
                    command.Execute(button.CommandParameter);
                }

                return true;
            }

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return true;
        }

        if (focused is ComboBox combo)
        {
            return CycleCombo(combo, 1);
        }

        if (focused is TabItem tab)
        {
            TabControl? tabs = tab.GetVisualAncestors().OfType<TabControl>().FirstOrDefault()
                                ?? tab.Parent as TabControl;
            if (tabs is null)
            {
                return false;
            }

            int index = tabs.IndexFromContainer(tab);
            if (index >= 0)
            {
                tabs.SelectedIndex = index;
            }

            return true;
        }

        return focused is Slider;
    }

    /// <summary>Cancels a dialog with its IsCancel button or closes it as a fallback.</summary>
    /// <param name="dialog">Active dialog window.</param>
    /// <returns>True when the dialog handled the back action.</returns>
    internal static bool CancelDialog(Window dialog)
    {
        if (dialog.FocusManager.GetFocusedElement() is ComboBox { IsDropDownOpen: true } combo)
        {
            combo.IsDropDownOpen = false;
            return true;
        }

        Button? cancel = dialog.GetVisualDescendants()
            .OfType<Button>()
            .FirstOrDefault(button => button.IsCancel && IsUsable(button));
        if (cancel is not null)
        {
            return Activate(cancel);
        }

        dialog.Close();
        return true;
    }

    /// <summary>Focuses the selected item or first item of a list.</summary>
    /// <param name="list">Target list.</param>
    /// <param name="preferSelected">Whether the current selection should be kept.</param>
    /// <returns>True when an item or the list received focus.</returns>
    internal static bool FocusListSelection(ListBox list, bool preferSelected)
    {
        if (!IsUsable(list))
        {
            return false;
        }

        if (list.ItemCount == 0)
        {
            return FocusElement(list, NavigationMethod.Directional);
        }

        object? selected = preferSelected ? list.SelectedItem : null;
        if (selected is null && list.SelectedItems is { Count: > 0 } selectedItems)
        {
            selected = selectedItems[0];
        }

        if (selected is null)
        {
            selected = list.Items[0];
            if (selected is null)
            {
                return FocusElement(list, NavigationMethod.Directional);
            }

            SelectItem(list, selected);
        }

        if (list.ContainerFromItem(selected) is ListBoxItem item)
        {
            return FocusListItem(list, item);
        }

        int index = list.Items.IndexOf(selected);
        if (index < 0)
        {
            index = 0;
            object? first = list.Items[0];
            if (first is null)
            {
                return FocusElement(list, NavigationMethod.Directional);
            }

            selected = first;
            SelectItem(list, selected);
        }

        list.ScrollIntoView(index);
        if (list.ContainerFromItem(selected) is ListBoxItem scrolled)
        {
            return FocusListItem(list, scrolled);
        }

        return FocusElement(list, NavigationMethod.Directional);
    }

    /// <summary>Selects and focuses one item container in a list.</summary>
    /// <param name="list">Owning list.</param>
    /// <param name="item">Item container to focus.</param>
    /// <returns>True when the item received focus.</returns>
    internal static bool FocusListItem(ListBox list, ListBoxItem item)
    {
        if (item.DataContext is { } data)
        {
            SelectItem(list, data);
        }

        int index = list.IndexFromContainer(item);
        if (index >= 0)
        {
            list.ScrollIntoView(index);
        }

        return FocusElement(item, NavigationMethod.Directional);
    }

    private static bool FocusTarget(ListBox list, ListBoxItem currentItem, IInputElement? next)
    {
        if (next is null)
        {
            return false;
        }

        if (next is ListBoxItem nextItem)
        {
            return ReferenceEquals(nextItem, currentItem) || FocusListItem(list, nextItem);
        }

        if (next is Visual nextVisual
            && nextVisual.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault() is { } nested)
        {
            if (ReferenceEquals(nested, currentItem))
            {
                return false;
            }

            return FocusListItem(list, nested);
        }

        return FocusElement(next, NavigationMethod.Directional);
    }

    private static void SelectItem(ListBox list, object data)
    {
        if (list.SelectionMode == SelectionMode.Multiple && list.SelectedItems is { } selected)
        {
            if (selected.Count != 1 || !ReferenceEquals(selected[0], data))
            {
                selected.Clear();
                selected.Add(data);
            }
        }

        list.SelectedItem = data;
    }

    private static ListBoxItem? FindListNeighbor(ListBox list, ListBoxItem current, ShellPadDirection direction)
    {
        if (!TryBounds(list, current, out Rect currentBounds))
        {
            return null;
        }

        double currentX = currentBounds.X + (currentBounds.Width / 2);
        double currentY = currentBounds.Y + (currentBounds.Height / 2);
        ListBoxItem? best = null;
        double bestScore = double.PositiveInfinity;
        foreach (Control container in list.GetRealizedContainers())
        {
            if (container is not ListBoxItem candidate
                || ReferenceEquals(candidate, current)
                || !IsUsable(candidate)
                || !TryBounds(list, candidate, out Rect bounds))
            {
                continue;
            }

            double candidateX = bounds.X + (bounds.Width / 2);
            double candidateY = bounds.Y + (bounds.Height / 2);
            double dx = candidateX - currentX;
            double dy = candidateY - currentY;
            double primary;
            double secondary;
            switch (direction)
            {
                case ShellPadDirection.Right when dx > 4:
                    primary = dx;
                    secondary = Math.Abs(dy);
                    break;
                case ShellPadDirection.Left when dx < -4:
                    primary = -dx;
                    secondary = Math.Abs(dy);
                    break;
                case ShellPadDirection.Down when dy > 4:
                    primary = dy;
                    secondary = Math.Abs(dx);
                    break;
                case ShellPadDirection.Up when dy < -4:
                    primary = -dy;
                    secondary = Math.Abs(dx);
                    break;
                default:
                    continue;
            }

            double score = primary + (secondary * 3);
            if (score < bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }

        return best;
    }

    private static bool TryBounds(ListBox list, Control control, out Rect bounds)
    {
        Point? origin = control.TranslatePoint(new Point(0, 0), list);
        if (origin is { } point)
        {
            bounds = new Rect(point, control.Bounds.Size);
            return true;
        }

        bounds = default;
        return false;
    }

    private static bool TryAdjustWithDirection(IInputElement focused, ShellPadDirection direction)
    {
        if (direction is not (ShellPadDirection.Left or ShellPadDirection.Right))
        {
            return false;
        }

        int delta = direction == ShellPadDirection.Right ? 1 : -1;
        if (focused is Slider slider)
        {
            AdjustSlider(slider, delta);
            return true;
        }

        if (focused is ComboBox combo)
        {
            return CycleCombo(combo, delta);
        }

        return false;
    }

    private static void AdjustSlider(Slider slider, int direction)
    {
        double range = slider.Maximum - slider.Minimum;
        if (range <= 0)
        {
            return;
        }

        double step = slider.TickFrequency > 0
            ? slider.TickFrequency
            : slider.SmallChange > 0
                ? slider.SmallChange
                : range / 20;
        double next = Math.Clamp(slider.Value + (step * direction), slider.Minimum, slider.Maximum);
        if (slider.IsSnapToTickEnabled && slider.TickFrequency > 0)
        {
            double steps = Math.Round((next - slider.Minimum) / slider.TickFrequency);
            next = Math.Clamp(
                slider.Minimum + (steps * slider.TickFrequency),
                slider.Minimum,
                slider.Maximum);
        }

        slider.Value = next;
    }

    private static bool CycleCombo(ComboBox combo, int direction)
    {
        int count = combo.ItemCount;
        if (count == 0)
        {
            return false;
        }

        int current = combo.SelectedIndex;
        int next = current < 0
            ? (direction >= 0 ? 0 : count - 1)
            : ((current + direction) % count + count) % count;
        combo.SelectedIndex = next;
        return true;
    }

    private static NavigationDirection ToNavigationDirection(ShellPadDirection direction)
    {
        return direction switch
        {
            ShellPadDirection.Up => NavigationDirection.Up,
            ShellPadDirection.Down => NavigationDirection.Down,
            ShellPadDirection.Left => NavigationDirection.Left,
            _ => NavigationDirection.Right,
        };
    }

    private static IFocusManager? ManagerFor(InputElement root)
    {
        TopLevel? topLevel = root as TopLevel ?? TopLevel.GetTopLevel(root);
        return topLevel?.FocusManager;
    }

    private static bool IsUsable(IInputElement element)
    {
        if (element is InputElement input && !input.IsEffectivelyEnabled)
        {
            return false;
        }

        if (element is Visual visual && !visual.IsEffectivelyVisible)
        {
            return false;
        }

        return true;
    }
}
