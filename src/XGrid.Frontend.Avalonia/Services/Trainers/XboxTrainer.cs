using System.Collections.Generic;

namespace XGrid.Frontend.Avalonia.Services.Trainers;

/// <summary>Parsed metadata and option labels of one Xbox console trainer file.</summary>
internal sealed class XboxTrainer
{
    /// <summary>Largest number of options one trainer can expose.</summary>
    internal const int MaxOptions = 100;

    /// <summary>Largest accepted trainer file size.</summary>
    internal const int MaxFileBytes = 1024 * 1024;

    /// <summary>Gets the trainer's own title.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Gets the option labels in option order.</summary>
    public IReadOnlyList<string> Labels { get; init; } = [];

    /// <summary>Gets the three title ids the trainer targets.</summary>
    public IReadOnlyList<uint> TitleIds { get; init; } = [];

    /// <summary>Gets a value indicating whether the file was scrambled .xbtf form.</summary>
    public bool IsXbtf { get; init; }

    /// <summary>Gets the trainer entry offset from its data start.</summary>
    public int EntryOffset { get; init; }

    /// <summary>Gets a value indicating whether the trainer checks the XBE build timestamp.</summary>
    public bool ChecksBuild { get; init; }

    /// <summary>Gets the build timestamps the trainer accepts, when known.</summary>
    public IReadOnlyList<uint> BuildTimes { get; init; } = [];

    /// <summary>Returns whether the trainer targets one title id.</summary>
    /// <param name="titleId">XBE certificate title id.</param>
    /// <returns>True when one of the trainer's title ids matches.</returns>
    public bool SupportsTitle(uint titleId)
    {
        if (titleId == 0)
        {
            return false;
        }

        foreach (uint candidate in TitleIds)
        {
            if (candidate == titleId)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Returns whether the trainer accepts one XBE build timestamp.</summary>
    /// <param name="timestamp">XBE header timestamp, or 0 when unknown.</param>
    /// <returns>True when the trainer has no known build list or the timestamp matches.</returns>
    public bool MatchesBuild(uint timestamp)
    {
        if (BuildTimes.Count == 0 || timestamp == 0)
        {
            return true;
        }

        foreach (uint candidate in BuildTimes)
        {
            if (candidate == timestamp)
            {
                return true;
            }
        }

        return false;
    }
}
