using System;
using System.IO;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the core recording options and their file naming.</summary>
public sealed class RecordingSettingsTests : IDisposable
{
    private readonly string _root;

    public RecordingSettingsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "xgrid-recording-" + Guid.NewGuid().ToString("N"));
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
    public void DefaultsKeepThirtySecondsOfSixtyFpsReplay()
    {
        var settings = new RecordingSettings();

        Assert.True(settings.InstantReplay);
        Assert.Equal(60, settings.Fps);
        Assert.Equal(80, settings.Quality);
        Assert.Equal(30, settings.ReplaySeconds);
    }

    [Fact]
    public void Normalize_ClampsEveryValue()
    {
        var settings = new RecordingSettings
        {
            Fps = 999,
            Quality = -4,
            ReplaySeconds = 0,
        };

        settings.Normalize();

        Assert.Equal(120, settings.Fps);
        Assert.Equal(1, settings.Quality);
        Assert.Equal(1, settings.ReplaySeconds);
    }

    [Fact]
    public void Clone_DoesNotShareState()
    {
        var settings = new RecordingSettings { InstantReplay = false, Fps = 30, Quality = 50, ReplaySeconds = 10 };

        RecordingSettings clone = settings.Clone();
        clone.Fps = 90;

        Assert.False(settings.InstantReplay);
        Assert.Equal(30, settings.Fps);
        Assert.Equal(90, clone.Fps);
    }

    [Fact]
    public void EmulatorSettingsNormalizeRepairsMissingRecordingBlock()
    {
        var settings = new EmulatorSettings { Recording = null! };

        settings.Normalize();

        Assert.NotNull(settings.Recording);
        Assert.Equal(RecordingSettings.DefaultFps, settings.Recording.Fps);
        Assert.Equal(RecordingSettings.DefaultQuality, settings.Recording.Quality);
        Assert.Equal(RecordingSettings.DefaultReplaySeconds, settings.Recording.ReplaySeconds);
    }

    [Fact]
    public void EmulatorSettingsCloneCopiesTheRecordingBlock()
    {
        var settings = new EmulatorSettings
        {
            Recording = new RecordingSettings
            {
                InstantReplay = false,
                Fps = 24,
                Quality = 65,
                ReplaySeconds = 12,
            },
        };

        EmulatorSettings clone = settings.Clone();
        clone.Recording.Fps = 48;

        Assert.False(settings.Recording.InstantReplay);
        Assert.Equal(24, settings.Recording.Fps);
        Assert.Equal(48, clone.Recording.Fps);
    }

    [Fact]
    public void NamingUsesTheRecordingsFolderAndAvoidsOverwrites()
    {
        string directory = RecordingNaming.Directory(_root);
        var timestamp = new DateTimeOffset(2026, 11, 30, 12, 34, 56, TimeSpan.Zero);

        string first = RecordingNaming.NextRecordingPath(directory, timestamp, "mp4");
        Assert.Equal(Path.Combine(directory, "recording-20261130-123456.mp4"), first);

        Directory.CreateDirectory(directory);
        File.WriteAllBytes(first, []);
        string second = RecordingNaming.NextRecordingPath(directory, timestamp, "mp4");
        string replay = RecordingNaming.NextReplayPath(directory, timestamp, "mp4");

        Assert.Equal(Path.Combine(directory, "recording-20261130-123456-1.mp4"), second);
        Assert.Equal(Path.Combine(directory, "replay-20261130-123456.mp4"), replay);
    }

    [Fact]
    public void NamingAcceptsTheAviFallbackAndNormalizesTheDot()
    {
        string directory = RecordingNaming.Directory(_root);
        var timestamp = new DateTimeOffset(2026, 11, 30, 12, 34, 56, TimeSpan.Zero);

        string path = RecordingNaming.NextReplayPath(directory, timestamp, ".avi");

        Assert.Equal(Path.Combine(directory, "replay-20261130-123456.avi"), path);
    }

    [Fact]
    public void InputRecordingUsesTheRecordingsFolderAndXginExtension()
    {
        string directory = RecordingNaming.Directory(_root);
        var timestamp = new DateTimeOffset(2026, 11, 30, 12, 34, 56, TimeSpan.Zero);

        string path = RecordingNaming.NextInputPath(directory, timestamp);

        Assert.Equal(Path.Combine(directory, "input-20261130-123456.xgin"), path);
    }
}
