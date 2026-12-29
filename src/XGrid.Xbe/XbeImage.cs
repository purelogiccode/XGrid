using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace XGrid.Xbe;

/// <summary>
/// Xbox Executable (XBE) image parser for inspection tooling.
/// Field facts (from Cxbx kernel/XBE documentation): all structs `#pragma pack(1)`;
/// file offset of a virtual address is VA minus the image base; magic `XBEH`;
/// image base is usually `0x00010000`; entry point and kernel thunk table are
/// XOR-obfuscated per image type (retail/debug/Chihiro); sections carry raw bytes
/// (no section encryption). Signatures are not verified (unsigned XBEs run).
/// </summary>
public sealed class XbeImage
{
    private const uint Magic = 0x48454258u;
    private const uint RetailEntryXor = 0xA8FC57ABu;
    private const uint DebugEntryXor = 0x94859D4Bu;
    private const uint ChihiroEntryXor = 0x40B5C16Eu;
    private const uint RetailThunkXor = 0x5B6D40B6u;
    private const uint DebugThunkXor = 0xEFB1F152u;
    private const uint ChihiroThunkXor = 0x2290059Du;

    private XbeImage()
    {
    }

    /// <summary>Retail, debug, or Chihiro image, detected per Cxbx rules.</summary>
    public enum ImageType
    {
        /// <summary>Retail signed image.</summary>
        Retail,

        /// <summary>Debug image (kernel thunk address in kernel space).</summary>
        Debug,

        /// <summary>Chihiro arcade image.</summary>
        Chihiro,
    }

    /// <summary>A parsed section header with its raw bytes.</summary>
    /// <remarks>Creates a section record.</remarks>
    public readonly struct Section(
        string name, uint flags, uint virtualAddress, uint virtualSize,
        uint rawSize, byte[] rawData)
    {

        /// <summary>Gets the section name.</summary>
        public string Name { get; } = name;

        /// <summary>Gets the flag bits (1 = writable, 2 = preload, 4 = executable).</summary>
        public uint Flags { get; } = flags;

        /// <summary>Gets the virtual address.</summary>
        public uint VirtualAddress { get; } = virtualAddress;

        /// <summary>Gets the virtual (memory) size.</summary>
        public uint VirtualSize { get; } = virtualSize;

        /// <summary>Gets the raw (file) size.</summary>
        public uint RawSize { get; } = rawSize;

        /// <summary>Gets the raw section bytes.</summary>
        // ReSharper disable once UnusedAutoPropertyAccessor.Global
        // ReSharper disable once UnusedMember.Global
        public byte[] RawData { get; } = rawData;
    }

    /// <summary>A parsed library version entry.</summary>
    /// <remarks>Creates a library version record.</remarks>
    public readonly struct LibraryVersion(string name, ushort major, ushort minor, ushort build, ushort flags)
    {

        /// <summary>Gets the library name.</summary>
        public string Name { get; } = name;

        /// <summary>Gets the major version.</summary>
        public ushort Major { get; } = major;

        /// <summary>Gets the minor version.</summary>
        public ushort Minor { get; } = minor;

        /// <summary>Gets the build version.</summary>
        public ushort Build { get; } = build;

        /// <summary>Gets the flag bits.</summary>
        // ReSharper disable once UnusedAutoPropertyAccessor.Global
        // ReSharper disable once UnusedMember.Global
        public ushort Flags { get; } = flags;
    }

    /// <summary>Thread-local storage directory (24 bytes).</summary>
    /// <remarks>Creates a TLS directory record.</remarks>
    [StructLayout(LayoutKind.Auto)]
    // ReSharper disable once MemberCanBePrivate.Global
    public readonly struct TlsDirectory(
        uint dataStart, uint dataEnd, uint indexAddress, uint callbackAddress,
        uint zeroFill, uint characteristics)
    {

        /// <summary>Gets the TLS data start address.</summary>
        // ReSharper disable once UnusedAutoPropertyAccessor.Global
        // ReSharper disable once UnusedMember.Global
        public uint DataStart { get; } = dataStart;

        /// <summary>Gets the TLS data end address.</summary>
        // ReSharper disable once UnusedAutoPropertyAccessor.Global
        // ReSharper disable once UnusedMember.Global
        public uint DataEnd { get; } = dataEnd;

        /// <summary>Gets the TLS index address.</summary>
        // ReSharper disable once UnusedAutoPropertyAccessor.Global
        // ReSharper disable once UnusedMember.Global
        public uint IndexAddress { get; } = indexAddress;

        /// <summary>Gets the TLS callback address.</summary>
        // ReSharper disable once UnusedAutoPropertyAccessor.Global
        // ReSharper disable once UnusedMember.Global
        public uint CallbackAddress { get; } = callbackAddress;

        /// <summary>Gets the zero-fill size.</summary>
        // ReSharper disable once UnusedAutoPropertyAccessor.Global
        // ReSharper disable once UnusedMember.Global
        public uint ZeroFill { get; } = zeroFill;

        /// <summary>Gets the characteristics.</summary>
        // ReSharper disable once UnusedAutoPropertyAccessor.Global
        // ReSharper disable once UnusedMember.Global
        public uint Characteristics { get; } = characteristics;
    }

    /// <summary>Gets the image base address (usually 0x00010000).</summary>
    public uint BaseAddress { get; init; }

    /// <summary>Gets the detected image type.</summary>
    public ImageType Type { get; private set; }

    /// <summary>Gets the stored (possibly XOR-encoded) entry point.</summary>
    public uint EntryPointStored { get; private set; }

    /// <summary>Gets the decoded entry point virtual address.</summary>
    public uint EntryPoint { get; private set; }

    /// <summary>Gets the stored kernel thunk table address.</summary>
    public uint KernelThunkStored { get; private set; }

    /// <summary>Gets the decoded kernel thunk table address.</summary>
    public uint KernelThunk { get; private set; }

    /// <summary>Gets the init flags.</summary>
    public uint InitFlags { get; private set; }

    /// <summary>Gets the image size stored in the XBE header.</summary>
    public uint ImageSize { get; private set; }

    /// <summary>Gets the image timestamp stored in the XBE header.</summary>
    public uint TimeDate { get; private set; }

    /// <summary>Gets the certificate title ID.</summary>
    public uint TitleId { get; private set; }

    /// <summary>Gets the certificate title name.</summary>
    public string TitleName { get; private set; } = string.Empty;

    /// <summary>Gets the allowed media mask.</summary>
    public uint AllowedMedia { get; private set; }

    /// <summary>Gets the game region mask.</summary>
    public uint GameRegion { get; private set; }

    /// <summary>Gets the disc version.</summary>
    public uint Version { get; private set; }

    /// <summary>Gets the 16-byte certificate signature key, or an empty array when the certificate is shorter.</summary>
    public byte[] SignatureKey { get; private set; } = [];

    /// <summary>Gets the 16 alternate title ids in the certificate (zero entries are unused).</summary>
    public IReadOnlyList<uint> AlternateTitleIds { get; private set; } = [];

    /// <summary>Gets the alternate certificate signature keys when the full certificate is present.</summary>
    public IReadOnlyList<byte[]> AlternateSignatureKeys { get; private set; } = [];

    /// <summary>Gets the section headers.</summary>
    public IReadOnlyList<Section> Sections { get; private set; } = Array.Empty<Section>();

    /// <summary>Gets the library versions.</summary>
    public IReadOnlyList<LibraryVersion> Libraries { get; private set; } = Array.Empty<LibraryVersion>();

    /// <summary>Gets the TLS directory (null when absent).</summary>
    public TlsDirectory? Tls { get; private set; }

    /// <summary>Loads and validates an XBE image from memory.</summary>
    public static XbeImage Load(ReadOnlySpan<byte> image)
    {
        if (image.Length < 0x178 || ReadU32(image, 0) != Magic)
        {
            throw new InvalidDataException("Not an XBE image.");
        }

        var parsed = new XbeImage
        {
            BaseAddress = ReadU32(image, 0x104)
        };
        uint headersSize = ReadU32(image, 0x108);
        if (headersSize > image.Length)
        {
            throw new InvalidDataException("XBE headers extend past the file.");
        }

        parsed.ImageSize = ReadU32(image, 0x10C);
        parsed.TimeDate = ReadU32(image, 0x114);
        parsed.EntryPointStored = ReadU32(image, 0x128);
        parsed.KernelThunkStored = ReadU32(image, 0x158);
        parsed.InitFlags = ReadU32(image, 0x124);
        parsed.Type = DetectType(parsed.EntryPointStored, parsed.KernelThunkStored);
        parsed.EntryPoint = parsed.EntryPointStored ^ EntryXor(parsed.Type);
        parsed.KernelThunk = parsed.KernelThunkStored ^ ThunkXor(parsed.Type);
        parsed.ReadCertificate(image);
        parsed.ReadSections(image);
        parsed.ReadLibraries(image);
        parsed.ReadTls(image);
        return parsed;
    }

    private static ImageType DetectType(uint entry, uint thunk)
    {
        return (entry & 0xF0000000u) == 0x40000000u ? ImageType.Chihiro : thunk >= 0x80000000u ? ImageType.Debug : ImageType.Retail;
    }

    private static uint EntryXor(ImageType type)
    {
        return type switch
        {
            ImageType.Chihiro => ChihiroEntryXor,
            ImageType.Debug => DebugEntryXor,
            _ => RetailEntryXor,
        };
    }

    private static uint ThunkXor(ImageType type)
    {
        return type switch
        {
            ImageType.Chihiro => ChihiroThunkXor,
            ImageType.Debug => DebugThunkXor,
            _ => RetailThunkXor,
        };
    }

    private void ReadCertificate(ReadOnlySpan<byte> image)
    {
        uint certAddr = ReadU32(image, 0x118);
        uint certOffset = ToFileOffset(certAddr, image.Length, "certificate");
        if ((ulong)certOffset + 0xB0 > (ulong)image.Length)
        {
            throw new InvalidDataException("XBE certificate extends past the file.");
        }

        TitleId = ReadU32(image, (int)certOffset + 0x08);
        TitleName = Encoding.Unicode.GetString(image.Slice((int)certOffset + 0x0C, 80)).TrimEnd('\0');
        AllowedMedia = ReadU32(image, (int)certOffset + 0x9C);
        GameRegion = ReadU32(image, (int)certOffset + 0xA0);
        Version = ReadU32(image, (int)certOffset + 0xAC);

        var alternateIds = new uint[16];
        for (int i = 0; i < alternateIds.Length; i++)
        {
            alternateIds[i] = ReadU32(image, (int)certOffset + 0x5C + (i * 4));
        }

        AlternateTitleIds = alternateIds;
        if ((ulong)certOffset + 0xD0 <= (ulong)image.Length)
        {
            SignatureKey = image.Slice((int)certOffset + 0xC0, 16).ToArray();
        }

        if ((ulong)certOffset + 0x1D0 <= (ulong)image.Length)
        {
            var alternateKeys = new byte[16][];
            for (int i = 0; i < alternateKeys.Length; i++)
            {
                alternateKeys[i] = image.Slice((int)certOffset + 0xD0 + (i * 16), 16).ToArray();
            }

            AlternateSignatureKeys = alternateKeys;
        }
    }

    /// <summary>
    /// Reads only the certificate fields needed to derive per-title save keys.
    /// Unlike <see cref="Load"/>, this does not parse or copy XBE sections.
    /// </summary>
    /// <param name="image">Complete XBE image bytes.</param>
    /// <param name="keys">Parsed title and signature keys.</param>
    /// <returns>True when the header and certificate signature key are present.</returns>
    public static bool TryReadTitleKeys(ReadOnlySpan<byte> image, out XbeTitleKeys? keys)
    {
        keys = null;
        if (image.Length < 0x11C || BinaryPrimitives.ReadUInt32LittleEndian(image) != Magic)
        {
            return false;
        }

        uint baseAddress = BinaryPrimitives.ReadUInt32LittleEndian(image[0x104..]);
        uint certificateAddress = BinaryPrimitives.ReadUInt32LittleEndian(image[0x118..]);
        if (certificateAddress < baseAddress)
        {
            return false;
        }

        ulong certificateOffset = certificateAddress - baseAddress;
        if (certificateOffset + 0xD0 > (ulong)image.Length)
        {
            return false;
        }

        int cert = (int)certificateOffset;
        uint titleId = BinaryPrimitives.ReadUInt32LittleEndian(image[(cert + 0x08)..]);
        byte[] signatureKey = image.Slice(cert + 0xC0, 16).ToArray();
        var alternateIds = new uint[16];
        for (int i = 0; i < alternateIds.Length; i++)
        {
            alternateIds[i] = BinaryPrimitives.ReadUInt32LittleEndian(image[(cert + 0x5C + (i * 4))..]);
        }

        var alternateKeys = new List<byte[]>();
        if (certificateOffset + 0x1D0 <= (ulong)image.Length)
        {
            for (int i = 0; i < 16; i++)
            {
                alternateKeys.Add(image.Slice(cert + 0xD0 + (i * 16), 16).ToArray());
            }
        }

        keys = new XbeTitleKeys(titleId, signatureKey, alternateIds, alternateKeys);
        return true;
    }

    private void ReadSections(ReadOnlySpan<byte> image)
    {
        uint count = ReadU32(image, 0x11C);
        if (count == 0 || count > 256)
        {
            throw new InvalidDataException($"XBE section count {count} is out of range.");
        }

        uint tableAddr = ReadU32(image, 0x120);
        uint offset = ToFileOffset(tableAddr, image.Length, "section table");
        var sections = new List<Section>();
        ulong totalRawSize = 0;
        for (uint i = 0; i < count; i++)
        {
            if (offset + 0x38 > (uint)image.Length)
            {
                throw new InvalidDataException("XBE section table extends past the file.");
            }

            uint flags = ReadU32(image, (int)offset);
            uint va = ReadU32(image, (int)offset + 0x04);
            uint vsize = ReadU32(image, (int)offset + 0x08);
            uint rawAddr = ReadU32(image, (int)offset + 0x0C);
            uint rawSize = ReadU32(image, (int)offset + 0x10);
            uint nameAddr = ReadU32(image, (int)offset + 0x14);
            if ((ulong)rawAddr + rawSize > (ulong)image.Length)
            {
                throw new InvalidDataException($"Section at 0x{va:X8} extends past the file.");
            }

            // Sections are views of the image, so their raw bytes cannot add
            // up to more than the file. Reject a table that would make the
            // parser copy the same bytes once per entry.
            totalRawSize += rawSize;
            if (totalRawSize > (ulong)image.Length)
            {
                throw new InvalidDataException(
                    $"XBE section data totals {totalRawSize} bytes for a {image.Length}-byte file.");
            }

            string name = ReadCString(image, nameAddr);
            byte[] raw = image.Slice((int)rawAddr, (int)rawSize).ToArray();
            sections.Add(new Section(name, flags, va, vsize, rawSize, raw));
            offset += 0x38;
        }

        Sections = sections;
    }

    private void ReadLibraries(ReadOnlySpan<byte> image)
    {
        uint count = ReadU32(image, 0x160);
        uint tableAddr = ReadU32(image, 0x164);
        if (count == 0 || tableAddr == 0)
        {
            return;
        }

        uint offset = ToFileOffset(tableAddr, image.Length, "library table");
        var libraries = new List<LibraryVersion>();
        for (uint i = 0; i < count && i < 64; i++)
        {
            if (offset + 16 > (uint)image.Length)
            {
                throw new InvalidDataException("XBE library table extends past the file.");
            }

            string name = Encoding.ASCII.GetString(image.Slice((int)offset, 8)).TrimEnd('\0');
            libraries.Add(new LibraryVersion(
                name,
                (ushort)ReadU16(image, (int)offset + 8),
                (ushort)ReadU16(image, (int)offset + 10),
                (ushort)ReadU16(image, (int)offset + 12),
                (ushort)ReadU16(image, (int)offset + 14)));
            offset += 16;
        }

        Libraries = libraries;
    }

    private void ReadTls(ReadOnlySpan<byte> image)
    {
        uint tlsAddr = ReadU32(image, 0x12C);
        if (tlsAddr == 0)
        {
            return;
        }

        uint offset = ToFileOffset(tlsAddr, image.Length, "TLS directory");
        if (offset + 24 > (uint)image.Length)
        {
            throw new InvalidDataException("XBE TLS directory extends past the file.");
        }

        Tls = new TlsDirectory(
            ReadU32(image, (int)offset),
            ReadU32(image, (int)offset + 4),
            ReadU32(image, (int)offset + 8),
            ReadU32(image, (int)offset + 12),
            ReadU32(image, (int)offset + 16),
            ReadU32(image, (int)offset + 20));
    }

    private uint ToFileOffset(uint virtualAddress, int length, string what)
    {
        if (virtualAddress < BaseAddress)
        {
            throw new InvalidDataException($"XBE {what} address 0x{virtualAddress:X8} is below the image base.");
        }

        uint offset = virtualAddress - BaseAddress;
        return offset >= (uint)length
            ? throw new InvalidDataException($"XBE {what} address 0x{virtualAddress:X8} is past the file.")
            : offset;
    }

    private string ReadCString(ReadOnlySpan<byte> image, uint virtualAddress)
    {
        if (virtualAddress == 0)
        {
            return string.Empty;
        }

        uint offset = ToFileOffset(virtualAddress, image.Length, "section name");
        int end = (int)offset;
        while (end < image.Length && end < offset + 64 && image[end] != 0)
        {
            end++;
        }

        return Encoding.ASCII.GetString(image.Slice((int)offset, end - (int)offset));
    }

    private static uint ReadU32(ReadOnlySpan<byte> data, int offset)
    {
        return (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24));
    }

    private static uint ReadU16(ReadOnlySpan<byte> data, int offset)
    {
        return (uint)(data[offset] | (data[offset + 1] << 8));
    }
}
