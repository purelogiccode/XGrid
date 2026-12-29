using System.Threading.Tasks;
using XGrid.Frontend.Avalonia.ViewModels;
using XGrid.XboxFs;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins hard-disk manager row formatting and read-only entry state.</summary>
public sealed class HddPresentationTests
{
    [Fact]
    public void PartitionItem_ReportsFormattedSpaceAndUsedFraction()
    {
        var partition = new XboxHddPartition(
            "E",
            "Game saves and data",
            1,
            0x55F400,
            XboxHddPartitionTable.ESectorCount,
            isRetail: true,
            fromPartitionTable: false);
        var space = new FatxVolumeSpace(100, 40, 16_384);

        var item = new HddPartitionItem(partition, space, isDamaged: false);

        Assert.Equal("E:", item.DriveLabel);
        Assert.True(item.IsFormatted);
        Assert.False(item.IsDamaged);
        Assert.False(item.IsGameCache);
        Assert.Contains("free of", item.SpaceLabel, System.StringComparison.Ordinal);
        Assert.InRange(item.UsedPercent, 59.9, 60.1);
    }

    [Fact]
    public void PartitionItem_ReportsUnformattedAndDamagedGameCachePartitions()
    {
        var partition = new XboxHddPartition(
            "X",
            "Game cache",
            3,
            XboxHddPartitionTable.XStartLba,
            XboxHddPartitionTable.GameCacheSectors,
            isRetail: true,
            fromPartitionTable: false);

        var unformatted = new HddPartitionItem(partition, space: null, isDamaged: false);
        var damaged = new HddPartitionItem(partition, space: null, isDamaged: true);

        Assert.False(unformatted.IsFormatted);
        Assert.Equal("Not formatted", unformatted.SpaceLabel);
        Assert.True(unformatted.IsGameCache);
        Assert.Equal("Damaged", damaged.SpaceLabel);
        Assert.True(damaged.IsDamaged);
    }

    [Fact]
    public void SoundtrackImportResult_MentionsCountsSkippedFilesAndPreservedConsoleMusic()
    {
        var result = new XboxSoundtrackImportResult(
            Soundtracks: 2,
            Songs: 3,
            Converted: 1,
            Copied: 1,
            Reused: 1,
            PreservedConsoleMusic: true,
            Skipped: [new XboxSoundtrackSkip("Album", "Bad.mp3", "ffmpeg was not found.")]);

        string message = HddManagerViewModel.DescribeSoundtrackImport(result);

        Assert.Contains("3 song(s) in 2 soundtrack(s)", message, System.StringComparison.Ordinal);
        Assert.Contains("1 converted, 1 copied, 1 reused", message, System.StringComparison.Ordinal);
        Assert.Contains("1 file(s) skipped: ffmpeg was not found.", message, System.StringComparison.Ordinal);
        Assert.Contains("kept as MUSIC.console", message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void EntryItem_ReadOnlyDisablesRenameAndDelete()
    {
        Task NoOp(MemoryCardEntryItem _) => Task.CompletedTask;
        var writable = new MemoryCardEntryItem("FILE.BIN", "\\FILE.BIN", false, 10, NoOp, NoOp, NoOp, NoOp);
        var readOnly = new MemoryCardEntryItem(
            "LOCKED.BIN",
            "\\LOCKED.BIN",
            false,
            10,
            NoOp,
            NoOp,
            NoOp,
            NoOp,
            isReadOnly: true);

        Assert.True(writable.RenameCommand.CanExecute(null));
        Assert.True(writable.DeleteCommand.CanExecute(null));
        Assert.True(readOnly.IsReadOnly);
        Assert.False(readOnly.RenameCommand.CanExecute(null));
        Assert.False(readOnly.DeleteCommand.CanExecute(null));
        Assert.True(readOnly.ExportCommand.CanExecute(null));
    }
}
