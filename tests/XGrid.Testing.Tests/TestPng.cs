using System;
using System.IO;
using System.IO.Compression;

namespace XGrid.Testing.Tests;

internal static class TestPng
{
    public static byte[] Encode(int width, int height, byte[] pixels, byte colorType = 2, byte filter = 0)
    {
        int channels = colorType switch
        {
            0 => 1,
            2 => 3,
            4 => 2,
            6 => 4,
            _ => throw new ArgumentOutOfRangeException(nameof(colorType)),
        };
        if (pixels.Length != width * height * channels)
        {
            throw new ArgumentException("Pixel buffer size does not match dimensions.", nameof(pixels));
        }

        byte[] raw = new byte[height * ((width * channels) + 1)];
        int rowLength = width * channels;
        for (int y = 0; y < height; y++)
        {
            int rawStart = y * (rowLength + 1);
            raw[rawStart] = filter;
            int source = y * rowLength;
            int previous = source - rowLength;
            for (int x = 0; x < rowLength; x++)
            {
                int left = x >= channels ? pixels[source + x - channels] : 0;
                int up = y > 0 ? pixels[previous + x] : 0;
                int upLeft = y > 0 && x >= channels ? pixels[previous + x - channels] : 0;
                int predictor = filter switch
                {
                    0 => 0,
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    4 => Paeth(left, up, upLeft),
                    _ => throw new ArgumentOutOfRangeException(nameof(filter)),
                };
                raw[rawStart + 1 + x] = (byte)(pixels[source + x] - predictor);
            }
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        using var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        byte[] header = new byte[13];
        WriteUInt32BigEndian(header, 0, (uint)width);
        WriteUInt32BigEndian(header, 4, (uint)height);
        header[8] = 8;
        header[9] = colorType;
        WriteChunk(png, "IHDR"u8, header);
        WriteChunk(png, "IDAT"u8, compressed.ToArray());
        WriteChunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    public static byte[] SolidRgb(int width, int height, byte r, byte g, byte b)
    {
        byte[] pixels = new byte[width * height * 3];
        for (int index = 0; index < pixels.Length; index += 3)
        {
            pixels[index] = r;
            pixels[index + 1] = g;
            pixels[index + 2] = b;
        }

        return pixels;
    }

    public static byte[] BootRgb(int width, int height)
    {
        byte[] pixels = new byte[width * height * 3];
        int greenRows = Math.Max(1, height / 5);
        for (int y = 0; y < greenRows; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int offset = ((y * width) + x) * 3;
                pixels[offset] = 0;
                pixels[offset + 1] = 100;
                pixels[offset + 2] = 0;
            }
        }

        return pixels;
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, byte[] data)
    {
        byte[] length = new byte[4];
        WriteUInt32BigEndian(length, 0, (uint)data.Length);
        stream.Write(length);
        stream.Write(type);
        stream.Write(data);
        stream.Write(new byte[] { 0, 0, 0, 0 });
    }

    private static void WriteUInt32BigEndian(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }

    private static int Paeth(int left, int up, int upLeft)
    {
        int p = left + up - upLeft;
        int pa = Math.Abs(p - left);
        int pb = Math.Abs(p - up);
        int pc = Math.Abs(p - upLeft);
        if (pa <= pb && pa <= pc)
        {
            return left;
        }

        return pb <= pc ? up : upLeft;
    }
}
