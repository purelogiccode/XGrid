using System.IO;
using System.Text;
using XGrid.Frontend.Avalonia.Services;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Pins the embedded shutter asset and its cached playback file.</summary>
public sealed class ScreenshotSoundTests
{
    [Fact]
    public void EnsurePath_WritesTheEmbeddedWave()
    {
        string path = ScreenshotSound.EnsurePath();

        Assert.True(File.Exists(path));
        using FileStream stream = File.OpenRead(path);
        var header = new byte[12];
        stream.ReadExactly(header);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(header, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(header, 8, 4));
        Assert.True(stream.Length > 44);
    }
}
