using System;
using System.IO;
using Xunit;

namespace XGrid.Testing.Tests;

public sealed class TestImageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "xgrid-png-" + Guid.NewGuid().ToString("N"));

    public TestImageTests()
    {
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
            // Best effort cleanup.
        }
    }

    [Theory]
    [InlineData((byte)0)]
    [InlineData((byte)1)]
    [InlineData((byte)2)]
    [InlineData((byte)3)]
    [InlineData((byte)4)]
    public void PngDecoder_HandlesEveryRowFilter(byte filter)
    {
        const int width = 13;
        const int height = 9;
        byte[] pixels = new byte[width * height * 3];
        for (int index = 0; index < pixels.Length; index++)
        {
            pixels[index] = (byte)((index * 37) % 251);
        }

        PngImage image = PngDecoder.Decode(TestPng.Encode(width, height, pixels, colorType: 2, filter));

        Assert.Equal(width, image.Width);
        Assert.Equal(height, image.Height);
        Assert.Equal(pixels, image.Rgb);
    }

    [Fact]
    public void PngDecoder_ConvertsRgbaAndGrayscaleToRgb()
    {
        byte[] rgba = [10, 20, 30, 40, 50, 60, 70, 80];
        PngImage color = PngDecoder.Decode(TestPng.Encode(2, 1, rgba, colorType: 6));
        Assert.Equal(new byte[] { 10, 20, 30, 50, 60, 70 }, color.Rgb);

        byte[] gray = [7, 99];
        PngImage monochrome = PngDecoder.Decode(TestPng.Encode(2, 1, gray, colorType: 0));
        Assert.Equal(new byte[] { 7, 7, 7, 99, 99, 99 }, monochrome.Rgb);
    }

    [Fact]
    public void Analyzer_BlackImageIsBlackAndInvalid()
    {
        PngImage image = PngDecoder.Decode(
            TestPng.Encode(16, 16, TestPng.SolidRgb(16, 16, 0, 0, 0)));

        CaptureImageInfo info = ImageAnalyzer.Analyze(image, null, 8);

        Assert.True(info.Ok);
        Assert.Equal("black", info.Status);
        Assert.False(info.Valid);
        Assert.False(info.Boot);
        Assert.False(info.Dashboard);
        Assert.Equal(0, info.MaximumLuma);
    }

    [Fact]
    public void Analyzer_ColorfulImageIsRendered()
    {
        PngImage image = PngDecoder.Decode(
            TestPng.Encode(16, 16, TestPng.SolidRgb(16, 16, 180, 100, 40)));

        CaptureImageInfo info = ImageAnalyzer.Analyze(image, null, 8);

        Assert.True(info.Ok);
        Assert.Equal("rendered", info.Status);
        Assert.True(info.Valid);
        Assert.False(info.Boot);
        Assert.Equal(16, info.Width);
        Assert.Equal(16, info.Height);
        Assert.False(string.Equals(info.Hash, "0000000000000000", StringComparison.Ordinal));
    }

    [Fact]
    public void Analyzer_BootAnimationIsBoot()
    {
        PngImage image = PngDecoder.Decode(
            TestPng.Encode(20, 20, TestPng.BootRgb(20, 20)));

        CaptureImageInfo info = ImageAnalyzer.Analyze(image, null, 8);

        Assert.True(info.Ok);
        Assert.True(info.Boot);
        Assert.Equal("boot", info.Status);
        Assert.False(info.Valid);
        Assert.True(info.GreenFraction > 0.85);
        Assert.True(info.BrightFraction < 0.30);
        Assert.True(info.AverageLuma < 45);
    }

    [Fact]
    public void Analyzer_DashboardHashMarksMatchingImage()
    {
        PngImage image = PngDecoder.Decode(
            TestPng.Encode(32, 32, TestPng.SolidRgb(32, 32, 120, 80, 200)));
        ulong hash = ImageAnalyzer.DifferenceHash(image);

        CaptureImageInfo matching = ImageAnalyzer.Analyze(image, hash, 0);
        Assert.Equal("dashboard", matching.Status);
        Assert.True(matching.Dashboard);
        Assert.False(matching.Valid);

        CaptureImageInfo different = ImageAnalyzer.Analyze(image, hash ^ 0xFFFFUL, 0);
        Assert.Equal("rendered", different.Status);
        Assert.False(different.Dashboard);
        Assert.True(different.Valid);
    }

    [Fact]
    public void Analyzer_UnreadableFileIsReported()
    {
        string path = Path.Combine(_root, "broken.png");
        File.WriteAllBytes(path, [1, 2, 3, 4]);

        CaptureImageInfo info = ImageAnalyzer.Analyze(path, null, 8);

        Assert.False(info.Ok);
        Assert.Equal("unreadable", info.Status);
        Assert.NotNull(info.Error);
    }

    [Fact]
    public void PngDecoder_RejectsChunkLengthOverflowAsInvalidData()
    {
        byte[] png =
        [
            137, 80, 78, 71, 13, 10, 26, 10,
            0xFF, 0xFF, 0xFF, 0xFF,
            (byte)'I', (byte)'H', (byte)'D', (byte)'R',
        ];
        string path = Path.Combine(_root, "overflow.png");
        File.WriteAllBytes(path, png);

        Assert.Throws<InvalidDataException>(() => PngDecoder.Decode(path));
        CaptureImageInfo info = ImageAnalyzer.Analyze(path, null, 8);
        Assert.False(info.Ok);
        Assert.Equal("unreadable", info.Status);
    }

    [Fact]
    public void Hamming_CountsDifferentBits()
    {
        Assert.Equal(0, ImageAnalyzer.Hamming(0x1234UL, 0x1234UL));
        Assert.Equal(3, ImageAnalyzer.Hamming(0b1011UL, 0b0000UL));
    }
}
