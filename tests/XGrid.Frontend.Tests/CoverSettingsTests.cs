using System;
using System.IO;
using XGrid.Frontend.Avalonia.Models;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the per-platform local cover-folder settings.</summary>
public sealed class CoverSettingsTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "xgrid-cover-settings-" + Guid.NewGuid().ToString("N"));

    public CoverSettingsTests()
    {
        _ = Directory.CreateDirectory(_root);
    }

    [Fact]
    public void Clone_CopiesBothCoverDirectories()
    {
        var settings = new CoverSettings
        {
            Directory = @"D:\covers\xbox",
            ChihiroDirectory = @"D:\covers\chihiro",
        };

        CoverSettings copy = settings.Clone();

        Assert.Equal(settings.Directory, copy.Directory);
        Assert.Equal(settings.ChihiroDirectory, copy.ChihiroDirectory);
        copy.ChihiroDirectory = @"D:\other";
        Assert.Equal(@"D:\covers\chihiro", settings.ChihiroDirectory);
    }

    [Fact]
    public void Normalize_TrimsTheChihiroDirectory()
    {
        var settings = new CoverSettings
        {
            Directory = "  D:\\covers\\xbox  ",
            ChihiroDirectory = "  D:\\covers\\chihiro  ",
        };

        settings.Normalize();

        Assert.Equal(@"D:\covers\xbox", settings.Directory);
        Assert.Equal(@"D:\covers\chihiro", settings.ChihiroDirectory);
    }

    [Fact]
    public void ResolveChihiroDirectory_UsesTheExplicitFolder()
    {
        string explicitFolder = Path.Combine(_root, "custom");
        _ = Directory.CreateDirectory(explicitFolder);
        var settings = new CoverSettings
        {
            Directory = Path.Combine(_root, "xbox"),
            ChihiroDirectory = explicitFolder,
        };

        Assert.Equal(explicitFolder, settings.ResolveChihiroDirectory());
    }

    [Fact]
    public void ResolveChihiroDirectory_AutoDetectsTheSimpleLauncherFolder()
    {
        string xbox = Path.Combine(_root, "Microsoft Xbox");
        string chihiro = Path.Combine(_root, "Sega Chiriro");
        _ = Directory.CreateDirectory(xbox);
        _ = Directory.CreateDirectory(chihiro);
        var settings = new CoverSettings { Directory = xbox };

        Assert.Equal(chihiro, settings.ResolveChihiroDirectory());
    }

    [Fact]
    public void ResolveChihiroDirectory_RecognizesTheCorrectSpelling()
    {
        string xbox = Path.Combine(_root, "Microsoft Xbox");
        string chihiro = Path.Combine(_root, "Sega Chihiro");
        _ = Directory.CreateDirectory(xbox);
        _ = Directory.CreateDirectory(chihiro);
        var settings = new CoverSettings { Directory = xbox };

        Assert.Equal(chihiro, settings.ResolveChihiroDirectory());
    }

    [Fact]
    public void ResolveChihiroDirectory_FallsBackToTheSharedFolder()
    {
        string xbox = Path.Combine(_root, "Microsoft Xbox");
        _ = Directory.CreateDirectory(xbox);
        var settings = new CoverSettings { Directory = xbox };

        Assert.Equal(xbox, settings.ResolveChihiroDirectory());
    }

    [Fact]
    public void ResolveChihiroDirectory_IsEmptyWhenNothingIsConfigured()
    {
        var settings = new CoverSettings();

        Assert.Equal(string.Empty, settings.ResolveChihiroDirectory());
    }

    /// <inheritdoc />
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
}
