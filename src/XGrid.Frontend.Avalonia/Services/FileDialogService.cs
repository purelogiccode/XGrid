using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>Host file and folder pickers backed by the main window's storage provider.</summary>
public sealed class FileDialogService
{
    /// <summary>Gets or sets the window whose storage provider is used.</summary>
    public Window? Window { get; set; }

    /// <summary>Opens a single-file picker and returns a local path, or null when cancelled.</summary>
    public async Task<string?> PickFileAsync(string title, IReadOnlyList<FilePickerFileType>? types = null)
    {
        if (Window?.StorageProvider is not { } storage)
        {
            return null;
        }

        IReadOnlyList<IStorageFile> files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = types,
        });

        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    /// <summary>Opens a save picker and returns a local path, or null when cancelled.</summary>
    public async Task<string?> PickSaveFileAsync(
        string title,
        string suggestedName,
        IReadOnlyList<FilePickerFileType>? types = null)
    {
        if (Window?.StorageProvider is not { } storage)
        {
            return null;
        }

        string extension = Path.GetExtension(suggestedName).TrimStart('.');
        IStorageFile? file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            FileTypeChoices = types,
            DefaultExtension = extension.Length > 0 ? extension : "bin",
            ShowOverwritePrompt = true,
        });

        return file?.TryGetLocalPath();
    }

    /// <summary>Opens a folder picker and returns a local path, or null when cancelled.</summary>
    public async Task<string?> PickFolderAsync(string title)
    {
        if (Window?.StorageProvider is not { } storage)
        {
            return null;
        }

        IReadOnlyList<IStorageFolder> folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
        });

        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    /// <summary>Launches the platform file manager at a folder path.</summary>
    public async Task OpenFolderAsync(string path)
    {
        if (Window?.Launcher is not { } launcher || string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        await launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(path));
    }

    /// <summary>Opens a URI in the platform browser.</summary>
    public async Task OpenUriAsync(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (Window?.Launcher is { } launcher)
        {
            await launcher.LaunchUriAsync(uri);
        }
    }

    /// <summary>Copies text to the platform clipboard.</summary>
    public async Task CopyTextAsync(string text)
    {
        if (Window?.Clipboard is { } clipboard)
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.CreateText(text));
            await clipboard.SetDataAsync(data);
        }
    }

    /// <summary>Common firmware filter.</summary>
    public static IReadOnlyList<FilePickerFileType> FirmwareTypes { get; } =
    [
        new FilePickerFileType("Firmware images") { Patterns = ["*.bin", "*.rom", "*.bios"] },
        new FilePickerFileType("All files") { Patterns = ["*"] },
    ];

    /// <summary>XBE images for the Developer symbol mapper.</summary>
    public static IReadOnlyList<FilePickerFileType> XbeTypes { get; } =
    [
        new FilePickerFileType("Xbox executables") { Patterns = ["*.xbe"] },
        new FilePickerFileType("All files") { Patterns = ["*"] },
    ];

    /// <summary>Symbol files that gdb can load for a homebrew build.</summary>
    public static IReadOnlyList<FilePickerFileType> SymbolTypes { get; } =
    [
        new FilePickerFileType("Symbol files")
        {
            Patterns = ["*.elf", "*.coff", "*.obj", "*.sym", "*.map", "*.out"],
        },
        new FilePickerFileType("All files") { Patterns = ["*"] },
    ];

    /// <summary>Xbox memory-unit images.</summary>
    public static IReadOnlyList<FilePickerFileType> MemoryCardTypes { get; } =
    [
        new FilePickerFileType("Xbox memory units") { Patterns = ["*.img", "*.bin", "*.xmu"] },
        new FilePickerFileType("All files") { Patterns = ["*"] },
    ];

    /// <summary>xemu configuration files.</summary>
    public static IReadOnlyList<FilePickerFileType> XemuConfigTypes { get; } =
    [
        new FilePickerFileType("xemu configuration") { Patterns = ["*.toml"] },
        new FilePickerFileType("All files") { Patterns = ["*"] },
    ];

    /// <summary>Raw and qcow2 Xbox hard-disk images.</summary>
    public static IReadOnlyList<FilePickerFileType> HardDiskTypes { get; } =
    [
        new FilePickerFileType("Xbox hard-disk images") { Patterns = ["*.qcow2", "*.raw", "*.img", "*.bin"] },
        new FilePickerFileType("All files") { Patterns = ["*"] },
    ];

    /// <summary>Common disc-image filter.</summary>
    public static IReadOnlyList<FilePickerFileType> DiscTypes { get; } =
    [
        new FilePickerFileType("Xbox and Chihiro images") { Patterns = ["*.iso", "*.xiso", "*.chd", "*.cci", "*.zar", "*.bin", "*.xbe"] },
        new FilePickerFileType("All files") { Patterns = ["*"] },
    ];

    /// <summary>Text bundles written by the Activity diagnostics export.</summary>
    public static IReadOnlyList<FilePickerFileType> DiagnosticsTextTypes { get; } =
    [
        new FilePickerFileType("Diagnostics text") { Patterns = ["*.txt", "*.log"] },
        new FilePickerFileType("All files") { Patterns = ["*"] },
    ];

    /// <summary>Cover images for the custom-cover importer.</summary>
    public static IReadOnlyList<FilePickerFileType> CoverImageTypes { get; } =
    [
        new FilePickerFileType("Cover images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp"] },
        new FilePickerFileType("All files") { Patterns = ["*"] },
    ];

    /// <summary>Xbox-format Chihiro games that can be converted to netboot images.</summary>
    public static IReadOnlyList<FilePickerFileType> ChihiroIsoTypes { get; } =
    [
        new FilePickerFileType("Chihiro Xbox-format ISOs") { Patterns = ["*.iso", "*.xiso"] },
        new FilePickerFileType("All files") { Patterns = ["*"] },
    ];

    /// <summary>Chihiro netboot images.</summary>
    public static IReadOnlyList<FilePickerFileType> NetbootTypes { get; } =
    [
        new FilePickerFileType("Chihiro netboot images") { Patterns = ["*.bin"] },
        new FilePickerFileType("All files") { Patterns = ["*"] },
    ];

    /// <summary>Core input recordings.</summary>
    public static IReadOnlyList<FilePickerFileType> InputRecordingTypes { get; } =
    [
        new FilePickerFileType("XGrid input recordings") { Patterns = ["*.xgin"] },
        new FilePickerFileType("All files") { Patterns = ["*"] },
    ];

    /// <summary>Chihiro card images.</summary>
    public static IReadOnlyList<FilePickerFileType> CardTypes { get; } =
    [
        new FilePickerFileType("Chihiro card images") { Patterns = ["*.bin"] },
        new FilePickerFileType("All files") { Patterns = ["*"] },
    ];

    /// <summary>Chihiro GD-ROM images that can be converted with a key ZIP.</summary>
    public static IReadOnlyList<FilePickerFileType> ChihiroDiscTypes { get; } =
    [
        new FilePickerFileType("Chihiro GD-ROM images") { Patterns = ["*.cue", "*.chd"] },
        new FilePickerFileType("All files") { Patterns = ["*"] },
    ];

    /// <summary>Sources a direct Chihiro launch can prepare.</summary>
    public static IReadOnlyList<FilePickerFileType> ChihiroSourceTypes { get; } =
    [
        new FilePickerFileType("Chihiro GD-ROM and netboot sources")
        {
            Patterns = ["*.cue", "*.chd", "*.zip", "*.iso", "*.xiso", "*.bin"],
        },
        new FilePickerFileType("All files") { Patterns = ["*"] },
    ];

    /// <summary>MAME key archives for a Chihiro GD-ROM.</summary>
    public static IReadOnlyList<FilePickerFileType> KeyArchiveTypes { get; } =
    [
        new FilePickerFileType("MAME key archives") { Patterns = ["*.zip"] },
        new FilePickerFileType("All files") { Patterns = ["*"] },
    ];

    /// <summary>Dynamic libraries used as an optional librashader runtime.</summary>
    public static IReadOnlyList<FilePickerFileType> RuntimeLibraryTypes { get; } =
    [
        new FilePickerFileType("shader runtime libraries")
        {
            Patterns = ["*.dll", "*.so", "*.dylib"],
        },
        new FilePickerFileType("All files") { Patterns = ["*"] },
    ];

    /// <summary>Common cheat and patch JSON files.</summary>
    public static IReadOnlyList<FilePickerFileType> CheatFileTypes { get; } =
    [
        new FilePickerFileType("Cheat and patch JSON") { Patterns = ["*.json"] },
        new FilePickerFileType("All files") { Patterns = ["*"] },
    ];

    /// <summary>Common hard-disk-image filter.</summary>
    public static IReadOnlyList<FilePickerFileType> DiskTypes { get; } =
    [
        new FilePickerFileType("Xbox disk images") { Patterns = ["*.qcow2", "*.img", "*.vhd", "*.bin"] },
        new FilePickerFileType("All files") { Patterns = ["*"] },
    ];

}
