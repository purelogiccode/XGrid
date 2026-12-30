using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services.Memory;
using XGrid.Frontend.Avalonia.Services.Patches;
using XGrid.Frontend.Avalonia.Services.Trainers;
using XGrid.Frontend.Avalonia.ViewModels;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the memory and cheat workbench: hex viewer validation and chunking,
/// exact/changed scans with hashing, watch/freeze writes, confirmation,
/// per-title cheat files in patch format, save-state reapply and shutdown.
/// </summary>
public sealed class MemoryWorkbenchTests : IDisposable
{
    private const uint TitleId = 0x4D530002u;
    private const uint XbeVersion = 0x01020304u;
    private const string TitleName = "Test Title";

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "xgrid-memory-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void ValueCodec_ParsesDecimalAndHexAndFormatsLittleEndian()
    {
        Assert.True(MemoryValue.TryParseValue("100", 4, out byte[] decimalValue, out _));
        Assert.Equal(new byte[] { 0x64, 0, 0, 0 }, decimalValue);
        Assert.True(MemoryValue.TryParseValue("0x1234", 2, out byte[] hexValue, out _));
        Assert.Equal(new byte[] { 0x34, 0x12 }, hexValue);
        Assert.False(MemoryValue.TryParseValue("0x100", 1, out _, out string overflow));
        Assert.Contains("does not fit", overflow, StringComparison.Ordinal);
        Assert.False(MemoryValue.TryParseValue("nope", 4, out _, out _));
        Assert.False(MemoryValue.TryParseValue(" ", 4, out _, out _));
        Assert.False(MemoryValue.TryParseValue("1", 3, out _, out _));

        Assert.Equal("0x00000123", MemoryValue.FormatValue(new byte[] { 0x23, 0x01, 0, 0 }));
        Assert.Equal("0x0064", MemoryValue.FormatValue(new byte[] { 0x64, 0 }));
        Assert.Equal("23 01 00 00", MemoryValue.FormatBytes(new byte[] { 0x23, 0x01, 0, 0 }));
        Assert.True(MemoryValue.TryParseWriteBytes("DE AD,BE-EF:01", out byte[] write, out _));
        Assert.Equal(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0x01 }, write);
        Assert.False(MemoryValue.TryParseWriteBytes("123", out _, out string odd));
        Assert.NotEmpty(odd);
        Assert.False(MemoryValue.TryParseWriteBytes("ZZ", out _, out _));
    }

    [Fact]
    public void ValueCodec_EncodesUtf8AndUtf16LeTextAndEnforcesLimits()
    {
        Assert.True(MemoryValue.TryParseString("Halo", MemoryStringEncoding.Utf8, out byte[] utf8, out _));
        Assert.Equal(new byte[] { 0x48, 0x61, 0x6C, 0x6F }, utf8);
        Assert.Equal("Halo", MemoryValue.FormatString(utf8, MemoryStringEncoding.Utf8));

        Assert.True(MemoryValue.TryParseString("Hi", MemoryStringEncoding.Utf16Le, out byte[] utf16, out _));
        Assert.Equal(new byte[] { 0x48, 0x00, 0x69, 0x00 }, utf16);
        Assert.Equal("Hi", MemoryValue.FormatString(utf16, MemoryStringEncoding.Utf16Le));

        Assert.True(MemoryValue.TryParseString("hé", MemoryStringEncoding.Utf8, out byte[] accented, out _));
        Assert.Equal(new byte[] { 0x68, 0xC3, 0xA9 }, accented);

        Assert.False(MemoryValue.TryParseString(string.Empty, MemoryStringEncoding.Utf8, out _, out string empty));
        Assert.Contains("Enter text", empty, StringComparison.Ordinal);

        Assert.False(MemoryValue.TryParseString(
            new string('a', MemoryValue.MaxStringCharacters + 1),
            MemoryStringEncoding.Utf8,
            out _,
            out string tooLong));
        Assert.Contains("characters", tooLong, StringComparison.Ordinal);

        Assert.False(MemoryValue.TryParseString(
            new string('€', 100),
            MemoryStringEncoding.Utf8,
            out _,
            out string tooManyBytes));
        Assert.Contains("bytes", tooManyBytes, StringComparison.Ordinal);
    }

    [Fact]
    public void MemoryAccess_ChunksTransfersAtOneMiBAndRejectsOutsideRam()
    {
        const int size = 3 * 1024 * 1024;
        var memory = new FakeMemory(size);
        memory.Fill(static index => (byte)((index * 31) + 7));
        int readLength = (2 * MemoryAccess.MaxTransferBytes) + 123;
        byte[] read = new byte[readLength];

        Assert.True(
            MemoryAccess.TryReadRange(memory, memory.RamSize, 0x1000, read, out string problem),
            problem);
        Assert.Equal(memory.ReadBytes(0x1000, readLength), read);
        Assert.Equal(3, memory.Reads.Count);
        Assert.All(memory.Reads, call => Assert.True(call.Size <= MemoryAccess.MaxTransferBytes));
        Assert.True(memory.MaxReadSize <= MemoryAccess.MaxTransferBytes);

        byte[] write = new byte[(2 * MemoryAccess.MaxTransferBytes) + 55];
        for (int index = 0; index < write.Length; index++)
        {
            write[index] = (byte)(index % 251);
        }

        Assert.True(
            MemoryAccess.TryWriteRange(memory, memory.RamSize, 0x2000, write, out problem),
            problem);
        Assert.Equal(write, memory.ReadBytes(0x2000, write.Length));
        Assert.Equal(3, memory.Writes.Count);
        Assert.True(memory.MaxWriteSize <= MemoryAccess.MaxTransferBytes);

        Assert.False(
            MemoryAccess.ValidateRange(64 * 1024, 0x10000, 1, out string rangeProblem));
        Assert.Contains("outside guest RAM", rangeProblem, StringComparison.Ordinal);
        Assert.Contains("MMIO", rangeProblem, StringComparison.Ordinal);
        Assert.False(MemoryAccess.ValidateRange(64 * 1024, 0, 0, out _));
        Assert.False(MemoryAccess.ValidateRange(0, 0, 4, out _));
        int readsBefore = memory.Reads.Count;
        Assert.False(MemoryAccess.TryReadRange(
            memory,
            memory.RamSize,
            memory.RamSize - 3,
            new byte[8],
            out _));
        Assert.Equal(readsBefore, memory.Reads.Count);
    }

    [Fact]
    public void Scanner_FindsValuesAcrossChunksAndOverlap()
    {
        const int ramSize = 2500000;
        int stride = MemoryAccess.MaxTransferBytes - MemoryScanner.MaxPatternBytes;
        byte[] pattern = [0x11, 0x22, 0x33, 0x44];
        var memory = new FakeMemory(ramSize);
        uint[] expected =
        [
            0x100,
            (uint)(stride - 2),
            (uint)(stride + 1000),
            ramSize - 8,
        ];
        foreach (uint address in expected)
        {
            memory.WriteBytesSilently(address, pattern);
        }

        var progress = new List<MemoryScanProgress>();
        MemoryScanResult result = MemoryScanner.FirstExact(
            memory,
            memory.RamSize,
            pattern,
            CancellationToken.None,
            progress.Add);

        Assert.True(result.Succeeded, result.Problem);
        Assert.NotNull(result.State);
        Assert.Equal(expected, result.State!.Candidates.Select(item => item.Address).ToArray());
        Assert.All(result.State.Candidates, item => Assert.Equal(pattern, item.Value));
        Assert.True(memory.MaxReadSize <= MemoryAccess.MaxTransferBytes);
        Assert.True(memory.MaxHashSize <= MemoryAccess.MaxTransferBytes);
        Assert.True(memory.Hashes.Count >= 2);
        Assert.NotEmpty(progress);
        Assert.Equal(100, progress[^1].Percent);
    }

    [Fact]
    public void Scanner_NextExactAndChangedUseThePollingHashAndSkipUnchangedChunks()
    {
        int stride = MemoryAccess.MaxTransferBytes - MemoryScanner.MaxPatternBytes;
        var memory = new FakeMemory(2_500_000);
        byte[] pattern = [0x64, 0, 0, 0];
        uint addressA = 0x200;
        uint addressB = (uint)(stride + 0x300);
        uint addressC = (uint)((2 * stride) + 0x100);
        memory.WriteBytesSilently(addressA, pattern);
        memory.WriteBytesSilently(addressB, pattern);
        memory.WriteBytesSilently(addressC, pattern);

        MemoryScanResult first = MemoryScanner.FirstExact(
            memory,
            memory.RamSize,
            pattern,
            CancellationToken.None);
        Assert.True(first.Succeeded, first.Problem);
        Assert.Equal(3, first.State!.Candidates.Count);

        memory.ResetCalls();
        memory.WriteBytesSilently(addressB, new byte[] { 1, 0, 0, 0 });
        MemoryScanResult exact = MemoryScanner.NextExact(
            memory,
            memory.RamSize,
            first.State,
            pattern,
            CancellationToken.None);
        Assert.True(exact.Succeeded, exact.Problem);
        Assert.Equal(
            [addressA, addressC],
            exact.State!.Candidates.Select(item => item.Address).ToArray());
        Assert.Equal(3, memory.Hashes.Count);
        Assert.Single(memory.Reads);
        Assert.Equal((uint)stride, memory.Reads[0].Address);
        Assert.True(memory.MaxReadSize <= MemoryAccess.MaxTransferBytes);
        Assert.True(memory.MaxHashSize <= MemoryAccess.MaxTransferBytes);

        memory.ResetCalls();
        memory.WriteBytesSilently(addressA, new byte[] { 0x64, 0, 0, 1 });
        MemoryScanResult changed = MemoryScanner.NextChanged(
            memory,
            memory.RamSize,
            exact.State,
            CancellationToken.None);
        Assert.True(changed.Succeeded, changed.Problem);
        Assert.Equal(
            [addressA],
            changed.State!.Candidates.Select(item => item.Address).ToArray());
        Assert.Equal(new byte[] { 0x64, 0, 0, 1 }, changed.State.Candidates[0].Value);
        Assert.Equal(2, memory.Hashes.Count);
        Assert.Single(memory.Reads);
        Assert.Equal(0u, memory.Reads[0].Address);

        memory.ResetCalls();
        MemoryScanResult unchanged = MemoryScanner.NextChanged(
            memory,
            memory.RamSize,
            changed.State,
            CancellationToken.None);
        Assert.True(unchanged.Succeeded, unchanged.Problem);
        Assert.Empty(unchanged.State!.Candidates);
        Assert.Single(memory.Hashes);
        Assert.Empty(memory.Reads);
    }

    [Fact]
    public void Scanner_ReportsCoreFailuresAndHonorsCancellation()
    {
        var memory = new FakeMemory(2 * 1024 * 1024);
        byte[] pattern = [1, 2, 3, 4];
        memory.RejectHashes = true;
        MemoryScanResult hashFailure = MemoryScanner.FirstExact(
            memory,
            memory.RamSize,
            pattern,
            CancellationToken.None);
        Assert.False(hashFailure.Succeeded);
        Assert.NotEmpty(hashFailure.Problem);

        memory.RejectHashes = false;
        memory.RejectReads = true;
        MemoryScanResult readFailure = MemoryScanner.FirstExact(
            memory,
            memory.RamSize,
            pattern,
            CancellationToken.None);
        Assert.False(readFailure.Succeeded);
        Assert.NotEmpty(readFailure.Problem);

        memory.RejectReads = false;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            MemoryScanner.FirstExact(memory, memory.RamSize, pattern, cancellation.Token));
    }

    [Fact]
    public void Scanner_FindsUtf8AndUtf16TextAcrossChunksAndFiltersThem()
    {
        const int ramSize = 2_500_000;
        byte[] utf8 = Encoding.UTF8.GetBytes("HELLO-XBOX");
        byte[] changedUtf8 = Encoding.UTF8.GetBytes("HELLO-XBOY");
        byte[] utf16 = Encoding.Unicode.GetBytes("Halo");
        int stride = MemoryAccess.MaxTransferBytes - Math.Max(MemoryScanner.MaxPatternBytes, utf8.Length - 1);
        var memory = new FakeMemory(ramSize);
        uint first = (uint)(stride - 5);
        uint second = (uint)(stride + 0x800);
        memory.WriteBytesSilently(first, utf8);
        memory.WriteBytesSilently(second, utf8);
        memory.WriteBytesSilently(0x120, utf16);

        MemoryScanResult result = MemoryScanner.FirstText(
            memory,
            memory.RamSize,
            MemoryScanKind.TextUtf8,
            utf8,
            CancellationToken.None);

        Assert.True(result.Succeeded, result.Problem);
        Assert.NotNull(result.State);
        Assert.True(result.State!.IsText);
        Assert.Equal(MemoryScanKind.TextUtf8, result.State.Kind);
        Assert.Equal([first, second], result.State.Candidates.Select(item => item.Address).ToArray());
        Assert.All(result.State.Candidates, item => Assert.Equal(utf8, item.Value));
        Assert.True(memory.MaxReadSize <= MemoryAccess.MaxTransferBytes);
        Assert.True(memory.MaxHashSize <= MemoryAccess.MaxTransferBytes);

        memory.ResetCalls();
        memory.WriteBytesSilently(second, changedUtf8);
        MemoryScanResult exact = MemoryScanner.NextExact(
            memory,
            memory.RamSize,
            result.State,
            utf8,
            CancellationToken.None);
        Assert.True(exact.Succeeded, exact.Problem);
        Assert.Equal([first], exact.State!.Candidates.Select(item => item.Address).ToArray());
        Assert.True(exact.State.IsText);
        Assert.Single(memory.Reads);
        Assert.Equal((uint)stride, memory.Reads[0].Address);

        MemoryScanResult changed = MemoryScanner.NextChanged(
            memory,
            memory.RamSize,
            result.State,
            CancellationToken.None);
        Assert.True(changed.Succeeded, changed.Problem);
        MemoryScanCandidate changedCandidate = Assert.Single(changed.State!.Candidates);
        Assert.Equal(second, changedCandidate.Address);
        Assert.Equal(changedUtf8, changedCandidate.Value);

        MemoryScanResult text16 = MemoryScanner.FirstText(
            memory,
            memory.RamSize,
            MemoryScanKind.TextUtf16Le,
            utf16,
            CancellationToken.None);
        Assert.True(text16.Succeeded, text16.Problem);
        MemoryScanCandidate utf16Candidate = Assert.Single(text16.State!.Candidates);
        Assert.Equal(0x120u, utf16Candidate.Address);
        Assert.Equal(utf16, utf16Candidate.Value);
        Assert.Equal(MemoryScanKind.TextUtf16Le, text16.State.Kind);
        Assert.True(memory.MaxReadSize <= MemoryAccess.MaxTransferBytes);
    }

    [Fact]
    public async Task Workbench_TextScansFindUtf8AndUtf16LeAndKeepWatchNumeric()
    {
        using TestContext context = CreateSession(ramSize: 64 * 1024);
        byte[] utf16 = Encoding.Unicode.GetBytes("Halo");
        context.Memory.WriteBytesSilently(0x200, utf16);
        context.Vm.SelectedScanModeIndex = 2;
        context.Vm.ValueText = "Halo";

        Assert.True(await context.Vm.RunFirstScanAsync(), context.Vm.ScanStatus);
        MemoryCandidateItem candidate = Assert.Single(context.Vm.Candidates);
        Assert.Equal(0x200u, candidate.Address);
        Assert.Equal("\"Halo\"", candidate.ValueText);
        Assert.False(candidate.CanWatch);
        context.Vm.WatchCandidate(candidate);
        Assert.Empty(context.Vm.Watches);
        Assert.Contains("1, 2 or 4 bytes", context.Host.Toasts[^1], StringComparison.Ordinal);

        Assert.True(await context.Vm.RunNextScanAsync(changed: false), context.Vm.ScanStatus);
        Assert.Single(context.Vm.Candidates);

        context.Vm.SelectedScanModeIndex = 0;
        Assert.False(await context.Vm.RunNextScanAsync(changed: true));
        Assert.Contains("same scan type", context.Vm.ScanStatus, StringComparison.Ordinal);

        byte[] utf8 = Encoding.UTF8.GetBytes("Xbox");
        context.Memory.WriteBytesSilently(0x400, utf8);
        context.Vm.SelectedScanModeIndex = 1;
        context.Vm.ValueText = "Xbox";
        Assert.True(await context.Vm.RunFirstScanAsync(), context.Vm.ScanStatus);
        MemoryCandidateItem textCandidate = Assert.Single(context.Vm.Candidates);
        Assert.Equal(0x400u, textCandidate.Address);
        Assert.Equal("\"Xbox\"", textCandidate.ValueText);

        context.Vm.ValueText = "Xbo";
        Assert.False(await context.Vm.RunNextScanAsync(changed: false));
        Assert.Contains("same encoded length", context.Vm.ScanStatus, StringComparison.Ordinal);

        context.Vm.ValueText = new string('a', MemoryValue.MaxStringCharacters + 1);
        Assert.False(await context.Vm.RunFirstScanAsync());
        Assert.Contains("128 characters", context.Vm.ScanStatus, StringComparison.Ordinal);
    }

    [Fact]
    public void Scanner_CapsLargeScanCandidates()
    {
        var memory = new FakeMemory(64 * 1024);
        MemoryScanResult result = MemoryScanner.FirstExact(
            memory,
            memory.RamSize,
            [0],
            CancellationToken.None);

        Assert.True(result.Succeeded, result.Problem);
        Assert.NotNull(result.State);
        Assert.True(result.State!.Capped);
        Assert.Equal(MemoryScanner.MaxCandidates, result.State.Candidates.Count);
        Assert.True(memory.MaxReadSize <= MemoryAccess.MaxTransferBytes);
    }

    [Fact]
    public async Task Workbench_HexViewerJumpRangeValidationAndWriteConfirmation()
    {
        using TestContext context = CreateSession(ramSize: 1024);
        context.Memory.Fill(static index => (byte)index);
        context.Vm.AddressText = "0x00000010";

        await context.Vm.JumpCommand.ExecuteAsync(null);

        Assert.Equal(0x10u, context.Vm.ViewAddress);
        Assert.Equal(16, context.Vm.HexRows.Count);
        Assert.Equal("0x00000010", context.Vm.HexRows[0].AddressText);
        Assert.Contains("Showing 0x00000010", context.Vm.HexStatus, StringComparison.Ordinal);
        Assert.True(context.Memory.MaxReadSize <= MemoryAccess.MaxTransferBytes);

        context.Vm.AddressText = "not-an-address";
        await context.Vm.JumpCommand.ExecuteAsync(null);
        Assert.Contains("hexadecimal address", context.Vm.HexStatus, StringComparison.Ordinal);
        Assert.Equal(0x10u, context.Vm.ViewAddress);

        int readsBefore = context.Memory.Reads.Count;
        context.Vm.AddressText = "0x00000400";
        await context.Vm.JumpCommand.ExecuteAsync(null);
        Assert.Contains("outside guest RAM", context.Vm.HexStatus, StringComparison.Ordinal);
        Assert.Equal(0x10u, context.Vm.ViewAddress);
        Assert.Equal(readsBefore, context.Memory.Reads.Count);

        context.Vm.AddressText = "0x00000110";
        await context.Vm.JumpCommand.ExecuteAsync(null);
        Assert.Equal(0x110u, context.Vm.ViewAddress);
        await context.Vm.PreviousPageCommand.ExecuteAsync(null);
        Assert.Equal(0x10u, context.Vm.ViewAddress);

        context.Vm.WriteAddressText = "0x00000200";
        context.Vm.WriteBytesText = "DE AD BE EF";
        context.Host.ConfirmResult = false;
        Assert.False(await context.Vm.TryWriteDirectAsync());
        Assert.Equal("Write cancelled.", context.Vm.WriteStatus);
        Assert.Equal(0, context.Memory.WriteAttempts);

        context.Host.ConfirmResult = true;
        Assert.True(await context.Vm.TryWriteDirectAsync());
        Assert.Equal(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }, context.Memory.ReadBytes(0x200, 4));
        Assert.Equal(2, context.Host.Confirmations.Count);
        Assert.Equal("Write guest RAM?", context.Host.Confirmations[^1].Headline);
        Assert.Contains("Wrote 4 byte", context.Vm.WriteStatus, StringComparison.Ordinal);

        context.Vm.WriteAddressText = "0x00000400";
        int confirmations = context.Host.Confirmations.Count;
        int writeAttempts = context.Memory.WriteAttempts;
        Assert.False(await context.Vm.TryWriteDirectAsync());
        Assert.Contains("outside guest RAM", context.Vm.WriteStatus, StringComparison.Ordinal);
        Assert.Equal(confirmations, context.Host.Confirmations.Count);
        Assert.Equal(writeAttempts, context.Memory.WriteAttempts);

        context.Vm.WriteAddressText = "0x00000210";
        context.Vm.WriteBytesText = "01 02";
        context.Memory.RejectWrites = true;
        Assert.False(await context.Vm.TryWriteDirectAsync());
        Assert.Contains("core refused", context.Vm.WriteStatus, StringComparison.Ordinal);
        Assert.Contains(context.Host.Warnings, message =>
            message.Contains("Guest-memory write failed", StringComparison.Ordinal));
        Assert.Empty(context.Host.Errors);
    }

    [Fact]
    public async Task Workbench_FindsValueFreezesRewritesAndUnfreezes()
    {
        using TestContext context = CreateSession(ramSize: 64 * 1024);
        byte[] target = [0x64, 0, 0, 0];
        MemoryWatchItem watch = await WatchValueAsync(context, 0x100, target);

        Assert.True(context.Vm.HasWatches);
        Assert.Single(context.Host.Confirmations);
        Assert.Equal("Freeze guest RAM value?", context.Host.Confirmations[0].Headline);
        Assert.True(watch.Frozen);
        Assert.True(File.Exists(context.Store.PathForTitle(TitleId)));

        context.Memory.WriteBytesSilently(0x100, new byte[4]);
        int writesBefore = context.Memory.Writes.Count;
        await context.Vm.PollNowAsync();
        Assert.Equal(target, context.Memory.ReadBytes(0x100, 4));
        Assert.True(context.Memory.Writes.Count > writesBefore);
        Assert.All(context.Memory.Writes, write => Assert.Equal(target, write.Bytes));

        await context.Vm.SetWatchFrozenAsync(watch, false);
        Assert.False(watch.Frozen);
        context.Memory.WriteBytesSilently(0x100, new byte[4]);
        int writesAfterUnfreeze = context.Memory.Writes.Count;
        await context.Vm.PollNowAsync();
        Assert.Equal(writesAfterUnfreeze, context.Memory.Writes.Count);
        Assert.Equal(new byte[4], context.Memory.ReadBytes(0x100, 4));
        Assert.True(context.Store.TryLoadTitle(TitleId, out MemoryCheatDocument saved, out _));
        Assert.False(Assert.Single(saved.Entries).Frozen);

        context.Vm.WatchCandidate(Assert.Single(context.Vm.Candidates));
        Assert.Single(context.Vm.Watches);
        Assert.Contains(context.Host.Toasts, toast =>
            toast.Contains("already watched", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Workbench_FreezeRequiresConfirmationAndCoreRefusalDisablesIt()
    {
        using TestContext context = CreateSession(ramSize: 64 * 1024);
        byte[] target = [0x2A, 0, 0, 0];
        context.Memory.WriteBytesSilently(0x80, target);
        context.Vm.SelectedWidth = 4;
        context.Vm.ValueText = "0x2A";
        Assert.True(await context.Vm.RunFirstScanAsync());
        context.Vm.WatchCandidate(Assert.Single(context.Vm.Candidates));
        MemoryWatchItem watch = Assert.Single(context.Vm.Watches);
        Assert.False(watch.Frozen);

        context.Host.ConfirmResult = false;
        await context.Vm.SetWatchFrozenAsync(watch, true);
        Assert.False(watch.Frozen);
        Assert.Equal(0, context.Memory.WriteAttempts);
        Assert.Single(context.Host.Confirmations);

        context.Memory.RejectWrites = true;
        context.Host.ConfirmResult = true;
        await context.Vm.SetWatchFrozenAsync(watch, true);
        Assert.False(watch.Frozen);
        Assert.True(context.Memory.WriteAttempts > 0);
        Assert.Contains("refused", watch.ProblemText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(context.Host.Warnings, message =>
            message.Contains("was refused by the core", StringComparison.Ordinal));
        Assert.True(context.Store.TryLoadTitle(TitleId, out MemoryCheatDocument saved, out _));
        Assert.False(Assert.Single(saved.Entries).Frozen);
    }

    [Fact]
    public async Task Workbench_LoadedOutOfRangeFreezeIsRefusedWithoutAWrite()
    {
        PrepareDirectory();
        var store = new MemoryCheatStore(_directory);
        Assert.True(store.SaveTitle(
            TitleId,
            XbeVersion,
            TitleName,
            [new MemoryCheatEntry
            {
                Address = 0xFFFF0000u,
                Bytes = [1, 0, 0, 0],
                Frozen = true,
            }],
            out _));
        using TestContext context = CreateSession(ramSize: 64 * 1024);
        MemoryWatchItem watch = Assert.Single(context.Vm.Watches);
        Assert.True(watch.Frozen);

        await context.Vm.PollNowAsync();

        Assert.False(watch.Frozen);
        Assert.Contains("outside guest RAM", watch.ProblemText, StringComparison.Ordinal);
        Assert.Equal(0, context.Memory.WriteAttempts);
        Assert.Contains(context.Host.Warnings, message =>
            message.Contains("was refused by the core", StringComparison.Ordinal));
        Assert.True(store.TryLoadTitle(TitleId, out MemoryCheatDocument saved, out _));
        Assert.False(Assert.Single(saved.Entries).Frozen);
    }

    [Fact]
    public async Task Workbench_SaveStateLoadReappliesFreezesAndPausesDuringBusyChannel()
    {
        using TestContext context = CreateSession(ramSize: 64 * 1024);
        byte[] target = [0x09, 0, 0, 0];
        MemoryWatchItem watch = await WatchValueAsync(context, 0x120, target);
        Assert.True(watch.Frozen);

        context.Memory.WriteBytesSilently(0x120, new byte[4]);
        context.Host.IsSaveStateBusy = true;
        int writesBefore = context.Memory.Writes.Count;
        await context.Vm.PollNowAsync();
        Assert.Equal(writesBefore, context.Memory.Writes.Count);
        Assert.Equal(new byte[4], context.Memory.ReadBytes(0x120, 4));
        context.Host.IsSaveStateBusy = false;

        await context.Vm.ReapplyFreezesAfterSaveStateLoadAsync();

        Assert.Equal(target, context.Memory.ReadBytes(0x120, 4));
        Assert.True(context.Memory.Writes.Count > writesBefore);
        Assert.Contains("Reapplied 1 active freeze", context.Vm.CheatStatus, StringComparison.Ordinal);
        Assert.Contains(context.Host.Infos, message =>
            message.Contains("after the save-state load", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Workbench_SessionEndAndShutdownStopWritesAndRestorePersistedFreezes()
    {
        using TestContext context = CreateSession(ramSize: 64 * 1024);
        byte[] target = [0x55, 0, 0, 0];
        MemoryWatchItem watch = await WatchValueAsync(context, 0x140, target);
        Assert.True(watch.Frozen);

        context.Host.IsRunning = false;
        context.Vm.OnSessionEnded();
        context.Memory.WriteBytesSilently(0x140, new byte[4]);
        int writesAfterStop = context.Memory.Writes.Count;
        await context.Vm.PollNowAsync();
        Assert.Equal(writesAfterStop, context.Memory.Writes.Count);
        Assert.Equal(new byte[4], context.Memory.ReadBytes(0x140, 4));
        Assert.Contains("Freeze polling stopped", context.Vm.CheatStatus, StringComparison.Ordinal);

        Assert.True(context.Store.TryLoadTitle(TitleId, out MemoryCheatDocument saved, out _));
        Assert.True(Assert.Single(saved.Entries).Frozen);

        var host = new FakeHost(_directory, context.Memory);
        var reopened = new MemoryWorkbenchViewModel(host);
        reopened.OnSessionStarted();
        MemoryWatchItem restored = Assert.Single(reopened.Watches);
        Assert.True(restored.Frozen);
        await reopened.PollNowAsync();
        Assert.Equal(target, context.Memory.ReadBytes(0x140, 4));

        context.Memory.WriteBytesSilently(0x140, new byte[4]);
        int writesBeforeShutdown = context.Memory.Writes.Count;
        reopened.Shutdown();
        await reopened.PollNowAsync();
        await reopened.ReapplyFreezesAfterSaveStateLoadAsync();
        Assert.Equal(writesBeforeShutdown, context.Memory.Writes.Count);
        Assert.Equal(new byte[4], context.Memory.ReadBytes(0x140, 4));
    }

    [Fact]
    public async Task Workbench_ImportsPatchFormatExportsFrozenEntriesAndTracksFile()
    {
        using TestContext context = CreateSession(ramSize: 64 * 1024);
        string importPath = Path.Combine(_directory, "import.json");
        PrepareDirectory();
        File.WriteAllText(
            importPath,
            $$"""
            {
              "titleId": "{{TitleId:X8}}",
              "name": "Imported patch",
              "writes": [{ "address": "0x00000100", "bytes": "64 00 00 00" }]
            }
            """,
            new UTF8Encoding(false));
        context.Host.ImportPath = importPath;

        Assert.True(await context.Vm.RunImportAsync());
        MemoryWatchItem watch = Assert.Single(context.Vm.Watches);
        Assert.Equal(0x100u, watch.Entry.Address);
        Assert.False(watch.Frozen);
        Assert.Empty(context.Host.Confirmations);
        Assert.True(context.Store.TryLoadTitle(TitleId, out MemoryCheatDocument imported, out _));
        Assert.False(Assert.Single(imported.Entries).Frozen);

        string exportPath = Path.Combine(_directory, "export", "cheat.json");
        context.Host.ExportPath = exportPath;
        Assert.False(await context.Vm.RunExportAsync());
        Assert.False(File.Exists(exportPath));

        context.Memory.WriteBytesSilently(0x100, new byte[] { 0x64, 0, 0, 0 });
        await context.Vm.SetWatchFrozenAsync(watch, true);
        Assert.True(await context.Vm.RunExportAsync());
        Assert.True(File.Exists(exportPath));
        string json = File.ReadAllText(exportPath);
        Assert.True(
            TitlePatchStore.TryParseText(exportPath, json, string.Empty, string.Empty, string.Empty, out TitlePatch? patch, out string parseError),
            parseError);
        Assert.NotNull(patch);
        Assert.Equal(TitleId, patch.TitleId);
        Assert.Equal(XbeVersion, patch.Version);
        Assert.Equal(new byte[] { 0x64, 0, 0, 0 }, Assert.Single(patch.Writes).Bytes);
        Assert.DoesNotContain("\"label\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"frozen\"", json, StringComparison.Ordinal);

        string activePath = Path.Combine(_directory, "active.json");
        File.WriteAllText(
            activePath,
            $$"""
            {
              "titleId": "{{TitleId:X8}}",
              "writes": [
                { "address": "0x00000200", "bytes": "0A 00 00 00", "label": "Ammo", "frozen": true }
              ]
            }
            """,
            new UTF8Encoding(false));
        context.Host.ImportPath = activePath;
        context.Host.ConfirmResult = false;
        Assert.True(await context.Vm.RunImportAsync());
        MemoryWatchItem unfrozen = context.Vm.Watches.Single(item => item.Entry.Address == 0x200u);
        Assert.False(unfrozen.Frozen);
        Assert.Equal("Ammo", unfrozen.Label);

        string activePath2 = Path.Combine(_directory, "active2.json");
        File.WriteAllText(
            activePath2,
            $$"""
            {
              "titleId": "{{TitleId:X8}}",
              "writes": [
                { "address": "0x00000300", "bytes": "05 00 00 00", "label": "Lives", "frozen": true }
              ]
            }
            """,
            new UTF8Encoding(false));
        context.Host.ImportPath = activePath2;
        context.Host.ConfirmResult = true;
        Assert.True(await context.Vm.RunImportAsync());
        MemoryWatchItem frozen = context.Vm.Watches.Single(item => item.Entry.Address == 0x300u);
        Assert.True(frozen.Frozen);
        Assert.Equal(new byte[] { 5, 0, 0, 0 }, context.Memory.ReadBytes(0x300, 4));

        string mismatchPath = Path.Combine(_directory, "mismatch.json");
        File.WriteAllText(
            mismatchPath,
            """{ "titleId": "12345678", "writes": [{ "address": "0x1000", "bytes": "01" }] }""",
            new UTF8Encoding(false));
        context.Host.ImportPath = mismatchPath;
        Assert.False(await context.Vm.RunImportAsync());
        Assert.Contains("targets title", context.Vm.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Workbench_OfflineFilterLoadsSavedTitleCheatsForDiscovery()
    {
        PrepareDirectory();
        var store = new MemoryCheatStore(_directory);
        Assert.True(store.SaveTitle(
            TitleId,
            XbeVersion,
            TitleName,
            [new MemoryCheatEntry
            {
                Address = 0x200u,
                Bytes = [0x0A, 0],
                Label = "Ammo",
                Frozen = false,
            }],
            out _));
        var memory = new FakeMemory(64 * 1024);
        var host = new FakeHost(_directory, memory) { IsRunning = false };
        var vm = new MemoryWorkbenchViewModel(host);
        GameEntry game = GameEntry.FromCache(
            "game.iso",
            "Cached Title",
            GameFormat.Iso,
            1024,
            null,
            TitleId);

        vm.FilterTo(game);

        Assert.Equal(TitleId, vm.ActiveTitleId);
        Assert.Contains("Cached Title", vm.TitleText, StringComparison.Ordinal);
        MemoryWatchItem watch = Assert.Single(vm.Watches);
        Assert.Equal(0x200u, watch.Entry.Address);
        Assert.Equal("Ammo", watch.Label);
        Assert.Contains("Loaded 1 watch entry", vm.CheatStatus, StringComparison.Ordinal);

        await vm.SetWatchFrozenAsync(watch, true);
        Assert.False(watch.Frozen);
        Assert.Empty(host.Confirmations);
        Assert.Equal(0, memory.WriteAttempts);
    }

    [Fact]
    public async Task Workbench_LoadsTrainerFilesAndPersistsOptionToggles()
    {
        PrepareDirectory();
        var catalog = new TrainerCatalog(_directory);
        string titleDirectory = catalog.TitleDirectory(TitleId);
        _ = TrainerTestData.WriteEtm(titleDirectory, "alpha.etm", TitleId);
        _ = TrainerTestData.WriteEtm(titleDirectory, "other.etm", 0x12345678u);
        var memory = new FakeMemory(64 * 1024);
        var host = new FakeHost(_directory, memory) { IsRunning = false };
        var vm = new MemoryWorkbenchViewModel(host);
        GameEntry game = GameEntry.FromCache(
            "game.iso",
            "Cached Title",
            GameFormat.Iso,
            1024,
            null,
            TitleId);

        vm.FilterTo(game);

        Assert.True(vm.HasTrainers);
        Assert.False(vm.HasNoTrainers);
        Assert.True(vm.HasTrainerWarning);
        Assert.Contains("other.etm", vm.TrainerWarning, StringComparison.Ordinal);
        MemoryTrainerFileItem file = Assert.Single(vm.Trainers);
        Assert.Equal("alpha.etm", file.FileName);
        Assert.Equal("Test Trainer", file.Name);
        Assert.Equal("ETM", file.FormatText);
        Assert.Equal(2, file.Options.Count);
        Assert.False(file.Options[0].Enabled);
        Assert.Contains("1 trainer file", vm.TrainerStatus, StringComparison.Ordinal);
        Assert.Contains("next launch", vm.TrainerStatus, StringComparison.Ordinal);

        await vm.SetTrainerOptionAsync(file.Options[0], true);

        Assert.True(file.Options[0].Enabled);
        Assert.Contains("1 option(s) enabled in 1 file(s)", vm.TrainerStatus, StringComparison.Ordinal);
        TrainerScanResult scan = catalog.ScanTitle(TitleId);
        Assert.Equal("10", scan.States["alpha.etm"]);
        Assert.Contains(host.Infos, message =>
            message.Contains("option 'Infinite Health' enabled", StringComparison.Ordinal));

        var reopenedHost = new FakeHost(_directory, memory) { IsRunning = false };
        var reopened = new MemoryWorkbenchViewModel(reopenedHost);
        reopened.FilterTo(game);
        Assert.True(Assert.Single(reopened.Trainers).Options[0].Enabled);

        host.SupportsTrainers = false;
        vm.RefreshTrainersCommand.Execute(null);
        Assert.Contains("does not list trainer support", vm.TrainerStatus, StringComparison.Ordinal);
        await vm.OpenTrainersFolderCommand.ExecuteAsync(null);
        Assert.True(host.TrainersFolderOpened);
    }

    [Fact]
    public async Task Workbench_ScanFlowReportsCapsAndValidatesInputs()
    {
        using TestContext context = CreateSession(ramSize: 64 * 1024);
        context.Vm.SelectedWidth = 1;
        context.Vm.ValueText = "0";

        Assert.True(await context.Vm.RunFirstScanAsync());
        Assert.Equal(MemoryScanner.MaxCandidates, context.Vm.Candidates.Count);
        Assert.True(context.Vm.ScanState!.Capped);
        Assert.Contains("capped at 4096", context.Vm.ScanStatus, StringComparison.Ordinal);

        context.Vm.ValueText = "not a number";
        Assert.False(await context.Vm.RunFirstScanAsync());
        Assert.Contains("decimal value", context.Vm.ScanStatus, StringComparison.Ordinal);

        context.Vm.SelectedWidth = 2;
        Assert.False(await context.Vm.RunNextScanAsync(changed: true));
        Assert.Contains("same value width", context.Vm.ScanStatus, StringComparison.Ordinal);

        context.Vm.SelectedWidth = 1;
        context.Vm.ValueText = "0";
        await context.Vm.RunFirstScanAsync();
        context.Vm.OnSessionEnded();
        Assert.Empty(context.Vm.Candidates);
        context.Host.IsRunning = true;
        Assert.False(await context.Vm.RunNextScanAsync(changed: true));
        Assert.Contains("Run First scan", context.Vm.ScanStatus, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheatStore_RoundTripsValidatesAndStaysPatchCompatible()
    {
        PrepareDirectory();
        var store = new MemoryCheatStore(_directory);
        MemoryCheatEntry[] entries =
        [
            new MemoryCheatEntry
            {
                Address = 0x00100000u,
                Bytes = [0x64, 0, 0, 0],
                Label = "Health",
                Frozen = true,
            },
            new MemoryCheatEntry
            {
                Address = 0x00100010u,
                Bytes = [0x0A, 0],
                Label = "Ammo",
                Frozen = false,
            },
        ];

        Assert.True(store.SaveTitle(TitleId, XbeVersion, TitleName, entries, out string problem), problem);
        string path = store.PathForTitle(TitleId);
        Assert.True(File.Exists(path));
        Assert.True(store.TryLoadTitle(TitleId, out MemoryCheatDocument document, out problem), problem);
        Assert.Equal(TitleId, document.TitleId);
        Assert.Equal(XbeVersion, document.Version);
        Assert.Equal(TitleName, document.Name);
        Assert.Equal(2, document.Entries.Count);
        Assert.Equal("Health", document.Entries[0].Label);
        Assert.True(document.Entries[0].Frozen);
        Assert.False(document.Entries[1].Frozen);

        string json = File.ReadAllText(path);
        Assert.True(
            TitlePatchStore.TryParseText(path, json, string.Empty, string.Empty, string.Empty, out TitlePatch? patch, out problem),
            problem);
        Assert.NotNull(patch);
        Assert.Equal(2, patch.Writes.Count);
        Assert.Equal(0x00100000u, patch.Writes[0].Address);
        Assert.Equal(new byte[] { 0x64, 0, 0, 0 }, patch.Writes[0].Bytes);

        string patchesDirectory = Path.Combine(_directory, "patches");
        Directory.CreateDirectory(patchesDirectory);
        File.Copy(path, Path.Combine(patchesDirectory, "from-cheats.json"));
        TitlePatchLoadResult loaded = TitlePatchStore.Load(patchesDirectory);
        Assert.Empty(loaded.Errors);
        Assert.Equal(2, Assert.Single(loaded.Patches).Writes.Count);

        string exportPath = Path.Combine(_directory, "exported", "patch.json");
        Assert.True(
            MemoryCheatStore.ExportPatch(
                exportPath,
                TitleId,
                null,
                TitleName,
                [entries[0]],
                out problem),
            problem);
        string exportedJson = File.ReadAllText(exportPath);
        Assert.DoesNotContain("\"frozen\"", exportedJson, StringComparison.Ordinal);
        Assert.True(
            TitlePatchStore.TryParseText(exportPath, exportedJson, string.Empty, string.Empty, string.Empty, out TitlePatch? exported, out problem),
            problem);
        Assert.Null(exported!.Version);
        Assert.Equal(new byte[] { 0x64, 0, 0, 0 }, Assert.Single(exported.Writes).Bytes);

        Assert.True(store.TryLoadTitle(0x12345678u, out MemoryCheatDocument missing, out problem), problem);
        Assert.Empty(missing.Entries);

        Assert.True(store.SaveTitle(TitleId, null, TitleName, [], out problem), problem);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void CheatStore_RoundTripsScriptedCheatsAndScriptOnlyFiles()
    {
        PrepareDirectory();
        var store = new MemoryCheatStore(_directory);
        MemoryCheatScript[] scripts =
        [
            new MemoryCheatScript
            {
                Name = "Infinite ammo",
                Note = "Locks the ammo counter.",
                Enabled = true,
                Once = false,
                Lines = ["if32 0x1000 0", "w32 0x2000 999", "end"],
            },
            new MemoryCheatScript
            {
                Name = "One shot setup",
                Enabled = false,
                Once = true,
                Lines = ["w8 0x3000 1"],
            },
        ];

        Assert.True(
            store.SaveTitle(TitleId, XbeVersion, TitleName, [], scripts, out string problem),
            problem);
        string path = store.PathForTitle(TitleId);
        string json = File.ReadAllText(path);
        Assert.Contains("\"scripts\"", json, StringComparison.Ordinal);
        Assert.Contains("\"once\": true", json, StringComparison.Ordinal);

        Assert.True(store.TryLoadTitle(TitleId, out MemoryCheatDocument document, out problem), problem);
        Assert.Empty(document.Entries);
        Assert.Equal(2, document.Scripts.Count);
        Assert.Equal("Infinite ammo", document.Scripts[0].Name);
        Assert.Equal("Locks the ammo counter.", document.Scripts[0].Note);
        Assert.True(document.Scripts[0].Enabled);
        Assert.False(document.Scripts[0].Once);
        Assert.Equal(3, document.Scripts[0].Lines.Count);
        Assert.Equal("if32 0x1000 0", document.Scripts[0].Lines[0]);
        Assert.Equal("w32 0x2000 999", document.Scripts[0].Lines[1]);
        Assert.Equal("end", document.Scripts[0].Lines[2]);
        Assert.Equal("One shot setup", document.Scripts[1].Name);
        Assert.False(document.Scripts[1].Enabled);
        Assert.True(document.Scripts[1].Once);
        Assert.Equal(string.Empty, document.Scripts[1].Note);

        Assert.True(
            store.SaveTitle(TitleId, XbeVersion, TitleName, [], [], out problem),
            problem);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Workbench_UploadsAndTogglesScriptedCheatsThroughCore()
    {
        PrepareDirectory();
        var store = new MemoryCheatStore(_directory);
        Assert.True(
            store.SaveTitle(
                TitleId,
                XbeVersion,
                TitleName,
                [new MemoryCheatEntry { Address = 0x200u, Bytes = [1], Label = "Flag" }],
                [
                    new MemoryCheatScript
                    {
                        Name = "Always on",
                        Enabled = true,
                        Lines = ["w8 0x200 1", "w8 0x201 2"],
                    },
                    new MemoryCheatScript
                    {
                        Name = "Manual once",
                        Enabled = false,
                        Once = true,
                        Lines = ["w32 0x300 5"],
                    },
                    new MemoryCheatScript
                    {
                        Name = "Broken",
                        Enabled = false,
                        Lines = ["broken"],
                    },
                ],
                out string problem),
            problem);

        using TestContext context = CreateSession(ramSize: 64 * 1024, start: false);
        FakeCheats core = context.Host.CoreCheats;
        core.LineErrors["broken"] = "unknown command";
        context.Vm.OnSessionStarted();

        Assert.Equal(3, core.Entries.Count);
        Assert.Equal("Always on", core.Entries[0].Name);
        Assert.False(core.Entries[0].Once);
        Assert.Equal(2, core.Entries[0].Lines.Count);
        Assert.Equal("w8 0x200 1", core.Entries[0].Lines[0]);
        Assert.Equal("w8 0x201 2", core.Entries[0].Lines[1]);
        Assert.True(core.Entries[0].Enabled);
        Assert.Equal("Manual once", core.Entries[1].Name);
        Assert.True(core.Entries[1].Once);
        Assert.False(core.Entries[1].Enabled);
        Assert.Equal("Broken", core.Entries[2].Name);
        Assert.False(core.Entries[2].Enabled);

        int addZero = core.Operations.FindIndex(
            static op => string.Equals(op, "add:0:Always on:0:0", StringComparison.Ordinal));
        int addOne = core.Operations.FindIndex(
            static op => string.Equals(op, "add:1:Manual once:1:0", StringComparison.Ordinal));
        int addTwo = core.Operations.FindIndex(
            static op => string.Equals(op, "add:2:Broken:0:0", StringComparison.Ordinal));
        int secondLine = core.Operations.FindIndex(
            static op => string.Equals(op, "line:0:w8 0x201 2", StringComparison.Ordinal));
        int enableZero = core.Operations.FindIndex(
            static op => string.Equals(op, "set:0:1", StringComparison.Ordinal));
        Assert.True(addZero >= 0);
        Assert.True(addOne > addZero);
        Assert.True(addTwo > addOne);
        Assert.True(secondLine > addZero && enableZero > secondLine);

        Assert.Equal(3, context.Vm.Scripts.Count);
        Assert.True(context.Vm.Scripts[0].RuntimeActive);
        Assert.False(context.Vm.Scripts[1].RuntimeActive);
        Assert.Contains("1 active", context.Vm.ScriptSummary, StringComparison.Ordinal);
        Assert.Contains("unknown command", context.Vm.Scripts[2].ProblemText, StringComparison.Ordinal);
        Assert.Contains("line 1", context.Vm.Scripts[2].ProblemText, StringComparison.Ordinal);

        int initialSetCalls = core.SetCalls;
        Assert.Equal(1, initialSetCalls);
        context.Host.ConfirmResult = false;
        context.Vm.Scripts[1].Enabled = true;
        Assert.False(context.Vm.Scripts[1].Enabled);
        Assert.False(core.Entries[1].Enabled);
        Assert.Equal(initialSetCalls, core.SetCalls);

        context.Host.ConfirmResult = true;
        context.Vm.Scripts[1].Enabled = true;
        Assert.True(context.Vm.Scripts[1].Enabled);
        Assert.True(context.Vm.Scripts[1].RuntimeActive);
        Assert.True(core.Entries[1].Enabled);
        Assert.Equal(initialSetCalls + 1, core.SetCalls);
        Assert.Contains("Enable scripted cheat?", context.Host.Confirmations[^1].Headline, StringComparison.Ordinal);
        Assert.True(store.TryLoadTitle(TitleId, out MemoryCheatDocument saved, out _));
        Assert.True(saved.Scripts[1].Enabled);

        int confirmations = context.Host.Confirmations.Count;
        context.Vm.Scripts[2].Enabled = true;
        Assert.False(context.Vm.Scripts[2].Enabled);
        Assert.Equal(confirmations, context.Host.Confirmations.Count);
        Assert.False(core.Entries[2].Enabled);

        context.Vm.Scripts[0].Enabled = false;
        Assert.False(context.Vm.Scripts[0].Enabled);
        Assert.False(context.Vm.Scripts[0].RuntimeActive);
        Assert.False(core.Entries[0].Enabled);
        Assert.True(store.TryLoadTitle(TitleId, out saved, out _));
        Assert.False(saved.Scripts[0].Enabled);

        context.Vm.OnSessionEnded();
        Assert.Empty(core.Entries);
        Assert.False(context.Vm.Scripts[0].RuntimeActive);
        Assert.False(context.Vm.Scripts[1].RuntimeActive);
        Assert.Contains("0 active", context.Vm.ScriptSummary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Workbench_ImportsScriptedCheatsWithConfirmation()
    {
        PrepareDirectory();
        using TestContext context = CreateSession(ramSize: 64 * 1024);
        string importPath = Path.Combine(_directory, "scripts.json");
        File.WriteAllText(
            importPath,
            $$"""
            {
              "titleId": "{{TitleId:X8}}",
              "scripts": [
                {
                  "name": "Imported enemy",
                  "note": "Enabled in the file",
                  "enabled": true,
                  "once": false,
                  "lines": ["w8 0x200 1"]
                },
                {
                  "name": "Imported manual",
                  "enabled": false,
                  "once": true,
                  "lines": ["w8 0x201 2"]
                }
              ]
            }
            """,
            new UTF8Encoding(false));
        context.Host.ImportPath = importPath;
        context.Host.ConfirmResult = false;

        Assert.True(await context.Vm.RunImportAsync());
        Assert.Equal(2, context.Vm.Scripts.Count);
        Assert.False(context.Vm.Scripts[0].Enabled);
        Assert.False(context.Vm.Scripts[0].RuntimeActive);
        Assert.False(context.Vm.Scripts[1].Enabled);
        Assert.Contains(
            "Import enabled scripted cheats?",
            context.Host.Confirmations[^1].Headline,
            StringComparison.Ordinal);
        Assert.Equal(2, context.Host.CoreCheats.Entries.Count);
        Assert.False(context.Host.CoreCheats.Entries[0].Enabled);
        Assert.False(context.Host.CoreCheats.Entries[1].Enabled);
        Assert.True(context.Store.TryLoadTitle(TitleId, out MemoryCheatDocument saved, out _));
        Assert.Equal(2, saved.Scripts.Count);
        Assert.False(saved.Scripts[0].Enabled);
        Assert.True(saved.Scripts[1].Once);

        int confirmations = context.Host.Confirmations.Count;
        Assert.True(await context.Vm.RunImportAsync());
        Assert.Equal(2, context.Vm.Scripts.Count);
        Assert.Equal(confirmations, context.Host.Confirmations.Count);
    }

    [Fact]
    public async Task Workbench_RetriesScriptUploadWhenControlChannelBecomesReady()
    {
        PrepareDirectory();
        var store = new MemoryCheatStore(_directory);
        Assert.True(
            store.SaveTitle(
                TitleId,
                XbeVersion,
                TitleName,
                [],
                [
                    new MemoryCheatScript
                    {
                        Name = "Ammo",
                        Enabled = true,
                        Lines = ["w8 0x200 1"],
                    },
                ],
                out string problem),
            problem);
        using TestContext context = CreateSession(ramSize: 64 * 1024, start: false);
        context.Host.CoreCheats.FailClear = true;

        context.Vm.OnSessionStarted();
        Assert.Empty(context.Host.CoreCheats.Entries);
        Assert.Single(context.Vm.Scripts);
        Assert.Equal(-1, context.Vm.Scripts[0].CoreIndex);
        Assert.True(context.Vm.Scripts[0].Enabled);
        Assert.Contains("not ready", context.Vm.Warning, StringComparison.Ordinal);

        context.Host.CoreCheats.FailClear = false;
        await Task.Delay(400);
        context.Vm.OnTitleReported(TitleId);

        FakeCheats.Entry entry = Assert.Single(context.Host.CoreCheats.Entries);
        Assert.Equal("Ammo", entry.Name);
        Assert.True(entry.Enabled);
        Assert.Equal(0, context.Vm.Scripts[0].CoreIndex);
        Assert.True(context.Vm.Scripts[0].RuntimeActive);
        Assert.Equal(string.Empty, context.Vm.Warning);
    }

    [Fact]
    public async Task Workbench_FirstTitleReportMergesPendingWatchIntoExistingFile()
    {
        PrepareDirectory();
        var store = new MemoryCheatStore(_directory);
        Assert.True(
            store.SaveTitle(
                TitleId,
                XbeVersion,
                TitleName,
                [new MemoryCheatEntry { Address = 0x100u, Bytes = [3], Label = "Existing" }],
                [
                    new MemoryCheatScript
                    {
                        Name = "Existing script",
                        Enabled = true,
                        Lines = ["w8 0x300 1"],
                    },
                ],
                out string problem),
            problem);
        using TestContext context = CreateSession(ramSize: 64 * 1024, start: false);
        context.Host.CurrentTitleId = 0;
        context.Vm.OnSessionStarted();

        context.Memory.WriteBytesSilently(0x200, [7]);
        context.Vm.SelectedWidth = 1;
        context.Vm.ValueText = "7";
        Assert.True(await context.Vm.RunFirstScanAsync(), context.Vm.ScanStatus);
        context.Vm.WatchCandidate(Assert.Single(
            context.Vm.Candidates,
            candidate => candidate.Address == 0x200u));
        Assert.Single(context.Vm.Watches);
        Assert.Equal(0u, context.Vm.ActiveTitleId);

        context.Host.CurrentTitleId = TitleId;
        context.Host.CurrentTitleName = TitleName;
        context.Host.CurrentXbeVersion = XbeVersion;
        context.Vm.OnTitleReported(TitleId);

        Assert.Equal(TitleId, context.Vm.ActiveTitleId);
        Assert.Equal(2, context.Vm.Watches.Count);
        Assert.Contains(context.Vm.Watches, item => item.Entry.Address == 0x100u);
        Assert.Contains(context.Vm.Watches, item => item.Entry.Address == 0x200u);
        Assert.Single(context.Vm.Scripts);
        Assert.True(context.Vm.Scripts[0].RuntimeActive);
        Assert.True(store.TryLoadTitle(TitleId, out MemoryCheatDocument saved, out problem), problem);
        Assert.Equal(2, saved.Entries.Count);
        Assert.Single(saved.Scripts);
        Assert.Equal("Existing script", saved.Scripts[0].Name);
    }

    [Fact]
    public void Workbench_TransientToggleFailureDoesNotBlockRetry()
    {
        PrepareDirectory();
        var store = new MemoryCheatStore(_directory);
        Assert.True(
            store.SaveTitle(
                TitleId,
                XbeVersion,
                TitleName,
                [],
                [
                    new MemoryCheatScript
                    {
                        Name = "Manual",
                        Enabled = false,
                        Lines = ["w8 0x200 1"],
                    },
                ],
                out string problem),
            problem);
        using TestContext context = CreateSession(ramSize: 64 * 1024);
        MemoryCheatScriptItem script = Assert.Single(context.Vm.Scripts);
        Assert.False(script.Enabled);
        context.Host.CoreCheats.FailNextSet = true;

        script.Enabled = true;
        Assert.False(script.Enabled);
        Assert.True(script.HasProblem);
        Assert.False(script.CompileFailed);

        script.Enabled = true;
        Assert.True(script.Enabled);
        Assert.True(script.RuntimeActive);
        Assert.False(script.HasProblem);
        Assert.True(store.TryLoadTitle(TitleId, out MemoryCheatDocument saved, out problem), problem);
        Assert.True(saved.Scripts[0].Enabled);
    }

    [Fact]
    public void Workbench_DisablesPersistedScriptWhenCoreIsUnavailable()
    {
        PrepareDirectory();
        var store = new MemoryCheatStore(_directory);
        Assert.True(
            store.SaveTitle(
                TitleId,
                XbeVersion,
                TitleName,
                [],
                [
                    new MemoryCheatScript
                    {
                        Name = "Enabled at save",
                        Enabled = true,
                        Lines = ["w8 0x200 1"],
                    },
                ],
                out string problem),
            problem);
        using TestContext context = CreateSession(ramSize: 64 * 1024, start: false);
        context.Host.Cheats = null;
        context.Vm.OnSessionStarted();
        MemoryCheatScriptItem script = Assert.Single(context.Vm.Scripts);
        Assert.True(script.Enabled);
        Assert.Equal(-1, script.CoreIndex);

        script.Enabled = false;

        Assert.False(script.Enabled);
        Assert.False(script.RuntimeActive);
        Assert.True(store.TryLoadTitle(TitleId, out MemoryCheatDocument saved, out problem), problem);
        Assert.False(saved.Scripts[0].Enabled);
    }

    [Fact]
    public void Workbench_SkipsBlankScriptLinesWhenUploading()
    {
        PrepareDirectory();
        var store = new MemoryCheatStore(_directory);
        Assert.True(
            store.SaveTitle(
                TitleId,
                XbeVersion,
                TitleName,
                [],
                [
                    new MemoryCheatScript
                    {
                        Name = "Blank line",
                        Enabled = true,
                        Lines = ["", "w8 0x200 1"],
                    },
                ],
                out string problem),
            problem);
        using TestContext context = CreateSession(ramSize: 64 * 1024);

        FakeCheats.Entry entry = Assert.Single(context.Host.CoreCheats.Entries);
        Assert.Equal(["w8 0x200 1"], entry.Lines);
        Assert.True(entry.Enabled);
        Assert.True(context.Vm.Scripts[0].RuntimeActive);
    }

    [Fact]
    public void CheatStore_RejectsSerializedFileAboveLoaderLimit()
    {
        PrepareDirectory();
        var store = new MemoryCheatStore(_directory);
        string longLine = "w8 0x200 1 # " + new string('x', 1000);
        var lines = new List<string>();
        for (int index = 0; index < 2100; index++)
        {
            lines.Add(longLine);
        }

        Assert.False(
            store.SaveTitle(
                TitleId,
                XbeVersion,
                TitleName,
                [],
                [
                    new MemoryCheatScript
                    {
                        Name = "Too large",
                        Enabled = false,
                        Lines = lines,
                    },
                ],
                out string problem));
        Assert.Contains("2 MiB", problem, StringComparison.Ordinal);
        Assert.False(File.Exists(store.PathForTitle(TitleId)));
    }

    [Fact]
    public void CheatStore_RejectsMalformedFilesAndTooManyEntries()
    {
        PrepareDirectory();
        string path = Path.Combine(_directory, "bad.json");
        string[] invalidDocuments =
        [
            """{ "titleId": "4D530002" }""",
            """{ "titleId": "zz", "writes": [{ "address": "0x100", "bytes": "01" }] }""",
            """{ "titleId": "4D530002", "writes": [{ "address": "0x100", "bytes": "01 02 03" }] }""",
            """{ "titleId": "4D530002", "writes": [{ "address": "0x100", "bytes": "1" }] }""",
            """{ "titleId": "4D530002", "writes": [{ "address": "0x100", "bytes": "01" }, { "address": "0x100", "bytes": "02" }] }""",
            """{ "titleId": "4D530002", "scripts": [{ "name": "Empty" }] }""",
            """{ "titleId": "4D530002", "scripts": [{ "name": "Bad line", "lines": ["a\nb"] }] }""",
        ];
        foreach (string json in invalidDocuments)
        {
            File.WriteAllText(path, json, new UTF8Encoding(false));
            Assert.False(MemoryCheatStore.TryLoadFile(path, out _, out string problem));
            Assert.NotEmpty(problem);
        }

        var tooMany = new StringBuilder();
        _ = tooMany.Append("""{ "titleId": "4D530002", "writes": [""");
        for (int index = 0; index < MemoryAccess.MaxWatchEntries + 1; index++)
        {
            if (index > 0)
            {
                _ = tooMany.Append(',');
            }

            _ = tooMany.Append(string.Create(
                CultureInfo.InvariantCulture,
                $$"""{ "address": "0x{{(0x1000 + index):X4}}", "bytes": "01" }"""));
        }

        _ = tooMany.Append("] }");
        File.WriteAllText(path, tooMany.ToString(), new UTF8Encoding(false));
        Assert.False(MemoryCheatStore.TryLoadFile(path, out _, out string tooManyProblem));
        Assert.Contains("more than", tooManyProblem, StringComparison.Ordinal);
    }

    [Fact]
    public void WatchOperations_WritesFrozenReadsValuesAndReportsCoreFailures()
    {
        var memory = new FakeMemory(64 * 1024);
        memory.WriteBytesSilently(0x10, new byte[] { 0xFF, 0xFF });
        MemoryWatchSnapshot[] watches =
        [
            new MemoryWatchSnapshot
            {
                Address = 0x10,
                Width = 2,
                Frozen = true,
                FrozenValue = [0x34, 0x12],
            },
        ];

        MemoryWatchPollResult poll = MemoryWatchOperations.Poll(
            memory,
            watches,
            writeFreezes: true,
            readWatches: true);
        Assert.Empty(poll.FreezeFailures);
        MemoryWatchReadResult read = Assert.Single(poll.Values);
        Assert.Equal(new byte[] { 0x34, 0x12 }, read.Value);
        Assert.Equal(new byte[] { 0x34, 0x12 }, memory.ReadBytes(0x10, 2));

        memory.RejectWrites = true;
        MemoryWatchPollResult failed = MemoryWatchOperations.Poll(
            memory,
            watches,
            writeFreezes: true,
            readWatches: false);
        MemoryWatchFreezeFailure failure = Assert.Single(failed.FreezeFailures);
        Assert.Equal(0x10u, failure.Address);
        Assert.NotEmpty(failure.Problem);

        memory.RejectWrites = false;
        memory.ResetCalls();
        MemoryWatchPollResult cancelled = MemoryWatchOperations.Poll(
            memory,
            watches,
            writeFreezes: true,
            readWatches: true,
            static () => false);
        Assert.Empty(cancelled.FreezeFailures);
        Assert.Empty(cancelled.Values);
        Assert.Equal(0, memory.WriteAttempts);
        Assert.Empty(memory.Reads);
    }

    private TestContext CreateSession(int ramSize, bool start = true)
    {
        var memory = new FakeMemory(ramSize);
        var host = new FakeHost(_directory, memory);
        var vm = new MemoryWorkbenchViewModel(host);
        if (start)
        {
            vm.OnSessionStarted();
        }

        return new TestContext(_directory, memory, host, vm);
    }

    private static async Task<MemoryWatchItem> WatchValueAsync(
        TestContext context,
        uint address,
        byte[] value)
    {
        context.Memory.WriteBytesSilently(address, value);
        context.Vm.SelectedWidth = value.Length;
        context.Vm.ValueText = MemoryValue.FormatValue(value);
        Assert.True(
            await context.Vm.RunFirstScanAsync().ConfigureAwait(false),
            context.Vm.ScanStatus);
        MemoryCandidateItem candidate = Assert.Single(
            context.Vm.Candidates,
            item => item.Address == address);
        context.Vm.WatchCandidate(candidate);
        MemoryWatchItem watch = Assert.Single(
            context.Vm.Watches,
            item => item.Entry.Address == address && item.Entry.Width == value.Length);
        await context.Vm.SetWatchFrozenAsync(watch, true).ConfigureAwait(false);
        return watch;
    }

    private void PrepareDirectory()
    {
        _ = Directory.CreateDirectory(_directory);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // A leftover temp folder must not fail a test run.
        }
    }

    private sealed class TestContext(
        string directory,
        FakeMemory memory,
        FakeHost host,
        MemoryWorkbenchViewModel vm) : IDisposable
    {
        public MemoryCheatStore Store { get; } = new(directory);

        public FakeMemory Memory { get; } = memory;

        public FakeHost Host { get; } = host;

        public MemoryWorkbenchViewModel Vm { get; } = vm;

        public void Dispose()
        {
        }
    }

    private sealed class FakeHost : IMemoryWorkbenchHost
    {
        public FakeHost(string directory, FakeMemory memory)
        {
            DataDirectory = directory;
            Memory = memory;
            Cheats = CoreCheats;
        }

        public bool IsRunning { get; set; } = true;

        public bool IsSaveStateBusy { get; set; }

        public ICoreMemory? Memory { get; set; }

        public ICoreCheats? Cheats { get; set; }

        public bool SupportsTrainers { get; set; } = true;

        public bool TrainersFolderOpened { get; private set; }

        public FakeCheats CoreCheats { get; } = new();

        public uint CurrentTitleId { get; set; } = TitleId;

        public string CurrentTitleName { get; set; } = TitleName;

        public uint CurrentXbeVersion { get; set; } = XbeVersion;

        public string DataDirectory { get; }

        public bool ConfirmResult { get; set; } = true;

        public List<(string Headline, string Message, string ConfirmText)> Confirmations { get; } = [];

        public List<string> Infos { get; } = [];

        public List<string> Warnings { get; } = [];

        public List<string> Errors { get; } = [];

        public List<string> Toasts { get; } = [];

        public string? ImportPath { get; set; }

        public string? ExportPath { get; set; }

        public Task<bool> ConfirmWriteAsync(string headline, string message, string confirmText)
        {
            Confirmations.Add((headline, message, confirmText));
            return Task.FromResult(ConfirmResult);
        }

        public void LogInfo(string message)
        {
            Infos.Add(message);
        }

        public void LogWarning(string message)
        {
            Warnings.Add(message);
        }

        public void LogError(string message)
        {
            Errors.Add(message);
        }

        public void ShowToast(string message)
        {
            Toasts.Add(message);
        }

        public Task OpenCheatsFolderAsync()
        {
            return Task.CompletedTask;
        }

        public Task OpenTrainersFolderAsync()
        {
            TrainersFolderOpened = true;
            return Task.CompletedTask;
        }

        public Task<string?> PickImportFileAsync()
        {
            return Task.FromResult(ImportPath);
        }

        public Task<string?> PickExportFileAsync(string suggestedName)
        {
            _ = suggestedName;
            return Task.FromResult(ExportPath);
        }
    }

    private sealed class FakeCheats : ICoreCheats
    {
        public sealed class Entry
        {
            public string Name { get; init; } = string.Empty;

            public bool Once { get; init; }

            public bool Enabled { get; set; }

            public List<string> Lines { get; } = [];
        }

        public List<Entry> Entries { get; } = [];

        public List<string> Operations { get; } = [];

        public Dictionary<string, string> LineErrors { get; } = new(StringComparer.Ordinal);

        public int ClearCalls { get; private set; }

        public int SetCalls { get; private set; }

        public bool FailClear { get; set; }

        public bool FailNextSet { get; set; }

        public bool TryClear(out string problem)
        {
            ClearCalls++;
            Operations.Add("clear");
            if (FailClear)
            {
                problem = "The core control channel is not ready yet.";
                return false;
            }

            Entries.Clear();
            problem = string.Empty;
            return true;
        }

        public int Add(string name, bool once, bool enabled, out string problem)
        {
            int index = Entries.Count;
            Entries.Add(new Entry { Name = name, Once = once, Enabled = enabled });
            Operations.Add(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"add:{index}:{name}:{(once ? 1 : 0)}:{(enabled ? 1 : 0)}"));
            problem = string.Empty;
            return index;
        }

        public bool TryAddLine(int index, string line, out string problem)
        {
            if (LineErrors.TryGetValue(line, out string? error))
            {
                problem = error;
                Operations.Add(
                    string.Create(CultureInfo.InvariantCulture, $"line-fail:{index}:{line}"));
                return false;
            }

            if (index < 0 || index >= Entries.Count)
            {
                problem = "The cheat index is out of range.";
                return false;
            }

            Entries[index].Lines.Add(line);
            Operations.Add(string.Create(CultureInfo.InvariantCulture, $"line:{index}:{line}"));
            problem = string.Empty;
            return true;
        }

        public bool TrySetEnabled(int index, bool enabled, out string problem)
        {
            SetCalls++;
            if (FailNextSet)
            {
                FailNextSet = false;
                problem = "The core control channel is temporarily busy.";
                return false;
            }

            if (index < 0 || index >= Entries.Count)
            {
                problem = "The cheat index is out of range.";
                return false;
            }

            Entries[index].Enabled = enabled;
            Operations.Add(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"set:{index}:{(enabled ? 1 : 0)}"));
            problem = string.Empty;
            return true;
        }
    }

    private sealed class FakeMemory : ICoreMemory
    {
        private readonly byte[] _ram;
        private readonly List<(uint Address, byte[] Bytes)> _writes = [];
        private readonly List<(uint Address, uint Size)> _reads = [];
        private readonly List<(uint Address, uint Size)> _hashes = [];

        public FakeMemory(int size)
        {
            _ram = new byte[size];
        }

        public uint RamSize => (uint)_ram.Length;

        public bool RejectReads { get; set; }

        public bool RejectWrites { get; set; }

        public bool RejectHashes { get; set; }

        public string RejectProblem { get; set; } = "The core refused the request.";

        public int ReadCalls { get; private set; }

        public int WriteAttempts { get; private set; }

        public int HashCalls { get; private set; }

        public int MaxReadSize { get; private set; }

        public int MaxWriteSize { get; private set; }

        public int MaxHashSize { get; private set; }

        public List<(uint Address, uint Size)> Reads => _reads;

        public List<(uint Address, byte[] Bytes)> Writes => _writes;

        public List<(uint Address, uint Size)> Hashes => _hashes;

        public void Fill(Func<int, byte> generator)
        {
            for (int index = 0; index < _ram.Length; index++)
            {
                _ram[index] = generator(index);
            }
        }

        public byte[] ReadBytes(uint address, int length)
        {
            byte[] data = new byte[length];
            Buffer.BlockCopy(_ram, (int)address, data, 0, length);
            return data;
        }

        public void WriteBytesSilently(uint address, ReadOnlySpan<byte> data)
        {
            data.CopyTo(_ram.AsSpan((int)address));
        }

        public void ResetCalls()
        {
            _reads.Clear();
            _writes.Clear();
            _hashes.Clear();
            ReadCalls = 0;
            WriteAttempts = 0;
            HashCalls = 0;
            MaxReadSize = 0;
            MaxWriteSize = 0;
            MaxHashSize = 0;
        }

        public bool TryRead(uint address, byte[] destination, out string problem)
        {
            ReadCalls++;
            _reads.Add((address, (uint)destination.Length));
            MaxReadSize = Math.Max(MaxReadSize, destination.Length);
            if (destination.Length > MemoryAccess.MaxTransferBytes)
            {
                problem = "The core refused a transfer larger than 1 MiB.";
                return false;
            }

            if (RejectReads)
            {
                problem = RejectProblem;
                return false;
            }

            if ((ulong)address + (uint)destination.Length > RamSize)
            {
                problem = "The core refused an out-of-range read.";
                return false;
            }

            Buffer.BlockCopy(_ram, (int)address, destination, 0, destination.Length);
            problem = string.Empty;
            return true;
        }

        public bool TryWrite(uint address, ReadOnlySpan<byte> data, out string problem)
        {
            WriteAttempts++;
            MaxWriteSize = Math.Max(MaxWriteSize, data.Length);
            if (data.Length > MemoryAccess.MaxTransferBytes)
            {
                problem = "The core refused a transfer larger than 1 MiB.";
                return false;
            }

            if (RejectWrites)
            {
                problem = RejectProblem;
                return false;
            }

            if ((ulong)address + (uint)data.Length > RamSize)
            {
                problem = "The core refused an out-of-range write.";
                return false;
            }

            data.CopyTo(_ram.AsSpan((int)address));
            _writes.Add((address, data.ToArray()));
            problem = string.Empty;
            return true;
        }

        public bool TryHash(uint address, uint size, out uint hash, out string problem)
        {
            HashCalls++;
            _hashes.Add((address, size));
            MaxHashSize = Math.Max(MaxHashSize, (int)Math.Min(size, int.MaxValue));
            hash = 2166136261u;
            if (RejectHashes)
            {
                problem = RejectProblem;
                return false;
            }

            if ((ulong)address + size > RamSize)
            {
                problem = "The core refused an out-of-range hash.";
                return false;
            }

            for (uint index = 0; index < size; index++)
            {
                hash ^= _ram[(int)(address + index)];
                hash *= 16777619u;
            }

            problem = string.Empty;
            return true;
        }
    }
}
