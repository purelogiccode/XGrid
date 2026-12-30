using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services.TexturePacks;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>One texture pack folder row shown on the game information panel.</summary>
public sealed class TitleTexturePackItem : ObservableObject
{
    private readonly TitleTexturePacksViewModel _owner;
    private readonly TexturePackEntry _entry;
    private bool _enabled;
    private bool _changing;

    internal TitleTexturePackItem(
        TitleTexturePacksViewModel owner,
        TexturePackEntry entry,
        bool enabled)
    {
        _owner = owner;
        _entry = entry;
        _enabled = enabled;
    }

    /// <summary>Gets the folder name used in the selection file.</summary>
    public string FolderName => _entry.FolderName;

    /// <summary>Gets the display name from metadata or the folder name.</summary>
    public string Name => _entry.Name;

    /// <summary>Gets the folder name caption.</summary>
    public string FolderText => "Folder: " + _entry.FolderName;

    /// <summary>Gets the number of valid replacement texture files in this pack.</summary>
    public int TextureCount => _entry.TextureCount;

    /// <summary>Gets the replacement texture count and metadata line.</summary>
    public string DetailsText
    {
        get
        {
            var parts = new List<string>
            {
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{_entry.TextureCount} replacement texture(s)"),
            };
            if (_entry.Author.Length > 0)
            {
                parts.Add("by " + _entry.Author);
            }

            if (_entry.Version.Length > 0)
            {
                parts.Add("version " + _entry.Version);
            }

            return string.Join("; ", parts);
        }
    }

    /// <summary>Gets the optional pack description, or an empty string.</summary>
    public string Description => _entry.Description;

    /// <summary>Gets a value indicating whether a description is present.</summary>
    public bool HasDescription => Description.Length > 0;

    /// <summary>Gets readable warnings for this pack, or an empty string.</summary>
    public string Warnings => string.Join(" ", _entry.Problems);

    /// <summary>Gets a value indicating whether this pack has warnings.</summary>
    public bool HasWarnings => Warnings.Length > 0;

    /// <summary>Gets a value indicating whether the active core accepts texture packs.</summary>
    public bool CanToggle => _owner.SupportsCore;

    /// <summary>Gets or sets whether this pack is enabled for the next launch.</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_changing || value == _enabled)
            {
                return;
            }

            _changing = true;
            bool saved = _owner.TrySetPackEnabled(this, value);
            _changing = false;
            if (!saved)
            {
                OnPropertyChanged();
            }
        }
    }

    internal void ApplyEnabled(bool value)
    {
        _enabled = value;
        OnPropertyChanged(nameof(Enabled));
    }
}

/// <summary>
/// Title-page texture pack section: lists pack folders under
/// <c>texture-packs/&lt;TITLEID&gt;/</c>, toggles each pack, and controls
/// core-side texture dumping for pack authoring.
/// </summary>
public sealed class TitleTexturePacksViewModel : ObservableObject
{
    private readonly MainWindowViewModel _shell;
    private readonly GameEntry _game;
    private readonly TexturePackCatalog _catalog;
    private readonly string _titleName;
    private string _statusText = string.Empty;
    private string _warning = string.Empty;
    private bool _dumpTextures;
    private bool _updating;

    internal TitleTexturePacksViewModel(
        MainWindowViewModel shell,
        GameEntry game,
        string titleName)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(game);
        _shell = shell;
        _game = game;
        _titleName = titleName;
        _catalog = new TexturePackCatalog(shell.MemoryDataDirectory);
        RefreshCommand = new RelayCommand(Refresh);
        OpenFolderCommand = new RelayCommand(() => _ = _shell.OpenTexturePacksFolderAsync(_game.TitleId));
        OpenDumpsFolderCommand = new RelayCommand(
            () => _ = _shell.OpenTextureDumpsFolderAsync(_game.TitleId));
        Refresh();
    }

    /// <summary>Gets the discovered texture packs in folder-name order.</summary>
    public ObservableCollection<TitleTexturePackItem> Packs { get; } = [];

    /// <summary>Gets a value indicating whether the active core accepts texture packs.</summary>
    public bool SupportsCore => _shell.SupportsTexturePacks;

    /// <summary>Gets a value indicating whether any pack folders were found.</summary>
    public bool HasPacks => Packs.Count > 0;

    /// <summary>Gets a value indicating whether the empty state is shown.</summary>
    public bool IsEmpty => Packs.Count == 0;

    /// <summary>Gets the section status line.</summary>
    public string StatusText
    {
        get => _statusText;
        private set
        {
            _statusText = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Gets readable scan warnings, or an empty string.</summary>
    public string Warning
    {
        get => _warning;
        private set
        {
            _warning = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasWarning));
        }
    }

    /// <summary>Gets a value indicating whether warnings are shown.</summary>
    public bool HasWarning => Warning.Length > 0;

    /// <summary>Gets or sets a value indicating whether the core dumps guest textures for authoring.</summary>
    public bool DumpTextures
    {
        get => _dumpTextures;
        set
        {
            if (_updating || value == _dumpTextures)
            {
                return;
            }

            if (!TrySetDumpTextures(value))
            {
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Gets the dump-mode explanation and target folder.</summary>
    public string DumpStatusText
    {
        get
        {
            if (!SupportsCore)
            {
                return "The active core does not list texture-packs support.";
            }

            if (_game.TitleId == 0)
            {
                return "A resolved title id is needed before guest textures can be dumped.";
            }

            string folder = _catalog.DumpDirectory(_game.TitleId);
            return _dumpTextures
                ? $"Texture dumping is on for the next launch. The core writes 16 hex-digit hash PNGs to {folder}; copy the files into a pack folder under its hash names."
                : $"Turn on guest texture dumping to export canonical RGBA PNGs to {folder} on the next launch, then use them to author pack files named <16-hex-hash>.png or .dds.";
        }
    }

    /// <summary>Gets the command that re-scans the title's texture pack folder.</summary>
    public IRelayCommand RefreshCommand { get; }

    /// <summary>Gets the command that opens the title's texture pack folder.</summary>
    public IRelayCommand OpenFolderCommand { get; }

    /// <summary>Gets the command that opens the title's texture dump folder.</summary>
    public IRelayCommand OpenDumpsFolderCommand { get; }

    /// <summary>Re-reads the title's texture pack folder and selection.</summary>
    public void Refresh()
    {
        Packs.Clear();
        Warning = string.Empty;
        _updating = true;
        try
        {
            if (_game.TitleId == 0)
            {
                _dumpTextures = false;
                OnPropertyChanged(nameof(DumpTextures));
                StatusText = "This title has no resolved title id yet; its texture packs cannot be discovered.";
                OnPropertyChanged(nameof(HasPacks));
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(DumpStatusText));
                return;
            }

            TexturePackScanResult scan = _catalog.ScanTitle(_game.TitleId);
            foreach (TexturePackEntry entry in scan.Packs)
            {
                Packs.Add(new TitleTexturePackItem(
                    this,
                    entry,
                    scan.EnabledFolders.Contains(entry.FolderName)));
            }

            _dumpTextures = scan.DumpTextures;
            OnPropertyChanged(nameof(DumpTextures));
            Warning = string.Join(" ", scan.Problems);
        }
        finally
        {
            _updating = false;
        }

        OnPropertyChanged(nameof(HasPacks));
        OnPropertyChanged(nameof(IsEmpty));
        UpdateStatus();
    }

    internal bool TrySetPackEnabled(TitleTexturePackItem item, bool value)
    {
        if (!SupportsCore)
        {
            _shell.ShowToast("The active core does not list texture-packs support.");
            return false;
        }

        var enabled = new List<string>();
        foreach (TitleTexturePackItem pack in Packs)
        {
            if (ReferenceEquals(pack, item) ? value : pack.Enabled)
            {
                enabled.Add(pack.FolderName);
            }
        }

        if (!_catalog.SaveSelections(_game.TitleId, enabled, _dumpTextures, out string problem))
        {
            _shell.ShowToast(problem);
            return false;
        }

        item.ApplyEnabled(value);
        UpdateStatus();
        return true;
    }

    private bool TrySetDumpTextures(bool value)
    {
        if (!SupportsCore)
        {
            _shell.ShowToast("The active core does not list texture-packs support.");
            return false;
        }

        if (_game.TitleId == 0)
        {
            _shell.ShowToast("This title has no resolved title id yet.");
            return false;
        }

        List<string> enabled = [.. Packs.Where(static pack => pack.Enabled).Select(static pack => pack.FolderName)];
        if (!_catalog.SaveSelections(_game.TitleId, enabled, value, out string problem))
        {
            _shell.ShowToast(problem);
            return false;
        }

        _dumpTextures = value;
        OnPropertyChanged(nameof(DumpTextures));
        OnPropertyChanged(nameof(DumpStatusText));
        UpdateStatus();
        return true;
    }

    private void UpdateStatus()
    {
        if (_game.TitleId == 0)
        {
            return;
        }

        int enabled = Packs.Count(static pack => pack.Enabled);
        int textures = Packs.Sum(static pack => pack.TextureCount);
        string data = string.Create(
            CultureInfo.InvariantCulture,
            $"{Packs.Count} texture pack(s), {textures} replacement texture(s) for {_titleName} (0x{_game.TitleId:X8}); {enabled} enabled. Enabled packs apply on the next launch.");
        if (!SupportsCore)
        {
            StatusText = "The active core does not list texture-packs support; the selection is saved but ignored until a supporting core runs. " + data;
        }
        else if (Packs.Count == 0)
        {
            string folder = _catalog.TitleDirectory(_game.TitleId);
            StatusText = string.Create(
                CultureInfo.InvariantCulture,
                $"No texture packs for 0x{_game.TitleId:X8}. Add a pack folder under {folder} containing <16-hex-hash>.png or .dds files, then choose Refresh texture packs.");
        }
        else
        {
            StatusText = data;
        }

        OnPropertyChanged(nameof(DumpStatusText));
    }
}
