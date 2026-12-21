using System;
using System.IO;
using XGrid.Core.Xemu;
using Xunit;

namespace XGrid.Core.Tests;

/// <summary>Covers timeline editing, segment export, rerecord splicing and matching checks.</summary>
public sealed class InputRecordingDocumentTests : IDisposable
{
    private readonly string _root;

    public InputRecordingDocumentTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "xgrid-tas-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder must not fail a test run.
        }
    }

    [Fact]
    public void SaveAndLoad_RoundTripsSamplesMarkersAndBinding()
    {
        InputPadState pressed = Pressed(InputPadButtons.A);
        var document = new InputRecordingDocument(
            0x4D530004,
            1000,
            [
                Sample(0, 1000, InputPadState.Neutral),
                Sample(16_666_667, 1001, pressed),
            ],
            endFrame: 1004,
            endOffsetNanoseconds: 5 * 16_666_667UL,
            stateHash: 0x12345678,
            coreVersion: "0.8.139",
            coreCommit: "aa54c34cae1c09410d74c69a44210a9867fe2d16")
        {
            StateSnapshotName = "xgrid-tas-start",
        };
        document.AddMarker(1, "Press A");
        string path = Path.Combine(_root, "roundtrip.xgin");
        document.Save(path);

        Assert.True(InputRecordingDocument.TryLoad(path, out InputRecordingDocument? loaded, out string problem), problem);
        Assert.NotNull(loaded);
        Assert.Equal(0x4D530004u, loaded.TitleId);
        Assert.Equal(1000ul, loaded.StartFrame);
        Assert.Equal(1004ul, loaded.EndFrame);
        Assert.Equal(5ul, loaded.FrameCount);
        Assert.Equal(2, loaded.SampleCount);
        Assert.Equal(0x12345678u, loaded.StateHash);
        Assert.Equal("0.8.139", loaded.CoreVersion);
        Assert.Equal("xgrid-tas-start", loaded.StateSnapshotName);
        Assert.Equal(InputPadButtons.A, loaded.PadAtFrame(1, 0).Buttons);
        InputRecordingMarker marker = Assert.Single(loaded.Markers);
        Assert.Equal(1ul, marker.Frame);
        Assert.Equal("Press A", marker.Label);
    }

    [Fact]
    public void InsertAndDeleteInput_UpdatesTimelineState()
    {
        var document = new InputRecordingDocument(
            0x4D530004,
            100,
            [Sample(0, 100, InputPadState.Neutral)],
            endFrame: 110,
            endOffsetNanoseconds: 10 * 16_666_667UL,
            stateHash: 0x11111111);

        Assert.True(document.InsertInput(4, 1, Pressed(InputPadButtons.Start)));
        Assert.Equal(InputPadButtons.Start, document.PadAtFrame(4, 1).Buttons);
        Assert.Equal(InputPadButtons.Start, document.PadAtFrame(9, 1).Buttons);
        Assert.True(document.InsertInput(4, 1, Pressed(InputPadButtons.Start | InputPadButtons.A)));
        Assert.Equal(
            InputPadButtons.Start | InputPadButtons.A,
            document.PadAtFrame(4, 1).Buttons);
        Assert.True(document.DeleteInput(4, 1));
        Assert.Equal(InputPadState.Neutral, document.PadAtFrame(4, 1));
        Assert.Equal(1, document.SampleCount);
    }

    [Fact]
    public void ClearInput_NeutralizesRangeAndRestoresHeldInput()
    {
        InputPadState a = Pressed(InputPadButtons.A);
        var document = new InputRecordingDocument(
            0x4D530004,
            100,
            [
                Sample(0, 100, InputPadState.Neutral),
                Sample(16_666_667, 101, a),
                Sample(166_666_670, 110, InputPadState.Neutral),
            ],
            endFrame: 115,
            endOffsetNanoseconds: 15 * 16_666_667UL);

        document.ClearInput(2, 4);

        Assert.True(document.PadAtFrame(2, 0).IsNeutral);
        Assert.True(document.PadAtFrame(4, 0).IsNeutral);
        Assert.Equal(InputPadButtons.A, document.PadAtFrame(1, 0).Buttons);
        Assert.Equal(InputPadButtons.A, document.PadAtFrame(5, 0).Buttons);
    }

    [Fact]
    public void ClearInput_AtTheRecordingEndDoesNotAddAPhantomRestoreSample()
    {
        InputPadState a = Pressed(InputPadButtons.A);
        var document = new InputRecordingDocument(
            0x4D530004,
            100,
            [
                Sample(0, 100, InputPadState.Neutral),
                Sample(16_666_667, 109, a),
            ],
            endFrame: 110,
            endOffsetNanoseconds: 11 * 16_666_667UL);

        document.ClearInput(8, 10);

        Assert.True(document.PadAtFrame(10, 0).IsNeutral);
        Assert.Equal(110ul, document.EndFrame);
        Assert.All(document.Samples, sample => Assert.True(sample.Frame <= document.EndFrame));
        Assert.DoesNotContain(document.Samples, sample => sample.Frame == 111);
    }

    [Fact]
    public void ExportSegment_RebasesTimeFrameAndBoundState()
    {
        InputPadState a = Pressed(InputPadButtons.A);
        InputPadState b = Pressed(InputPadButtons.B);
        var document = new InputRecordingDocument(
            0x4D530004,
            1000,
            [
                Sample(0, 1000, InputPadState.Neutral),
                Sample(10 * 16_666_667UL, 1010, a),
                Sample(20 * 16_666_667UL, 1020, b),
                Sample(30 * 16_666_667UL, 1030, InputPadState.Neutral),
            ],
            endFrame: 1035,
            endOffsetNanoseconds: 36 * 16_666_667UL,
            stateHash: 0xAAAAAAAA,
            coreVersion: "0.8.139",
            coreCommit: "commit-a");
        document.AddMarker(12, "Inside");
        document.AddMarker(30, "Outside");

        string path = Path.Combine(_root, "segment.xgin");
        document.ExportSegment(10, 25, path, stateHash: 0xBBBBBBBB, stateSnapshotName: "seg-state");

        Assert.True(InputRecordingDocument.TryLoad(path, out InputRecordingDocument? segment, out string problem), problem);
        Assert.NotNull(segment);
        Assert.Equal(1010ul, segment.StartFrame);
        Assert.Equal(1025ul, segment.EndFrame);
        Assert.Equal(0xBBBBBBBBu, segment.StateHash);
        Assert.Equal("seg-state", segment.StateSnapshotName);
        Assert.Equal(0ul, segment.Samples[0].OffsetNanoseconds);
        Assert.Equal(InputPadButtons.A, segment.Samples[0].Pad1.Buttons);
        Assert.Equal(InputPadButtons.B, segment.PadAtFrame(10, 0).Buttons);
        Assert.Equal(InputPadButtons.B, segment.PadAtFrame(15, 0).Buttons);
        Assert.Equal(InputPadButtons.B, segment.PadAtFrame(20, 0).Buttons);
        InputRecordingMarker marker = Assert.Single(segment.Markers);
        Assert.Equal(2ul, marker.Frame);
        Assert.Equal("Inside", marker.Label);
    }

    [Fact]
    public void SpliceRerecord_ReplacesTailAndKeepsStartBinding()
    {
        InputPadState a = Pressed(InputPadButtons.A);
        InputPadState b = Pressed(InputPadButtons.B);
        var original = new InputRecordingDocument(
            0x4D530004,
            500,
            [
                Sample(0, 500, InputPadState.Neutral),
                Sample(5 * 16_666_667UL, 505, a),
                Sample(10 * 16_666_667UL, 510, InputPadState.Neutral),
                Sample(15 * 16_666_667UL, 515, a),
            ],
            endFrame: 520,
            endOffsetNanoseconds: 20 * 16_666_667UL,
            stateHash: 0x55555555,
            coreVersion: "0.8.139",
            coreCommit: "commit-a");
        original.AddMarker(4, "Before");
        original.AddMarker(12, "After");
        var tail = new InputRecordingDocument(
            0x4D530004,
            9000,
            [
                Sample(0, 9000, b),
                Sample(3 * 16_666_667UL, 9003, InputPadState.Neutral),
            ],
            endFrame: 9006,
            endOffsetNanoseconds: 6 * 16_666_667UL);
        tail.AddMarker(2, "Tail");

        original.SpliceRerecord(8, tail);

        Assert.Equal(500 + 8 + 6, (int)original.EndFrame);
        Assert.Equal(0x55555555u, original.StateHash);
        Assert.Equal(InputPadButtons.A, original.PadAtFrame(5, 0).Buttons);
        Assert.Equal(InputPadButtons.B, original.PadAtFrame(8, 0).Buttons);
        Assert.Equal(InputPadState.Neutral, original.PadAtFrame(11, 0));
        Assert.DoesNotContain(original.Samples, sample => sample.Frame == 515 && sample.Pad1.Buttons == InputPadButtons.A);
        Assert.Contains(original.Markers, marker => string.Equals(marker.Label, "Before", StringComparison.Ordinal));
        Assert.DoesNotContain(original.Markers, marker => string.Equals(marker.Label, "After", StringComparison.Ordinal));
        Assert.Contains(
            original.Markers,
            marker => string.Equals(marker.Label, "Tail", StringComparison.Ordinal) && marker.Frame == 10);
    }

    [Fact]
    public void MismatchedState_IsRejectedByCompatibilityCheck()
    {
        var document = new InputRecordingDocument(
            0x4D530004,
            500,
            [Sample(0, 500, InputPadState.Neutral)],
            endFrame: 510,
            endOffsetNanoseconds: 10 * 16_666_667UL,
            stateHash: 0x12345678,
            coreVersion: "0.8.139",
            coreCommit: "commit-a");

        string? mismatch = document.DescribeIncompatibility(
            "0.8.139",
            "commit-a",
            0x4D530004,
            0x87654321,
            requireBoundState: true);

        Assert.NotNull(mismatch);
        Assert.Contains("does not match", mismatch, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnotherCoreBuild_IsRejectedByCompatibilityCheck()
    {
        var document = new InputRecordingDocument(
            0x4D530004,
            500,
            [Sample(0, 500, InputPadState.Neutral)],
            endFrame: 510,
            endOffsetNanoseconds: 10 * 16_666_667UL,
            stateHash: 0x12345678,
            coreVersion: "0.8.139",
            coreCommit: "commit-a");

        string? mismatch = document.DescribeIncompatibility(
            "0.8.139",
            "commit-b",
            0x4D530004,
            0x12345678,
            requireBoundState: true);

        Assert.NotNull(mismatch);
        Assert.Contains("core build", mismatch, StringComparison.Ordinal);
    }

    [Fact]
    public void AnotherTitle_IsRejectedEvenWithoutAStateHash()
    {
        var document = new InputRecordingDocument(
            0x4D530004,
            500,
            [Sample(0, 500, InputPadState.Neutral)],
            endFrame: 510,
            endOffsetNanoseconds: 10 * 16_666_667UL,
            stateHash: 0,
            coreVersion: "0.8.139",
            coreCommit: "commit-a");

        string? mismatch = document.DescribeIncompatibility(
            "0.8.139",
            "commit-a",
            0x4D530005,
            0,
            requireBoundState: false);

        Assert.NotNull(mismatch);
        Assert.Contains("belongs to title", mismatch, StringComparison.Ordinal);
    }

    [Fact]
    public void TruncatedMovie_FailsToLoad()
    {
        var document = new InputRecordingDocument(
            0x4D530004,
            500,
            [Sample(0, 500, InputPadState.Neutral), Sample(16_666_667UL, 501, Pressed(InputPadButtons.A))],
            endFrame: 510,
            endOffsetNanoseconds: 10 * 16_666_667UL);
        string path = Path.Combine(_root, "truncated.xgin");
        document.Save(path);
        using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write))
        {
            stream.Write(new byte[10]);
        }

        Assert.False(InputRecordingDocument.TryLoad(path, out _, out string problem));
        Assert.Contains("complete samples", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void DeleteInput_WithoutSampleAtFrame_IsANoOp()
    {
        var document = new InputRecordingDocument(
            0x4D530004,
            100,
            [Sample(0, 100, InputPadState.Neutral)],
            endFrame: 110,
            endOffsetNanoseconds: 10 * 16_666_667UL);

        Assert.False(document.DeleteInput(3, 0));
        Assert.Equal(1, document.SampleCount);
    }

    private static InputRecordingSample Sample(
        ulong offset,
        ulong frame,
        InputPadState pad)
    {
        return new InputRecordingSample(offset, frame, pad, InputPadState.Neutral, InputPadState.Neutral, InputPadState.Neutral);
    }

    private static InputPadState Pressed(uint buttons)
    {
        return new InputPadState(buttons, 0, 0, 0, 0, 0, 0);
    }
}
