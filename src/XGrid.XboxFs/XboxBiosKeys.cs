using System;
using System.IO;
using System.Linq;

namespace XGrid.XboxFs;

/// <summary>Extracts the Xbox certificate key from an MCPX 1.0 boot ROM and BIOS.</summary>
public static class XboxBiosKeys
{
    private const int McpxSize = 512;
    private const int McpxRc4KeyOffset = 0x1A5;
    private const int BootLoaderSize = 0x6000;
    private const int BootLoaderTail = 0x200;
    private const int BiosMinimumSize = 0x40000;
    private const int BiosMaximumSize = 0x100000;

    private static readonly byte[] Mcpx10KeySha1 =
    [
        0xD9, 0xFF, 0xEC, 0xB1, 0xDA, 0x78, 0xA4, 0x02, 0xE1, 0x1D,
        0xDE, 0x3E, 0x98, 0x52, 0x65, 0x20, 0x87, 0x4D, 0x83, 0xEF,
    ];

    /// <summary>Returns true when a 512-byte boot ROM carries the MCPX 1.0 RC4 key.</summary>
    /// <param name="mcpx">Boot ROM bytes.</param>
    public static bool IsMcpx10(ReadOnlySpan<byte> mcpx)
    {
        if (mcpx.Length != McpxSize)
        {
            return false;
        }

        XboxSha1State state = XboxSha1State.Create();
        state.Update(mcpx.Slice(McpxRc4KeyOffset, 16));
        return state.Finish().AsSpan().SequenceEqual(Mcpx10KeySha1);
    }

    /// <summary>
    /// Tries to extract the 16-byte certificate key from the BIOS second-stage
    /// boot loader opened by an MCPX 1.0 boot ROM.
    /// </summary>
    /// <param name="mcpx">512-byte MCPX 1.0 boot ROM.</param>
    /// <param name="flash">BIOS flash image.</param>
    /// <param name="key">Certificate key on success.</param>
    /// <param name="reason">Explanation on failure.</param>
    public static bool TryExtractCertificateKey(
        ReadOnlySpan<byte> mcpx,
        ReadOnlySpan<byte> flash,
        out byte[] key,
        out string reason)
    {
        key = [];
        reason = string.Empty;
        if (mcpx.Length != McpxSize)
        {
            reason = $"the boot ROM is {mcpx.Length} bytes, not the 512 of the MCPX 1.0 boot ROM";
            return false;
        }

        if (!IsMcpx10(mcpx))
        {
            reason = "the boot ROM isn't the MCPX 1.0 one";
            return false;
        }

        if (flash.Length < BootLoaderSize + BootLoaderTail)
        {
            reason = $"the BIOS is {flash.Length} bytes, less than a BIOS's {BiosMinimumSize / 1024} KiB";
            return false;
        }

        byte[] bootLoader = flash.Slice(flash.Length - BootLoaderTail - BootLoaderSize, BootLoaderSize).ToArray();
        byte[] rc4Key = mcpx.Slice(McpxRc4KeyOffset, 16).ToArray();
        XboxRc4.Transform(rc4Key, bootLoader);

        Span<byte> pad = stackalloc byte[64];
        for (int offset = 0; offset + 48 <= bootLoader.Length; offset++)
        {
            pad.Fill(0x36);
            for (int i = 0; i < 16; i++)
            {
                pad[i] ^= bootLoader[offset + i];
            }

            uint[] state = XboxSha1State.ComputeMidstate(pad);
            if (XboxKnownKeys.MatchesEepromInnerState(state))
            {
                key = bootLoader.AsSpan(offset + 16, 16).ToArray();
                return true;
            }
        }

        reason =
            "the BIOS has no key where the MCPX 1.0 boot ROM opens it "
            + "(an Xbox v1.1 or later's own BIOS, and some modified BIOS images, have none there)";
        return false;
    }

    /// <summary>
    /// Tries to extract the certificate key from boot ROM and BIOS files.
    /// </summary>
    /// <param name="mcpxPath">MCPX 1.0 boot ROM path, or blank.</param>
    /// <param name="biosPath">BIOS flash image path, or blank.</param>
    /// <param name="key">Certificate key on success.</param>
    /// <param name="reason">Explanation on failure.</param>
    public static bool TryExtractCertificateKey(
        string? mcpxPath,
        string? biosPath,
        out byte[] key,
        out string reason)
    {
        key = [];
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(mcpxPath))
        {
            reason = "no boot ROM (bootrom_path) is configured";
            return false;
        }

        if (string.IsNullOrWhiteSpace(biosPath))
        {
            reason = "no BIOS (flashrom_path) is configured";
            return false;
        }

        string mcpxName = Path.GetFileName(mcpxPath);
        string biosName = Path.GetFileName(biosPath);
        if (!File.Exists(mcpxPath))
        {
            reason = $"the boot ROM {mcpxName} can't be read";
            return false;
        }

        if (!File.Exists(biosPath))
        {
            reason = $"the BIOS {biosName} can't be read";
            return false;
        }

        byte[] mcpx;
        byte[] bios;
        try
        {
            mcpx = File.ReadAllBytes(mcpxPath);
            bios = File.ReadAllBytes(biosPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            reason = $"the BIOS or boot ROM can't be read: {exception.Message}";
            return false;
        }

        if (!TryExtractCertificateKey(mcpx, bios, out key, out reason))
        {
            const string bootPrefix = "the boot ROM ";
            const string biosPrefix = "the BIOS ";
            if (reason.StartsWith(bootPrefix, StringComparison.Ordinal))
            {
                reason = $"the boot ROM {mcpxName} {reason[bootPrefix.Length..]}";
            }
            else if (reason.StartsWith(biosPrefix, StringComparison.Ordinal))
            {
                reason = $"the BIOS {biosName} {reason[biosPrefix.Length..]}";
            }

            return false;
        }

        return true;
    }

    /// <summary>
    /// Searches the top-level files of a folder for an MCPX 1.0 boot ROM and
    /// a BIOS whose 2BL opens under it, by content rather than by name.
    /// </summary>
    /// <param name="folderPath">Folder to search.</param>
    /// <param name="key">Certificate key on success.</param>
    /// <param name="reason">Explanation when no key was found.</param>
    /// <param name="mcpxPath">Boot ROM path on success.</param>
    /// <param name="biosPath">BIOS path on success.</param>
    public static bool TryExtractCertificateKeyFromFolder(
        string folderPath,
        out byte[] key,
        out string reason,
        out string? mcpxPath,
        out string? biosPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);
        key = [];
        reason = string.Empty;
        mcpxPath = null;
        biosPath = null;

        string[] files;
        try
        {
            files = Directory.EnumerateFiles(folderPath, "*", SearchOption.TopDirectoryOnly)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            reason = $"the folder can't be read: {exception.Message}";
            return false;
        }

        byte[]? mcpx = null;
        string? otherBootRom = null;
        foreach (string file in files)
        {
            var info = new FileInfo(file);
            if (info.Length != McpxSize)
            {
                continue;
            }

            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(file);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (IsMcpx10(bytes))
            {
                mcpx = bytes;
                mcpxPath = file;
                break;
            }

            string extension = Path.GetExtension(file);
            if (extension.Equals(".bin", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".rom", StringComparison.OrdinalIgnoreCase))
            {
                otherBootRom ??= file;
            }
        }

        if (mcpx is null)
        {
            reason = otherBootRom is not null
                ? $"the boot ROM {Path.GetFileName(otherBootRom)} in the folder isn't the MCPX 1.0 one "
                  + "(an MCPX 1.1 or a damaged dump)"
                : "no MCPX 1.0 boot ROM in the folder";
            return false;
        }

        string? triedBios = null;
        foreach (string file in files)
        {
            var info = new FileInfo(file);
            if (info.Length < BiosMinimumSize || info.Length > BiosMaximumSize)
            {
                continue;
            }

            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(file);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (TryExtractCertificateKey(mcpx, bytes, out key, out _))
            {
                biosPath = file;
                reason = string.Empty;
                return true;
            }

            triedBios ??= file;
        }

        key = [];
        reason = triedBios is not null
            ? $"the BIOS {Path.GetFileName(triedBios)} in the folder has no key where the MCPX 1.0 boot ROM opens it"
            : $"no BIOS of 256 KiB to 1 MiB in the folder beside the boot ROM {Path.GetFileName(mcpxPath)}";
        return false;
    }
}
