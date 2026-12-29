using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;

namespace XGrid.XboxFs;

/// <summary>The console identity fields read from an original Xbox EEPROM.</summary>
/// <param name="HdKey">The 16-byte hard-disk key.</param>
/// <param name="MacAddress">The 6-byte Ethernet MAC address.</param>
public sealed record XboxEepromData(byte[] HdKey, byte[] MacAddress);

/// <summary>
/// The known HMAC-SHA1 keys used by the original Xbox EEPROM security block,
/// the retail certificate key and the MCPX 1.0 boot ROM. The HMAC keys are
/// represented by their inner and outer SHA-1 states after the 64-byte key
/// pad, matching the values used by xemu's EEPROM generation.
/// </summary>
internal static class XboxKnownKeys
{
    public static readonly XboxHmacKey[] EepromKeys =
    [
        XboxHmacKey.FromMidstates(
            [0x72127625u, 0x336472B9u, 0xBE609BEAu, 0xF55E226Bu, 0x99958DACu],
            [0x76441D41u, 0x4DE82659u, 0x2E8EF85Eu, 0xB256FACAu, 0xC4FE2DE8u]),
        XboxHmacKey.FromMidstates(
            [0x39B06E79u, 0xC9BD25E8u, 0xDBC6B498u, 0x40B4389Du, 0x86BBD7EDu],
            [0x9B49BED3u, 0x84B430FCu, 0x6B8749CDu, 0xEBFE5FE5u, 0xD96E7393u]),
        XboxHmacKey.FromMidstates(
            [0x8058763Au, 0xF97D4E0Eu, 0x865A9762u, 0x8A3D920Du, 0x08995B2Cu],
            [0x01075307u, 0xA2F1E037u, 0x1186EEEAu, 0x88DA9992u, 0x168A5609u]),
        XboxHmacKey.FromMidstates(
            [0x85F9E51Au, 0xE04613D2u, 0x6D86A50Cu, 0x77C32E3Cu, 0x4BD717A4u],
            [0x5D7A9C6Bu, 0xE1922BEBu, 0xB82CCDBCu, 0x3137AB34u, 0x486B52B3u]),
    ];

    public static readonly XboxHmacKey RetailCertificate = XboxHmacKey.FromKey(
        [0x5C, 0x07, 0x33, 0xAE, 0x04, 0x01, 0xF7, 0xE8, 0xBA, 0x79, 0x93, 0xFD, 0xCD, 0x2F, 0x1F, 0xE0]);

    public static bool MatchesEepromInnerState(ReadOnlySpan<uint> state)
    {
        foreach (XboxHmacKey key in EepromKeys)
        {
            ReadOnlySpan<uint> inner = key.InnerStateWords;
            if (state.SequenceEqual(inner))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>Reads and decrypts the encrypted security section of an Xbox EEPROM.</summary>
public static class XboxEeprom
{
    /// <summary>Minimum length needed to hold the EEPROM security block and MAC address.</summary>
    public const int MinimumSize = 0x46;

    /// <summary>Length of the encrypted confounder, hard-disk key and region block.</summary>
    private const int SecurityBlockOffset = 0x14;

    /// <summary>Length of the encrypted security block.</summary>
    private const int SecurityBlockLength = 0x1C;

    /// <summary>Offset of the Ethernet MAC address in the EEPROM.</summary>
    private const int MacOffset = 0x40;

    /// <summary>Attempts to parse the hard-disk key and MAC address from an EEPROM image.</summary>
    /// <param name="image">EEPROM image bytes.</param>
    /// <param name="data">Parsed fields on success.</param>
    /// <param name="error">Reason when parsing fails.</param>
    /// <returns>True when the security block verified under a known EEPROM key.</returns>
    public static bool TryRead(ReadOnlySpan<byte> image, out XboxEepromData? data, out string? error)
    {
        data = null;
        error = null;
        if (image.Length < MinimumSize)
        {
            error = $"The EEPROM image is {image.Length} bytes; an Xbox EEPROM needs at least {MinimumSize} bytes.";
            return false;
        }

        ReadOnlySpan<byte> storedHash = image[..20];
        ReadOnlySpan<byte> encrypted = image.Slice(SecurityBlockOffset, SecurityBlockLength);
        Span<byte> plain = stackalloc byte[SecurityBlockLength];
        foreach (XboxHmacKey key in XboxKnownKeys.EepromKeys)
        {
            byte[] seed = key.Compute(storedHash);
            encrypted.CopyTo(plain);
            XboxRc4.Transform(seed, plain);
            byte[] hash = key.Compute(plain);
            if (CryptographicOperations.FixedTimeEquals(hash, storedHash))
            {
                byte[] hdKey = plain.Slice(8, 16).ToArray();
                byte[] mac = image.Slice(MacOffset, 6).ToArray();
                data = new XboxEepromData(hdKey, mac);
                return true;
            }
        }

        error = "The EEPROM security block did not verify under any known Xbox EEPROM key.";
        return false;
    }

    /// <summary>Reads the hard-disk key and MAC address from an EEPROM image.</summary>
    /// <param name="image">EEPROM image bytes.</param>
    /// <returns>The parsed EEPROM fields.</returns>
    /// <exception cref="InvalidDataException">The image is too small or its security block is invalid.</exception>
    public static XboxEepromData Read(ReadOnlySpan<byte> image)
    {
        return TryRead(image, out XboxEepromData? data, out string? error)
            ? data!
            : throw new InvalidDataException(error);
    }

    /// <summary>Reads the hard-disk key and MAC address from an EEPROM file.</summary>
    /// <param name="path">EEPROM image path.</param>
    /// <returns>The parsed EEPROM fields.</returns>
    public static XboxEepromData ReadFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("The EEPROM image was not found.", path);
        }

        return Read(File.ReadAllBytes(path));
    }

    /// <summary>
    /// Creates a synthetic EEPROM whose security block is encrypted under the
    /// first known EEPROM key. Used by tests and synthetic fixtures.
    /// </summary>
    internal static byte[] Create(ReadOnlySpan<byte> hdKey, ReadOnlySpan<byte> macAddress, ReadOnlySpan<byte> confounder = default)
    {
        if (hdKey.Length != 16)
        {
            throw new ArgumentException("An HD key is 16 bytes.", nameof(hdKey));
        }

        if (macAddress.Length != 6)
        {
            throw new ArgumentException("A MAC address is 6 bytes.", nameof(macAddress));
        }

        byte[] image = new byte[256];
        Span<byte> plain = image.AsSpan(SecurityBlockOffset, SecurityBlockLength);
        if (confounder.Length == 8)
        {
            confounder.CopyTo(plain);
        }
        else if (confounder.IsEmpty)
        {
            for (int i = 0; i < 8; i++)
            {
                plain[i] = (byte)(0x11 + i);
            }
        }
        else
        {
            throw new ArgumentException("The confounder is 8 bytes.", nameof(confounder));
        }

        hdKey.CopyTo(plain[8..]);
        BinaryPrimitives.WriteUInt32LittleEndian(plain[24..], 1);
        XboxHmacKey key = XboxKnownKeys.EepromKeys[0];
        key.Compute(plain).CopyTo(image, 0);
        byte[] seed = key.Compute(image.AsSpan(0, 20));
        XboxRc4.Transform(seed, plain);
        macAddress.CopyTo(image.AsSpan(MacOffset, 6));
        return image;
    }
}
