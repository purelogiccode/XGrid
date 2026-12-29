using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace XGrid.XboxFs;

/// <summary>
/// The file paths read from xemu's <c>xemu.toml</c> <c>[sys.files]</c> section:
/// the hard-disk image, EEPROM, MCPX boot ROM and BIOS flash image.
/// </summary>
public sealed class XemuConfiguration
{
    private XemuConfiguration(
        string configPath,
        string hddPath,
        string eepromPath,
        string bootRomPath,
        string flashRomPath)
    {
        ConfigPath = configPath;
        HddPath = hddPath;
        EepromPath = eepromPath;
        BootRomPath = bootRomPath;
        FlashRomPath = flashRomPath;
    }

    /// <summary>Gets the xemu configuration path.</summary>
    public string ConfigPath { get; }

    /// <summary>Gets the configured hard-disk image path, or an empty string.</summary>
    public string HddPath { get; }

    /// <summary>
    /// Gets the EEPROM path. When xemu.toml does not name one, this is
    /// <c>eeprom.bin</c> beside the configuration file.
    /// </summary>
    public string EepromPath { get; }

    /// <summary>Gets the MCPX boot ROM path, or an empty string when not configured.</summary>
    public string BootRomPath { get; }

    /// <summary>Gets the BIOS flash image path, or an empty string when not configured.</summary>
    public string FlashRomPath { get; }

    /// <summary>Reads the <c>[sys.files]</c> paths from an xemu configuration file.</summary>
    /// <param name="path">Path to <c>xemu.toml</c>.</param>
    /// <returns>The parsed configuration.</returns>
    /// <exception cref="FileNotFoundException">The configuration file was not found.</exception>
    /// <exception cref="InvalidDataException">The file could not be read as a TOML text file.</exception>
    public static XemuConfiguration Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("xemu's configuration file was not found.", path);
        }

        string fullPath;
        string[] lines;
        try
        {
            fullPath = Path.GetFullPath(path);
            lines = File.ReadAllLines(fullPath);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or ArgumentException
                                              or NotSupportedException)
        {
            throw new InvalidDataException($"xemu's configuration file can't be read: {exception.Message}", exception);
        }

        string configDirectory = Path.GetDirectoryName(fullPath) ?? string.Empty;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        bool inFiles = false;
        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith('['))
            {
                inFiles = line.StartsWith("[sys.files]", StringComparison.Ordinal)
                          && line.IndexOf(']') == "[sys.files]".Length - 1;
                continue;
            }

            if (!inFiles)
            {
                continue;
            }

            int equals = line.IndexOf('=');
            if (equals <= 0)
            {
                continue;
            }

            string key = line[..equals].Trim();
            if (key is not ("hdd_path" or "eeprom_path" or "bootrom_path" or "flashrom_path"))
            {
                continue;
            }

            string? value = ParseTomlString(line[(equals + 1)..]);
            if (value is not null)
            {
                values[key] = ResolvePath(configDirectory, value);
            }
        }

        string hdd = values.GetValueOrDefault("hdd_path", string.Empty);
        string eeprom = values.GetValueOrDefault(
            "eeprom_path",
            string.IsNullOrEmpty(configDirectory) ? string.Empty : Path.Combine(configDirectory, "eeprom.bin"));
        string bootRom = values.GetValueOrDefault("bootrom_path", string.Empty);
        string flash = values.GetValueOrDefault("flashrom_path", string.Empty);
        return new XemuConfiguration(fullPath, hdd, eeprom, bootRom, flash);
    }

    /// <summary>
    /// Returns the first existing default xemu configuration path for the
    /// current user, or null when none exists.
    /// </summary>
    public static string? FindDefaultPath()
    {
        foreach (string candidate in DefaultCandidates())
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    private static IEnumerable<string> DefaultCandidates()
    {
        if (OperatingSystem.IsWindows())
        {
            string? appData = Environment.GetEnvironmentVariable("APPDATA");
            if (!string.IsNullOrWhiteSpace(appData))
            {
                yield return Path.Combine(appData, "xemu", "xemu", "xemu.toml");
            }

            yield break;
        }

        string? xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (!string.IsNullOrWhiteSpace(xdg))
        {
            yield return Path.Combine(xdg, "xemu", "xemu", "xemu.toml");
        }

        string? home = Environment.GetEnvironmentVariable("HOME");
        if (!string.IsNullOrWhiteSpace(home))
        {
            yield return Path.Combine(home, ".local", "share", "xemu", "xemu", "xemu.toml");
            yield return Path.Combine(home, ".var", "app", "app.xemu.xemu", "data", "xemu", "xemu", "xemu.toml");
        }
    }

    private static string? ParseTomlString(string value)
    {
        string trimmed = value.TrimStart();
        if (trimmed.Length == 0 || (trimmed[0] != '\'' && trimmed[0] != '"'))
        {
            return null;
        }

        char quote = trimmed[0];
        var builder = new StringBuilder();
        for (int i = 1; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (c == quote)
            {
                return builder.ToString();
            }

            if (quote == '"' && c == '\\' && i + 1 < trimmed.Length)
            {
                char escaped = trimmed[++i];
                switch (escaped)
                {
                    case 'n':
                        builder.Append('\n');
                        break;
                    case 'r':
                        builder.Append('\r');
                        break;
                    case 't':
                        builder.Append('\t');
                        break;
                    case '\\':
                        builder.Append('\\');
                        break;
                    case '"':
                        builder.Append('"');
                        break;
                    default:
                        builder.Append(escaped);
                        break;
                }

                continue;
            }

            builder.Append(c);
        }

        return null;
    }

    private static string ResolvePath(string baseDirectory, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        try
        {
            if (Path.IsPathRooted(value))
            {
                return Path.GetFullPath(value);
            }

            string besideConfig = Path.GetFullPath(Path.Combine(baseDirectory, value));
            if (File.Exists(besideConfig) || Directory.Exists(besideConfig))
            {
                return besideConfig;
            }

            string fromWorkingDirectory = Path.GetFullPath(value);
            return File.Exists(fromWorkingDirectory) || Directory.Exists(fromWorkingDirectory)
                ? fromWorkingDirectory
                : besideConfig;
        }
        catch (Exception exception) when (exception is ArgumentException
                                              or NotSupportedException
                                              or PathTooLongException)
        {
            return value;
        }
    }
}
