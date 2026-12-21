using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.IO.Compression;

namespace XGrid.Testing;

/// <summary>Decoded, top-down 8-bit RGB image.</summary>
internal sealed class PngImage
{
    public PngImage(int width, int height, byte[] rgb)
    {
        Width = width;
        Height = height;
        Rgb = rgb;
    }

    public int Width { get; }

    public int Height { get; }

    public byte[] Rgb { get; }
}

/// <summary>
/// Minimal PNG reader for the 8-bit RGB/RGBA screenshots the native core writes.
/// It avoids System.Drawing so the test runner works on Windows, Linux and macOS.
/// </summary>
internal static class PngDecoder
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];

    public static PngImage Decode(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Decode(File.ReadAllBytes(path));
    }

    public static PngImage Decode(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length < Signature.Length)
        {
            throw new InvalidDataException("The file is too short to be a PNG image.");
        }

        for (int index = 0; index < Signature.Length; index++)
        {
            if (data[index] != Signature[index])
            {
                throw new InvalidDataException("The file does not have a PNG signature.");
            }
        }

        int width = 0;
        int height = 0;
        int channels = 0;
        int bitDepth;
        int colorType;
        int interlace;
        bool headerSeen = false;
        bool endSeen = false;
        using var compressed = new MemoryStream();

        int offset = Signature.Length;
        while (offset + 12 <= data.Length)
        {
            uint chunkLength = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
            if (chunkLength > int.MaxValue
                || offset + 12L + chunkLength > data.Length)
            {
                throw new InvalidDataException("The PNG chunk length exceeds the file size.");
            }

            int length = (int)chunkLength;
            ReadOnlySpan<byte> type = data.AsSpan(offset + 4, 4);
            ReadOnlySpan<byte> payload = data.AsSpan(offset + 8, length);
            offset += 12 + length;

            if (type.SequenceEqual("IHDR"u8))
            {
                if (headerSeen || length != 13)
                {
                    throw new InvalidDataException("The PNG header is repeated or malformed.");
                }

                headerSeen = true;
                uint widthValue = BinaryPrimitives.ReadUInt32BigEndian(payload[..4]);
                uint heightValue = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(4, 4));
                if (widthValue > int.MaxValue
                    || heightValue > int.MaxValue)
                {
                    throw new InvalidDataException("The PNG dimensions are out of range.");
                }

                width = (int)widthValue;
                height = (int)heightValue;
                bitDepth = payload[8];
                colorType = payload[9];
                int compression = payload[10];
                int filter = payload[11];
                interlace = payload[12];
                const long MaxPixels = 33_554_432;
                if (width <= 0 || height <= 0 || width > 16384 || height > 16384
                    || (long)width * height > MaxPixels)
                {
                    throw new InvalidDataException("The PNG dimensions are out of range.");
                }

                if (bitDepth != 8 || compression != 0 || filter != 0 || interlace != 0)
                {
                    throw new InvalidDataException("Only non-interlaced 8-bit PNG screenshots are supported.");
                }

                channels = colorType switch
                {
                    0 => 1,
                    2 => 3,
                    4 => 2,
                    6 => 4,
                    _ => 0,
                };
                if (channels == 0)
                {
                    throw new InvalidDataException($"Unsupported PNG color type {colorType}.");
                }
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                if (!headerSeen)
                {
                    throw new InvalidDataException("The PNG has image data before its header.");
                }

                compressed.Write(payload);
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                endSeen = true;
                break;
            }
        }

        if (!headerSeen || !endSeen)
        {
            throw new InvalidDataException("The PNG is incomplete.");
        }

        if (compressed.Length == 0)
        {
            throw new InvalidDataException("The PNG has no image data.");
        }

        byte[] raw = new byte[checked((height * ((width * channels) + 1)))];
        compressed.Position = 0;
        using (var zlib = new ZLibStream(compressed, CompressionMode.Decompress, leaveOpen: true))
        {
            ReadExactly(zlib, raw);
        }

        byte[] pixels = Unfilter(raw, width, height, channels);
        byte[] rgb = new byte[checked(width * height * 3)];
        for (int index = 0, count = width * height; index < count; index++)
        {
            int source = index * channels;
            int destination = index * 3;
            if (channels <= 2)
            {
                byte gray = pixels[source];
                rgb[destination] = gray;
                rgb[destination + 1] = gray;
                rgb[destination + 2] = gray;
            }
            else
            {
                rgb[destination] = pixels[source];
                rgb[destination + 1] = pixels[source + 1];
                rgb[destination + 2] = pixels[source + 2];
            }
        }

        return new PngImage(width, height, rgb);
    }

    private static void ReadExactly(Stream stream, byte[] destination)
    {
        int read = 0;
        while (read < destination.Length)
        {
            int count = stream.Read(destination, read, destination.Length - read);
            if (count == 0)
            {
                throw new InvalidDataException("The PNG image data ended early.");
            }

            read += count;
        }
    }

    private static byte[] Unfilter(byte[] raw, int width, int height, int channels)
    {
        int rowLength = checked(width * channels);
        byte[] pixels = new byte[checked(rowLength * height)];
        for (int y = 0; y < height; y++)
        {
            int rawStart = y * (rowLength + 1);
            byte filter = raw[rawStart];
            int source = rawStart + 1;
            int destination = y * rowLength;
            int previous = destination - rowLength;
            for (int x = 0; x < rowLength; x++)
            {
                int left = x >= channels ? pixels[destination + x - channels] : 0;
                int up = y > 0 ? pixels[previous + x] : 0;
                int upLeft = y > 0 && x >= channels ? pixels[previous + x - channels] : 0;
                int value = raw[source + x];
                int predictor = filter switch
                {
                    0 => 0,
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    4 => Paeth(left, up, upLeft),
                    _ => throw new InvalidDataException($"Unknown PNG row filter {filter}."),
                };
                pixels[destination + x] = (byte)(value + predictor);
            }
        }

        return pixels;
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

/// <summary>Offline image evidence for one core screenshot.</summary>
internal sealed class CaptureImageInfo
{
    public bool Ok { get; init; }

    public string? Error { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    public double AverageLuma { get; init; }

    public double BrightFraction { get; init; }

    public double GreenFraction { get; init; }

    public int MaximumLuma { get; init; }

    public bool Boot { get; init; }

    public bool Dashboard { get; init; }

    public bool Valid { get; init; }

    public string Hash { get; init; } = string.Empty;

    public ulong HashValue { get; init; }

    public string Status { get; init; } = "unreadable";
}

internal static class ImageAnalyzer
{
    public static CaptureImageInfo Analyze(string path, ulong? dashboardHash, int dashboardDistance)
    {
        try
        {
            PngImage image = PngDecoder.Decode(path);
            return Analyze(image, dashboardHash, dashboardDistance);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidDataException
                                              or NotSupportedException)
        {
            return new CaptureImageInfo
            {
                Ok = false,
                Error = exception.Message,
                Status = "unreadable",
            };
        }
    }

    public static CaptureImageInfo Analyze(PngImage image, ulong? dashboardHash, int dashboardDistance)
    {
        ArgumentNullException.ThrowIfNull(image);
        (double average, double bright, double green, int maximum) = GetStats(image);
        bool boot = green > 0.85 && bright < 0.30 && average < 45;
        ulong hash = DifferenceHash(image);
        bool dashboard = dashboardHash is { } baseline
                         && Hamming(hash, baseline) <= dashboardDistance;
        bool valid = maximum >= 32 && bright >= 0.005 && !boot && !dashboard;
        string status = dashboard
            ? "dashboard"
            : boot
                ? "boot"
                : valid
                    ? "rendered"
                    : "black";
        return new CaptureImageInfo
        {
            Ok = true,
            Width = image.Width,
            Height = image.Height,
            AverageLuma = average,
            BrightFraction = bright,
            GreenFraction = green,
            MaximumLuma = maximum,
            Boot = boot,
            Dashboard = dashboard,
            Valid = valid,
            Hash = hash.ToString("x16", CultureInfo.InvariantCulture),
            HashValue = hash,
            Status = status,
        };
    }

    public static (double Average, double BrightFraction, double GreenFraction, int Maximum) GetStats(PngImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        const int step = 3;
        long sum = 0;
        long count = 0;
        long bright = 0;
        long green = 0;
        int maximum = 0;
        byte[] rgb = image.Rgb;
        for (int y = 0; y < image.Height; y += step)
        {
            for (int x = 0; x < image.Width; x += step)
            {
                int offset = ((y * image.Width) + x) * 3;
                int r = rgb[offset];
                int g = rgb[offset + 1];
                int b = rgb[offset + 2];
                int luma = (r + g + b) / 3;
                sum += luma;
                count++;
                if (luma >= 24)
                {
                    bright++;
                }

                if (luma > maximum)
                {
                    maximum = luma;
                }

                if (g >= 70 && g > r * 1.35 && g > b * 1.35)
                {
                    green++;
                }
            }
        }

        if (count == 0)
        {
            return (0, 0, 0, 0);
        }

        double averageValue = (double)sum / count;
        double brightFraction = (double)bright / count;
        double greenFraction = (double)green / Math.Max(1, bright);
        return (averageValue, brightFraction, greenFraction, maximum);
    }

    public static ulong DifferenceHash(PngImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        const int width = 9;
        const int height = 8;
        double[,] cells = new double[height, width];
        byte[] rgb = image.Rgb;
        for (int y = 0; y < height; y++)
        {
            double sourceY = ((y + 0.5) * image.Height / height) - 0.5;
            for (int x = 0; x < width; x++)
            {
                double sourceX = ((x + 0.5) * image.Width / width) - 0.5;
                cells[y, x] = SampleLuminance(rgb, image.Width, image.Height, sourceX, sourceY);
            }
        }

        ulong hash = 0;
        int bit = 0;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width - 1; x++)
            {
                if (cells[y, x] > cells[y, x + 1])
                {
                    hash |= 1UL << bit;
                }

                bit++;
            }
        }

        return hash;
    }

    public static int Hamming(ulong left, ulong right)
    {
        return System.Numerics.BitOperations.PopCount(left ^ right);
    }

    private static double SampleLuminance(byte[] rgb, int width, int height, double x, double y)
    {
        double clampedX = Math.Clamp(x, 0, width - 1);
        double clampedY = Math.Clamp(y, 0, height - 1);
        int x0 = (int)Math.Floor(clampedX);
        int y0 = (int)Math.Floor(clampedY);
        int x1 = Math.Min(width - 1, x0 + 1);
        int y1 = Math.Min(height - 1, y0 + 1);
        double fx = clampedX - x0;
        double fy = clampedY - y0;
        double top = (LumaAt(rgb, width, x0, y0) * (1 - fx)) + (LumaAt(rgb, width, x1, y0) * fx);
        double bottom = (LumaAt(rgb, width, x0, y1) * (1 - fx)) + (LumaAt(rgb, width, x1, y1) * fx);
        return (top * (1 - fy)) + (bottom * fy);
    }

    private static double LumaAt(byte[] rgb, int width, int x, int y)
    {
        int offset = ((y * width) + x) * 3;
        return (0.299 * rgb[offset]) + (0.587 * rgb[offset + 1]) + (0.114 * rgb[offset + 2]);
    }
}
