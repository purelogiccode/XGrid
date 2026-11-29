using System;
using System.IO;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services.Netplay;

/// <summary>Names the game a room is for so two players can check they match.</summary>
internal static class NetplayContent
{
    /// <summary>Builds the lobby content id for a game.</summary>
    /// <param name="game">Selected game.</param>
    /// <returns>A stable id, or an empty string when the game has no identity.</returns>
    internal static string ForGame(GameEntry game)
    {
        ArgumentNullException.ThrowIfNull(game);
        game.ResolveTitleId();
        if (game.HasDistinctTitleId)
        {
            return "xbox:" + game.TitleId.ToString("X8", System.Globalization.CultureInfo.InvariantCulture);
        }

        string name = Path.GetFileName(game.Path);
        return string.IsNullOrWhiteSpace(name)
            ? string.Empty
            : "file:" + name.ToUpperInvariant();
    }

    /// <summary>Returns true when a local game matches the room's content id.</summary>
    /// <param name="game">Local game.</param>
    /// <param name="contentId">Room content id.</param>
    /// <returns>True when the ids match, or when the room has no id.</returns>
    internal static bool Matches(GameEntry game, string? contentId)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (string.IsNullOrWhiteSpace(contentId))
        {
            return true;
        }

        string local = ForGame(game);
        return string.Equals(local, contentId, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Returns a short label for a content id.</summary>
    /// <param name="contentId">Room content id.</param>
    /// <returns>A human-readable label.</returns>
    internal static string Describe(string? contentId)
    {
        if (string.IsNullOrWhiteSpace(contentId))
        {
            return "Any game";
        }

        if (contentId.StartsWith("xbox:", StringComparison.OrdinalIgnoreCase))
        {
            return "Title " + contentId[5..].ToUpperInvariant();
        }

        if (contentId.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return contentId[5..];
        }

        return contentId;
    }
}
