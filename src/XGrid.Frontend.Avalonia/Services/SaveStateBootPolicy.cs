using System;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Pre-launch checks for "boot with save state". The core version, store
/// fingerprint and reported title id are checked again from the refresh once
/// the child process is running; this only prevents an obviously wrong title
/// from being booted.
/// </summary>
public static class SaveStateBootPolicy
{
    /// <summary>
    /// Explains why a library title cannot boot a managed state, or returns
    /// null when the pair is plausible.
    /// </summary>
    /// <param name="game">Library title to boot.</param>
    /// <param name="entry">State metadata.</param>
    /// <returns>A readable refusal, or null.</returns>
    public static string? DescribeMismatch(GameEntry game, SaveStateEntry entry)
    {
        ArgumentNullException.ThrowIfNull(game);
        return DescribeMismatch(game.TitleId, entry, game.XbeVersion);
    }

    /// <summary>
    /// Explains why a title id cannot boot a managed state, or returns null.
    /// </summary>
    /// <param name="gameTitleId">Title id of the library title, or 0 when unknown.</param>
    /// <param name="entry">State metadata.</param>
    /// <param name="gameXbeVersion">XBE version of the library title, or 0 when unknown.</param>
    /// <returns>A readable refusal, or null.</returns>
    public static string? DescribeMismatch(
        uint gameTitleId,
        SaveStateEntry entry,
        uint gameXbeVersion = 0)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (string.IsNullOrWhiteSpace(entry.SnapshotName))
        {
            return "the save-state record has no snapshot name";
        }

        if (entry.TitleId != 0 && gameTitleId != 0 && entry.TitleId != gameTitleId)
        {
            return "the save state belongs to a different title";
        }

        if (entry.XbeVersion != 0
            && gameXbeVersion != 0
            && entry.XbeVersion != gameXbeVersion)
        {
            return "the save state belongs to a different XBE version";
        }

        return null;
    }
}
