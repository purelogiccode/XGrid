using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Serilog;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;
using XGrid.Localization;
using XGrid.XboxFs;

namespace XGrid.Frontend.Avalonia;

/// <summary>One timed button press for a headless run.</summary>
/// <param name="Seconds">Elapsed seconds when the press is sent.</param>
/// <param name="Buttons">The XID button mask to hold.</param>
/// <param name="HoldMilliseconds">Hold time, or 0 to use the run default.</param>
public sealed record HeadlessPress(double Seconds, uint Buttons, int HoldMilliseconds = 0);

/// <summary>One guest-frame button press for a headless run.</summary>
/// <param name="Frame">Guest flip count when the press is sent.</param>
/// <param name="Buttons">The XID button mask to hold.</param>
/// <param name="HoldMilliseconds">Hold time, or 0 to use the run default.</param>
public sealed record HeadlessFramePress(long Frame, uint Buttons, int HoldMilliseconds = 0);

/// <summary>
/// The command-line switches the shell handles itself. Recognized switches are
/// removed from the arguments Avalonia sees; everything else is passed through
/// unchanged.
/// </summary>
/// <remarks>
/// The parser is deliberately forgiving about unknown arguments, because the
/// platform and Avalonia still receive their own switches. A recognized switch
/// with a bad value is an error instead: silently ignoring a mistyped renderer
/// would make an automated run look successful while booting something else.
/// </remarks>
public sealed record LaunchArguments
{
    /// <summary>The default headless run length, in seconds.</summary>
    public const int DefaultHeadlessSeconds = 60;

    /// <summary>The frame limit used by <c>--benchmark</c> when no limit is given.</summary>
    public const long DefaultBenchmarkFrames = 600;

    /// <summary>Gets a value indicating whether the console powers on at startup.</summary>
    public bool Autostart { get; init; }

    /// <summary>
    /// Gets a value indicating whether the launched content opens fullscreen:
    /// the game's own window when a disc or autostart starts the console, or
    /// the shell when it opens on its own.
    /// </summary>
    public bool Fullscreen { get; init; }

    /// <summary>Gets a value indicating whether the run is headless (no shell window).</summary>
    public bool Headless { get; init; }

    /// <summary>
    /// Gets a value indicating whether the headless run is a benchmark. Benchmark
    /// runs default to <see cref="DefaultBenchmarkFrames"/> presented frames when
    /// neither <c>--seconds</c> nor <c>--frames</c> is given.
    /// </summary>
    public bool Benchmark { get; init; }

    /// <summary>Gets a value indicating whether the run should print the command-line help.</summary>
    public bool Help { get; init; }

    /// <summary>Gets a value indicating whether the run should print the application version.</summary>
    public bool Version { get; init; }

    /// <summary>Gets the disc image to insert, or null for the configured disc.</summary>
    public string? DiscPath { get; init; }

    /// <summary>Gets the headless run length in seconds, or null when no wall-clock limit is set.</summary>
    public int? Seconds { get; init; }

    /// <summary>Gets the number of presented frames after which a headless run stops, or null.</summary>
    public long? Frames { get; init; }

    /// <summary>Gets the number of guest flips after which a headless run pauses and stops, or null.</summary>
    public long? GuestFrames { get; init; }

    /// <summary>Gets the PNG the core should capture at the end of a headless run, or null.</summary>
    public string? ScreenshotPath { get; init; }

    /// <summary>
    /// Gets the wall-clock seconds at which to capture screenshots in a
    /// headless run, in ascending order. When empty, only
    /// <see cref="ScreenshotPath"/> is captured at the end.
    /// </summary>
    public IReadOnlyList<int> ScreenshotAtSeconds { get; init; } = [];

    /// <summary>
    /// Gets the guest-frame counts at which to capture screenshots in a
    /// headless run, in ascending order. When empty, no guest-frame captures
    /// are taken.
    /// </summary>
    public IReadOnlyList<long> ScreenshotAtFrames { get; init; } = [];

    /// <summary>
    /// Gets the headless elapsed second at which to press the A button once,
    /// or null to leave the pads neutral.
    /// </summary>
    public int? PressAtSeconds { get; init; }

    /// <summary>
    /// Gets the timed button presses for a headless run, in ascending order.
    /// Each press uses its own hold, or the run default when it is zero.
    /// </summary>
    public IReadOnlyList<HeadlessPress> Presses { get; init; } = [];

    /// <summary>
    /// Gets the guest-frame button presses for a headless run, in ascending
    /// order. Each press uses its own hold, or the run default when it is zero.
    /// </summary>
    public IReadOnlyList<HeadlessFramePress> FramePresses { get; init; } = [];

    /// <summary>
    /// Gets how long each scripted press holds its buttons, in milliseconds.
    /// </summary>
    public int PressHoldMilliseconds { get; init; } = 150;

    /// <summary>
    /// Gets the single pad index a scripted press targets, or -1 to press on
    /// every pad.
    /// </summary>
    public int PressPad { get; init; } = -1;

    /// <summary>Gets a value indicating whether the headless core opens the QEMU gdbstub.</summary>
    public bool GdbEnabled { get; init; }

    /// <summary>Gets the gdbstub TCP port, or null for the configured/default port.</summary>
    public int? GdbPort { get; init; }

    /// <summary>Gets a value indicating whether the headless guest starts paused for a debugger.</summary>
    public bool GdbWait { get; init; }

    /// <summary>Gets a value indicating whether the headless gdbstub may listen on all interfaces.</summary>
    public bool GdbRemote { get; init; }

    /// <summary>Gets the path of the JSON run report to write, or null.</summary>
    public string? SummaryPath { get; init; }

    /// <summary>Gets the shell data folder to use for this run, or null for the default.</summary>
    public string? DataDirectory { get; init; }

    /// <summary>Gets the UI locale override for this run, or null for the saved setting.</summary>
    public string? Locale { get; init; }

    /// <summary>Gets the emulator binary to use for this run, or null for the configured one.</summary>
    public string? CorePath { get; init; }

    /// <summary>Gets the flash ROM image to use for this run, or null for the configured one.</summary>
    public string? BiosPath { get; init; }

    /// <summary>Gets the 512-byte MCPX boot ROM to use for this run, or null for the configured one.</summary>
    public string? McpxRomPath { get; init; }

    /// <summary>Gets the EEPROM image to use for this run, or null for the configured one.</summary>
    public string? EepromPath { get; init; }

    /// <summary>Gets the hard-disk image to use for this run, or null for the configured one.</summary>
    public string? HddPath { get; init; }

    /// <summary>Gets the core renderer key (<c>OPENGL</c>, <c>VULKAN</c> or <c>NULL</c>), or null.</summary>
    public string? Renderer { get; init; }

    /// <summary>Gets the internal surface scale (1-8), or null for the configured one.</summary>
    public int? SurfaceScale { get; init; }

    /// <summary>Gets the core texture filtering (<c>linear</c> or <c>nearest</c>), or null.</summary>
    public string? Filtering { get; init; }

    /// <summary>Gets the core presentation filter, or null for the configured one.</summary>
    public string? PresentationFilter { get; init; }

    /// <summary>Gets the aspect-ratio mode, or null for the configured one.</summary>
    public string? AspectRatio { get; init; }

    /// <summary>Gets the fit mode, or null for the configured one.</summary>
    public string? Fit { get; init; }

    /// <summary>Gets the guest RAM size in megabytes (64, 128 or 256), or null.</summary>
    public int? RamMb { get; init; }

    /// <summary>Gets the CPU clock cap (<c>off</c>, <c>stock</c> or <c>boost</c>), or null.</summary>
    public string? CpuClock { get; init; }

    /// <summary>Gets the host audio backend, or null for the configured one.</summary>
    public string? AudioBackend { get; init; }

    /// <summary>Gets the backend-specific audio device, or null for the configured one.</summary>
    public string? AudioDevice { get; init; }

    /// <summary>Gets the arguments Avalonia and the platform should still see.</summary>
    public IReadOnlyList<string> Remaining { get; init; } = [];

    /// <summary>Gets the recognized switches that could not be parsed.</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>Gets a value indicating whether at least one switch was rejected.</summary>
    public bool HasErrors => Errors.Count > 0;

    /// <summary>Gets a value indicating whether a session override is present.</summary>
    public bool HasOverrides =>
        Fullscreen
        || BiosPath is not null
        || McpxRomPath is not null
        || EepromPath is not null
        || HddPath is not null
        || CorePath is not null
        || Renderer is not null
        || SurfaceScale is not null
        || Filtering is not null
        || PresentationFilter is not null
        || AspectRatio is not null
        || Fit is not null
        || RamMb is not null
        || CpuClock is not null
        || AudioBackend is not null
        || AudioDevice is not null;

    /// <summary>Gets the command-line help text.</summary>
    public static string Usage { get; } = """
        XGrid - Xbox emulator shell

        Usage:
          XGrid [options] [disc-image]

        Session:
          --autostart                 Power on as soon as the shell is ready.
          -f, -fullscreen, --fullscreen
                                      Start a launched game fullscreen; otherwise
                                      open the shell fullscreen.
          --disc <path>               Insert this ISO/XISO, CHD, CCI, ZAR or game folder and power on.
          --core <path>               Use this emulator binary for this run.
          --data-dir <path>           Use this shell data folder for this run.
          --locale <code>             UI locale for this run, such as en, de, ja or pt-br.
          --bios <path>               Flash ROM image for this run.
          --mcpx <path>               512-byte MCPX boot ROM for this run.
          --eeprom <path>             256-byte EEPROM image for this run.
          --hdd <path>                Hard-disk image for this run.

        Graphics and audio:
          --renderer <name>           OPENGL, VULKAN or NULL.
          --scale <1-8>               Internal surface scale.
          --filtering <mode>          Core texture filtering: linear or nearest.
          --filter <mode>             Presentation filter: nearest, bilinear, scanline, crt,
                                      sharp-bilinear, crt-curved, bicubic, lanczos, scale2x,
                                      crt-slot, crt-shadow, cas or fsr.
          --aspect <mode>             native, auto, 4x3 or 16x9.
          --fit <mode>                center, scale or stretch.
          --ram <64|128|256>          Guest RAM in megabytes (256 is experimental).
          --cpu-clock <mode>          CPU clock cap: off, stock (733 MHz) or boost (1.4 GHz).
          --audio <backend>           auto, dsound, pa, alsa, jack, pipewire, none or wav.
          --audio-device <id>         Backend-specific output device (GUID for dsound).

        Headless:
          --headless                  Run without a shell window.
          --benchmark                 Benchmark run; 600 frames when no limit is given.
          --seconds <n>               Stop after n seconds (60 when no frame limit; also caps a frame/guest-frame run).
          --frames <n>                Stop after n presented frames.
          --guest-frames <n>          Pause and stop after n guest flips.
          --screenshot <path>         Capture the last frame as a PNG.
          --screenshot-at <seconds>   Capture additional PNGs at comma-separated elapsed seconds.
          --screenshot-frame <frame>  Capture additional PNGs at comma-separated guest frames.
          --press-at <seconds>        Press A once at this headless elapsed time.
          --press <seconds>:<button>[:<ms>][,...]
                                      Press a button once (repeatable, comma-separated); buttons: a, b, x, y, start, back,
                                      white, black, dleft, dup, dright, ddown, l3, r3, lt, rt.
          --press-frame <frame>:<button>[:<ms>][,...]
                                      Press a button at a guest flip count (repeatable, comma-separated).
          --press-hold-ms <ms>        Hold each scripted press for ms milliseconds (default 150).
          --press-pad <0-3>           Send each scripted press on one pad instead of all four.
          --gdb                       Open the QEMU gdbstub (headless).
          --gdb-port <n>              gdbstub TCP port (default 1234).
          --gdb-wait                  Start the guest paused for a debugger.
          --gdb-remote                Listen on all interfaces instead of loopback.
          --summary <path>            Write a JSON run report.

        Other:
          --                          Pass the remaining arguments through.
          A positional .iso/.xiso/.chd/.cci/.zar/.bin or game-folder path is --disc plus --autostart.

        This build:
          -h, --help                  Show this help.
          --version                   Show the application version.
        """;

    /// <summary>Parses the process arguments, accepting the switches in any case.</summary>
    /// <param name="arguments">The command line, not including the executable.</param>
    /// <returns>The recognized switches, the remaining arguments and any errors.</returns>
    public static LaunchArguments Parse(IEnumerable<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        string[] args = [.. arguments];
        var builder = new Builder();
        var remaining = new List<string>();
        bool endOfOptions = false;
        for (int index = 0; index < args.Length; index++)
        {
            string argument = args[index];
            if (endOfOptions)
            {
                remaining.Add(argument);
                continue;
            }

            if (string.Equals(argument, "--", StringComparison.Ordinal))
            {
                endOfOptions = true;
                continue;
            }

            if (!builder.TryApply(args, ref index))
            {
                remaining.Add(argument);
            }
        }

        return builder.Build(remaining);
    }

    /// <summary>
    /// Applies the session overrides to a settings copy. Values that were not
    /// given on the command line are left untouched.
    /// </summary>
    /// <param name="settings">Settings to update in place.</param>
    public void ApplyTo(EmulatorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (BiosPath is not null)
        {
            settings.BiosPath = BiosPath;
        }

        if (McpxRomPath is not null)
        {
            settings.McpxRomPath = McpxRomPath;
        }

        if (EepromPath is not null)
        {
            settings.EepromPath = EepromPath;
        }

        if (HddPath is not null)
        {
            settings.HddPath = HddPath;
        }

        if (CorePath is not null)
        {
            settings.XemuCorePath = CorePath;
            settings.CoreSelection = EmulatorSettings.CoreSelectionExplicit;
        }

        if (Renderer is not null)
        {
            settings.Graphics.Renderer = Renderer;
        }

        if (Fullscreen)
        {
            // The shell is only a manager in the separate-window design. The
            // fullscreen switch follows the picture: the core's game window
            // starts fullscreen for every launch in this session.
            settings.Graphics.FullscreenOnStartup = true;
        }

        if (SurfaceScale is { } scale)
        {
            settings.Graphics.SurfaceScale = scale;
        }

        if (Filtering is not null)
        {
            settings.Graphics.Filtering = Filtering;
        }

        if (PresentationFilter is not null)
        {
            settings.Filter = PresentationFilter;
        }

        if (AspectRatio is not null)
        {
            settings.Graphics.AspectRatio = AspectRatio;
        }

        if (Fit is not null)
        {
            settings.Graphics.Fit = Fit;
        }

        if (RamMb is { } ram)
        {
            settings.RamMb = ram;
        }

        if (CpuClock is not null)
        {
            settings.CpuClock = CpuClock;
        }

        if (AudioBackend is not null)
        {
            settings.Audio.Backend = AudioBackend;
        }

        if (AudioDevice is not null)
        {
            settings.Audio.Device = AudioDevice;
        }

        settings.Normalize();
    }

    private sealed class Builder
    {
        private bool _autostart;
        private bool _fullscreen;
        private bool _headless;
        private bool _benchmark;
        private bool _help;
        private bool _version;
        private string? _discPath;
        private int? _seconds;
        private long? _frames;
        private long? _guestFrames;
        private string? _screenshotPath;
        private List<int>? _screenshotAtSeconds;
        private List<long>? _screenshotAtFrames;
        private int? _pressAtSeconds;
        private readonly List<HeadlessPress> _presses = [];
        private readonly List<HeadlessFramePress> _framePresses = [];
        private int _pressHoldMilliseconds = 150;
        private int _pressPad = -1;
        private bool _gdbEnabled;
        private int? _gdbPort;
        private bool _gdbWait;
        private bool _gdbRemote;
        private string? _summaryPath;
        private string? _dataDirectory;
        private string? _locale;
        private string? _corePath;
        private string? _biosPath;
        private string? _mcpxRomPath;
        private string? _eepromPath;
        private string? _hddPath;
        private string? _renderer;
        private int? _surfaceScale;
        private string? _filtering;
        private string? _presentationFilter;
        private string? _aspectRatio;
        private string? _fit;
        private int? _ramMb;
        private string? _cpuClock;
        private string? _audioBackend;
        private string? _audioDevice;
        private List<string>? _errors;

        private List<string> Errors => _errors ??= [];

        /// <summary>Applies one command-line switch at the current index.</summary>
        /// <param name="args">Command-line arguments.</param>
        /// <param name="index">Index of the switch; advanced past its value.</param>
        /// <returns><see langword="true"/> when the argument was recognized.</returns>
        public bool TryApply(string[] args, ref int index)
        {
            string argument = args[index];
            switch (argument.ToLowerInvariant())
            {
                case "--autostart":
                    _autostart = true;
                    return true;
                case "-f":
                case "-fullscreen":
                case "--fullscreen":
                    _fullscreen = true;
                    return true;
                case "--headless":
                    _headless = true;
                    return true;
                case "--benchmark":
                    _benchmark = true;
                    return true;
                case "-h":
                case "-?":
                case "--help":
                    _help = true;
                    return true;
                case "--version":
                    _version = true;
                    return true;
            }

            string name = argument;
            string? inline = null;
            int equals = argument.IndexOf('=', StringComparison.Ordinal);
            if (equals > 2 && argument.StartsWith("--", StringComparison.Ordinal))
            {
                name = argument[..equals];
                inline = argument[(equals + 1)..];
            }

            switch (name.ToLowerInvariant())
            {
                case "--disc":
                    return ReadDisc(args, ref index, inline);
                case "--seconds":
                    return ReadSeconds(args, ref index, inline);
                case "--frames":
                    return ReadFrames(args, ref index, inline);
                case "--guest-frames":
                    return ReadGuestFrames(args, ref index, inline);
                case "--screenshot":
                    return ReadPath(args, ref index, inline, "--screenshot", path => _screenshotPath = path);
                case "--screenshot-at":
                    return ReadScreenshotAt(args, ref index, inline);
                case "--screenshot-frame":
                    return ReadScreenshotAtFrame(args, ref index, inline);
                case "--press-at":
                    return ReadPressAt(args, ref index, inline);
                case "--press":
                    return ReadPress(args, ref index, inline);
                case "--press-frame":
                    return ReadPressFrame(args, ref index, inline);
                case "--press-hold-ms":
                    return ReadPressHold(args, ref index, inline);
                case "--press-pad":
                    return ReadPressPad(args, ref index, inline);
                case "--gdb":
                    _gdbEnabled = true;
                    return true;
                case "--gdb-port":
                    return ReadGdbPort(args, ref index, inline);
                case "--gdb-wait":
                    _gdbEnabled = true;
                    _gdbWait = true;
                    return true;
                case "--gdb-remote":
                    _gdbEnabled = true;
                    _gdbRemote = true;
                    return true;
                case "--summary":
                    return ReadPath(args, ref index, inline, "--summary", path => _summaryPath = path);
                case "--data-dir":
                    return ReadPath(args, ref index, inline, "--data-dir", path => _dataDirectory = path);
                case "--locale":
                    return ReadLocale(args, ref index, inline);
                case "--core":
                    return ReadPath(args, ref index, inline, "--core", path => _corePath = path);
                case "--bios":
                    return ReadPath(args, ref index, inline, "--bios", path => _biosPath = path);
                case "--mcpx":
                    return ReadPath(args, ref index, inline, "--mcpx", path => _mcpxRomPath = path);
                case "--eeprom":
                    return ReadPath(args, ref index, inline, "--eeprom", path => _eepromPath = path);
                case "--hdd":
                    return ReadPath(args, ref index, inline, "--hdd", path => _hddPath = path);
                case "--renderer":
                    return ReadValue(args, ref index, inline, "--renderer", SetRenderer);
                case "--scale":
                    return ReadValue(args, ref index, inline, "--scale", SetScale);
                case "--filtering":
                    return ReadValue(args, ref index, inline, "--filtering", SetFiltering);
                case "--filter":
                    return ReadValue(args, ref index, inline, "--filter", SetPresentationFilter);
                case "--aspect":
                    return ReadValue(args, ref index, inline, "--aspect", SetAspectRatio);
                case "--fit":
                    return ReadValue(args, ref index, inline, "--fit", SetFit);
                case "--ram":
                    return ReadValue(args, ref index, inline, "--ram", SetRam);
                case "--cpu-clock":
                    return ReadValue(args, ref index, inline, "--cpu-clock", SetCpuClock);
                case "--audio":
                    return ReadValue(args, ref index, inline, "--audio", SetAudioBackend);
                case "--audio-device":
                    return ReadValue(args, ref index, inline, "--audio-device", SetAudioDevice);
            }

            if (!argument.StartsWith('-'))
            {
                string candidate = JoinPositionalDiscTokens(args, ref index, argument);
                if (GameLibraryService.IsGameCandidate(candidate))
                {
                    SetDisc(candidate);
                    return true;
                }
            }

            return false;
        }

        /// <summary>Builds the immutable launch options from the collected switches.</summary>
        /// <param name="remaining">Arguments that were not consumed by the parser.</param>
        /// <returns>The parsed launch options.</returns>
        public LaunchArguments Build(List<string> remaining)
        {
            // A headless limit or report has no meaning in the windowed shell,
            // so it selects the headless run instead of being silently ignored.
            bool headless = _headless
                            || _benchmark
                            || _seconds is not null
                            || _frames is not null
                            || _guestFrames is not null
                            || _screenshotPath is not null
                            || _screenshotAtSeconds is { Count: > 0 }
                            || _screenshotAtFrames is { Count: > 0 }
                            || _pressAtSeconds is not null
                            || _presses.Count > 0
                            || _framePresses.Count > 0
                            || _pressHoldMilliseconds != 150
                            || _pressPad != -1
                            || _gdbEnabled
                            || _gdbPort is not null
                            || _gdbWait
                            || _gdbRemote
                            || _summaryPath is not null;
            if (_screenshotAtSeconds is { Count: > 0 } && _screenshotPath is null)
            {
                Errors.Add("--screenshot-at needs --screenshot <path> as the base file name.");
            }

            if (_screenshotAtFrames is { Count: > 0 } && _screenshotPath is null)
            {
                Errors.Add("--screenshot-frame needs --screenshot <path> as the base file name.");
            }
            long? frames = _frames;
            if (_benchmark && frames is null && _seconds is null
                && _guestFrames is null)
            {
                // A fixed frame count keeps repeated benchmark runs comparable.
                frames = DefaultBenchmarkFrames;
            }

            return new LaunchArguments
            {
                // A disc on the command line is a request to launch it; the
                // explicit switch is only needed when the path could be
                // mistaken for a platform argument.
                Autostart = _autostart || _discPath is not null,
                Fullscreen = _fullscreen,
                Headless = headless,
                Benchmark = _benchmark,
                Help = _help,
                Version = _version,
                DiscPath = _discPath,
                Seconds = _seconds,
                Frames = frames,
                GuestFrames = _guestFrames,
                ScreenshotPath = _screenshotPath,
                ScreenshotAtSeconds = _screenshotAtSeconds ?? [],
                ScreenshotAtFrames = _screenshotAtFrames ?? [],
                PressAtSeconds = _pressAtSeconds,
                Presses = [.. _presses.OrderBy(press => press.Seconds)],
                FramePresses = [.. _framePresses.OrderBy(press => press.Frame)],
                PressHoldMilliseconds = _pressHoldMilliseconds,
                PressPad = _pressPad,
                GdbEnabled = _gdbEnabled,
                GdbPort = _gdbPort,
                GdbWait = _gdbWait,
                GdbRemote = _gdbRemote,
                SummaryPath = _summaryPath,
                DataDirectory = _dataDirectory,
                Locale = _locale,
                CorePath = _corePath,
                BiosPath = _biosPath,
                McpxRomPath = _mcpxRomPath,
                EepromPath = _eepromPath,
                HddPath = _hddPath,
                Renderer = _renderer,
                SurfaceScale = _surfaceScale,
                Filtering = _filtering,
                PresentationFilter = _presentationFilter,
                AspectRatio = _aspectRatio,
                Fit = _fit,
                RamMb = _ramMb,
                CpuClock = _cpuClock,
                AudioBackend = _audioBackend,
                AudioDevice = _audioDevice,
                Remaining = remaining,
                Errors = _errors ?? [],
            };
        }

        private bool ReadDisc(string[] args, ref int index, string? inline)
        {
            if (!TakeValue(args, ref index, inline, "--disc", out string value))
            {
                return true;
            }

            // Windows launchers and shortcuts sometimes drop the quotes around
            // a path with spaces, leaving "--disc E:\Microsoft Xbox\game.chd"
            // as several process arguments. Rejoin tokens until they form a
            // supported image so the launch does not fail on the first word.
            value = JoinDiscTokens(args, ref index, value);
            SetDisc(value);
            return true;
        }

        private static string JoinExistingPathTokens(string[] args, ref int index, string value)
        {
            if (File.Exists(value) || Directory.Exists(value))
            {
                return value;
            }

            string candidate = value;
            int scan = index;
            while (scan + 1 < args.Length)
            {
                string next = args[scan + 1];
                if (next.Length > 1 && next[0] == '-')
                {
                    break;
                }

                candidate += " " + next;
                scan++;
                if (File.Exists(candidate) || Directory.Exists(candidate))
                {
                    index = scan;
                    return candidate;
                }
            }

            return value;
        }

        private static string JoinDiscTokens(string[] args, ref int index, string value)
        {
            if (GameLibraryService.IsGameCandidate(value))
            {
                return value;
            }

            string candidate = value;
            int scan = index;
            while (scan + 1 < args.Length)
            {
                string next = args[scan + 1];
                if (next.Length > 1 && next[0] == '-')
                {
                    break;
                }

                candidate += " " + next;
                scan++;
                if (GameLibraryService.IsGameCandidate(candidate))
                {
                    index = scan;
                    return candidate;
                }
            }

            return value;
        }

        /// <summary>
        /// Rejoins a positional disc path that a launcher split at spaces. A
        /// path-shaped first token is always considered; a relative path is
        /// only accepted when the joined file exists, so Avalonia's own
        /// arguments still pass through untouched.
        /// </summary>
        private static string JoinPositionalDiscTokens(string[] args, ref int index, string value)
        {
            if (GameLibraryService.IsGameCandidate(value))
            {
                return value;
            }

            bool pathLike = Path.IsPathRooted(value)
                            || value.Contains(Path.DirectorySeparatorChar)
                            || value.Contains(Path.AltDirectorySeparatorChar);

            string candidate = value;
            int scan = index;
            while (scan + 1 < args.Length)
            {
                string next = args[scan + 1];
                if (next.Length > 1 && next[0] == '-')
                {
                    break;
                }

                candidate += " " + next;
                scan++;
                if (GameLibraryService.IsGameCandidate(candidate)
                    && (pathLike || File.Exists(candidate) || Directory.Exists(candidate)))
                {
                    index = scan;
                    return candidate;
                }
            }

            return value;
        }

        private bool ReadSeconds(string[] args, ref int index, string? inline)
        {
            if (!TakeValue(args, ref index, inline, "--seconds", out string value))
            {
                return true;
            }

            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds)
                || seconds is < 1 or > 86400)
            {
                Errors.Add($"--seconds needs a whole number from 1 to 86400, not '{value}'.");
                return true;
            }

            _seconds = seconds;
            return true;
        }

        private bool ReadPressAt(string[] args, ref int index, string? inline)
        {
            if (!TakeValue(args, ref index, inline, "--press-at", out string value))
            {
                return true;
            }

            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds)
                || seconds is < 1 or > 86400)
            {
                Errors.Add($"--press-at needs a whole number from 1 to 86400, not '{value}'.");
                return true;
            }

            _pressAtSeconds = seconds;
            return true;
        }

        private bool ReadPress(string[] args, ref int index, string? inline)
        {
            if (!TakeValue(args, ref index, inline, "--press", out string value))
            {
                return true;
            }

            string[] specs = value.Split(
                ',',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (specs.Length == 0)
            {
                Errors.Add($"--press needs <seconds>:<button>[:<hold-ms>], not '{value}'.");
                return true;
            }

            foreach (string spec in specs)
            {
                string[] parts = spec.Split(':');
                if (parts.Length is < 2 or > 3 || parts[0].Length == 0 || parts[1].Length == 0)
                {
                    Errors.Add($"--press needs <seconds>:<button>[:<hold-ms>], not '{spec}'.");
                    continue;
                }

                int hold = 0;
                if (parts.Length == 3 &&
                    (!int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out hold)
                     || hold is < 1 or > 60_000))
                {
                    Errors.Add($"--press hold needs milliseconds from 1 to 60000, not '{parts[2]}'.");
                    continue;
                }

                string secondsText = parts[0];
                string buttonText = parts[1];
                if (!double.TryParse(secondsText, NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out double seconds)
                    || seconds is < 0 or > 86400)
                {
                    Errors.Add($"--press needs seconds from 0 to 86400, not '{secondsText}'.");
                    continue;
                }

                uint buttons = ButtonMask(buttonText);
                if (buttons == 0)
                {
                    Errors.Add($"--press button '{buttonText}' is not a recognized button.");
                    continue;
                }

                _presses.Add(new HeadlessPress(seconds, buttons, hold));
            }

            return true;
        }

        private bool ReadPressFrame(string[] args, ref int index, string? inline)
        {
            if (!TakeValue(args, ref index, inline, "--press-frame", out string value))
            {
                return true;
            }

            string[] specs = value.Split(
                ',',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (specs.Length == 0)
            {
                Errors.Add($"--press-frame needs <frame>:<button>[:<hold-ms>], not '{value}'.");
                return true;
            }

            foreach (string spec in specs)
            {
                string[] parts = spec.Split(':');
                if (parts.Length is < 2 or > 3 || parts[0].Length == 0 || parts[1].Length == 0)
                {
                    Errors.Add($"--press-frame needs <frame>:<button>[:<hold-ms>], not '{spec}'.");
                    continue;
                }

                int hold = 0;
                if (parts.Length == 3 &&
                    (!int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out hold)
                     || hold is < 1 or > 60_000))
                {
                    Errors.Add($"--press-frame hold needs milliseconds from 1 to 60000, not '{parts[2]}'.");
                    continue;
                }

                string frameText = parts[0];
                string buttonText = parts[1];
                if (!long.TryParse(frameText, NumberStyles.None,
                        CultureInfo.InvariantCulture, out long frame)
                    || frame is < 1 or > 100000000)
                {
                    Errors.Add($"--press-frame needs a frame from 1 to 100000000, not '{frameText}'.");
                    continue;
                }

                uint buttons = ButtonMask(buttonText);
                if (buttons == 0)
                {
                    Errors.Add($"--press-frame button '{buttonText}' is not a recognized button.");
                    continue;
                }

                _framePresses.Add(new HeadlessFramePress(frame, buttons, hold));
            }

            return true;
        }

        private bool ReadPressHold(string[] args, ref int index, string? inline)
        {
            if (!TakeValue(args, ref index, inline, "--press-hold-ms", out string value))
            {
                return true;
            }

            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int milliseconds)
                || milliseconds is < 1 or > 2_000)
            {
                Errors.Add($"--press-hold-ms needs a whole number from 1 to 2000, not '{value}'.");
                return true;
            }

            _pressHoldMilliseconds = milliseconds;
            return true;
        }

        private bool ReadPressPad(string[] args, ref int index, string? inline)
        {
            if (!TakeValue(args, ref index, inline, "--press-pad", out string value))
            {
                return true;
            }

            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int pad)
                || pad is < 0 or > 3)
            {
                Errors.Add($"--press-pad needs a pad index from 0 to 3, not '{value}'.");
                return true;
            }

            _pressPad = pad;
            return true;
        }

        private static uint ButtonMask(string name)
        {
            return name.ToLowerInvariant() switch
            {
                "a" => 1u << 0,
                "b" => 1u << 1,
                "x" => 1u << 2,
                "y" => 1u << 3,
                "dleft" or "left" => 1u << 4,
                "dup" or "up" => 1u << 5,
                "dright" or "right" => 1u << 6,
                "ddown" or "down" => 1u << 7,
                "back" => 1u << 8,
                "start" => 1u << 9,
                "white" => 1u << 10,
                "black" => 1u << 11,
                "l3" or "leftthumb" => 1u << 12,
                "r3" or "rightthumb" => 1u << 13,
                "lt" or "lefttrigger" => 1u << 30,
                "rt" or "righttrigger" => 1u << 31,
                _ => 0u,
            };
        }

        private bool ReadGdbPort(string[] args, ref int index, string? inline)
        {
            if (!TakeValue(args, ref index, inline, "--gdb-port", out string value))
            {
                return true;
            }

            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int port)
                || port is < 1 or > 65535)
            {
                Errors.Add($"--gdb-port needs a whole number from 1 to 65535, not '{value}'.");
                return true;
            }

            _gdbPort = port;
            _gdbEnabled = true;
            return true;
        }

        private bool ReadFrames(string[] args, ref int index, string? inline)
        {
            if (!TakeValue(args, ref index, inline, "--frames", out string value))
            {
                return true;
            }

            if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long frames)
                || frames is < 1 or > 100_000_000)
            {
                Errors.Add($"--frames needs a whole number from 1 to 100000000, not '{value}'.");
                return true;
            }

            _frames = frames;
            return true;
        }

        private bool ReadGuestFrames(string[] args, ref int index, string? inline)
        {
            if (!TakeValue(args, ref index, inline, "--guest-frames", out string value))
            {
                return true;
            }

            if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long frames)
                || frames is < 1 or > 100_000_000)
            {
                Errors.Add($"--guest-frames needs a whole number from 1 to 100000000, not '{value}'.");
                return true;
            }

            _guestFrames = frames;
            return true;
        }

        private bool ReadScreenshotAt(string[] args, ref int index, string? inline)
        {
            if (!TakeValue(args, ref index, inline, "--screenshot-at", out string value))
            {
                return true;
            }

            var seconds = new List<int>();
            foreach (string part in value.Split(
                         ',',
                         StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int second)
                    || second is < 1 or > 86_400)
                {
                    Errors.Add($"--screenshot-at needs comma-separated elapsed seconds, not '{value}'.");
                    return true;
                }

                seconds.Add(second);
            }

            if (seconds.Count == 0)
            {
                Errors.Add("--screenshot-at needs at least one elapsed second.");
                return true;
            }

            seconds.Sort();
            _screenshotAtSeconds = seconds.Distinct().ToList();
            return true;
        }

        private bool ReadScreenshotAtFrame(string[] args, ref int index, string? inline)
        {
            if (!TakeValue(args, ref index, inline, "--screenshot-frame", out string value))
            {
                return true;
            }

            var frames = new List<long>();
            foreach (string part in value.Split(
                         ',',
                         StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!long.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out long frame)
                    || frame is < 1 or > 100_000_000)
                {
                    Errors.Add($"--screenshot-frame needs comma-separated guest frames, not '{value}'.");
                    return true;
                }

                frames.Add(frame);
            }

            if (frames.Count == 0)
            {
                Errors.Add("--screenshot-frame needs at least one guest frame.");
                return true;
            }

            frames.Sort();
            _screenshotAtFrames = frames.Distinct().ToList();
            return true;
        }

        private bool ReadPath(
            string[] args,
            ref int index,
            string? inline,
            string name,
            Action<string> apply)
        {
            if (!TakeValue(args, ref index, inline, name, out string value))
            {
                return true;
            }

            value = JoinExistingPathTokens(args, ref index, value);
            string? path = ResolvePath(value, name);
            if (path is not null)
            {
                apply(path);
            }

            return true;
        }

        private bool ReadLocale(string[] args, ref int index, string? inline)
        {
            if (!TakeValue(args, ref index, inline, "--locale", out string value))
            {
                return true;
            }

            if (!Localizer.IsSupported(value))
            {
                Errors.Add($"Unknown locale '{value}'.");
                return true;
            }

            _locale = value;
            return true;
        }

        private bool ReadValue(
            string[] args,
            ref int index,
            string? inline,
            string name,
            Action<string> apply)
        {
            if (TakeValue(args, ref index, inline, name, out string value))
            {
                apply(value);
            }

            return true;
        }

        private bool TakeValue(
            string[] args,
            ref int index,
            string? inline,
            string name,
            out string value)
        {
            if (inline is not null)
            {
                value = inline;
                if (value.Length == 0)
                {
                    Errors.Add($"{name} needs a value.");
                    return false;
                }

                return true;
            }

            if (index + 1 >= args.Length)
            {
                value = string.Empty;
                Errors.Add($"{name} needs a value.");
                return false;
            }

            // Do not swallow the next switch as this switch's value. A
            // recognized option with a missing value is an error, and the
            // following option still has to be applied.
            string next = args[index + 1];
            if (next.StartsWith("--", StringComparison.Ordinal)
                || (next.Length == 2
                    && next[0] == '-'
                    && char.IsLetter(next[1])))
            {
                value = string.Empty;
                Errors.Add($"{name} needs a value.");
                return false;
            }

            value = args[++index];
            return true;
        }

        private string? ResolvePath(string value, string name)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                Errors.Add($"{name} needs a non-empty path.");
                return null;
            }

            try
            {
                return Path.GetFullPath(value);
            }
            catch (Exception exception) when (exception is ArgumentException
                                                  or NotSupportedException
                                                  or PathTooLongException)
            {
                Log.Warning(exception, "The command-line path for {Option} is not valid: {Value}", name, value);
                Errors.Add($"{name} is not a valid path: {value}");
                return null;
            }
        }

        private void SetDisc(string path)
        {
            if (_discPath is not null)
            {
                Errors.Add("Only one disc image can be given.");
                return;
            }

            if (!GameLibraryService.IsGameCandidate(path))
            {
                Errors.Add($"'{path}' is not a supported image. Use .iso, .xiso, .chd, .cci, .zar, a Chihiro .bin or a folder with default.xbe.");
                return;
            }

            if (Path.GetExtension(path).Equals(".xbe", StringComparison.OrdinalIgnoreCase)
                && !XboxGameFolder.TryResolve(path, out _, out _))
            {
                Errors.Add("A loose .xbe is not bootable; use a game folder with default.xbe or wrap it in an ISO, CHD, CCI or ZAR image.");
                return;
            }

            string? resolved = ResolvePath(path, "--disc");
            if (resolved is not null)
            {
                _discPath = XboxGameFolder.TryResolve(resolved, out string folder, out _)
                    ? folder
                    : resolved;
            }
        }

        private void SetRenderer(string value)
        {
            switch (value.ToUpperInvariant())
            {
                case "AUTO":
                    _renderer = GraphicsSettings.RendererAuto;
                    break;
                case "OPENGL":
                case "GL":
                    _renderer = GraphicsSettings.RendererOpenGl;
                    break;
                case "VULKAN":
                case "VK":
                    _renderer = GraphicsSettings.RendererVulkan;
                    break;
                case "NULL":
                    _renderer = GraphicsSettings.RendererNull;
                    break;
                default:
                    Errors.Add($"Unknown renderer '{value}'. Use AUTO, OPENGL, VULKAN or NULL.");
                    break;
            }
        }

        private void SetScale(string value)
        {
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int scale)
                || scale is < 1 or > 8)
            {
                Errors.Add($"--scale needs a whole number from 1 to 8, not '{value}'.");
                return;
            }

            _surfaceScale = scale;
        }

        private void SetFiltering(string value)
        {
            switch (value.ToLowerInvariant())
            {
                case GraphicsSettings.FilterLinear:
                    _filtering = GraphicsSettings.FilterLinear;
                    break;
                case GraphicsSettings.FilterNearest:
                    _filtering = GraphicsSettings.FilterNearest;
                    break;
                default:
                    Errors.Add($"Unknown texture filtering '{value}'. Use linear or nearest.");
                    break;
            }
        }

        private void SetPresentationFilter(string value)
        {
            foreach ((string key, _) in XemuPresentationFilter.All)
            {
                if (string.Equals(key, value, StringComparison.OrdinalIgnoreCase))
                {
                    _presentationFilter = key;
                    return;
                }
            }

            Errors.Add($"Unknown presentation filter '{value}'. Use nearest, bilinear, scanline, crt, sharp-bilinear, crt-curved, bicubic, lanczos, scale2x, crt-slot, crt-shadow, cas or fsr.");
        }

        private void SetAspectRatio(string value)
        {
            switch (value.ToLowerInvariant())
            {
                case "native":
                    _aspectRatio = "native";
                    break;
                case "auto":
                    _aspectRatio = "auto";
                    break;
                case "4x3":
                case "4:3":
                    _aspectRatio = "4x3";
                    break;
                case "16x9":
                case "16:9":
                    _aspectRatio = "16x9";
                    break;
                default:
                    Errors.Add($"Unknown aspect ratio '{value}'. Use native, auto, 4x3 or 16x9.");
                    break;
            }
        }

        private void SetFit(string value)
        {
            switch (value.ToLowerInvariant())
            {
                case "center":
                    _fit = "center";
                    break;
                case "scale":
                    _fit = "scale";
                    break;
                case "stretch":
                    _fit = "stretch";
                    break;
                default:
                    Errors.Add($"Unknown fit mode '{value}'. Use center, scale or stretch.");
                    break;
            }
        }

        private void SetRam(string value)
        {
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int ram)
                || ram is not (64 or 128 or 256))
            {
                Errors.Add($"--ram must be 64, 128 or 256, not '{value}'.");
                return;
            }

            _ramMb = ram;
        }

        private void SetCpuClock(string value)
        {
            string clock = value.Trim().ToLowerInvariant();
            if (!XemuCpuClock.IsKnown(clock))
            {
                Errors.Add($"--cpu-clock must be off, stock or boost, not '{value}'.");
                return;
            }

            _cpuClock = clock;
        }

        private void SetAudioBackend(string value)
        {
            string backend = value.Trim().ToLowerInvariant();
            if (!AudioBackends.IsKnown(backend))
            {
                Errors.Add($"Unknown audio backend '{value}'.");
                return;
            }

            if (!AudioBackends.IsAvailableOnThisHost(backend))
            {
                Errors.Add($"The {backend} audio backend is not available on this platform.");
                return;
            }

            _audioBackend = backend;
        }

        private void SetAudioDevice(string value)
        {
            string device = value.Trim();
            if (device.AsSpan().IndexOfAny(",\r\n") >= 0)
            {
                Errors.Add("The audio device name cannot contain a comma or a line break.");
                return;
            }

            _audioDevice = device;
        }
    }
}
