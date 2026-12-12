using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace XGrid.Frontend.Avalonia.Services.Patches;

/// <summary>One conflict between two or more per-title patches.</summary>
internal sealed class TitlePatchConflict
{
    /// <summary>Creates a conflict.</summary>
    /// <param name="message">Readable explanation.</param>
    /// <param name="patches">Patches involved in the conflict.</param>
    public TitlePatchConflict(string message, IReadOnlyList<TitlePatch> patches)
    {
        Message = message;
        Patches = patches;
    }

    /// <summary>Gets the readable explanation.</summary>
    public string Message { get; }

    /// <summary>Gets the patches involved in the conflict.</summary>
    public IReadOnlyList<TitlePatch> Patches { get; }
}

/// <summary>The conflicts found in one set of patch files.</summary>
internal sealed class TitlePatchConflictReport
{
    /// <summary>Gets the conflicts, in discovery order.</summary>
    public IReadOnlyList<TitlePatchConflict> Conflicts { get; init; } = [];

    /// <summary>Gets a value indicating whether any patch is conflicted.</summary>
    public bool HasConflicts => Conflicts.Count > 0;

    /// <summary>Gets the conflict messages for one patch file.</summary>
    /// <param name="fileName">Bare patch file name.</param>
    /// <returns>The messages that mention this patch.</returns>
    public IReadOnlyList<string> For(string fileName)
    {
        var messages = new List<string>();
        foreach (TitlePatchConflict conflict in Conflicts)
        {
            if (conflict.Patches.Any(patch =>
                    string.Equals(patch.FileName, fileName, StringComparison.OrdinalIgnoreCase)))
            {
                messages.Add(conflict.Message);
            }
        }

        return messages;
    }
}

/// <summary>
/// Finds duplicate names, identical write sets and overlapping write ranges
/// with different bytes. A conflict is never resolved automatically: every
/// involved patch is shown and skipped until the user disables one.
/// </summary>
internal static class TitlePatchConflictAnalyzer
{
    /// <summary>Analyzes a set of loaded patches.</summary>
    /// <param name="patches">Patches to compare.</param>
    /// <returns>The report, with each patch's conflicts attached.</returns>
    public static TitlePatchConflictReport Analyze(IReadOnlyList<TitlePatch> patches)
    {
        ArgumentNullException.ThrowIfNull(patches);
        var conflicts = new List<TitlePatchConflict>();

        for (int leftIndex = 0; leftIndex < patches.Count; leftIndex++)
        {
            TitlePatch left = patches[leftIndex];
            for (int rightIndex = leftIndex + 1; rightIndex < patches.Count; rightIndex++)
            {
                TitlePatch right = patches[rightIndex];
                if (!CanApplyTogether(left, right))
                {
                    continue;
                }

                AddDuplicateName(conflicts, left, right);
                AddIdenticalWrites(conflicts, left, right);
                AddOverlap(conflicts, left, right);
            }
        }

        var annotated = new TitlePatchConflictReport { Conflicts = conflicts };
        foreach (TitlePatch patch in patches)
        {
            patch.Conflicts = annotated.For(patch.FileName);
        }

        return annotated;
    }

    private static bool CanApplyTogether(TitlePatch left, TitlePatch right)
    {
        return left.TitleId == right.TitleId
               && (left.Version is null
                   || right.Version is null
                   || left.Version == right.Version);
    }

    private static void AddDuplicateName(
        List<TitlePatchConflict> conflicts,
        TitlePatch left,
        TitlePatch right)
    {
        if (!string.Equals(left.Name, right.Name, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        conflicts.Add(new TitlePatchConflict(
            string.Create(
                CultureInfo.InvariantCulture,
                $"'{left.Name}' is defined by both {left.FileName} and {right.FileName}."),
            [left, right]));
    }

    private static void AddIdenticalWrites(
        List<TitlePatchConflict> conflicts,
        TitlePatch left,
        TitlePatch right)
    {
        if (left.Writes.Count != right.Writes.Count)
        {
            return;
        }

        for (int index = 0; index < left.Writes.Count; index++)
        {
            TitlePatchWrite a = left.Writes[index];
            TitlePatchWrite b = right.Writes[index];
            if (a.Address != b.Address || !a.Bytes.AsSpan().SequenceEqual(b.Bytes))
            {
                return;
            }
        }

        conflicts.Add(new TitlePatchConflict(
            $"{left.FileName} and {right.FileName} contain identical write sets.",
            [left, right]));
    }

    private static void AddOverlap(
        List<TitlePatchConflict> conflicts,
        TitlePatch left,
        TitlePatch right)
    {
        foreach (TitlePatchWrite a in left.Writes)
        {
            foreach (TitlePatchWrite b in right.Writes)
            {
                ulong start = Math.Max(a.Address, b.Address);
                ulong end = Math.Min(a.End, b.End);
                if (start >= end)
                {
                    continue;
                }

                int aOffset = (int)(start - a.Address);
                int bOffset = (int)(start - b.Address);
                int length = (int)(end - start);
                if (a.Bytes.AsSpan(aOffset, length).SequenceEqual(b.Bytes.AsSpan(bOffset, length)))
                {
                    continue;
                }

                conflicts.Add(new TitlePatchConflict(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{left.FileName} and {right.FileName} write different bytes over 0x{start:X8}..0x{end - 1:X8}."),
                    [left, right]));
                return;
            }
        }
    }
}
