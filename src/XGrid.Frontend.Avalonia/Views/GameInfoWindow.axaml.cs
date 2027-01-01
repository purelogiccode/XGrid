using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Frontend.Avalonia.ViewModels;

namespace XGrid.Frontend.Avalonia.Views;

/// <summary>
/// Read-only game information panel: identity, path, size, metadata, play time,
/// notes, cover provenance and the render smoke-test result.
/// </summary>
public partial class GameInfoWindow : Window
{
    private readonly GameListItem? _item;
    private readonly MainWindowViewModel? _shell;

    /// <summary>Creates the dialog. Required by the XAML loader.</summary>
    public GameInfoWindow()
    {
        InitializeComponent();
    }

    /// <summary>Creates the panel for one library item.</summary>
    /// <param name="item">Game to inspect.</param>
    /// <param name="shell">Shell used for the running-title check and result messages.</param>
    public GameInfoWindow(GameListItem item, MainWindowViewModel shell)
        : this()
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(shell);
        DataContext = item;
        _item = item;
        _shell = shell;
        Title = "Game information - " + item.Title;
        TitleCatalog = new TitlePatchCatalogViewModel(
            item.Game.TitleId,
            item.Game.XbeVersion,
            shell.PatchCatalog,
            shell);
        HasTitleCatalog = true;
        TitleCheats = new TitleCheatsViewModel(shell, item.Game, item.Title);
        HasTitleCheats = true;
        TitleTexturePacks = new TitleTexturePacksViewModel(shell, item.Game, item.Title);
        HasTitleTexturePacks = true;
        TitleCache = new TitleShaderCacheViewModel(
            item.Game.TitleId,
            item.Path,
            new ShaderCacheMaintenance(Path.Combine(SettingsStore.ResolveDirectory(), "xemu")),
            () => shell.IsRunning
                  && string.Equals(shell.CurrentGame?.Path, item.Path, StringComparison.OrdinalIgnoreCase),
            message =>
            {
                shell.ShowToast(message);
                shell.AddLog(LogLevel.Info, message, category: LogCategory.Display);
            },
            () => shell.GetRunningCoreStatisticsForTitle(item.Game.TitleId, item.Path));
        HasTitleCache = true;
    }

    /// <summary>Gets the per-title shader-cache panel, or null when the window was created by the XAML loader.</summary>
    public TitleShaderCacheViewModel? TitleCache { get; }

    /// <summary>Gets a value indicating whether the shader-cache panel is available.</summary>
    public bool HasTitleCache { get; }

    /// <summary>Gets the per-title signed patch catalog panel, or null when created by the XAML loader.</summary>
    public TitlePatchCatalogViewModel? TitleCatalog { get; }

    /// <summary>Gets a value indicating whether the patch catalog panel is available.</summary>
    public bool HasTitleCatalog { get; }

    /// <summary>Gets the per-title cheat discovery panel, or null when created by the XAML loader.</summary>
    public TitleCheatsViewModel? TitleCheats { get; }

    /// <summary>Gets a value indicating whether the per-title cheat panel is available.</summary>
    public bool HasTitleCheats { get; }

    /// <summary>Gets the per-title texture pack panel, or null when created by the XAML loader.</summary>
    public TitleTexturePacksViewModel? TitleTexturePacks { get; }

    /// <summary>Gets a value indicating whether the per-title texture pack panel is available.</summary>
    public bool HasTitleTexturePacks { get; }

    private void OnClose(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    private async void OnOpenPerGameSettings(object? sender, RoutedEventArgs e)
    {
        if (_item is not null && _shell is not null)
        {
            await _shell.OpenPerGameSettingsAsync(_item.Game, this);
        }
    }

    private void OnUseRecommendedCore(object? sender, RoutedEventArgs e)
    {
        if (_item is { CoreRecommendation: { } recommendation }
            && _shell is not null
            && _shell.SetPerGameCoreOverride(_item.Game, recommendation.Core)
            && sender is Button button)
        {
            button.IsEnabled = false;
        }
    }
}
