using System;
using System.ComponentModel;
using System.Linq;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.ViewModels;

namespace XGrid.Frontend.Avalonia.Views;

/// <summary>Game library.</summary>
public partial class LibraryView : UserControl
{
    private const double CouchCardWidth = 280;

    private LibraryViewModel? _subscribedViewModel;

    /// <summary>Creates the library view.</summary>
    public LibraryView()
    {
        InitializeComponent();
        Resources["LibraryCardWidth"] = 176d;
        Resources["LibraryCardImageHeight"] = Math.Round(176 * 1.36);
        Loaded += OnLoaded;
        DataContextChanged += OnDataContextChanged;
        // ListBoxItem marks right-button presses handled while it selects the
        // card, so the card menu needs the handled-events path to see them.
        GridLibraryList.AddHandler(
            InputElement.PointerPressedEvent,
            OnLibraryPointerPressed,
            RoutingStrategies.Bubble,
            handledEventsToo: true);
        ListLibraryList.AddHandler(
            InputElement.PointerPressedEvent,
            OnLibraryPointerPressed,
            RoutingStrategies.Bubble,
            handledEventsToo: true);
        GridLibraryList.AddHandler(ScrollViewer.ScrollChangedEvent, OnLibraryScrollChanged);
        ListLibraryList.AddHandler(ScrollViewer.ScrollChangedEvent, OnLibraryScrollChanged);
    }

    /// <summary>Gets the game menu most recently opened, for UI tests.</summary>
    internal ContextMenu? LastOpenedContextMenu { get; private set; }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (DataContext is LibraryViewModel viewModel)
        {
            ApplyCardSize(viewModel);
        }
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_subscribedViewModel is not null)
        {
            _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _subscribedViewModel = DataContext as LibraryViewModel;
        if (_subscribedViewModel is not null)
        {
            _subscribedViewModel.PropertyChanged += OnViewModelPropertyChanged;
            ApplyCardSize(_subscribedViewModel);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is LibraryViewModel viewModel
            && string.Equals(e.PropertyName, nameof(LibraryViewModel.IsCouchLayout), StringComparison.Ordinal))
        {
            ApplyCardSize(viewModel);
        }
    }

    private void OnIconSizeValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (DataContext is LibraryViewModel { IsCouchLayout: true } viewModel)
        {
            ApplyCardSize(viewModel);
            return;
        }

        ApplyCardSize(e.NewValue);
    }

    private void ApplyCardSize(LibraryViewModel viewModel)
    {
        ApplyCardSize(viewModel.IsCouchLayout ? CouchCardWidth : viewModel.IconSize);
    }

    private void ApplyCardSize(double width)
    {
        Resources["LibraryCardWidth"] = width;
        Resources["LibraryCardImageHeight"] = Math.Round(width * 1.36);
    }

    /// <summary>Focuses the selected card or the first game for pad input.</summary>
    internal bool FocusDefaultPadTarget()
    {
        if (DataContext is not LibraryViewModel viewModel)
        {
            return false;
        }

        ListBox? list = VisibleGameList(viewModel);
        if (list is not null && list.ItemCount > 0)
        {
            return ShellPadFocus.FocusListSelection(list, preferSelected: true);
        }

        if (viewModel.ShowActionMenu && CouchActionMenuPanel.IsVisible)
        {
            return ShellPadFocus.EnsureFocus(CouchActionMenuPanel);
        }

        return ShellPadFocus.EnsureFocus(this);
    }

    /// <summary>Opens or focuses the short action menu from the pad.</summary>
    internal bool TogglePadActionMenu()
    {
        if (DataContext is not LibraryViewModel viewModel)
        {
            return false;
        }

        if (viewModel.IsCouchLayout)
        {
            return ShellPadFocus.EnsureFocus(CouchActionMenuPanel);
        }

        if (viewModel.IsActionMenuOpen)
        {
            viewModel.IsActionMenuOpen = false;
            return FocusDefaultPadTarget();
        }

        viewModel.IsActionMenuOpen = true;
        return ShellPadFocus.EnsureFocus(CouchActionMenuPanel);
    }

    /// <summary>Shows and focuses the short action menu for the next-section button.</summary>
    internal bool FocusPadActionMenu()
    {
        if (DataContext is not LibraryViewModel viewModel)
        {
            return false;
        }

        viewModel.IsActionMenuOpen = true;
        if (viewModel.ShowActionMenu)
        {
            return ShellPadFocus.EnsureFocus(CouchActionMenuPanel);
        }

        return FocusDefaultPadTarget();
    }

    /// <summary>Closes the temporary action menu in the standard layout.</summary>
    internal bool ClosePadActionMenu()
    {
        if (DataContext is not LibraryViewModel viewModel
            || viewModel.IsCouchLayout
            || !viewModel.IsActionMenuOpen)
        {
            return false;
        }

        viewModel.IsActionMenuOpen = false;
        return FocusDefaultPadTarget();
    }

    /// <summary>Launches the focused library card on the A button.</summary>
    internal bool TryAcceptFocusedPad(IInputElement? focused)
    {
        if (DataContext is not LibraryViewModel viewModel
            || focused is not ListBoxItem item
            || item.DataContext is not GameListItem game)
        {
            return false;
        }

        bool inGrid = ReferenceEquals(GridLibraryList.ContainerFromItem(game), item);
        bool inList = ReferenceEquals(ListLibraryList.ContainerFromItem(game), item);
        if (!inGrid && !inList)
        {
            return false;
        }

        viewModel.SelectForContext(game);
        viewModel.LaunchSelectedCommand.Execute(null);
        return true;
    }

    private ListBox? VisibleGameList(LibraryViewModel viewModel)
    {
        if (viewModel.ShowGameTiles)
        {
            return GridLibraryList;
        }

        return viewModel.ShowGameRows ? ListLibraryList : null;
    }

    private void OnLibraryScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (DataContext is not LibraryViewModel viewModel)
        {
            return;
        }

        ScrollViewer? viewer = e.Source as ScrollViewer;
        if (viewer is null && sender is ListBox list)
        {
            viewer = list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        }

        if (viewer is not null)
        {
            viewModel.EnsureMoreItems(viewer.Offset.Y, viewer.Viewport.Height, viewer.Extent.Height);
        }
    }

    private void OnLibrarySelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is not LibraryViewModel viewModel || sender is not ListBox list)
        {
            return;
        }

        viewModel.SetSelection(
            list.SelectedItems is { } selected
                ? selected.OfType<GameListItem>()
                : []);
    }

    private void OnGameDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not LibraryViewModel viewModel)
        {
            return;
        }

        if (sender is ListBox list && FindItem(e.Source as Visual) is { } item)
        {
            SelectSingle(list, item, viewModel);
        }

        viewModel.LaunchSelectedCommand.Execute(null);
        e.Handled = true;
    }

    private void OnGameKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not LibraryViewModel viewModel || sender is not ListBox list)
        {
            return;
        }

        if (LibraryKeyboard.OpensContextMenu(e.Key, e.KeyModifiers))
        {
            if (viewModel.SelectedGame is not null)
            {
                ShowGameMenu(list, viewModel);
                e.Handled = true;
            }

            return;
        }

        if (!LibraryKeyboard.IsLaunchKey(e.Key, e.KeyModifiers))
        {
            return;
        }

        viewModel.LaunchSelectedCommand.Execute(null);
        e.Handled = true;
    }

    private void OnLibraryPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not LibraryViewModel viewModel || sender is not ListBox list)
        {
            return;
        }

        if (!e.GetCurrentPoint(list).Properties.IsRightButtonPressed)
        {
            return;
        }

        if (FindItem(e.Source as Visual) is not { } item)
        {
            return;
        }

        if (list.SelectedItems is { } selected && !selected.Contains(item))
        {
            selected.Clear();
            selected.Add(item);
        }

        viewModel.SelectForContext(item);
        ShowGameMenu(list, viewModel);
        e.Handled = true;
    }

    private void OnLibraryPointerEntered(object? sender, PointerEventArgs e)
    {
        if (FindItem(e.Source as Visual) is { } item)
        {
            item.EnsureHoverPreviewLoaded();
        }
    }

    private static GameListItem? FindItem(Visual? source)
    {
        return source?
            .GetSelfAndVisualAncestors()
            .OfType<ListBoxItem>()
            .FirstOrDefault()?
            .DataContext as GameListItem;
    }

    private static void SelectSingle(ListBox list, GameListItem item, LibraryViewModel viewModel)
    {
        if (list.SelectedItems is { } selected)
        {
            selected.Clear();
            selected.Add(item);
        }

        list.SelectedItem = item;
        viewModel.SelectForContext(item);
    }

    private void ShowGameMenu(ListBox list, LibraryViewModel viewModel)
    {
        GameListItem? game = viewModel.SelectedGame;
        if (game is null)
        {
            return;
        }

        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
        menu.Items.Add(Item("Launch / Resume", viewModel.LaunchSelectedCommand));
        menu.Items.Add(Item("Game info…", viewModel.ShowGameInfoCommand));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Set cover…", viewModel.SetCoverCommand));
        menu.Items.Add(Item(
            "Remove custom cover",
            viewModel.RemoveCustomCoverCommand,
            game.HasCustomCover));
        menu.Items.Add(Item("Rename…", viewModel.RenameGameCommand));
        menu.Items.Add(Item("Notes…", viewModel.EditNotesCommand));
        if (game.HasCustomTitle)
        {
            menu.Items.Add(Item("Reset display title", viewModel.ResetCustomTitleCommand));
        }

        if (game.HasNotes)
        {
            menu.Items.Add(Item("Clear notes", viewModel.ClearNotesCommand));
        }

        var collections = new MenuItem { Header = "Add to collection", IsEnabled = viewModel.Collections.Count > 0 };
        foreach (GameSet collection in viewModel.Collections)
        {
            collections.Items.Add(Item(
                collection.Name,
                viewModel.AddSelectedToCollectionCommand,
                collection));
        }

        if (viewModel.Collections.Count == 0)
        {
            collections.Items.Add(new MenuItem { Header = "No collections yet", IsEnabled = false });
        }

        var removeCollection = new MenuItem
        {
            Header = "Remove from collection",
            IsEnabled = game.CollectionCount > 0,
        };
        foreach (GameSet collection in viewModel.Collections)
        {
            if (game.IsInCollection(collection.Id))
            {
                removeCollection.Items.Add(Item(
                    collection.Name,
                    viewModel.RemoveSelectedFromCollectionCommand,
                    collection));
            }
        }

        if (!removeCollection.IsEnabled)
        {
            removeCollection.Items.Add(new MenuItem { Header = "Not in a collection", IsEnabled = false });
        }

        var collectionMenu = new MenuItem { Header = "Collections" };
        collectionMenu.Items.Add(collections);
        collectionMenu.Items.Add(removeCollection);
        collectionMenu.Items.Add(Item("New collection…", viewModel.NewCollectionCommand));
        if (viewModel.HasCurrentCollection)
        {
            collectionMenu.Items.Add(Item(
                "Remove from " + viewModel.CurrentCollection?.Name,
                viewModel.RemoveSelectedFromCurrentCollectionCommand));
        }

        menu.Items.Add(collectionMenu);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(game.CompletedActionText, viewModel.ToggleCompletedCommand));
        menu.Items.Add(Item(game.BrokenActionText, viewModel.ToggleBrokenCommand));
        menu.Items.Add(Item(game.HiddenActionText, viewModel.ToggleHiddenCommand));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Open folder", viewModel.OpenSelectedFolderCommand));
        menu.Items.Add(Item(
            "Copy title ID",
            viewModel.CopyTitleIdCommand,
            game.HasDistinctTitleId));
        menu.Items.Add(Item("Copy path", viewModel.CopyPathCommand));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Reset play time", viewModel.ResetSelectedPlayTimeCommand));
        menu.Items.Add(Item("Game settings...", viewModel.OpenGameSettingsCommand));
        string? coreOverride = viewModel.GetSelectedCoreOverride();
        var coreMenu = new MenuItem { Header = "Core" };
        coreMenu.Items.Add(Item(
            CoreMenuLabel("Inherit global core", coreOverride is null),
            viewModel.SetGameCoreOverrideCommand,
            string.Empty));
        coreMenu.Items.Add(Item(
            CoreMenuLabel(EmulatorSettings.LleCoreLabel, string.Equals(coreOverride, "xgrid", StringComparison.OrdinalIgnoreCase)),
            viewModel.SetGameCoreOverrideCommand,
            "xgrid"));
        coreMenu.Items.Add(Item(
            CoreMenuLabel(EmulatorSettings.HleCoreLabel, string.Equals(coreOverride, "xbased", StringComparison.OrdinalIgnoreCase)),
            viewModel.SetGameCoreOverrideCommand,
            "xbased"));
        menu.Items.Add(coreMenu);
        menu.Items.Add(BuildSaveStateMenu(viewModel, game));
        menu.Items.Add(Item(
            "Manage patches",
            new RelayCommand(() => viewModel.ManagePatchesForSelected())));
        menu.Items.Add(Item(
            "Memory and cheats",
            new RelayCommand(() => viewModel.ManageMemoryForSelected())));
        menu.Items.Add(Item("Clear shader cache", viewModel.ClearSelectedShaderCacheCommand));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Create desktop shortcut", viewModel.CreateDesktopShortcutCommand));
        menu.Items.Add(Item("Create Start-menu shortcut", viewModel.CreateStartMenuShortcutCommand));
        menu.Items.Add(Item("Create Steam shortcut", viewModel.CreateSteamShortcutCommand));

        LastOpenedContextMenu = menu;
        menu.Open(list);
    }

    private static MenuItem BuildSaveStateMenu(LibraryViewModel viewModel, GameListItem game)
    {
        var menu = new MenuItem { Header = "Save states" };
        SaveStateEntry? last = viewModel.Shell.FindLastSaveState(game.Game);
        menu.Items.Add(Item(
            "Boot with last save state",
            new RelayCommand(() =>
            {
                SaveStateEntry? entry = viewModel.Shell.FindLastSaveState(game.Game);
                if (entry is not null)
                {
                    viewModel.Shell.BootWithSaveState(game.Game, entry);
                }
            }),
            last is not null));
        menu.Items.Add(Item(
            "Choose save state…",
            new RelayCommand(() => viewModel.Shell.ShowSaveStates(game.Game))));
        menu.Items.Add(new Separator());

        var save = new MenuItem { Header = "Save to slot" };
        var load = new MenuItem { Header = "Load from slot" };
        var delete = new MenuItem { Header = "Delete slot" };
        for (int slot = 1; slot <= SaveStateRunner.SlotCount; slot++)
        {
            int number = slot;
            save.Items.Add(Item(
                "Slot " + slot.ToString(System.Globalization.CultureInfo.InvariantCulture),
                new RelayCommand(() => viewModel.SaveGameStateToSlot(number))));
            load.Items.Add(Item(
                "Slot " + slot.ToString(System.Globalization.CultureInfo.InvariantCulture),
                new RelayCommand(() => viewModel.LoadGameStateFromSlot(number))));
            delete.Items.Add(Item(
                "Slot " + slot.ToString(System.Globalization.CultureInfo.InvariantCulture),
                new RelayCommand(() => viewModel.DeleteGameStateInSlot(number))));
        }

        menu.Items.Add(save);
        menu.Items.Add(load);
        menu.Items.Add(delete);
        return menu;
    }

    private static string CoreMenuLabel(string text, bool selected)
    {
        return selected ? "✓ " + text : "    " + text;
    }

    private static MenuItem Item(string header, ICommand command, bool enabled = true)
    {
        var item = new MenuItem
        {
            Header = header,
            Command = command,
            IsEnabled = enabled,
        };
        ToolTip.SetTip(item, header);
        return item;
    }

    private static MenuItem Item(string header, ICommand command, object? parameter)
    {
        var item = new MenuItem
        {
            Header = header,
            Command = command,
            CommandParameter = parameter,
        };
        ToolTip.SetTip(item, header);
        return item;
    }
}
