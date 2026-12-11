using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Creates desktop and Start-menu shortcuts that relaunch one library title
/// through the normal command line (<c>--disc &lt;path&gt;</c> and optionally
/// <c>--fullscreen</c>). Windows uses shell links; Linux writes freedesktop
/// <c>.desktop</c> files; macOS writes an executable <c>.command</c> script.
/// The game image is only referenced, never modified.
/// </summary>
public static class ShortcutService
{
    /// <summary>Builds the quoted frontend arguments for a title shortcut.</summary>
    /// <param name="discPath">Image or playlist path.</param>
    /// <param name="fullscreen">True to add <c>--fullscreen</c>.</param>
    /// <returns>The argument string, with the path quoted.</returns>
    public static string BuildArguments(string discPath, bool fullscreen)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(discPath);
        string arguments = "--disc " + Quote(discPath);
        return fullscreen ? arguments + " --fullscreen" : arguments;
    }

    /// <summary>Quotes one command-line argument.</summary>
    /// <param name="value">Argument text.</param>
    /// <returns>The argument wrapped in double quotes.</returns>
    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }

    /// <summary>Creates a shortcut on the user's desktop.</summary>
    /// <param name="title">Game display title.</param>
    /// <param name="discPath">Image or playlist path.</param>
    /// <param name="fullscreen">True to launch fullscreen.</param>
    /// <returns>The shortcut path.</returns>
    public static string CreateDesktopShortcut(string title, string discPath, bool fullscreen)
    {
        string folder = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        return Create(title, discPath, fullscreen, folder, startMenu: false);
    }

    /// <summary>Creates a shortcut in the user's Start menu (or application menu on Linux).</summary>
    /// <param name="title">Game display title.</param>
    /// <param name="discPath">Image or playlist path.</param>
    /// <param name="fullscreen">True to launch fullscreen.</param>
    /// <returns>The shortcut path.</returns>
    public static string CreateStartMenuShortcut(string title, string discPath, bool fullscreen)
    {
        string folder;
        bool startMenu = true;
        if (OperatingSystem.IsWindows())
        {
            folder = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        }
        else if (OperatingSystem.IsLinux())
        {
            string dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(dataHome))
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                dataHome = Path.Combine(home, ".local", "share");
            }

            folder = Path.Combine(dataHome, "applications");
        }
        else
        {
            throw new PlatformNotSupportedException(
                "A Start-menu shortcut is only available on Windows and Linux.");
        }

        return Create(title, discPath, fullscreen, folder, startMenu);
    }

    /// <summary>Sanitizes a display title for use as a file name.</summary>
    /// <param name="title">Game title.</param>
    /// <returns>A file-system-safe name without an extension.</returns>
    internal static string SanitizeFileName(string title)
    {
        string value = string.IsNullOrWhiteSpace(title) ? "Game" : title.Trim();
        var builder = new StringBuilder(value.Length);
        char[] invalid = Path.GetInvalidFileNameChars();
        foreach (char character in value)
        {
            bool allowed = Array.IndexOf(invalid, character) < 0
                           && character is not '/' and not '\\' and not ':' and not '?' and not '*'
                           && character is not '"' and not '<' and not '>' and not '|';
            builder.Append(allowed ? character : '-');
        }

        string cleaned = builder.ToString().Trim().TrimEnd('.');
        if (cleaned.Length == 0)
        {
            cleaned = "Game";
        }

        if (cleaned.Length > 96)
        {
            cleaned = cleaned[..96].TrimEnd('.', ' ');
        }

        return cleaned;
    }

    /// <summary>Returns the frontend executable path used as the shortcut target.</summary>
    /// <returns>The process path, or a fallback name.</returns>
    internal static string ResolveExecutable()
    {
        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            return processPath;
        }

        using Process process = Process.GetCurrentProcess();
        return process.MainModule?.FileName ?? "XGrid.exe";
    }

    private static string Create(
        string title,
        string discPath,
        bool fullscreen,
        string folder,
        bool startMenu)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(discPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);

        string executable = ResolveExecutable();
        string workingDirectory = Path.GetDirectoryName(executable) ?? AppContext.BaseDirectory;
        string arguments = BuildArguments(discPath, fullscreen);
        string name = "XGrid - " + SanitizeFileName(title);
        _ = Directory.CreateDirectory(folder);

        if (OperatingSystem.IsWindows())
        {
            string path = Path.Combine(folder, name + ".lnk");
            CreateWindowsLink(path, executable, arguments, workingDirectory, title);
            return path;
        }

        if (OperatingSystem.IsLinux())
        {
            string path = Path.Combine(
                folder,
                "xgrid-" + SanitizeFileName(title).ToLowerInvariant().Replace(' ', '-') + ".desktop");
            CreateLinuxDesktopFile(path, executable, arguments, title, startMenu);
            return path;
        }

        if (OperatingSystem.IsMacOS())
        {
            if (startMenu)
            {
                throw new PlatformNotSupportedException(
                    "macOS does not use a Start menu; create a desktop shortcut instead.");
            }

            string path = Path.Combine(folder, name + ".command");
            CreateMacCommand(path, executable, arguments);
            return path;
        }

        throw new PlatformNotSupportedException("Shortcuts are not supported on this platform.");
    }

    private static void CreateWindowsLink(
        string path,
        string executable,
        string arguments,
        string workingDirectory,
        string title)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows shell links need Windows.");
        }

        Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null)
        {
            throw new PlatformNotSupportedException("The Windows shell-link service is unavailable.");
        }

        object? shell = Activator.CreateInstance(shellType);
        if (shell is null)
        {
            throw new PlatformNotSupportedException("The Windows shell-link service is unavailable.");
        }

        try
        {
            object? shortcut = shellType.InvokeMember(
                "CreateShortcut",
                BindingFlags.InvokeMethod,
                binder: null,
                target: shell,
                args: [path],
                culture: CultureInfo.InvariantCulture);
            if (shortcut is null)
            {
                throw new InvalidOperationException("The Windows shell could not create a shortcut.");
            }

            Type shortcutType = shortcut.GetType();
            SetProperty(shortcutType, shortcut, "TargetPath", executable);
            SetProperty(shortcutType, shortcut, "Arguments", arguments);
            SetProperty(shortcutType, shortcut, "WorkingDirectory", workingDirectory);
            SetProperty(shortcutType, shortcut, "Description", "XGrid - " + title);
            SetProperty(shortcutType, shortcut, "IconLocation", executable + ",0");
            _ = shortcutType.InvokeMember(
                "Save",
                BindingFlags.InvokeMethod,
                binder: null,
                target: shortcut,
                args: null,
                culture: CultureInfo.InvariantCulture);
        }
        finally
        {
            if (shell is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }

    private static void SetProperty(Type type, object target, string name, string value)
    {
        _ = type.InvokeMember(
            name,
            BindingFlags.SetProperty,
            binder: null,
            target: target,
            args: [value],
            culture: CultureInfo.InvariantCulture);
    }

    private static void CreateLinuxDesktopFile(
        string path,
        string executable,
        string arguments,
        string title,
        bool startMenu)
    {
        var builder = new StringBuilder();
        _ = builder.AppendLine("[Desktop Entry]");
        _ = builder.AppendLine("Type=Application");
        _ = builder.AppendLine("Name=" + title.Replace('\n', ' ').Trim());
        _ = builder.AppendLine("Comment=Launch this title in XGrid");
        _ = builder.AppendLine("Exec=\"" + executable.Replace("\"", "\\\"", StringComparison.Ordinal) + "\" " + arguments);
        _ = builder.AppendLine("Terminal=false");
        _ = builder.AppendLine("Categories=Game;Emulator;");
        if (!startMenu)
        {
            _ = builder.AppendLine("X-GNOME-Autostart-enabled=false");
        }

        File.WriteAllText(path, builder.ToString());
    }

    private static void CreateMacCommand(string path, string executable, string arguments)
    {
        if (!OperatingSystem.IsMacOS())
        {
            throw new PlatformNotSupportedException("The .command shortcut is only available on macOS.");
        }

        string script = "#!/bin/sh\nexec \"" + executable.Replace("\"", "\\\"", StringComparison.Ordinal) + "\" "
                        + arguments + "\n";
        File.WriteAllText(path, script);
        File.SetUnixFileMode(
            path,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
    }
}
