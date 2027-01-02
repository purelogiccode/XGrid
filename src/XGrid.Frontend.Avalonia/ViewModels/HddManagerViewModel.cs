using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.XboxFs;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>One FATX partition of the opened Xbox hard-disk image.</summary>
public sealed class HddPartitionItem
{
    /// <summary>Creates a partition row.</summary>
    /// <param name="partition">Parsed Xbox partition descriptor.</param>
    /// <param name="space">Free-space report, or null when not formatted.</param>
    /// <param name="isDamaged">True when the partition has a FATX signature but cannot be read.</param>
    public HddPartitionItem(
        XboxHddPartition partition,
        FatxVolumeSpace? space,
        bool isDamaged)
    {
        ArgumentNullException.ThrowIfNull(partition);
        Partition = partition;
        IsFormatted = space is not null;
        IsDamaged = isDamaged;
        if (space is not null)
        {
            CapacityLabel = FormatBytes(space.TotalBytes);
            SpaceLabel = FormatBytes(space.FreeBytes) + " free of " + CapacityLabel;
            UsedPercent = space.TotalBytes == 0
                ? 0
                : Math.Clamp(space.UsedBytes * 100.0 / space.TotalBytes, 0, 100);
        }
        else
        {
            CapacityLabel = FormatBytes(partition.SizeBytes);
            SpaceLabel = isDamaged ? "Damaged" : "Not formatted";
            UsedPercent = 0;
        }
    }

    /// <summary>Gets the parsed Xbox partition descriptor.</summary>
    public XboxHddPartition Partition { get; }

    /// <summary>Gets the drive label, such as <c>C:</c>.</summary>
    public string DriveLabel => Partition.DriveLabel;

    /// <summary>Gets the partition role description.</summary>
    public string Description => Partition.Description;

    /// <summary>Gets the formatted free-space summary.</summary>
    public string SpaceLabel { get; }

    /// <summary>Gets the total size of the partition.</summary>
    public string CapacityLabel { get; }

    /// <summary>Gets the used fraction from 0 to 100.</summary>
    public double UsedPercent { get; }

    /// <summary>Gets a value indicating whether the partition holds a FATX volume.</summary>
    public bool IsFormatted { get; }

    /// <summary>Gets a value indicating whether the FATX volume has a readable signature but a damaged tree.</summary>
    public bool IsDamaged { get; }

    /// <summary>Gets a value indicating whether this is a game-cache partition (X, Y or Z).</summary>
    public bool IsGameCache => Partition.IsGameCache;

    internal static string FormatBytes(ulong bytes)
    {
        if (bytes >= 1024UL * 1024 * 1024)
        {
            return (bytes / (1024.0 * 1024 * 1024)).ToString("0.##", CultureInfo.CurrentCulture) + " GB";
        }

        if (bytes >= 1024UL * 1024)
        {
            return (bytes / (1024.0 * 1024)).ToString("0.#", CultureInfo.CurrentCulture) + " MB";
        }

        if (bytes >= 1024)
        {
            return (bytes / 1024.0).ToString("0.#", CultureInfo.CurrentCulture) + " KB";
        }

        return bytes.ToString("N0", CultureInfo.CurrentCulture) + " B";
    }
}

/// <summary>One browsable partition of Core2's folder-backed hard disk.</summary>
public sealed class Core2HddRootItem
{
    /// <summary>Creates a Core2 partition row.</summary>
    /// <param name="letter">Xbox drive letter, without the colon.</param>
    /// <param name="partitionName">Folder name under <c>xemu/hdd</c>.</param>
    /// <param name="description">Partition role description.</param>
    public Core2HddRootItem(string letter, string partitionName, string description)
    {
        Letter = letter;
        PartitionName = partitionName;
        Description = description;
    }

    /// <summary>Gets the Xbox drive letter, without the colon.</summary>
    public string Letter { get; }

    /// <summary>Gets the drive label, such as <c>E:</c>.</summary>
    public string DriveLabel => Letter + ":";

    /// <summary>Gets the partition folder name under <c>xemu/hdd</c>.</summary>
    public string PartitionName { get; }

    /// <summary>Gets the partition role description.</summary>
    public string Description { get; }
}

/// <summary>
/// Offline hard-disk manager: opens the configured raw or qcow2 Xbox image,
/// exposes its C, E, F, G, X, Y and Z partitions and edits FATX files through
/// verified temporary copies. For Core2 it browses and edits the folder-backed
/// <c>Partition1</c> and <c>Partition2</c> trees. Editing is refused while the
/// console runs.
/// </summary>
public sealed partial class HddManagerViewModel : PageViewModel
{
    private const string Core2BrowserStatus =
        "Browse Partition1 and Partition2, use the save imports, or open the HDD folder.";

    private string _browserPath = "\\";
    private string _selectedLetter = "C";
    private bool _rebuilding;
    private bool _imageReadOnly;
    private MemoryCardEntryItem? _renameEntry;
    private MemoryCardEntryItem? _deleteEntry;

    [ObservableProperty]
    private HddPartitionItem? _selectedPartition;

    [ObservableProperty]
    private Core2HddRootItem? _selectedCore2Root;

    [ObservableProperty]
    private string _imagePath = string.Empty;

    [ObservableProperty]
    private string _imageSummary = "No hard-disk image is configured.";

    [ObservableProperty]
    private string _imageState = "None";

    [ObservableProperty]
    private bool _hasImage;

    [ObservableProperty]
    private string _browserStatus = "Choose a hard-disk image to browse its files.";

    [ObservableProperty]
    private string _currentPath = "\\";

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _canGoUp;

    [ObservableProperty]
    private bool _hasEntries;

    [ObservableProperty]
    private bool _hasBackup;

    [ObservableProperty]
    private bool _overwriteExisting;

    [ObservableProperty]
    private bool _isRenameOpen;

    [ObservableProperty]
    private string _renameText = string.Empty;

    [ObservableProperty]
    private string _renamePrompt = string.Empty;

    [ObservableProperty]
    private bool _isDeletePending;

    [ObservableProperty]
    private string _deletePrompt = string.Empty;

    [ObservableProperty]
    private bool _isNewFolderOpen;

    [ObservableProperty]
    private string _newFolderText = string.Empty;

    [ObservableProperty]
    private bool _isRestorePending;

    [ObservableProperty]
    private string _restorePrompt = string.Empty;

    [ObservableProperty]
    private bool _isClearCachePending;

    [ObservableProperty]
    private string _clearCachePrompt = string.Empty;

    /// <summary>Creates the hard-disk manager page.</summary>
    /// <param name="shell">Application shell.</param>
    public HddManagerViewModel(MainWindowViewModel shell)
        : base(shell)
    {
        Core2Roots.Add(new Core2HddRootItem("E", XboxHddFolderWriter.GameDataPartition, "Game saves and data"));
        Core2Roots.Add(new Core2HddRootItem("C", XboxHddFolderWriter.SystemPartition, "System files (dashboard)"));
        shell.PropertyChanged += OnShellPropertyChanged;
    }

    /// <summary>Gets the browsable partitions of Core2's folder-backed hard disk.</summary>
    public ObservableCollection<Core2HddRootItem> Core2Roots { get; } = [];

    /// <summary>Gets the partitions found in the opened image.</summary>
    public ObservableCollection<HddPartitionItem> Partitions { get; } = [];

    /// <summary>Gets the files and folders in the current directory.</summary>
    public ObservableCollection<MemoryCardEntryItem> Entries { get; } = [];

    /// <summary>Gets a value indicating whether the selected or running core uses Core2's folder-backed HDD.</summary>
    public bool IsSecondaryCoreFolder => Shell.IsSecondaryCore && !Shell.SupportsXemuHdd;

    /// <summary>Gets a value indicating whether the page edits a raw or qcow2 hard-disk image.</summary>
    public bool IsImageMode => !IsSecondaryCoreFolder;

    /// <summary>Gets the Core2 folder-backed hard-disk path.</summary>
    public string Core2FolderPath => Shell.SecondaryHddDirectory;

    /// <summary>Gets the page introduction for the active core's hard-disk storage.</summary>
    public string Core2PageDescription { get; } =
        "HLE (High Level Emulation Core) keeps its hard disk as a folder of ordinary files. Browse and edit Partition1 (E:) and Partition2 (C:) while the console is off, or import saves, downloads and title updates with signatures rewritten for its console.";

    /// <summary>Gets the HLE hard-disk heading.</summary>
    public string Core2FolderHeading { get; } = "HLE (High Level Emulation Core) hard disk";

    /// <summary>Gets the explanation of HLE's folder-backed hard disk.</summary>
    public string Core2FolderSummary { get; } =
        "HLE (High Level Emulation Core) does not use a raw or qcow2 hard-disk image. Its memfs hard disk is the xemu/hdd folder: Partition1 holds UDATA and TDATA saves and Partition2 holds the dashboard. Saves and ContentMeta.xbx metadata imported here are re-signed for this console's eeprom.bin identity; before its first run the legacy HD key is used and the console MAC is planned in eeprom.mac. Stop HLE before importing or editing files, then start it again.";

    /// <summary>Gets the HLE folder action label.</summary>
    public string OpenCore2FolderLabel { get; } = "Open HDD folder";

    /// <summary>Gets the tooltip for the HLE folder action.</summary>
    public string OpenCore2FolderToolTip { get; } =
        "Open the HLE (High Level Emulation Core) folder-backed hard-disk folder in the host file manager";

    /// <summary>Gets the tooltip for importing xemu saves into HLE's folder-backed hard disk.</summary>
    public string Core2ImportXemuToolTip { get; } =
        "Import UDATA and TDATA from an xemu hard-disk image into the HLE folder and re-sign them for this HLE console";

    /// <summary>Gets the tooltip for importing a saves folder into HLE's folder-backed hard disk.</summary>
    public string Core2ImportSavesFolderToolTip { get; } =
        "Import saves from a folder and re-sign them for this HLE console";

    /// <summary>Gets the tooltip for importing downloads into HLE's folder-backed hard disk.</summary>
    public string Core2ImportDownloadsToolTip { get; } =
        "Import downloads or title updates into the HLE folder and re-sign their ContentMeta.xbx metadata";

    /// <summary>Gets the tooltip for the HLE partition list.</summary>
    public string Core2RootsToolTip { get; } =
        "Select an HLE partition to browse its files";

    /// <summary>Gets the tooltip for refreshing the HLE folder browser.</summary>
    public string Core2RefreshToolTip { get; } =
        "Re-read the HLE hard-disk folder";

    /// <summary>Gets a value indicating whether another hard-disk image can be chosen.</summary>
    public bool CanChooseImage => IsImageMode && !IsBusy && !Shell.IsRunning;

    /// <summary>Gets a value indicating whether the selected image partition can be edited.</summary>
    public bool CanEditPartition =>
        IsImageMode
        && !IsBusy
        && HasImage
        && !Shell.IsRunning
        && !_imageReadOnly
        && SelectedPartition is { IsFormatted: true, IsDamaged: false };

    /// <summary>Gets a value indicating whether the selected Core2 folder can be edited.</summary>
    public bool CanEditFolder =>
        IsSecondaryCoreFolder
        && !IsBusy
        && !Shell.IsRunning
        && SelectedCore2Root is not null;

    /// <summary>Gets a value indicating whether the current browser location can be edited.</summary>
    public bool CanEditActive => CanEditPartition || CanEditFolder;

    /// <summary>Gets a value indicating whether saves or content can be imported into the hard disk.</summary>
    public bool CanImport =>
        !IsBusy
        && !Shell.IsRunning
        && (IsSecondaryCoreFolder || (HasImage && !_imageReadOnly));

    /// <summary>Gets a value indicating whether custom soundtracks can be imported into E:.</summary>
    public bool CanImportSoundtracks =>
        IsImageMode
        && !IsBusy
        && HasImage
        && !Shell.IsRunning
        && !_imageReadOnly
        && Partitions.Any(partition =>
            string.Equals(partition.Partition.Letter, "E", StringComparison.OrdinalIgnoreCase)
            && partition.IsFormatted
            && !partition.IsDamaged);

    /// <summary>Gets a value indicating whether the selected game-cache partition can be cleared.</summary>
    public bool CanClearCache =>
        IsImageMode
        && !IsBusy
        && HasImage
        && !Shell.IsRunning
        && !_imageReadOnly
        && SelectedPartition?.IsGameCache == true;

    /// <summary>Gets a value indicating whether the image can be restored from its backup.</summary>
    public bool CanRestoreBackup =>
        IsImageMode
        && !IsBusy
        && HasImage
        && HasBackup
        && !Shell.IsRunning
        && !_imageReadOnly;

    /// <summary>Refreshes the hard-disk image and browser when the page is shown.</summary>
    public void OnNavigatedTo()
    {
        ReloadImage(resetBrowserPath: true);
    }

    partial void OnIsBusyChanged(bool value)
    {
        _ = value;
        NotifyCommands();
    }

    partial void OnHasBackupChanged(bool value)
    {
        _ = value;
        NotifyCommands();
    }

    partial void OnSelectedPartitionChanged(HddPartitionItem? value)
    {
        if (value is not null)
        {
            _selectedLetter = value.Partition.Letter;
        }

        if (_rebuilding)
        {
            return;
        }

        _browserPath = "\\";
        CloseEditors();
        ReloadEntries();
        NotifyCommands();
    }

    partial void OnSelectedCore2RootChanged(Core2HddRootItem? value)
    {
        _ = value;
        if (_rebuilding)
        {
            return;
        }

        _browserPath = "\\";
        CloseEditors();
        ReloadEntries();
        NotifyCommands();
    }

    /// <summary>Opens the folder that holds Core2's folder-backed hard disk.</summary>
    [RelayCommand]
    private async Task OpenCore2HddFolderAsync()
    {
        string directory = Core2FolderPath;
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Report("The HLE hard-disk folder could not be created: " + exception.Message, error: true);
            return;
        }

        try
        {
            await Shell.Dialogs.OpenFolderAsync(directory).ConfigureAwait(true);
            Shell.AddLog(
                LogLevel.Info,
                "Opened the HLE hard-disk folder: " + directory,
                category: LogCategory.HardDrive);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidOperationException
                                              or System.ComponentModel.Win32Exception)
        {
            Report("Could not open the HLE hard-disk folder: " + exception.Message, error: true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanChooseImage))]
    private async Task OpenImageAsync()
    {
        string? path = await Shell.Dialogs.PickFileAsync(
            "Choose an Xbox hard-disk image",
            FileDialogService.HardDiskTypes);
        if (path is null)
        {
            return;
        }

        EmulatorSettings next = Shell.Config.Clone();
        next.HddPath = path;
        if (!Shell.SaveSettings(next))
        {
            Report("The hard-disk image setting could not be saved.", error: true);
            return;
        }

        ReloadImage(resetBrowserPath: true);
    }

    [RelayCommand]
    private void Refresh()
    {
        if (IsBusy)
        {
            return;
        }

        ReloadImage(resetBrowserPath: false);
    }

    [RelayCommand]
    private void Up()
    {
        if (string.Equals(_browserPath, "\\", StringComparison.Ordinal) || IsBusy)
        {
            return;
        }

        int separator = _browserPath.LastIndexOf('\\');
        _browserPath = separator <= 0 ? "\\" : _browserPath[..separator];
        CloseEditors();
        ReloadEntries();
    }

    [RelayCommand(CanExecute = nameof(CanEditActive))]
    private async Task ImportFileAsync()
    {
        bool folderMode = IsSecondaryCoreFolder;
        if (folderMode)
        {
            if (!EnsureFolderEditable(out _, out _))
            {
                return;
            }
        }
        else if (!EnsureEditable(out _, out _))
        {
            return;
        }

        string? source = await Shell.Dialogs.PickFileAsync("Choose a file to import");
        if (source is null)
        {
            return;
        }

        string name = Path.GetFileName(source);
        if (folderMode)
        {
            if (!EnsureFolderEditable(out string hddFolder, out Core2HddRootItem root))
            {
                return;
            }

            string folderDirectory = _browserPath;
            bool folderOverwrite = OverwriteExisting;
            _ = await RunImageActionAsync(
                () =>
                {
                    XboxHddFolderWriter.ImportFile(
                        hddFolder,
                        root.PartitionName,
                        folderDirectory,
                        source,
                        folderOverwrite);
                    return "Imported " + name + ".";
                },
                reload: true);
            return;
        }

        if (!EnsureEditable(out string imagePath, out HddPartitionItem partition))
        {
            return;
        }

        string directory = _browserPath;
        string letter = partition.Partition.Letter;
        bool overwrite = OverwriteExisting;
        _ = await RunImageActionAsync(
            () =>
            {
                XboxHddWriter.ImportFile(imagePath, letter, directory, source, overwrite);
                return "Imported " + name + ".";
            },
            reload: true);
    }

    [RelayCommand(CanExecute = nameof(CanEditPartition))]
    private async Task ImportFolderAsync()
    {
        if (!EnsureEditable(out string imagePath, out HddPartitionItem partition))
        {
            return;
        }

        string? folder = await Shell.Dialogs.PickFolderAsync("Choose a folder to install");
        if (folder is null)
        {
            return;
        }

        string directory = _browserPath;
        string letter = partition.Partition.Letter;
        bool overwrite = OverwriteExisting;
        string name = Path.GetFileName(folder.TrimEnd('\\', '/'));
        _ = await RunImageActionAsync(
            () =>
            {
                XboxHddWriter.ImportFolder(imagePath, letter, directory, folder, overwrite);
                return "Installed " + name + ".";
            },
            reload: true);
    }

    [RelayCommand(CanExecute = nameof(CanImport))]
    private async Task ImportXemuSavesAsync()
    {
        if (!EnsureImportAvailable(out _))
        {
            return;
        }

        string? config = await Shell.Dialogs.PickFileAsync(
            "Choose xemu's xemu.toml",
            FileDialogService.XemuConfigTypes);
        if (config is null)
        {
            return;
        }

        _ = await ImportXemuSavesFromPathAsync(config);
    }

    internal Task<bool> ImportXemuSavesFromPathAsync(string configPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configPath);
        if (!EnsureImportAvailable(out string destination))
        {
            return Task.FromResult(false);
        }

        if (IsSecondaryCoreFolder)
        {
            XboxHddFolderImportOptions folderOptions = CreateFolderImportOptions();
            return RunImportActionAsync(() =>
            {
                XboxSaveImportResult result = XboxHddFolderImporter.ImportFromXemu(
                    configPath,
                    destination,
                    folderOptions);
                return (result.Describe(), result.Warnings);
            });
        }

        XboxSaveImportOptions options = CreateSaveImportOptions();
        return RunImportActionAsync(() =>
        {
            XboxSaveImportResult result = XboxSaveImporter.ImportFromXemu(configPath, destination, options);
            return (result.Describe(), result.Warnings);
        });
    }

    [RelayCommand(CanExecute = nameof(CanImport))]
    private async Task ImportSavesFolderAsync()
    {
        if (!EnsureImportAvailable(out _))
        {
            return;
        }

        string? folder = await Shell.Dialogs.PickFolderAsync(
            "Choose a folder with Xbox saves (UDATA/TDATA or title folders)");
        if (folder is null)
        {
            return;
        }

        _ = await ImportSavesFolderFromPathAsync(folder);
    }

    internal Task<bool> ImportSavesFolderFromPathAsync(string sourceFolderPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFolderPath);
        if (!EnsureImportAvailable(out string destination))
        {
            return Task.FromResult(false);
        }

        if (IsSecondaryCoreFolder)
        {
            XboxHddFolderImportOptions folderOptions = CreateFolderImportOptions();
            return RunImportActionAsync(() =>
            {
                XboxSaveImportResult result = XboxHddFolderImporter.ImportSavesFromFolder(
                    sourceFolderPath,
                    destination,
                    folderOptions);
                return (result.Describe(), result.Warnings);
            });
        }

        XboxSaveImportOptions options = CreateSaveImportOptions();
        return RunImportActionAsync(() =>
        {
            XboxSaveImportResult result = XboxSaveImporter.ImportSavesFromFolder(
                sourceFolderPath,
                destination,
                options);
            return (result.Describe(), result.Warnings);
        });
    }

    [RelayCommand(CanExecute = nameof(CanImportSoundtracks))]
    private async Task ImportSoundtracksAsync()
    {
        if (!EnsureImageAvailable(out string imagePath))
        {
            return;
        }

        string? folder = await Shell.Dialogs.PickFolderAsync(
            "Choose a music folder for custom soundtracks");
        if (folder is null)
        {
            return;
        }

        _ = await RunImageActionAsync(
            () =>
            {
                XboxSoundtrackImportResult result =
                    XboxHddWriter.ImportSoundtracks(imagePath, folder);
                return DescribeSoundtrackImport(result);
            },
            reload: true);
    }

    [RelayCommand(CanExecute = nameof(CanImport))]
    private async Task ImportContentFolderAsync()
    {
        if (!EnsureImportAvailable(out _))
        {
            return;
        }

        string? folder = await Shell.Dialogs.PickFolderAsync(
            "Choose a folder with downloads or title updates");
        if (folder is null)
        {
            return;
        }

        _ = await ImportContentFolderFromPathAsync(folder);
    }

    internal Task<bool> ImportContentFolderFromPathAsync(string sourceFolderPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFolderPath);
        if (!EnsureImportAvailable(out string destination))
        {
            return Task.FromResult(false);
        }

        if (IsSecondaryCoreFolder)
        {
            XboxHddFolderImportOptions folderOptions = CreateFolderImportOptions();
            return RunImportActionAsync(() =>
            {
                XboxContentImportResult result = XboxHddFolderImporter.ImportContentFromFolder(
                    sourceFolderPath,
                    destination,
                    folderOptions);
                return (result.Describe(), result.Warnings);
            });
        }

        var options = new XboxContentImportOptions
        {
            OverwriteExisting = OverwriteExisting,
            DestinationEepromPath = XemuLaunchPlan.ResolveEepromPath(Shell.Config),
        };
        return RunImportActionAsync(() =>
        {
            XboxContentImportResult result = XboxSaveImporter.ImportContentFromFolder(
                sourceFolderPath,
                destination,
                options);
            return (result.Describe(), result.Warnings);
        });
    }

    private XboxSaveImportOptions CreateSaveImportOptions()
    {
        return new XboxSaveImportOptions
        {
            OverwriteExisting = OverwriteExisting,
            DestinationEepromPath = XemuLaunchPlan.ResolveEepromPath(Shell.Config),
            DestinationBiosPath = XemuLaunchPlan.ResolveBiosPath(Shell.Config),
            DestinationMcpxRomPath = XemuLaunchPlan.ResolveBootRomPath(Shell.Config),
            TitleSearchFolders = [.. Shell.Config.LibraryFolders],
            TitleSearchFiles = CreateTitleSearchFiles(),
            FallbackXemuConfigPath = XemuConfiguration.FindDefaultPath(),
        };
    }

    private XboxHddFolderImportOptions CreateFolderImportOptions()
    {
        return new XboxHddFolderImportOptions
        {
            OverwriteExisting = OverwriteExisting,
            TitleSearchFolders = [.. Shell.Config.LibraryFolders],
            TitleSearchFiles = CreateTitleSearchFiles(),
            FallbackXemuConfigPath = XemuConfiguration.FindDefaultPath(),
        };
    }

    private List<string> CreateTitleSearchFiles()
    {
        var extraPaths = new List<string>();
        if (!string.IsNullOrWhiteSpace(Shell.Config.DvdPath))
        {
            extraPaths.Add(Shell.Config.DvdPath);
        }

        if (Shell.CurrentGame is { } current)
        {
            extraPaths.Add(current.Path);
        }

        return extraPaths;
    }

    [RelayCommand(CanExecute = nameof(CanEditActive))]
    private void NewFolder()
    {
        if (IsSecondaryCoreFolder)
        {
            if (!EnsureFolderEditable(out _, out _))
            {
                return;
            }
        }
        else if (!EnsureEditable(out _, out _))
        {
            return;
        }

        CloseEditors();
        IsNewFolderOpen = true;
        NewFolderText = string.Empty;
    }

    [RelayCommand]
    private async Task CommitNewFolderAsync()
    {
        if (!IsNewFolderOpen)
        {
            return;
        }

        if (IsSecondaryCoreFolder)
        {
            if (!EnsureFolderEditable(out string hddFolder, out Core2HddRootItem root))
            {
                return;
            }

            string folderDirectory = _browserPath;
            string folderName = NewFolderText.Trim();
            bool created = await RunImageActionAsync(
                () =>
                {
                    XboxHddFolderWriter.CreateDirectory(
                        hddFolder,
                        root.PartitionName,
                        folderDirectory,
                        folderName);
                    return "Folder created.";
                },
                reload: true);
            if (created)
            {
                IsNewFolderOpen = false;
            }

            return;
        }

        if (!EnsureEditable(out string imagePath, out HddPartitionItem partition))
        {
            return;
        }

        string directory = _browserPath;
        string letter = partition.Partition.Letter;
        string name = NewFolderText.Trim();
        bool succeeded = await RunImageActionAsync(
            () =>
            {
                XboxHddWriter.CreateDirectory(imagePath, letter, directory, name);
                return "Folder created.";
            },
            reload: true);
        if (succeeded)
        {
            IsNewFolderOpen = false;
        }
    }

    [RelayCommand]
    private void CancelNewFolder()
    {
        IsNewFolderOpen = false;
    }

    [RelayCommand(CanExecute = nameof(CanClearCache))]
    private void ClearCache()
    {
        if (!EnsureImageAvailable(out _) || SelectedPartition is not { IsGameCache: true } partition)
        {
            return;
        }

        CloseEditors();
        IsClearCachePending = true;
        ClearCachePrompt =
            $"Format {partition.DriveLabel} and delete all cached data on this partition?";
    }

    [RelayCommand]
    private async Task CommitClearCacheAsync()
    {
        if (!IsClearCachePending
            || !EnsureImageAvailable(out string imagePath)
            || SelectedPartition is not { IsGameCache: true } partition)
        {
            return;
        }

        string letter = partition.Partition.Letter;
        bool succeeded = await RunImageActionAsync(
            () =>
            {
                XboxHddWriter.ClearCachePartition(imagePath, letter);
                return "Cleared the " + letter + ": cache partition.";
            },
            reload: true);
        if (succeeded)
        {
            IsClearCachePending = false;
        }
    }

    [RelayCommand]
    private void CancelClearCache()
    {
        IsClearCachePending = false;
    }

    [RelayCommand(CanExecute = nameof(CanRestoreBackup))]
    private void RestoreBackup()
    {
        if (!EnsureImageAvailable(out _) || !HasBackup)
        {
            return;
        }

        CloseEditors();
        IsRestorePending = true;
        RestorePrompt =
            "Restore the hard-disk image from its backup? The current contents will be replaced.";
    }

    [RelayCommand]
    private async Task CommitRestoreBackupAsync()
    {
        if (!IsRestorePending || !EnsureImageAvailable(out string imagePath))
        {
            return;
        }

        bool succeeded = await RunImageActionAsync(
            () =>
            {
                XboxHddWriter.Restore(imagePath);
                return "Restored the hard-disk image from its backup.";
            },
            reload: true);
        if (succeeded)
        {
            IsRestorePending = false;
        }
    }

    [RelayCommand]
    private void CancelRestoreBackup()
    {
        IsRestorePending = false;
    }

    [RelayCommand]
    private async Task CommitRenameAsync()
    {
        if (_renameEntry is not { } entry)
        {
            return;
        }

        if (IsSecondaryCoreFolder)
        {
            if (!EnsureFolderEditable(out string hddFolder, out Core2HddRootItem root))
            {
                return;
            }

            string folderDirectory = _browserPath;
            string replacement = RenameText.Trim();
            bool renamed = await RunImageActionAsync(
                () =>
                {
                    XboxHddFolderWriter.Rename(
                        hddFolder,
                        root.PartitionName,
                        folderDirectory,
                        entry.Name,
                        replacement);
                    return "Renamed to " + replacement + ".";
                },
                reload: true);
            if (renamed)
            {
                IsRenameOpen = false;
                _renameEntry = null;
            }

            return;
        }

        if (!EnsureEditable(out string imagePath, out HddPartitionItem partition))
        {
            return;
        }

        string directory = _browserPath;
        string letter = partition.Partition.Letter;
        string imageReplacement = RenameText.Trim();
        bool succeeded = await RunImageActionAsync(
            () =>
            {
                XboxHddWriter.Rename(imagePath, letter, directory, entry.Name, imageReplacement);
                return "Renamed to " + imageReplacement + ".";
            },
            reload: true);
        if (succeeded)
        {
            IsRenameOpen = false;
            _renameEntry = null;
        }
    }

    [RelayCommand]
    private void CancelRename()
    {
        IsRenameOpen = false;
        _renameEntry = null;
    }

    [RelayCommand]
    private async Task CommitDeleteAsync()
    {
        if (_deleteEntry is not { } entry)
        {
            return;
        }

        if (IsSecondaryCoreFolder)
        {
            if (!EnsureFolderEditable(out string hddFolder, out Core2HddRootItem root))
            {
                return;
            }

            string folderDirectory = _browserPath;
            bool folderRecursive = entry.IsDirectory;
            bool deleted = await RunImageActionAsync(
                () =>
                {
                    XboxHddFolderWriter.Delete(
                        hddFolder,
                        root.PartitionName,
                        folderDirectory,
                        entry.Name,
                        folderRecursive);
                    return "Deleted " + entry.Name + ".";
                },
                reload: true);
            if (deleted)
            {
                IsDeletePending = false;
                _deleteEntry = null;
            }

            return;
        }

        if (!EnsureEditable(out string imagePath, out HddPartitionItem partition))
        {
            return;
        }

        string directory = _browserPath;
        string letter = partition.Partition.Letter;
        bool recursive = entry.IsDirectory;
        bool succeeded = await RunImageActionAsync(
            () =>
            {
                XboxHddWriter.Delete(imagePath, letter, directory, entry.Name, recursive);
                return "Deleted " + entry.Name + ".";
            },
            reload: true);
        if (succeeded)
        {
            IsDeletePending = false;
            _deleteEntry = null;
        }
    }

    [RelayCommand]
    private void CancelDelete()
    {
        IsDeletePending = false;
        _deleteEntry = null;
    }

    private Task OpenDirectoryAsync(MemoryCardEntryItem entry)
    {
        _browserPath = entry.Path;
        CloseEditors();
        ReloadEntries();
        return Task.CompletedTask;
    }

    private async Task ExportAsync(MemoryCardEntryItem entry)
    {
        if (IsBusy)
        {
            return;
        }

        if (IsSecondaryCoreFolder)
        {
            if (Shell.IsRunning || SelectedCore2Root is not { } folderRoot)
            {
                return;
            }

            string? folderDestination = await Shell.Dialogs.PickSaveFileAsync(
                "Export file from the hard disk",
                entry.Name);
            if (folderDestination is null)
            {
                return;
            }

            string hddFolder = Core2FolderPath;
            string partitionName = folderRoot.PartitionName;
            string folderFilePath = entry.Path;
            string folderName = entry.Name;
            _ = await RunImageActionAsync(
                () =>
                {
                    XboxHddFolderWriter.ExportFile(
                        hddFolder,
                        partitionName,
                        folderFilePath,
                        folderDestination);
                    return "Exported " + folderName + ".";
                },
                reload: false);
            return;
        }

        if (!HasImage
            || string.IsNullOrWhiteSpace(ImagePath)
            || SelectedPartition is not { } partition)
        {
            return;
        }

        string? destination = await Shell.Dialogs.PickSaveFileAsync(
            "Export file from the hard disk",
            entry.Name);
        if (destination is null)
        {
            return;
        }

        string imagePath = ImagePath;
        string letter = partition.Partition.Letter;
        string fatxPath = entry.Path;
        string name = entry.Name;
        _ = await RunImageActionAsync(
            () =>
            {
                XboxHddWriter.ExportFile(imagePath, letter, fatxPath, destination);
                return "Exported " + name + ".";
            },
            reload: false);
    }

    private Task BeginRenameAsync(MemoryCardEntryItem entry)
    {
        bool editable = IsSecondaryCoreFolder
            ? EnsureFolderEditable(out _, out _)
            : EnsureEditable(out _, out _);
        if (!editable)
        {
            return Task.CompletedTask;
        }

        CloseEditors();
        _renameEntry = entry;
        RenameText = entry.Name;
        RenamePrompt = $"Rename '{entry.Name}'";
        IsRenameOpen = true;
        return Task.CompletedTask;
    }

    private Task BeginDeleteAsync(MemoryCardEntryItem entry)
    {
        bool editable = IsSecondaryCoreFolder
            ? EnsureFolderEditable(out _, out _)
            : EnsureEditable(out _, out _);
        if (!editable)
        {
            return Task.CompletedTask;
        }

        CloseEditors();
        _deleteEntry = entry;
        DeletePrompt = entry.IsDirectory
            ? $"Delete '{entry.Name}' and everything inside it?"
            : $"Delete '{entry.Name}'?";
        IsDeletePending = true;
        return Task.CompletedTask;
    }

    private void ReloadImage(bool resetBrowserPath)
    {
        if (resetBrowserPath)
        {
            _browserPath = "\\";
        }

        CloseEditors();
        if (IsSecondaryCoreFolder)
        {
            ImagePath = Core2FolderPath;
            _imageReadOnly = false;
            HasBackup = false;
            HasImage = false;
            _rebuilding = true;
            try
            {
                SelectedPartition = null;
                Partitions.Clear();
                string? selectedPartition = SelectedCore2Root?.PartitionName;
                SelectedCore2Root = Core2Roots.FirstOrDefault(root =>
                        string.Equals(root.PartitionName, selectedPartition, StringComparison.OrdinalIgnoreCase))
                    ?? Core2Roots.FirstOrDefault();
                ImageState = Directory.Exists(ImagePath) ? "Folder" : "Not created";
                ImageSummary = "HLE keeps its saves and dashboard as ordinary files under Partition1 and Partition2.";
                BrowserStatus = Core2BrowserStatus;
            }
            finally
            {
                _rebuilding = false;
            }

            ReloadEntries();
            NotifyCommands();
            return;
        }

        ImagePath = Shell.Config.HddPath;
        string wantedLetter = _selectedLetter;
        _imageReadOnly = false;
        HasBackup = false;
        HasImage = false;
        _rebuilding = true;
        try
        {
            SelectedPartition = null;
            Partitions.Clear();
            if (string.IsNullOrWhiteSpace(ImagePath))
            {
                ImageState = "None";
                ImageSummary = "No hard-disk image is configured.";
                BrowserStatus = "Choose a hard-disk image to browse its files.";
            }
            else if (Shell.IsRunning && Shell.IsHddInUse(ImagePath))
            {
                ImageState = "In use";
                ImageSummary = "Power off the console before browsing or editing its hard-disk image.";
                BrowserStatus = ImageSummary;
            }
            else if (!File.Exists(ImagePath))
            {
                ImageState = "Missing";
                ImageSummary = "The hard-disk image was not found.";
                BrowserStatus = ImageSummary;
            }
            else
            {
                try
                {
                    using XboxHddImage image = XboxHddImage.Open(ImagePath);
                    var items = new List<HddPartitionItem>();
                    foreach (XboxHddPartition partition in image.Partitions)
                    {
                        FatxVolumeSpace? space = null;
                        bool damaged = false;
                        try
                        {
                            space = image.TryGetSpace(partition);
                        }
                        catch (InvalidDataException)
                        {
                            damaged = true;
                        }

                        items.Add(new HddPartitionItem(partition, space, damaged));
                    }

                    _imageReadOnly = File.GetAttributes(ImagePath).HasFlag(FileAttributes.ReadOnly);
                    foreach (HddPartitionItem item in items)
                    {
                        Partitions.Add(item);
                    }

                    HasImage = true;
                    HasBackup = XboxHddWriter.HasBackup(ImagePath);
                    int formatted = items.Count(item => item.IsFormatted);
                    string kind = image.IsQcow2 ? "qcow2" : "raw";
                    ImageState = _imageReadOnly ? "Read-only" : "Ready";
                    ImageSummary =
                        $"{kind} image, {HddPartitionItem.FormatBytes((ulong)image.SizeBytes)}, {formatted} formatted partition(s)"
                        + (_imageReadOnly ? " - read-only" : string.Empty);
                    HddPartitionItem? target = Partitions.FirstOrDefault(item =>
                        string.Equals(item.Partition.Letter, wantedLetter, StringComparison.Ordinal));
                    target ??= Partitions.FirstOrDefault(item => item.IsFormatted && !item.IsDamaged);
                    target ??= Partitions.FirstOrDefault();
                    SelectedPartition = target;
                }
                catch (Exception exception) when (
                    exception is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    ImageState = "Invalid";
                    ImageSummary = "The hard-disk image could not be opened: " + exception.Message;
                    BrowserStatus = ImageSummary;
                }
            }
        }
        finally
        {
            _rebuilding = false;
        }

        ReloadEntries();
        NotifyCommands();
    }

    private void ReloadEntries()
    {
        Entries.Clear();
        CurrentPath = _browserPath;
        CanGoUp = !string.Equals(_browserPath, "\\", StringComparison.Ordinal);
        HasEntries = false;
        if (IsSecondaryCoreFolder)
        {
            ReloadCore2Entries();
            return;
        }

        HddPartitionItem? selected = SelectedPartition;
        if (!HasImage || selected is null)
        {
            BrowserStatus = HasImage
                ? "Select a partition to browse its files."
                : ImageSummary;
            return;
        }

        if (selected.IsDamaged)
        {
            BrowserStatus = "This partition is damaged and could not be read.";
            return;
        }

        if (!selected.IsFormatted)
        {
            BrowserStatus = "This partition is not formatted as FATX.";
            return;
        }

        try
        {
            using XboxHddImage image = XboxHddImage.Open(ImagePath);
            XboxHddPartition? partition = image.FindPartition(selected.Partition.Letter);
            if (partition is null)
            {
                BrowserStatus = "The partition is no longer in the hard-disk image.";
                return;
            }

            FatxFileSystem volume = image.OpenVolume(partition);
            IReadOnlyList<FatxFileSystem.Entry> listing;
            try
            {
                listing = volume.ListDirectory(_browserPath);
            }
            catch (DirectoryNotFoundException) when (
                !string.Equals(_browserPath, "\\", StringComparison.Ordinal))
            {
                _browserPath = "\\";
                CurrentPath = "\\";
                CanGoUp = false;
                listing = volume.ListDirectory("\\");
            }

            foreach (FatxFileSystem.Entry entry in listing
                         .OrderByDescending(static item => item.IsDirectory)
                         .ThenBy(static item => item.Name, StringComparer.OrdinalIgnoreCase))
            {
                string entryPath = string.Equals(_browserPath, "\\", StringComparison.Ordinal)
                    ? "\\" + entry.Name
                    : _browserPath + "\\" + entry.Name;
                Entries.Add(new MemoryCardEntryItem(
                    entry.Name,
                    entryPath,
                    entry.IsDirectory,
                    entry.Size,
                    OpenDirectoryAsync,
                    ExportAsync,
                    BeginRenameAsync,
                    BeginDeleteAsync,
                    indices: null,
                    isReadOnly: entry.IsReadOnly));
            }

            HasEntries = Entries.Count > 0;
            BrowserStatus = HasEntries
                ? $"{Entries.Count} item(s)"
                : "This folder is empty.";
        }
        catch (Exception exception) when (
            exception is IOException
                or InvalidDataException
                or UnauthorizedAccessException
                or InvalidOperationException)
        {
            BrowserStatus = "The partition could not be read: " + exception.Message;
        }
    }

    private void ReloadCore2Entries()
    {
        Core2HddRootItem? root = SelectedCore2Root;
        CurrentPath = root is null ? "\\" : root.DriveLabel + _browserPath;
        if (root is null)
        {
            BrowserStatus = "Select an HLE partition to browse its files.";
            return;
        }

        try
        {
            IReadOnlyList<XboxHddFolderEntry> listing = XboxHddFolderWriter.ListDirectory(
                Core2FolderPath,
                root.PartitionName,
                _browserPath);
            foreach (XboxHddFolderEntry entry in listing)
            {
                string entryPath = string.Equals(_browserPath, "\\", StringComparison.Ordinal)
                    ? "\\" + entry.Name
                    : _browserPath + "\\" + entry.Name;
                uint size = entry.Size <= 0
                    ? 0
                    : (uint)Math.Min(entry.Size, uint.MaxValue);
                Entries.Add(new MemoryCardEntryItem(
                    entry.Name,
                    entryPath,
                    entry.IsDirectory,
                    size,
                    OpenDirectoryAsync,
                    ExportAsync,
                    BeginRenameAsync,
                    BeginDeleteAsync,
                    indices: null,
                    isReadOnly: entry.IsReadOnly));
            }

            HasEntries = Entries.Count > 0;
            BrowserStatus = HasEntries
                ? $"{Entries.Count} item(s)"
                : "This folder is empty.";
        }
        catch (Exception exception) when (
            exception is IOException
                or InvalidDataException
                or UnauthorizedAccessException
                or ArgumentException
                or InvalidOperationException
                or NotSupportedException
                or PathTooLongException)
        {
            BrowserStatus = "The folder could not be read: " + exception.Message;
        }
    }

    private bool EnsureFolderEditable(out string hddFolder, out Core2HddRootItem root)
    {
        hddFolder = Core2FolderPath;
        root = SelectedCore2Root!;
        if (IsBusy)
        {
            return false;
        }

        if (Shell.IsRunning)
        {
            Report("Power off HLE before changing its hard-disk folder.", error: true);
            return false;
        }

        if (SelectedCore2Root is not { } selected)
        {
            Report("Select an HLE partition first.", error: true);
            return false;
        }

        root = selected;
        return true;
    }

    private bool EnsureImportAvailable(out string destination)
    {
        destination = ImagePath;
        if (IsBusy)
        {
            return false;
        }

        if (IsSecondaryCoreFolder)
        {
            if (Shell.IsRunning)
            {
                Report("Power off HLE before importing saves into its hard disk.", error: true);
                return false;
            }

            destination = Core2FolderPath;
            return true;
        }

        return EnsureImageAvailable(out destination);
    }

    private bool EnsureImageAvailable(out string imagePath)
    {
        imagePath = ImagePath;
        if (IsBusy)
        {
            return false;
        }

        if (IsSecondaryCoreFolder)
        {
            Report("HLE uses the folder-backed hard disk; open its HDD folder or use its save imports instead.", error: true);
            return false;
        }

        if (Shell.IsRunning)
        {
            Report("Power off the console before changing the hard-disk image.", error: true);
            return false;
        }

        if (!HasImage || string.IsNullOrWhiteSpace(imagePath))
        {
            Report("Open an Xbox hard-disk image first.", error: true);
            return false;
        }

        if (Shell.IsHddInUse(imagePath))
        {
            Report("Stop the console before changing a mounted hard-disk image.", error: true);
            return false;
        }

        if (_imageReadOnly)
        {
            Report("The hard-disk image is read-only.", error: true);
            return false;
        }

        return true;
    }

    private bool EnsureEditable(out string imagePath, out HddPartitionItem partition)
    {
        partition = SelectedPartition!;
        if (!EnsureImageAvailable(out imagePath))
        {
            return false;
        }

        if (SelectedPartition is not { IsFormatted: true, IsDamaged: false } selected)
        {
            Report("Select a formatted partition first.", error: true);
            return false;
        }

        partition = selected;
        return true;
    }

    private async Task<bool> RunImageActionAsync(Func<string> action, bool reload)
    {
        IsBusy = true;
        try
        {
            string message = await Task.Run(action);
            Report(message, error: false);
            if (reload)
            {
                IsBusy = false;
                ReloadImage(resetBrowserPath: false);
            }

            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Report("The hard disk could not be changed: " + exception.Message, error: true);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<bool> RunImportActionAsync(
        Func<(string Message, IReadOnlyList<string> Warnings)> action)
    {
        IReadOnlyList<string> warnings = [];
        bool succeeded = await RunImageActionAsync(
            () =>
            {
                (string message, IReadOnlyList<string> actionWarnings) = action();
                warnings = actionWarnings;
                return message;
            },
            reload: true);
        if (succeeded)
        {
            foreach (string warning in warnings)
            {
                Shell.AddLog(
                    LogLevel.Warning,
                    warning,
                    reportBug: false,
                    category: LogCategory.HardDrive);
            }
        }

        return succeeded;
    }

    internal static string DescribeSoundtrackImport(XboxSoundtrackImportResult result)
    {
        string message =
            $"Imported {result.Songs} song(s) in {result.Soundtracks} soundtrack(s) "
            + $"({result.Converted} converted, {result.Copied} copied, {result.Reused} reused).";
        if (result.Skipped.Count > 0)
        {
            string reason = result.Skipped[0].Reason;
            message += $" {result.Skipped.Count} file(s) skipped";
            if (reason.Length > 0)
            {
                message += ": " + reason;
            }

            message += ".";
        }

        if (result.PreservedConsoleMusic)
        {
            message += " The existing MUSIC folder was kept as MUSIC.console.";
        }

        return message;
    }

    private void CloseEditors()
    {
        IsRenameOpen = false;
        IsDeletePending = false;
        IsNewFolderOpen = false;
        IsRestorePending = false;
        IsClearCachePending = false;
        _renameEntry = null;
        _deleteEntry = null;
    }

    private void NotifyCommands()
    {
        OnPropertyChanged(nameof(IsSecondaryCoreFolder));
        OnPropertyChanged(nameof(IsImageMode));
        OnPropertyChanged(nameof(Core2FolderPath));
        OnPropertyChanged(nameof(CanChooseImage));
        OnPropertyChanged(nameof(CanEditPartition));
        OnPropertyChanged(nameof(CanEditFolder));
        OnPropertyChanged(nameof(CanEditActive));
        OnPropertyChanged(nameof(CanImport));
        OnPropertyChanged(nameof(CanImportSoundtracks));
        OnPropertyChanged(nameof(CanClearCache));
        OnPropertyChanged(nameof(CanRestoreBackup));
        OpenImageCommand.NotifyCanExecuteChanged();
        ImportFileCommand.NotifyCanExecuteChanged();
        ImportFolderCommand.NotifyCanExecuteChanged();
        ImportXemuSavesCommand.NotifyCanExecuteChanged();
        ImportSavesFolderCommand.NotifyCanExecuteChanged();
        ImportContentFolderCommand.NotifyCanExecuteChanged();
        ImportSoundtracksCommand.NotifyCanExecuteChanged();
        NewFolderCommand.NotifyCanExecuteChanged();
        ClearCacheCommand.NotifyCanExecuteChanged();
        RestoreBackupCommand.NotifyCanExecuteChanged();
    }

    private void OnShellPropertyChanged(
        object? sender,
        System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!string.Equals(
                e.PropertyName,
                nameof(MainWindowViewModel.IsRunning),
                StringComparison.Ordinal))
        {
            return;
        }

        if (IsActive)
        {
            ReloadImage(resetBrowserPath: false);
        }
        else
        {
            NotifyCommands();
        }
    }

    private void Report(string message, bool error)
    {
        Shell.AddLog(
            error ? LogLevel.Error : LogLevel.Info,
            message,
            category: LogCategory.HardDrive);
        Shell.ShowToast(message);
    }
}
