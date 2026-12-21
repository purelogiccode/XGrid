using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace XGrid.Xbe;

/// <summary>A section mapped into the guest's runtime address space.</summary>
/// <remarks>Creates a loaded-section record.</remarks>
public readonly record struct XbeLoadedSection(
    string Name,
    uint RuntimeAddress,
    bool IsExecutable);

/// <summary>
/// Maps an XBE's sections onto gdb symbols. An XBE section's virtual address
/// is already absolute (usually the image base plus the section RVA), so it is
/// used directly by <c>add-symbol-file</c>.
/// </summary>
public sealed class XbeSymbolLayout
{
    private XbeSymbolLayout(
        uint imageBase,
        uint entryPoint,
        XbeLoadedSection text,
        IReadOnlyList<XbeLoadedSection> sections)
    {
        ImageBase = imageBase;
        EntryPoint = entryPoint;
        Text = text;
        Sections = sections;
    }

    /// <summary>Gets the image base recorded in the XBE header.</summary>
    public uint ImageBase { get; }

    /// <summary>Gets the decoded entry point.</summary>
    public uint EntryPoint { get; }

    /// <summary>Gets the executable section that owns the code symbols.</summary>
    public XbeLoadedSection Text { get; }

    /// <summary>Gets every section with its runtime address.</summary>
    public IReadOnlyList<XbeLoadedSection> Sections { get; }

    /// <summary>Builds the layout from a parsed image.</summary>
    /// <param name="image">Parsed XBE image.</param>
    /// <returns>The section-to-address map.</returns>
    public static XbeSymbolLayout FromImage(XbeImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.Sections.Count == 0)
        {
            throw new InvalidDataException("The XBE has no sections.");
        }

        var sections = new List<XbeLoadedSection>(image.Sections.Count);
        XbeLoadedSection? firstExecutable = null;
        XbeLoadedSection? namedText = null;
        foreach (XbeImage.Section section in image.Sections)
        {
            bool executable = (section.Flags & 0x4u) != 0;
            var loaded = new XbeLoadedSection(
                section.Name,
                section.VirtualAddress,
                executable);
            sections.Add(loaded);
            if (executable && firstExecutable is null)
            {
                firstExecutable = loaded;
            }

            if (namedText is null
                && string.Equals(section.Name, ".text", StringComparison.OrdinalIgnoreCase))
            {
                namedText = loaded;
            }
        }

        // Prefer the section actually named .text. A few images mark another
        // executable section before it, and loading the symbol file at that
        // section would place every function at the wrong address.
        XbeLoadedSection text = namedText ?? firstExecutable ?? sections[0];
        return new XbeSymbolLayout(image.BaseAddress, image.EntryPoint, text, sections);
    }

    private const long MaxExecutableBytes = 256L * 1024 * 1024;

    /// <summary>Reads and maps an XBE file.</summary>
    /// <param name="xbePath">Path to the XBE image.</param>
    /// <returns>The section-to-address map.</returns>
    public static XbeSymbolLayout Load(string xbePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xbePath);
        if (new FileInfo(xbePath).Length > MaxExecutableBytes)
        {
            throw new InvalidDataException("The XBE image is larger than the accepted limit.");
        }

        return FromImage(XbeImage.Load(File.ReadAllBytes(xbePath)));
    }

    /// <summary>
    /// Builds a gdb script that attaches to the stub and loads the build's
    /// symbol file at the XBE's code-section address.
    /// </summary>
    /// <param name="symbolPath">ELF, COFF or symbol file from the same build.</param>
    /// <param name="host">Debugger host name or address.</param>
    /// <param name="port">gdbstub TCP port.</param>
    /// <returns>The script text.</returns>
    public string CreateGdbScript(string symbolPath, string host = "127.0.0.1", int port = 1234)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbolPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        if (host.IndexOfAny(['\r', '\n', '\0', '"', ';', '#']) >= 0
            || host.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException("The debugger host contains unsupported characters.", nameof(host));
        }

        var script = new StringBuilder();
        script.AppendLine("set architecture i386");
        script.Append("target remote ").Append(host).Append(':')
            .Append(port.ToString(CultureInfo.InvariantCulture)).AppendLine();
        script.Append("add-symbol-file \"").Append(EscapePath(symbolPath)).Append("\" 0x")
            .Append(Text.RuntimeAddress.ToString("X8", CultureInfo.InvariantCulture)).AppendLine();
        script.Append("# XBE image base 0x")
            .Append(ImageBase.ToString("X8", CultureInfo.InvariantCulture))
            .Append(", entry point 0x")
            .Append(EntryPoint.ToString("X8", CultureInfo.InvariantCulture))
            .AppendLine();
        foreach (XbeLoadedSection section in Sections)
        {
            if (!string.Equals(section.Name, Text.Name, StringComparison.Ordinal))
            {
                script.Append("# ").Append(SanitizeComment(section.Name)).Append(' ')
                    .Append(section.RuntimeAddress.ToString("X8", CultureInfo.InvariantCulture))
                    .AppendLine();
            }
        }

        return script.ToString();
    }

    /// <summary>Formats the address layout for the Developer page.</summary>
    /// <returns>A one-line layout summary.</returns>
    public string Describe()
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Image base 0x{ImageBase:X8}; entry point 0x{EntryPoint:X8}; {Text.Name} 0x{Text.RuntimeAddress:X8}");
    }

    private static string EscapePath(string path)
    {
        string full = Path.GetFullPath(path);
        if (full.Any(char.IsControl))
        {
            throw new ArgumentException("The symbol path contains control characters.", nameof(path));
        }

        return full
            .Replace("\\", "/", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);
    }

    private static string SanitizeComment(string value)
    {
        if (!value.Any(char.IsControl))
        {
            return value;
        }

        var builder = new StringBuilder(value.Length);
        foreach (char character in value)
        {
            builder.Append(char.IsControl(character) ? '?' : character);
        }

        return builder.ToString();
    }
}
