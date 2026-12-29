using System;
using System.IO;
using XGrid.Core.Xemu;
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
    public void DefaultsUseSixtyFpsEightyQualityAndAutomaticEncoder()
    {
        var settings = new RecordingSettings();

        Assert.Equal(60, settings.Fps);
        Assert.Equal(80, settings.Quality);
        Assert.Equal(RecordingEncoders.Auto, settings.Encoder);
    }

    [Fact]
    public void Normalize_ClampsEveryValueAndCanonicalizesTheEncoder()
    {
        var settings = new RecordingSettings
        {
            Fps = 999,
            Quality = -4,
            Encoder = " x264 ",
        };

        settings.Normalize();

        Assert.Equal(120, settings.Fps);
        Assert.Equal(1, settings.Quality);
        Assert.Equal(RecordingEncoders.Software, settings.Encoder);

        var invalid = new RecordingSettings { Encoder = "bogus" };
        invalid.Normalize();
        Assert.Equal(RecordingEncoders.Auto, invalid.Encoder);
    }

    [Fact]
    public void Clone_DoesNotShareState()
    {
        var settings = new RecordingSettings
        {
            Fps = 30,
            Quality = 50,
            Encoder = RecordingEncoders.Nvenc,
        };

        RecordingSettings clone = settings.Clone();
        clone.Fps = 90;
        clone.Encoder = RecordingEncoders.Amf;

        Assert.Equal(30, settings.Fps);
        Assert.Equal(90, clone.Fps);
        Assert.Equal(RecordingEncoders.Nvenc, settings.Encoder);
        Assert.Equal(RecordingEncoders.Amf, clone.Encoder);
    }

    [Fact]
    public void EmulatorSettingsNormalizeRepairsMissingRecordingBlock()
    {
        var settings = new EmulatorSettings { Recording = null! };

        settings.Normalize();

        Assert.NotNull(settings.Recording);
        Assert.Equal(RecordingSettings.DefaultFps, settings.Recording.Fps);
        Assert.Equal(RecordingSettings.DefaultQuality, settings.Recording.Quality);
    }

    [Fact]
    public void EmulatorSettingsCloneCopiesTheRecordingBlock()
    {
        var settings = new EmulatorSettings
        {
            Recording = new RecordingSettings
            {
                Fps = 24,
                Quality = 65,
            },
        };

        EmulatorSettings clone = settings.Clone();
        clone.Recording.Fps = 48;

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

        Assert.Equal(Path.Combine(directory, "recording-20261130-123456-1.mp4"), second);
    }

    [Fact]
    public void NamingAcceptsTheAviFallbackAndNormalizesTheDot()
    {
        string directory = RecordingNaming.Directory(_root);
        var timestamp = new DateTimeOffset(2026, 11, 30, 12, 34, 56, TimeSpan.Zero);

        string path = RecordingNaming.NextRecordingPath(directory, timestamp, ".avi");

        Assert.Equal(Path.Combine(directory, "recording-20261130-123456.avi"), path);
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
