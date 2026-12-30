using System.Threading.Tasks;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>
/// Host services the memory workbench needs: the running core's memory
/// channel, title identity, confirmations, folder access and logging. The
/// shell implements this; tests substitute a fake host.
/// </summary>
internal interface IMemoryWorkbenchHost
{
    /// <summary>Gets a value indicating whether a console session is running.</summary>
    bool IsRunning { get; }

    /// <summary>Gets a value indicating whether a save-state operation owns the core channel.</summary>
    bool IsSaveStateBusy { get; }

    /// <summary>Gets the running core's guest-memory channel, or null.</summary>
    ICoreMemory? Memory { get; }

    /// <summary>Gets the running core's scripted cheat service, or null.</summary>
    ICoreCheats? Cheats { get; }

    /// <summary>Gets a value indicating whether the active core supports trainer files.</summary>
    bool SupportsTrainers { get; }

    /// <summary>Gets the running title id, or 0 when unknown.</summary>
    uint CurrentTitleId { get; }

    /// <summary>Gets the running title name.</summary>
    string CurrentTitleName { get; }

    /// <summary>Gets the running XBE certificate version, or 0 when unknown.</summary>
    uint CurrentXbeVersion { get; }

    /// <summary>Gets the shell data folder that holds <c>cheats/</c>.</summary>
    string DataDirectory { get; }

    /// <summary>Asks the user to confirm a guest-memory write.</summary>
    /// <param name="headline">Short dialog headline.</param>
    /// <param name="message">Consequence text.</param>
    /// <param name="confirmText">Confirm button label.</param>
    /// <returns>True when the user confirmed.</returns>
    Task<bool> ConfirmWriteAsync(string headline, string message, string confirmText);

    /// <summary>Logs an informational memory-workbench event.</summary>
    /// <param name="message">Log message.</param>
    void LogInfo(string message);

    /// <summary>Logs a memory-workbench warning.</summary>
    /// <param name="message">Log message.</param>
    void LogWarning(string message);

    /// <summary>Logs a memory-workbench error.</summary>
    /// <param name="message">Log message.</param>
    void LogError(string message);

    /// <summary>Shows a transient shell toast.</summary>
    /// <param name="message">Toast text.</param>
    void ShowToast(string message);

    /// <summary>Creates and opens the per-title cheat folder.</summary>
    /// <returns>A task that completes when the launcher request finishes.</returns>
    Task OpenCheatsFolderAsync();

    /// <summary>Creates and opens the per-title trainer folder.</summary>
    /// <returns>A task that completes when the launcher request finishes.</returns>
    Task OpenTrainersFolderAsync();

    /// <summary>Lets the user choose a cheat or patch JSON file to import.</summary>
    /// <returns>The chosen path, or null when cancelled.</returns>
    Task<string?> PickImportFileAsync();

    /// <summary>Lets the user choose where to export a patch JSON file.</summary>
    /// <param name="suggestedName">Suggested file name.</param>
    /// <returns>The chosen path, or null when cancelled.</returns>
    Task<string?> PickExportFileAsync(string suggestedName);
}

/// <summary>Adapts <see cref="MainWindowViewModel"/> to the memory-workbench host contract.</summary>
internal sealed class MemoryWorkbenchHost(MainWindowViewModel shell) : IMemoryWorkbenchHost
{
    /// <inheritdoc />
    public bool IsRunning => shell.IsMemoryWorkbenchRunning;

    /// <inheritdoc />
    public bool IsSaveStateBusy => shell.IsMemoryChannelBusy;

    /// <inheritdoc />
    public ICoreMemory? Memory => shell.ActiveMemory;

    /// <inheritdoc />
    public ICoreCheats? Cheats => shell.ActiveCheats;

    /// <inheritdoc />
    public bool SupportsTrainers => shell.SupportsTrainers;

    /// <inheritdoc />
    public uint CurrentTitleId => shell.CurrentTitleId;

    /// <inheritdoc />
    public string CurrentTitleName => shell.CurrentTitleName;

    /// <inheritdoc />
    public uint CurrentXbeVersion => shell.CurrentXbeVersion;

    /// <inheritdoc />
    public string DataDirectory => shell.MemoryDataDirectory;

    /// <inheritdoc />
    public Task<bool> ConfirmWriteAsync(string headline, string message, string confirmText)
    {
        return shell.ConfirmMemoryWriteAsync(headline, message, confirmText);
    }

    /// <inheritdoc />
    public void LogInfo(string message)
    {
        shell.AddLog(LogLevel.Info, message, reportBug: false, category: LogCategory.Memory);
    }

    /// <inheritdoc />
    public void LogWarning(string message)
    {
        shell.AddLog(LogLevel.Warning, message, reportBug: false, category: LogCategory.Memory);
    }

    /// <inheritdoc />
    public void LogError(string message)
    {
        shell.AddLog(LogLevel.Error, message, reportBug: false, category: LogCategory.Memory);
    }

    /// <inheritdoc />
    public void ShowToast(string message)
    {
        shell.ShowToast(message);
    }

    /// <inheritdoc />
    public Task OpenCheatsFolderAsync()
    {
        return shell.OpenMemoryCheatsFolderAsync();
    }

    /// <inheritdoc />
    public Task OpenTrainersFolderAsync()
    {
        return shell.OpenMemoryTrainersFolderAsync();
    }

    /// <inheritdoc />
    public Task<string?> PickImportFileAsync()
    {
        return shell.Dialogs.PickFileAsync(
            "Choose a cheat or patch JSON file",
            FileDialogService.CheatFileTypes);
    }

    /// <inheritdoc />
    public Task<string?> PickExportFileAsync(string suggestedName)
    {
        return shell.Dialogs.PickSaveFileAsync(
            "Export cheat patch",
            suggestedName,
            FileDialogService.CheatFileTypes);
    }
}
