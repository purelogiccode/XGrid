using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>One non-Steam shortcut to add to Steam's <c>shortcuts.vdf</c>.</summary>
/// <param name="Title">Game display title.</param>
/// <param name="ExecutablePath">Frontend executable path.</param>
/// <param name="StartingDirectory">Working directory for the launch.</param>
/// <param name="LaunchOptions">Quoted command-line arguments.</param>
public sealed record SteamShortcutEntry(
    string Title,
    string ExecutablePath,
    string StartingDirectory,
    string LaunchOptions);

/// <summary>The result of writing one Steam shortcut.</summary>
/// <param name="Success">True when the shortcut was written.</param>
/// <param name="ShortcutsPath">The target <c>shortcuts.vdf</c> path.</param>
/// <param name="BackupPath">The backup path when an existing file was copied.</param>
/// <param name="Message">A readable success or failure reason.</param>
public sealed record SteamShortcutWriteResult(
    bool Success,
    string ShortcutsPath,
    string BackupPath,
    string Message);

/// <summary>
/// Reads, updates and writes Steam's binary <c>shortcuts.vdf</c> without any
/// native dependency. Existing shortcuts and their unknown fields are
/// preserved, the previous file is backed up beside it, and an entry is
/// appended only after Steam is confirmed not to be running.
/// </summary>
public static class SteamShortcutWriter
{
    private const byte TypeObject = 0x00;
    private const byte TypeString = 0x01;
    private const byte TypeInt32 = 0x02;
    private const byte TypeFloat = 0x03;
    private const byte TypePointer = 0x04;
    private const byte TypeWideString = 0x05;
    private const byte TypeColor = 0x06;
    private const byte TypeUInt64 = 0x07;
    private const byte TypeEnd = 0x08;

    /// <summary>Writes one shortcut into a specific <c>shortcuts.vdf</c> path.</summary>
    /// <param name="shortcutsPath">Full path to <c>shortcuts.vdf</c>.</param>
    /// <param name="entry">Shortcut to append.</param>
    /// <param name="steamRunning">True when Steam is currently running.</param>
    /// <returns>The write result; no file is modified on failure.</returns>
    public static SteamShortcutWriteResult Write(
        string shortcutsPath,
        SteamShortcutEntry entry,
        bool steamRunning)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(shortcutsPath);
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.Title);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.ExecutablePath);
        if (steamRunning)
        {
            return Failure(
                shortcutsPath,
                "Close Steam before adding a shortcut; Steam can overwrite shortcuts.vdf while it runs.");
        }

        string directory = Path.GetDirectoryName(shortcutsPath) ?? string.Empty;
        if (directory.Length > 0 && !Directory.Exists(directory))
        {
            return Failure(shortcutsPath, "The Steam userdata folder was not found.");
        }

        byte[] existing = [];
        string backupPath = string.Empty;
        try
        {
            if (File.Exists(shortcutsPath))
            {
                existing = File.ReadAllBytes(shortcutsPath);
            }

            VdfNode root;
            if (existing.Length == 0)
            {
                root = new VdfNode(TypeObject, "shortcuts");
            }
            else
            {
                int offset = 0;
                VdfNode? parsed = ReadNode(existing, ref offset, allowEnd: false);
                if (parsed is null || parsed.Type != TypeObject)
                {
                    return Failure(
                        shortcutsPath,
                        "shortcuts.vdf is not a binary VDF shortcut file; it was left unchanged.");
                }

                root = parsed;
            }

            if (!string.Equals(root.Key, "shortcuts", StringComparison.OrdinalIgnoreCase))
            {
                // Some older files wrap the real root; keep the parsed tree
                // only when it has the standard shortcuts key.
                if (root.Children.All(child => !string.Equals(child.Key, "shortcuts", StringComparison.OrdinalIgnoreCase)))
                {
                    return Failure(
                        shortcutsPath,
                        "shortcuts.vdf does not contain a shortcuts table; it was left unchanged.");
                }

                root = root.Children.First(
                    child => string.Equals(child.Key, "shortcuts", StringComparison.OrdinalIgnoreCase));
            }

            int index = NextIndex(root);
            VdfNode item = new(TypeObject, index.ToString(CultureInfo.InvariantCulture));
            item.Children.Add(new VdfNode(TypeInt32, "appid", intValue: unchecked((int)ComputeAppId(entry))));
            item.Children.Add(new VdfNode(TypeString, "AppName", entry.Title));
            item.Children.Add(new VdfNode(TypeString, "Exe", "\"" + entry.ExecutablePath + "\""));
            item.Children.Add(new VdfNode(TypeString, "StartDir", "\"" + entry.StartingDirectory + "\""));
            item.Children.Add(new VdfNode(TypeString, "icon", string.Empty));
            item.Children.Add(new VdfNode(TypeString, "ShortcutPath", string.Empty));
            item.Children.Add(new VdfNode(TypeString, "LaunchOptions", entry.LaunchOptions));
            item.Children.Add(new VdfNode(TypeInt32, "IsHidden", intValue: 0));
            item.Children.Add(new VdfNode(TypeInt32, "AllowDesktopConfig", intValue: 1));
            item.Children.Add(new VdfNode(TypeInt32, "AllowOverlay", intValue: 1));
            item.Children.Add(new VdfNode(TypeInt32, "OpenVR", intValue: 0));
            item.Children.Add(new VdfNode(TypeInt32, "Devkit", intValue: 0));
            item.Children.Add(new VdfNode(TypeString, "DevkitGameID", string.Empty));
            item.Children.Add(new VdfNode(TypeInt32, "LastPlayTime", intValue: 0));
            item.Children.Add(new VdfNode(TypeString, "FlatpakAppID", string.Empty));
            root.Children.Add(item);

            byte[] output = WriteNode(root);
            if (existing.Length > 0)
            {
                backupPath = shortcutsPath + ".bak";
                File.WriteAllBytes(backupPath, existing);
            }

            string temporary = shortcutsPath + ".tmp";
            File.WriteAllBytes(temporary, output);
            File.Move(temporary, shortcutsPath, overwrite: true);
            return new SteamShortcutWriteResult(
                true,
                shortcutsPath,
                backupPath,
                "Steam shortcut added.");
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidDataException
                                              or ArgumentException)
        {
            return Failure(shortcutsPath, "Could not update shortcuts.vdf: " + exception.Message);
        }
    }

    /// <summary>Reads the number of shortcuts in a <c>shortcuts.vdf</c> file.</summary>
    /// <param name="shortcutsPath">Path to inspect.</param>
    /// <returns>The number of shortcut entries.</returns>
    public static int ReadShortcutCount(string shortcutsPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(shortcutsPath);
        if (!File.Exists(shortcutsPath))
        {
            return 0;
        }

        byte[] data = File.ReadAllBytes(shortcutsPath);
        if (data.Length == 0)
        {
            return 0;
        }

        int offset = 0;
        VdfNode? root = ReadNode(data, ref offset, allowEnd: false);
        if (root is null)
        {
            return 0;
        }

        VdfNode? table = string.Equals(root.Key, "shortcuts", StringComparison.OrdinalIgnoreCase)
            ? root
            : root.Children.FirstOrDefault(
                child => string.Equals(child.Key, "shortcuts", StringComparison.OrdinalIgnoreCase));
        return table?.Children.Count ?? 0;
    }

    /// <summary>Computes the stable Steam app id for a non-Steam shortcut.</summary>
    /// <param name="entry">Shortcut definition.</param>
    /// <returns>The unsigned app id with the non-Steam high bit set.</returns>
    public static uint ComputeAppId(SteamShortcutEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string text = entry.ExecutablePath + entry.Title;
        uint crc = Crc32(Encoding.UTF8.GetBytes(text));
        return crc | 0x80000000u;
    }

    private static SteamShortcutWriteResult Failure(string path, string message)
    {
        return new SteamShortcutWriteResult(false, path, string.Empty, message);
    }

    private static int NextIndex(VdfNode root)
    {
        int highest = -1;
        foreach (VdfNode child in root.Children)
        {
            if (int.TryParse(child.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
            {
                highest = Math.Max(highest, index);
            }
        }

        return highest + 1;
    }

    private static VdfNode? ReadNode(byte[] data, ref int offset, bool allowEnd)
    {
        if (offset >= data.Length)
        {
            return null;
        }

        byte type = data[offset++];
        if (type == TypeEnd)
        {
            return allowEnd ? null : throw new InvalidDataException("Unexpected VDF end marker.");
        }

        string key = ReadNullTerminatedUtf8(data, ref offset);
        switch (type)
        {
            case TypeObject:
                var node = new VdfNode(type, key);
                while (offset < data.Length)
                {
                    if (data[offset] == TypeEnd)
                    {
                        offset++;
                        return node;
                    }

                    VdfNode? child = ReadNode(data, ref offset, allowEnd: false);
                    if (child is not null)
                    {
                        node.Children.Add(child);
                    }
                }

                return node;
            case TypeString:
                return new VdfNode(type, key, stringValue: ReadNullTerminatedUtf8(data, ref offset));
            case TypeInt32:
                Require(data, offset, 4);
                int intValue = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset, 4));
                offset += 4;
                return new VdfNode(type, key, intValue: intValue);
            case TypeFloat:
                Require(data, offset, 4);
                float floatValue = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(offset, 4));
                offset += 4;
                return new VdfNode(type, key, floatValue: floatValue);
            case TypePointer:
            case TypeColor:
                Require(data, offset, 4);
                int pointerValue = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset, 4));
                offset += 4;
                return new VdfNode(type, key, intValue: pointerValue);
            case TypeUInt64:
                Require(data, offset, 8);
                ulong longValue = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(offset, 8));
                offset += 8;
                return new VdfNode(type, key, longValue: longValue);
            case TypeWideString:
                return new VdfNode(type, key, stringValue: ReadNullTerminatedUtf16(data, ref offset));
            default:
                throw new InvalidDataException(
                    "Unsupported VDF value type " + type.ToString(CultureInfo.InvariantCulture) + ".");
        }
    }

    private static byte[] WriteNode(VdfNode node)
    {
        using var stream = new MemoryStream();
        WriteNode(stream, node);
        return stream.ToArray();
    }

    private static void WriteNode(Stream stream, VdfNode node)
    {
        stream.WriteByte(node.Type);
        WriteNullTerminatedUtf8(stream, node.Key);
        switch (node.Type)
        {
            case TypeObject:
                foreach (VdfNode child in node.Children)
                {
                    WriteNode(stream, child);
                }

                stream.WriteByte(TypeEnd);
                break;
            case TypeString:
                WriteNullTerminatedUtf8(stream, node.StringValue ?? string.Empty);
                break;
            case TypeInt32:
            case TypePointer:
            case TypeColor:
                Span<byte> intBytes = stackalloc byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(intBytes, node.IntValue);
                stream.Write(intBytes);
                break;
            case TypeFloat:
                Span<byte> floatBytes = stackalloc byte[4];
                BinaryPrimitives.WriteSingleLittleEndian(floatBytes, node.FloatValue);
                stream.Write(floatBytes);
                break;
            case TypeUInt64:
                Span<byte> longBytes = stackalloc byte[8];
                BinaryPrimitives.WriteUInt64LittleEndian(longBytes, node.LongValue);
                stream.Write(longBytes);
                break;
            case TypeWideString:
                WriteNullTerminatedUtf16(stream, node.StringValue ?? string.Empty);
                break;
            default:
                throw new InvalidDataException("Unsupported VDF node type.");
        }
    }

    private static string ReadNullTerminatedUtf8(byte[] data, ref int offset)
    {
        int start = offset;
        while (offset < data.Length && data[offset] != 0)
        {
            offset++;
        }

        if (offset >= data.Length)
        {
            throw new InvalidDataException("Unterminated VDF string.");
        }

        string value = Encoding.UTF8.GetString(data, start, offset - start);
        offset++;
        return value;
    }

    private static string ReadNullTerminatedUtf16(byte[] data, ref int offset)
    {
        int start = offset;
        while (offset + 1 < data.Length && (data[offset] != 0 || data[offset + 1] != 0))
        {
            offset += 2;
        }

        if (offset + 1 >= data.Length)
        {
            throw new InvalidDataException("Unterminated VDF wide string.");
        }

        string value = Encoding.Unicode.GetString(data, start, offset - start);
        offset += 2;
        return value;
    }

    private static void WriteNullTerminatedUtf8(Stream stream, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        stream.Write(bytes);
        stream.WriteByte(0);
    }

    private static void WriteNullTerminatedUtf16(Stream stream, string value)
    {
        byte[] bytes = Encoding.Unicode.GetBytes(value);
        stream.Write(bytes);
        stream.WriteByte(0);
        stream.WriteByte(0);
    }

    private static void Require(byte[] data, int offset, int count)
    {
        if (offset + count > data.Length)
        {
            throw new InvalidDataException("Truncated VDF value.");
        }
    }

    private static uint Crc32(byte[] data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }

    private sealed class VdfNode
    {
        internal VdfNode(
            byte type,
            string key,
            string? stringValue = null,
            int intValue = 0,
            float floatValue = 0,
            ulong longValue = 0)
        {
            Type = type;
            Key = key;
            StringValue = stringValue;
            IntValue = intValue;
            FloatValue = floatValue;
            LongValue = longValue;
        }

        internal byte Type { get; }

        internal string Key { get; }

        internal string? StringValue { get; }

        internal int IntValue { get; }

        internal float FloatValue { get; }

        internal ulong LongValue { get; }

        internal List<VdfNode> Children { get; } = [];
    }
}

/// <summary>Locates Steam's shortcuts file and builds the manual fallback command.</summary>
public static class SteamShortcutService
{
    /// <summary>Returns true when a Steam process is running on this host.</summary>
    /// <returns>True when a process named steam or steamwebhelper exists.</returns>
    public static bool IsSteamRunning()
    {
        try
        {
            return Process.GetProcessesByName("steam").Length > 0
                   || Process.GetProcessesByName("steamwebhelper").Length > 0;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    /// <summary>Finds the active user's <c>shortcuts.vdf</c> under the Steam folders.</summary>
    /// <returns>The path, or null when Steam or a user profile was not found.</returns>
    public static string? FindShortcutsFile()
    {
        foreach (string root in SteamRoots())
        {
            string userData = Path.Combine(root, "userdata");
            if (!Directory.Exists(userData))
            {
                continue;
            }

            string? best = null;
            DateTime bestTime = DateTime.MinValue;
            foreach (string user in Directory.EnumerateDirectories(userData))
            {
                string candidate = Path.Combine(user, "config", "shortcuts.vdf");
                if (File.Exists(candidate))
                {
                    DateTime written = File.GetLastWriteTimeUtc(candidate);
                    if (best is null || written > bestTime)
                    {
                        best = candidate;
                        bestTime = written;
                    }
                }
            }

            if (best is not null)
            {
                return best;
            }

            string? onlyUser = Directory.EnumerateDirectories(userData).FirstOrDefault();
            if (onlyUser is not null)
            {
                return Path.Combine(onlyUser, "config", "shortcuts.vdf");
            }
        }

        return null;
    }

    /// <summary>Builds the quoted command line shown when the shortcut cannot be written.</summary>
    /// <param name="discPath">Image or playlist path.</param>
    /// <param name="fullscreen">True to add <c>--fullscreen</c>.</param>
    /// <returns>A copy-ready launch command.</returns>
    public static string BuildManualLaunchCommand(string discPath, bool fullscreen)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(discPath);
        string executable = ShortcutService.ResolveExecutable();
        return ShortcutService.Quote(executable) + " " + ShortcutService.BuildArguments(discPath, fullscreen);
    }

    /// <summary>Creates a Steam shortcut entry for the current executable.</summary>
    /// <param name="title">Game display title.</param>
    /// <param name="discPath">Image or playlist path.</param>
    /// <param name="fullscreen">True to add <c>--fullscreen</c>.</param>
    /// <returns>The entry to write.</returns>
    public static SteamShortcutEntry BuildEntry(string title, string discPath, bool fullscreen)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(discPath);
        string executable = ShortcutService.ResolveExecutable();
        string directory = Path.GetDirectoryName(executable) ?? AppContext.BaseDirectory;
        return new SteamShortcutEntry(
            title.Trim(),
            executable,
            directory,
            ShortcutService.BuildArguments(discPath, fullscreen));
    }

    private static IEnumerable<string> SteamRoots()
    {
        if (OperatingSystem.IsWindows())
        {
            string? programFilesX86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)");
            if (!string.IsNullOrWhiteSpace(programFilesX86))
            {
                yield return Path.Combine(programFilesX86, "Steam");
            }

            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrWhiteSpace(programFiles))
            {
                yield return Path.Combine(programFiles, "Steam");
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            yield return Path.Combine(home, "Library", "Application Support", "Steam");
        }
        else
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            yield return Path.Combine(home, ".steam", "steam");
            yield return Path.Combine(home, ".local", "share", "Steam");
        }
    }
}
