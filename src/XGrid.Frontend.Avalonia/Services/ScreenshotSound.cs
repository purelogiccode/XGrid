using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Plays the camera-shutter sound for a saved screenshot.
///
/// The sound is embedded as an Avalonia asset and copied to a per-user temporary
/// file on first use, because the Windows winmm and the desktop players work
/// with a path. Playback is asynchronous and best effort: a missing audio
/// endpoint never makes the screenshot fail.
/// </summary>
public static class ScreenshotSound
{
    private const string ResourceName = "XGrid.Assets.audio.shutter.wav";
    private const uint SndAsync = 0x0001;
    private const uint SndNoDefault = 0x0002;
    private const uint SndFilename = 0x00020000;

    private static readonly Lock Gate = new();
    private static string? _path;

    /// <summary>Plays the shutter once; failures are logged at debug level.</summary>
    public static void Play()
    {
        try
        {
            PlayPath(EnsurePath());
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidOperationException
                                              or NotSupportedException
                                              or Win32Exception
                                              or DllNotFoundException
                                              or EntryPointNotFoundException)
        {
            Log.Debug(exception, "Could not play the screenshot sound");
        }
    }

    internal static string EnsurePath()
    {
        lock (Gate)
        {
            if (_path is not null && File.Exists(_path))
            {
                return _path;
            }

            string directory = Path.Combine(Path.GetTempPath(), "xgrid-audio");
            _ = Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "screenshot-shutter.wav");
            using Stream source =
                typeof(ScreenshotSound).Assembly.GetManifestResourceStream(ResourceName)
                ?? throw new InvalidOperationException("The shutter sound is missing.");
            using var target = File.Create(path);
            source.CopyTo(target);
            _path = path;
            return path;
        }
    }

    private static void PlayPath(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            _ = PlaySound(path, IntPtr.Zero, SndAsync | SndNoDefault | SndFilename);
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            _ = TryStart("afplay", path);
            return;
        }

        if (OperatingSystem.IsLinux())
        {
            if (!TryStart("paplay", path))
            {
                _ = TryStart("aplay", path);
            }
        }
    }

    private static bool TryStart(string command, string path)
    {
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = command,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            info.ArgumentList.Add(path);
            using Process? process = Process.Start(info);
            return process is not null;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool PlaySound(string sound, IntPtr module, uint flags);
}
