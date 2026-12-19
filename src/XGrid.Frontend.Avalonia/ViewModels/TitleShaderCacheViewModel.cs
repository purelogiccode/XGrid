using System;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Services;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>
/// Per-title shader-cache panel. It reports the title's file count, size and
/// last use, and clears only that title. The global budget and trim remain the
/// responsibility of the settings page.
/// </summary>
public sealed partial class TitleShaderCacheViewModel : ObservableObject
{
    private readonly ShaderCacheMaintenance _cache;
    private readonly uint _titleId;
    private readonly string? _discPath;
    private readonly Func<bool> _isRunningThisTitle;
    private readonly Func<ExtendedCoreStatistics?>? _readStatistics;
    private readonly Action<string> _notify;

    [ObservableProperty]
    private string _statsText = "Reading cache...";

    [ObservableProperty]
    private string _lastUsedText = string.Empty;

    [ObservableProperty]
    private string _runtimeText = "Not running this title.";

    [ObservableProperty]
    private bool _hasCache;

    /// <summary>Creates the panel for one library title.</summary>
    /// <param name="titleId">XBE title id, or 0 when unknown.</param>
    /// <param name="discPath">Disc image path used by the cache namespace.</param>
    /// <param name="cache">Shared shader-cache maintenance.</param>
    /// <param name="isRunningThisTitle">True while this title owns the running core.</param>
    /// <param name="notify">Shows the clear result to the user.</param>
    /// <param name="readStatistics">
    /// Optional live core snapshot provider used for the session cache counters.
    /// </param>
    internal TitleShaderCacheViewModel(
        uint titleId,
        string? discPath,
        ShaderCacheMaintenance cache,
        Func<bool> isRunningThisTitle,
        Action<string> notify,
        Func<ExtendedCoreStatistics?>? readStatistics = null)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(isRunningThisTitle);
        ArgumentNullException.ThrowIfNull(notify);
        _titleId = titleId;
        _discPath = discPath;
        _cache = cache;
        _isRunningThisTitle = isRunningThisTitle;
        _readStatistics = readStatistics;
        _notify = notify;
        RefreshCommand = new RelayCommand(Refresh);
        ClearCommand = new RelayCommand(Clear);
        Refresh();
    }

    /// <summary>Gets the command that re-reads the cache folder.</summary>
    public IRelayCommand RefreshCommand { get; }

    /// <summary>Gets the command that clears this title's cache.</summary>
    public IRelayCommand ClearCommand { get; }

    /// <summary>Re-reads the title's cache size, file count and last use.</summary>
    public void Refresh()
    {
        ShaderCacheTitleStats stats = _cache.GetTitleStats(_titleId, _discPath);
        HasCache = stats.FileCount > 0;
        StatsText = stats.FileCount == 0
            ? "No cached shaders for this title."
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{stats.FileCount:N0} files · {stats.Bytes / 1048576.0:0.0} MB");
        LastUsedText = stats.LastUsedUtc is { } lastUsed
            ? lastUsed.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : "Not used yet";
        ExtendedCoreStatistics? core = _isRunningThisTitle()
            ? _readStatistics?.Invoke()
            : null;
        RuntimeText = core is { } snapshot
            ? CoreStatisticsText.FormatCache(snapshot)
            : "Not running this title.";
    }

    private void Clear()
    {
        if (_isRunningThisTitle())
        {
            _notify("Power off the console before clearing the running game's shader cache.");
            return;
        }

        long freed = _cache.ClearTitle(_titleId, _discPath);
        Refresh();
        _notify(freed > 0
            ? string.Create(CultureInfo.InvariantCulture, $"Cleared {freed / 1048576.0:0.0} MB of shader cache for this title.")
            : "This title has no shader cache.");
    }
}
