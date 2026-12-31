using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Serilog;

namespace XGrid.Core.Xemu;

/// <summary>
/// Runs one xemu core process for the shell: writes its configuration, starts
/// it, reaches its playback/snapshot/disc controls over a local channel, waits
/// for its window, and shuts it down through the core's own power-off path.
/// </summary>
/// <remarks>
/// The core is the emulator: QEMU TCG, the NV2A and its OpenGL renderer, the
/// MCPX/APU/ACI/IDE/USB devices, audio and input. XGrid owns the shell around
/// it, which is why this type does not emulate anything.
/// </remarks>
public sealed partial class XemuCoreProcess : IXemuCoreRuntime
{
    private const int SigTerm = 15;

    private readonly XemuLaunchSettings _settings;
    private readonly CoreControlClient _control;
    private readonly RemotePresentation _presentation;
    private readonly RemoteAudio _audio;
    private readonly RemoteMedia _media;
    private readonly string _controlPath;
    private readonly string _controlToken;
    private Process? _process;
    private CoreProcessJob? _lifetimeJob;
    private IntPtr _window;
    private long _startedAt;
    private long _stoppedAt;
    private int? _exitCode;
    private bool _disposed;
    private bool _stopRequested;
    private readonly Lock _logGate = new();
    private readonly ManualResetEventSlim _outputClosed = new(false);
    private readonly ManualResetEventSlim _errorClosed = new(false);

    /// <summary>Creates a host for one core launch.</summary>
    /// <param name="settings">Validated launch settings.</param>
    public XemuCoreProcess(XemuLaunchSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        ConfigPath = Path.Combine(settings.WorkingDirectory, "xemu.toml");
        LogPath = Path.Combine(settings.WorkingDirectory, "xgrid.log");
        _controlPath = Path.Combine(settings.WorkingDirectory, "xgrid-control.port");
        _controlToken = Guid.NewGuid().ToString("N");
        _control = new CoreControlClient(_controlPath, _controlToken);
        _presentation = new RemotePresentation(_control);
        _audio = new RemoteAudio(_control);
        _media = new RemoteMedia(_control);
        SaveStates = new RemoteSaveStateService(_control);
        Playback = new RemotePlayback(_control);
        Discs = new RemoteDiscs(_control);
        MemoryCards = new RemoteMemoryCards(_control);
        Recorder = new RemoteRecorder(_control);
        InputRecording = new RemoteInputRecording(_control);
        FrameHash = new RemoteFrameHash(_control);
        Cheats = new RemoteCheats(_control);
        Memory = new RemoteMemory(_control);
    }

    /// <summary>Gets the generated core configuration path.</summary>
    public string ConfigPath { get; }

    /// <summary>Gets the core's log path (<c>xgrid.log</c> in its working directory).</summary>
    public string LogPath { get; }

    /// <summary>
    /// Validates the settings, creates the working directory and writes the
    /// generated configuration.
    /// </summary>
    /// <param name="settings">Launch settings.</param>
    /// <returns>The configuration path.</returns>
    public static string WriteConfiguration(XemuLaunchSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.EnsureValid();
        Directory.CreateDirectory(settings.WorkingDirectory);
        string path = Path.Combine(settings.WorkingDirectory, "xemu.toml");
        File.WriteAllText(path, XemuTomlWriter.Build(settings));
        WriteTrainerSelections(settings);
        WriteTexturePackSelections(settings);
        return path;
    }

    /// <summary>
    /// Writes the primary core's trainer selection file (<c>xgrid-trainers.txt</c>)
    /// in the working directory, or removes a stale one when no trainer is armed.
    /// Each line is <c>&lt;absolute path&gt;|&lt;states&gt;</c>; the primary
    /// block overlay injects the listed trainers into <c>default.xbe</c>.
    /// </summary>
    /// <param name="settings">Launch settings.</param>
    internal static void WriteTrainerSelections(XemuLaunchSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string path = Path.Combine(settings.WorkingDirectory, "xgrid-trainers.txt");
        var lines = new List<string>();
        foreach (XemuTrainerSelection trainer in settings.TrainerSelections)
        {
            if (string.IsNullOrWhiteSpace(trainer.Path)
                || trainer.Path.Contains('|')
                || trainer.Path.Contains('\n')
                || trainer.Path.Contains('\r')
                || trainer.States.Length == 0
                || trainer.States.Any(static c => c is not ('0' or '1')))
            {
                continue;
            }

            lines.Add(trainer.Path + "|" + trainer.States);
            if (lines.Count == TrainerSelectionLimit)
            {
                break;
            }
        }

        if (lines.Count == 0)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.Debug(exception, "Could not remove the previous trainer selection file");
            }

            return;
        }

        File.WriteAllLines(path, lines, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private const int TrainerSelectionLimit = 8;

    /// <summary>
    /// Writes the enabled texture pack folders to
    /// <c>xgrid-texture-packs.txt</c> in the working directory, or removes a
    /// stale file when no pack is enabled. Each line is one absolute folder
    /// path; both cores read it through <c>XGRID_TEXTURE_PACKS_FILE</c>.
    /// </summary>
    /// <param name="settings">Launch settings.</param>
    internal static void WriteTexturePackSelections(XemuLaunchSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string path = Path.Combine(settings.WorkingDirectory, "xgrid-texture-packs.txt");
        var lines = new List<string>();
        foreach (string directory in settings.TexturePackDirectories)
        {
            string trimmed = directory.Trim();
            if (trimmed.Length == 0
                || trimmed.Contains('\r')
                || trimmed.Contains('\n'))
            {
                continue;
            }

            lines.Add(trimmed);
            if (lines.Count == TexturePackSelectionLimit)
            {
                break;
            }
        }

        if (lines.Count == 0)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.Debug(exception, "Could not remove the previous texture pack selection file");
            }

            return;
        }

        File.WriteAllLines(
            path,
            lines,
            new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private const int TexturePackSelectionLimit = 64;

    /// <summary>
    /// Applies the optional runtime environment overrides that have no TOML
    /// key: the media read-ahead depth, the initial Vulkan presentation mode,
    /// an explicit librashader library and the primary core's armed trainer
    /// selection file. The presentation mode travels through the environment
    /// rather than <c>-xgrid-config</c> so a live <c>CONFIG SET present.mode</c>
    /// command-layer change can override it.
    /// </summary>
    /// <param name="startInfo">Process start information to update.</param>
    /// <param name="settings">Launch settings.</param>
    internal static void ApplyOptionalEnvironment(
        ProcessStartInfo startInfo,
        XemuLaunchSettings settings)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        ArgumentNullException.ThrowIfNull(settings);
        startInfo.Environment["XGRID_MEDIA_READAHEAD"] =
            settings.MediaReadahead.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string presentMode = settings.PresentMode.Trim().ToLowerInvariant();
        startInfo.Environment["XGRID_PRESENT_MODE"] = presentMode is
            "vsync" or "mailbox" or "immediate" or "vrr"
            ? presentMode
            : "auto";
        if (!string.IsNullOrWhiteSpace(settings.ShaderRuntimePath))
        {
            startInfo.Environment["XGRID_LIBRASHADER"] = settings.ShaderRuntimePath;
        }

        if (!settings.IsXBased && settings.TrainerSelections.Count > 0)
        {
            startInfo.Environment["XGRID_TRAINERS_FILE"] =
                Path.Combine(settings.WorkingDirectory, "xgrid-trainers.txt");
        }
        else
        {
            _ = startInfo.Environment.Remove("XGRID_TRAINERS_FILE");
        }

        if (settings.TexturePacksSupported && settings.TexturePackDirectories.Count > 0)
        {
            startInfo.Environment["XGRID_TEXTURE_PACKS_FILE"] =
                Path.Combine(settings.WorkingDirectory, "xgrid-texture-packs.txt");
        }
        else
        {
            _ = startInfo.Environment.Remove("XGRID_TEXTURE_PACKS_FILE");
        }

        if (settings.TexturePacksSupported
            && !string.IsNullOrWhiteSpace(settings.TextureDumpDirectory))
        {
            startInfo.Environment["XGRID_TEXTURE_DUMP_DIR"] = settings.TextureDumpDirectory;
        }
        else
        {
            _ = startInfo.Environment.Remove("XGRID_TEXTURE_DUMP_DIR");
        }
    }

    /// <summary>
    /// Returns the core arguments that are not part of the configuration file.
    /// </summary>
    /// <param name="settings">Launch settings.</param>
    public static IReadOnlyList<string> BuildExtraArguments(XemuLaunchSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var arguments = new List<string>();
        switch (settings.AudioBackend)
        {
            case AudioBackends.None:
                arguments.Add("-audio");
                arguments.Add(AudioBackends.None);
                break;
            case AudioBackends.Wav:
                arguments.Add("-audio");
                arguments.Add("wav,path=" + settings.AudioWavPath);
                break;
            case AudioBackends.Auto:
                break;
            default:
                string audio = settings.AudioBackend;
                string? deviceOption = AudioBackends.DeviceOptionKey(audio);
                if (!string.IsNullOrWhiteSpace(settings.AudioDevice) && deviceOption is not null)
                {
                    audio += "," + deviceOption + "=" + settings.AudioDevice;
                }

                if (string.Equals(settings.AudioBackend, AudioBackends.Wasapi, StringComparison.Ordinal)
                    && settings.AudioLatencyMilliseconds < 50)
                {
                    audio += ",latency=" + (settings.AudioLatencyMilliseconds * 1000)
                        .ToString(System.Globalization.CultureInfo.InvariantCulture);
                    if (settings.AudioLatencyMilliseconds == 10)
                    {
                        audio += ",timer-period=5000";
                    }
                }

                arguments.Add("-audio");
                arguments.Add(audio);
                break;
        }

        if (settings.DisplaySinkCountersOnly)
        {
            arguments.Add("-xgrid-config");
            arguments.Add("present.sink-mode=1");
        }

        if (settings.GdbEnabled)
        {
            string host = settings.GdbAllowRemote ? "0.0.0.0" : "127.0.0.1";
            arguments.Add("-gdb");
            arguments.Add(
                "tcp:" + host + ":"
                + settings.GdbPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (settings.GdbStartPaused)
            {
                arguments.Add("-S");
            }
        }

        if (settings.Hdr && string.Equals(settings.Renderer, "VULKAN", StringComparison.Ordinal))
        {
            arguments.Add("-xgrid-config");
            arguments.Add(
                "present.hdr-mode="
                + (string.Equals(settings.HdrFormat, "scrg", StringComparison.Ordinal)
                    ? "2"
                    : "1"));
            arguments.Add("-xgrid-config");
            arguments.Add(
                "present.paper-white=" + settings.HdrPaperWhiteNits.ToString(
                    System.Globalization.CultureInfo.InvariantCulture));
            arguments.Add("-xgrid-config");
            arguments.Add(
                "present.peak-white=" + settings.HdrPeakNits.ToString(
                    System.Globalization.CultureInfo.InvariantCulture));
            if (string.Equals(settings.HdrToneMap, "soft", StringComparison.Ordinal))
            {
                arguments.Add("-xgrid-config");
                arguments.Add("present.tone-map=soft");
            }
        }

        AddChihiroLinkArguments(arguments, settings);
        return arguments;
    }

    /// <summary>
    /// Returns the Core2 host arguments for an xbased launch. Core2 has no
    /// xemu.toml: its host consumes the data directory, window geometry,
    /// picture options, disc path and xbased core options directly.
    /// </summary>
    /// <param name="settings">Validated launch settings.</param>
    public static IReadOnlyList<string> BuildCore2Arguments(XemuLaunchSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var arguments = new List<string>
        {
            "--data-dir",
            settings.WorkingDirectory,
        };
        if (!string.IsNullOrWhiteSpace(settings.ScreenshotDirectory))
        {
            arguments.Add("--screenshot-dir");
            arguments.Add(settings.ScreenshotDirectory);
        }

        arguments.Add("--state-dir");
        arguments.Add(settings.Core2StateDirectory);

        arguments.Add("--width");
        arguments.Add(settings.WindowWidth.ToString(System.Globalization.CultureInfo.InvariantCulture));
        arguments.Add("--height");
        arguments.Add(settings.WindowHeight.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (settings.FullscreenOnStartup)
        {
            arguments.Add("--fullscreen");
        }

        if (settings.FullscreenExclusive)
        {
            arguments.Add("--fullscreen-exclusive");
        }

        arguments.Add("--scale");
        arguments.Add(settings.SurfaceScale.ToString(System.Globalization.CultureInfo.InvariantCulture));
        arguments.Add("--aspect");
        arguments.Add(settings.AspectRatio switch
        {
            "native" => "native",
            "4x3" => "4:3",
            "16x9" => "16:9",
            _ => "auto",
        });
        if (!string.Equals(settings.Fit, "scale", StringComparison.Ordinal))
        {
            arguments.Add("--fit");
            arguments.Add(settings.Fit);
        }
        arguments.Add("--upscale");
        arguments.Add(settings.IntegerScale
            ? "integer"
            : settings.PresentationFilter switch
            {
                "nearest" => "nearest",
                "fsr" => "fsr",
                _ => string.Equals(settings.Filtering, "nearest", StringComparison.Ordinal) ? "nearest" : "bilinear",
            });
        arguments.Add("--filter");
        arguments.Add(XemuPresentationFilter.ToCoreValue(settings.PresentationFilter)
            .ToString(System.Globalization.CultureInfo.InvariantCulture));
        arguments.Add("--fxaa");
        arguments.Add(settings.Fxaa ? "1" : "0");
        arguments.Add("--downsample");
        arguments.Add(settings.Downsample.ToString(System.Globalization.CultureInfo.InvariantCulture));
        string presentMode = string.IsNullOrWhiteSpace(settings.PresentMode)
            ? "auto"
            : settings.PresentMode;
        arguments.Add("--vsync");
        arguments.Add(
            settings.VSync
            || string.Equals(presentMode, "vsync", StringComparison.Ordinal)
                ? "1"
                : "0");
        if (!string.Equals(presentMode, "auto", StringComparison.Ordinal))
        {
            arguments.Add("--present-mode");
            arguments.Add(presentMode);
        }

        if (settings.Hdr)
        {
            arguments.Add("--hdr-mode");
            arguments.Add(string.Equals(settings.HdrFormat, "scrg", StringComparison.Ordinal) ? "scrg" : "hdr10");
            arguments.Add("--paper-white");
            arguments.Add(settings.HdrPaperWhiteNits.ToString(System.Globalization.CultureInfo.InvariantCulture));
            arguments.Add("--peak-white");
            arguments.Add(settings.HdrPeakNits.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (string.Equals(settings.HdrToneMap, "soft", StringComparison.Ordinal))
            {
                arguments.Add("--tone-map");
                arguments.Add("soft");
            }
        }

        if (settings.Brightness != 0 || settings.Contrast != 0 || settings.Saturation != 0 || settings.Gamma != 100)
        {
            arguments.Add("--color");
            arguments.Add(settings.Brightness.ToString(System.Globalization.CultureInfo.InvariantCulture));
            arguments.Add(settings.Contrast.ToString(System.Globalization.CultureInfo.InvariantCulture));
            arguments.Add(settings.Saturation.ToString(System.Globalization.CultureInfo.InvariantCulture));
            arguments.Add(settings.Gamma.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (settings.CropLeft != 0 || settings.CropRight != 0 || settings.CropTop != 0 || settings.CropBottom != 0)
        {
            arguments.Add("--crop");
            arguments.Add(settings.CropLeft.ToString(System.Globalization.CultureInfo.InvariantCulture));
            arguments.Add(settings.CropRight.ToString(System.Globalization.CultureInfo.InvariantCulture));
            arguments.Add(settings.CropTop.ToString(System.Globalization.CultureInfo.InvariantCulture));
            arguments.Add(settings.CropBottom.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (settings.Overscan != 0)
        {
            arguments.Add("--overscan");
            arguments.Add(settings.Overscan.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (settings.Anisotropy != 0)
        {
            arguments.Add("--anisotropy");
            arguments.Add(settings.Anisotropy.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(settings.ShaderPreset))
        {
            arguments.Add("--preset");
            arguments.Add(settings.ShaderPreset.Trim());
        }

        if (!string.IsNullOrWhiteSpace(settings.ShaderPresetParams))
        {
            arguments.Add("--preset-params");
            arguments.Add(settings.ShaderPresetParams.Trim());
        }

        if (!string.IsNullOrWhiteSpace(settings.PreferredVulkanDevice))
        {
            arguments.Add("--vulkan-device");
            arguments.Add(settings.PreferredVulkanDevice.Trim());
        }

        if (settings.ControllerKindsSupported)
        {
            arguments.Add("--controller-kinds");
            arguments.Add(string.Join(
                ",",
                XemuControllerKinds.NormalizePorts(settings.ControllerKinds)));
        }

        if (settings.CpuClockSupported
            && !string.Equals(settings.CpuClock, XemuCpuClock.Off, StringComparison.Ordinal))
        {
            arguments.Add("--cpu-clock");
            arguments.Add(XemuCpuClock.Normalize(settings.CpuClock));
        }

        if (settings.MediaReadaheadSupported && settings.MediaReadahead != 2)
        {
            arguments.Add("--media-readahead");
            arguments.Add(settings.MediaReadahead.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (settings.VolumeLimit < 1.0)
        {
            arguments.Add("--volume");
            arguments.Add(settings.VolumeLimit.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
        }

        if (string.Equals(settings.AudioBackend, AudioBackends.Wav, StringComparison.Ordinal))
        {
            arguments.Add("--audio-wav");
            arguments.Add(settings.AudioWavPath);
        }

        if (!string.IsNullOrWhiteSpace(settings.AudioDevice))
        {
            arguments.Add("--audio-device");
            arguments.Add(settings.AudioDevice.Trim());
        }

        if (settings.VoiceWorkers != 0)
        {
            arguments.Add("--voice-workers");
            arguments.Add(settings.VoiceWorkers.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (string.IsNullOrWhiteSpace(settings.DvdPath))
        {
            if (settings.DashboardSupported)
            {
                arguments.Add("--dashboard");
            }

            arguments.Add("none");
        }
        else
        {
            arguments.Add(settings.DvdPath);
        }

        arguments.Add("ram=" + (settings.RamMb == 128 ? "128" : "64"));
        arguments.Add(
            settings.AudioSurround
            || string.Equals(settings.EepromAudioMode, "surround", StringComparison.Ordinal)
                ? "audio=5.1"
                : "audio=stereo");
        arguments.Add(settings.Hrtf ? "hrtf=1" : "hrtf=0");
        arguments.Add("avpack=" + (settings.AvPack switch
        {
            "scart" => "scart",
            "svideo" => "svideo",
            "hdtv" or "vga" => "hdtv",
            _ => "standard",
        }));
        string? language = settings.EepromLanguage switch
        {
            "english" => "lang=1",
            "japanese" => "lang=2",
            "german" => "lang=3",
            "french" => "lang=4",
            "spanish" => "lang=5",
            "italian" => "lang=6",
            "korean" => "lang=7",
            "chinese" => "lang=8",
            "portuguese" => "lang=9",
            _ => null,
        };
        if (language is not null)
        {
            arguments.Add(language);
        }

        // xbased's auto region and video standard follow the disc and keep
        // its multi-region language handling. The shell's resolved values are
        // used only when the profile choice was explicit.
        string regionChoice = string.IsNullOrWhiteSpace(settings.EepromRegionChoice)
            ? settings.EepromRegion
            : settings.EepromRegionChoice;
        if (!string.IsNullOrWhiteSpace(regionChoice))
        {
            arguments.Add("region=" + regionChoice);
        }

        string videoStandardChoice = string.IsNullOrWhiteSpace(settings.EepromVideoStandardChoice)
            ? settings.EepromVideoStandard
            : settings.EepromVideoStandardChoice;
        if (!string.IsNullOrWhiteSpace(videoStandardChoice))
        {
            arguments.Add("videostd=" + videoStandardChoice);
        }

        if (settings.EepromVideoAspect is "normal" or "widescreen" or "letterbox")
        {
            arguments.Add("videoaspect=" + settings.EepromVideoAspect);
        }

        AddCore2FlagOption(arguments, "p480", settings.EepromVideo480p);
        AddCore2FlagOption(arguments, "p720", settings.EepromVideo720p);
        AddCore2FlagOption(arguments, "i1080", settings.EepromVideo1080i);
        arguments.Add("pal60=" + settings.EepromVideoPal60 switch
        {
            "on" => "1",
            "off" => "0",
            _ => "auto",
        });
        arguments.Add("consoleaudio=" + settings.EepromAudioMode switch
        {
            "stereo" => "stereo",
            "mono" => "mono",
            "surround" => "surround",
            _ => "auto",
        });
        arguments.Add("ac3=" + Core2FlagMode(settings.EepromAudioAc3));
        arguments.Add("dts=" + Core2FlagMode(settings.EepromAudioDts));
        arguments.Add("dvdregion=" + (string.IsNullOrWhiteSpace(settings.EepromDvdRegion)
            ? "auto"
            : settings.EepromDvdRegion));

        arguments.Add("prebuild=" + (settings.CacheShaders ? "1" : "0"));
        if (settings.NetplayEnabled)
        {
            arguments.Add("net=udp");
            arguments.Add(
                "udpbind=127.0.0.1:"
                + settings.NetplayBindPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
            arguments.Add(
                "udpremote=127.0.0.1:"
                + settings.NetplayBridgePort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        else if (string.Equals(settings.NetworkProfile, XemuLaunchSettings.NetworkProfileLan, StringComparison.Ordinal))
        {
            arguments.Add("net=lan");
        }
        else
        {
            arguments.Add("net=nat");
            if (!string.IsNullOrWhiteSpace(settings.NetworkDns))
            {
                arguments.Add("dns=" + settings.NetworkDns.Trim());
            }

            foreach (XemuPortForward forward in settings.NatForwardPorts)
            {
                arguments.Add(
                    "hostfwd="
                    + forward.HostPort.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + ":"
                    + forward.GuestPort.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + ":"
                    + forward.Protocol);
            }
        }

        if (settings.CommunicatorSlot == 0)
        {
            arguments.Add("voice=1");
            arguments.Add(
                "voicemic=" + (settings.CommunicatorMicrophoneEnabled ? "1" : "0"));
            arguments.Add(
                "voicemicgain="
                + settings.CommunicatorMicrophoneGain.ToString(
                    "0.###",
                    System.Globalization.CultureInfo.InvariantCulture));
            arguments.Add(
                "voiceear=" + (settings.CommunicatorEarpieceEnabled ? "1" : "0"));
            arguments.Add(
                "voiceeargain="
                + settings.CommunicatorEarpieceGain.ToString(
                    "0.###",
                    System.Globalization.CultureInfo.InvariantCulture));
        }

        if (settings.MemoryUnitsSupported)
        {
            int slots = Math.Min(settings.MemoryCards.Length, XemuLaunchSettings.MemoryCardSlotCount);
            for (int index = 0; index < slots; index++)
            {
                string path = settings.MemoryCards[index];
                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                arguments.Add("--mu");
                arguments.Add(
                    (index / 2).ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + ":"
                    + (index % 2).ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + ":"
                    + path.Trim());
            }
        }

        if (settings.TrainersSupported)
        {
            int selected = 0;
            foreach (XemuTrainerSelection trainer in settings.TrainerSelections)
            {
                if (selected >= TrainerSelectionLimit)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(trainer.Path)
                    || trainer.Path.Contains('|')
                    || trainer.Path.Contains('\n')
                    || trainer.Path.Contains('\r')
                    || trainer.States.Length == 0
                    || !trainer.States.All(static c => c is '0' or '1'))
                {
                    continue;
                }

                arguments.Add("xcheat=" + trainer.Path + "|" + trainer.States);
                selected++;
            }
        }

        return arguments;
    }

    private static void AddCore2FlagOption(List<string> arguments, string name, string value)
    {
        if (string.Equals(value, "on", StringComparison.Ordinal))
        {
            arguments.Add(name + "=1");
        }
        else if (string.Equals(value, "off", StringComparison.Ordinal))
        {
            arguments.Add(name + "=0");
        }
    }

    private static string Core2FlagMode(string value)
    {
        return value switch
        {
            "on" => "on",
            "off" => "off",
            _ => "auto",
        };
    }

    /// <summary>
    /// Bridges the Chihiro network board's hub 0 to the linked cabinets over
    /// TCP. The host listens on port + each other cabinet's number; a client
    /// connects to the host on port + its own number. QEMU's socket netdev
    /// frames the Ethernet, and hubport puts each endpoint on the netboard's
    /// hub.
    /// </summary>
    private static void AddChihiroLinkArguments(
        List<string> arguments,
        XemuLaunchSettings settings)
    {
        if (!settings.ChihiroLinkEnabled)
        {
            return;
        }

        if (settings.ChihiroLinkCabinet == 1)
        {
            for (int cabinet = 2; cabinet <= settings.ChihiroLinkCabinets; cabinet++)
            {
                int port = settings.ChihiroLinkPort + cabinet;
                arguments.Add("-netdev");
                arguments.Add($"socket,id=chihiro-link{cabinet},listen=:{port}");
                arguments.Add("-netdev");
                arguments.Add($"hubport,id=chihiro-hub{cabinet},hubid=0,netdev=chihiro-link{cabinet}");
            }

            return;
        }

        int ownPort = settings.ChihiroLinkPort + settings.ChihiroLinkCabinet;
        arguments.Add("-netdev");
        arguments.Add(
            $"socket,id=chihiro-link,connect={settings.ChihiroLinkHost}:{ownPort}");
        arguments.Add("-netdev");
        arguments.Add("hubport,id=chihiro-hub,hubid=0,netdev=chihiro-link");
    }

    /// <summary>Asks the core to power off through its own shutdown path.</summary>
    public void RequestStop()
    {
        if (!_stopRequested)
        {
            _stopRequested = true;
            if (_control.Send("STOP").Ok)
            {
                return;
            }
        }

        RequestClose();
    }

    /// <inheritdoc />
    public bool TrySetSpeed(int multiplier)
    {
        if (multiplier is < 1 or > 8)
        {
            return false;
        }

        if (_control.Send(
                "SPEED " + multiplier.ToString(System.Globalization.CultureInfo.InvariantCulture)).Ok)
        {
            return true;
        }

        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        IntPtr window = TryFindWindow();
        if (window == IntPtr.Zero)
        {
            return false;
        }

        // The core registers this message and updates its vblank/virtual-clock
        // pace on its own window thread. A window message is the only channel
        // into a separate process that needs no extra shared section.
        uint message = Win32Window.RegisterWindowMessageW("XGrid.SetSpeed");
        return message != 0
               && Win32Window.PostMessageW(window, message, multiplier, IntPtr.Zero);
    }

    /// <inheritdoc />
    public bool TrySetPresentationFilter(string filter)
    {
        return _presentation.TrySetFilter(filter);
    }

    /// <inheritdoc />
    public string GetAudioBackendName()
    {
        return _audio.GetBackendName();
    }

    /// <inheritdoc />
    public bool TrySetAudioBackend(string backend)
    {
        return _audio.TrySetBackend(backend);
    }

    /// <inheritdoc />
    public bool TrySetAudioDevice(string device)
    {
        return _audio.TrySetDevice(device);
    }

    /// <inheritdoc />
    public bool TryReopenAudio()
    {
        return _audio.TryReopen();
    }

    /// <inheritdoc />
    public bool TrySetAudioVolume(double volume)
    {
        return _audio.TrySetVolume(volume);
    }

    /// <inheritdoc />
    public bool TrySetFpsOverlay(bool enabled)
    {
        return _presentation.TrySetFpsOverlay(enabled);
    }

    /// <inheritdoc />
    public bool TrySetDiagnosticOverlay(bool enabled)
    {
        return _presentation.TrySetDiagnosticOverlay(enabled);
    }

    /// <inheritdoc />
    public bool TrySetStatsOverlay(bool enabled)
    {
        return _presentation.TrySetStatsOverlay(enabled);
    }

    /// <inheritdoc />
    public bool TrySetInputOverlay(bool enabled)
    {
        return _presentation.TrySetInputOverlay(enabled);
    }

    /// <summary>Changes the core-drawn overlay style while the machine runs.</summary>
    public bool TrySetOverlayOptions(int position, int scale, int opacity, int detail, int intervalMs, int margin)
    {
        return _presentation.TrySetOverlayOptions(position, scale, opacity, detail, intervalMs, margin);
    }

    /// <inheritdoc />
    public bool TrySetFrameRateLimit(int fps)
    {
        return _presentation.TrySetFrameRateLimit(fps);
    }

    /// <inheritdoc />
    public bool TrySetFrameSkip(bool enabled)
    {
        return _presentation.TrySetFrameSkip(enabled);
    }

    /// <inheritdoc />
    public bool TrySetColorAdjust(int brightness, int contrast, int saturation, int gamma)
    {
        return _presentation.TrySetColorAdjust(brightness, contrast, saturation, gamma);
    }

    /// <inheritdoc />
    public bool TrySetGeometry(bool integerScale, int overscan)
    {
        return _presentation.TrySetGeometry(integerScale, overscan);
    }

    /// <inheritdoc />
    public bool TrySetAspectFit(string aspect, string fit)
    {
        return _presentation.TrySetAspectFit(aspect, fit);
    }

    /// <inheritdoc />
    public bool TrySetFullscreenExclusive(bool exclusive)
    {
        return Playback?.TrySetFullscreenExclusive(exclusive, out _) == true;
    }

    /// <inheritdoc />
    public bool TrySetCrop(int left, int right, int top, int bottom)
    {
        return _presentation.TrySetCrop(left, right, top, bottom);
    }

    /// <inheritdoc />
    public bool TrySetAnisotropy(int anisotropy)
    {
        return _presentation.TrySetAnisotropy(anisotropy);
    }

    /// <inheritdoc />
    public bool TrySetFxaa(bool enabled)
    {
        return _presentation.TrySetFxaa(enabled);
    }

    /// <inheritdoc />
    public bool TrySetDownsample(int factor)
    {
        return _presentation.TrySetDownsample(factor);
    }

    /// <inheritdoc />
    public bool TrySetShaderPreset(string? preset)
    {
        return _presentation.TrySetShaderPreset(preset);
    }

    /// <inheritdoc />
    public bool TrySetShaderPresetParams(string? parameters)
    {
        return _presentation.TrySetShaderPresetParams(parameters);
    }

    /// <inheritdoc />
    public bool TrySetPresentMode(string mode)
    {
        return _presentation.TrySetPresentMode(mode);
    }

    /// <inheritdoc />
    public bool TrySetHdr(
        bool enabled,
        string format,
        int paperWhiteNits,
        int peakWhiteNits,
        string toneMap)
    {
        return _presentation.TrySetHdr(enabled, format, paperWhiteNits, peakWhiteNits, toneMap);
    }

    /// <inheritdoc />
    public ICoreMemory? Memory { get; }

    /// <summary>Reads the events newer than a sequence from the core ring.</summary>
    /// <param name="after">Last sequence the shell consumed.</param>
    /// <param name="events">Receives the events in wire order.</param>
    /// <param name="problem">Describes a failed read.</param>
    /// <returns>True when the read succeeded.</returns>
    public bool TryReadEvents(uint after, out IReadOnlyList<CoreEvent> events,
                              out string problem)
    {
        return _control.TryGetEvents(after, out events, out problem);
    }

    /// <inheritdoc />
    public bool TrySubscribeStatistics(int intervalMs)
    {
        if (intervalMs < 0 || intervalMs > 60000)
        {
            return false;
        }

        try
        {
            ControlResponse response =
                _control.Send($"STATS_SUBSCRIBE {intervalMs}");
            return response.Ok;
        }
        catch (Exception exception) when (exception is ObjectDisposedException or InvalidOperationException)
        {
            Log.Debug(exception, "The statistics subscription could not be sent");
            return false;
        }
    }

    /// <inheritdoc />
    public bool TryRequestScreenshot()
    {
        try
        {
            ControlResponse response = _control.Send("SCREENSHOT");
            if (!response.Ok)
            {
                Log.Debug(
                    "The core refused the screenshot request: {Problem}",
                    response.Problem);
                return false;
            }

            return true;
        }
        catch (Exception exception) when (exception is ObjectDisposedException or InvalidOperationException)
        {
            Log.Debug(exception, "The screenshot request could not be sent");
            return false;
        }
    }

    /// <summary>Gets a value indicating whether the core process is alive.</summary>
    public bool IsRunning
    {
        get
        {
            Process? process = _process;
            if (process is null)
            {
                return false;
            }

            try
            {
                return !process.HasExited;
            }
            catch (InvalidOperationException exception)
            {
                Log.Debug(exception, "The core process ended while its running state was read");
                return false;
            }
        }
    }

    /// <summary>Gets the core process id, or 0 when it was never started or has exited.</summary>
    public int ProcessId
    {
        get
        {
            Process? process = _process;
            if (process is null)
            {
                return 0;
            }

            try
            {
                return process.Id;
            }
            catch (InvalidOperationException exception)
            {
                // Process.Id throws after the child has exited and the handle
                // has been released. A close request can race that exit.
                Log.Debug(exception, "The core process id is not available");
                return 0;
            }
        }
    }

    /// <summary>
    /// Gets the core's save-state controls. The requests travel over the local
    /// control channel and run on the core's own main loop.
    /// </summary>
    public ISaveStateService? SaveStates { get; }

    /// <summary>
    /// Gets the core's pause/step controls. The requests travel over the local
    /// control channel and run on the core's own main loop.
    /// </summary>
    public ICorePlayback? Playback { get; }

    /// <summary>
    /// Gets the core's disc-change controls. The requests travel over the local
    /// control channel and run on the core's own main loop.
    /// </summary>
    public ICoreDiscs? Discs { get; }

    /// <summary>
    /// Gets the core's media probe and browse controls. The core reads the
    /// image with its private reader; the shell never mounts the container.
    /// </summary>
    public ICoreMedia Media => _media;

    /// <summary>
    /// Gets the core's memory-unit controls. The requests travel over the local
    /// control channel and run on the core's own main loop.
    /// </summary>
    public ICoreMemoryCards? MemoryCards { get; }

    /// <summary>
    /// Gets the core's recording controls. The core captures its own picture;
    /// only paths and options travel over the control channel.
    /// </summary>
    public ICoreRecorder? Recorder { get; }

    /// <summary>
    /// Gets the core's input recording controls. The core reads the pad stream
    /// and replays it at the original virtual times over the control channel.
    /// </summary>
    public ICoreInputRecording? InputRecording { get; }

    /// <inheritdoc />
    public ICoreFrameHash? FrameHash { get; }

    /// <inheritdoc />
    public ICoreCheats? Cheats { get; }

    /// <inheritdoc />
    public bool TryGetCoreStatistics(out CoreStatistics stats)
    {
        if (TryGetExtendedCoreStatistics(out ExtendedCoreStatistics extended))
        {
            stats = extended.ToCoreStatistics();
            return true;
        }

        stats = default;
        return false;
    }

    /// <inheritdoc />
    public bool TryGetExtendedCoreStatistics(out ExtendedCoreStatistics stats)
    {
        stats = default;
        if (!_control.TryGetBytes("STATS", out byte[] payload, out _))
        {
            return false;
        }

        return ExtendedCoreStatistics.TryParse(payload, out stats);
    }

    /// <summary>Gets the process exit code once it has exited, or -1 before then.</summary>
    public int ExitCode
    {
        get
        {
            if (_exitCode is { } code)
            {
                return code;
            }

            // The event can lag a direct wait; read the handle when it is final.
            Process? process = _process;
            if (process is null)
            {
                return -1;
            }

            try
            {
                return process.HasExited ? process.ExitCode : -1;
            }
            catch (InvalidOperationException exception)
            {
                Log.Debug(exception, "The core exit code is not available yet");
                return -1;
            }
        }
    }

    /// <summary>Gets how long the core has been running.</summary>
    public TimeSpan Uptime
    {
        get
        {
            if (_startedAt == 0)
            {
                return TimeSpan.Zero;
            }

            long end = _stoppedAt != 0 ? _stoppedAt : Stopwatch.GetTimestamp();
            return Stopwatch.GetElapsedTime(_startedAt, end);
        }
    }

    /// <summary>
    /// Reads the core's diagnostics snapshot. The DIAGNOSTICS command is
    /// available on current core builds; an older build returns false.
    /// </summary>
    /// <param name="diagnostics">Receives the snapshot when the call succeeds.</param>
    /// <returns>True when the core answered with a valid snapshot.</returns>
    public bool TryGetDiagnostics(out CoreDiagnostics diagnostics)
    {
        diagnostics = null!;
        if (!_control.TryGetString("DIAGNOSTICS", out string json, out _))
        {
            return false;
        }

        try
        {
            diagnostics = CoreDiagnostics.Parse(json);
            return true;
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException
                                              or ArgumentException)
        {
            Log.Debug(exception, "The core sent an invalid diagnostics payload");
            return false;
        }
    }

    /// <summary>
    /// Writes the configuration and starts the core. The core opens its own
    /// top-level game window; <see cref="TryFindWindow"/> locates it for focus
    /// and close requests.
    /// </summary>
    /// <exception cref="XemuConfigurationException">The settings are unusable or the process could not start.</exception>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_process is not null)
        {
            throw new InvalidOperationException("The core process was already started.");
        }

        if (_settings.IsXBased)
        {
            _settings.EnsureValid();
            WriteTexturePackSelections(_settings);
        }
        else
        {
            _ = WriteConfiguration(_settings);
        }

        try
        {
            File.Delete(_controlPath);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException
                                              or ArgumentException)
        {
            Log.Debug(exception, "Could not remove the previous control port file");
        }

        string arguments;
        if (_settings.IsXBased)
        {
            var parts = new List<string>();
            foreach (string argument in BuildCore2Arguments(_settings))
            {
                parts.Add(Quote(argument));
            }

            arguments = string.Join(' ', parts);
        }
        else
        {
            arguments = "-config_path " + Quote(ConfigPath);
            foreach (string argument in BuildExtraArguments(_settings))
            {
                arguments += " " + Quote(argument);
            }
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = _settings.CorePath,
            Arguments = arguments,
            WorkingDirectory = _settings.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        ResetLogFile();

        if (!string.IsNullOrWhiteSpace(_settings.DisplaySinkName))
        {
            startInfo.Environment["XGRID_DISPLAY_SHM"] = _settings.DisplaySinkName;
        }

        if (!string.IsNullOrWhiteSpace(_settings.InputSinkName))
        {
            startInfo.Environment["XGRID_INPUT_SHM"] = _settings.InputSinkName;
        }

        if (!string.IsNullOrWhiteSpace(_settings.ModsDirectory))
        {
            startInfo.Environment["XGRID_MODS_DIR"] = _settings.ModsDirectory;
        }

        startInfo.Environment["XGRID_CONTROL_FILE"] = _controlPath;
        startInfo.Environment["XGRID_CONTROL_TOKEN"] = _controlToken;
        if (_settings.IsXBased
            && (string.Equals(_settings.AudioBackend, AudioBackends.None, StringComparison.Ordinal)
                || string.Equals(_settings.AudioBackend, AudioBackends.Wav, StringComparison.Ordinal)))
        {
            startInfo.Environment["SDL_AUDIODRIVER"] = "dummy";
        }

        // The core writes its own crash report (a minidump on Windows, a
        // backtrace on POSIX); the shell only names the folder.
        startInfo.Environment["XGRID_CRASH_DIR"] =
            Path.Combine(_settings.WorkingDirectory, "dumps");

        // The core owns filtering and the overlay. The separate-process path
        // passes the initial selection through the environment; live changes
        // travel over the control channel.
        startInfo.Environment["XGRID_PRESENT_FILTER"] = _settings.PresentationFilter;
        startInfo.Environment["XGRID_FPS_OVERLAY"] = _settings.FpsOverlay ? "1" : "0";
        startInfo.Environment["XGRID_DIAGNOSTIC_OVERLAY"] =
            _settings.DiagnosticOverlay ? "1" : "0";
        startInfo.Environment["XGRID_STATS_OVERLAY"] =
            _settings.StatsOverlay ? "1" : "0";
        startInfo.Environment["XGRID_INPUT_OVERLAY"] =
            _settings.InputOverlay ? "1" : "0";
        startInfo.Environment["XGRID_OVERLAY_POSITION"] =
            _settings.OverlayPosition.ToString(System.Globalization.CultureInfo.InvariantCulture);
        startInfo.Environment["XGRID_OVERLAY_SCALE"] =
            _settings.OverlayScale.ToString(System.Globalization.CultureInfo.InvariantCulture);
        startInfo.Environment["XGRID_OVERLAY_OPACITY"] =
            _settings.OverlayOpacity.ToString(System.Globalization.CultureInfo.InvariantCulture);
        startInfo.Environment["XGRID_OVERLAY_DETAIL"] =
            _settings.OverlayDetail.ToString(System.Globalization.CultureInfo.InvariantCulture);
        startInfo.Environment["XGRID_OVERLAY_INTERVAL"] =
            _settings.OverlayUpdateMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        startInfo.Environment["XGRID_OVERLAY_MARGIN"] =
            _settings.OverlayMargin.ToString(System.Globalization.CultureInfo.InvariantCulture);
        startInfo.Environment["XGRID_FPS_LIMIT"] =
            _settings.FrameRateLimit.ToString(System.Globalization.CultureInfo.InvariantCulture);
        startInfo.Environment["XGRID_FRAME_SKIP"] = _settings.FrameSkip ? "1" : "0";
        ApplyOptionalEnvironment(startInfo, _settings);

        try
        {
            _process = Process.Start(startInfo)
                       ?? throw new XemuConfigurationException("The core process did not start.");
            _startedAt = Stopwatch.GetTimestamp();
            _stoppedAt = 0;
            _exitCode = null;
            _stopRequested = false;
            Process started = _process;
            _outputClosed.Reset();
            _errorClosed.Reset();
            started.OutputDataReceived += (_, args) =>
            {
                if (args.Data is null)
                {
                    _outputClosed.Set();
                }
                else
                {
                    AppendLogLine(args.Data);
                }
            };
            started.ErrorDataReceived += (_, args) =>
            {
                if (args.Data is null)
                {
                    _errorClosed.Set();
                }
                else
                {
                    AppendLogLine(args.Data);
                }
            };
            started.BeginOutputReadLine();
            started.BeginErrorReadLine();
            if (OperatingSystem.IsWindows())
            {
                // Tie the core to this process: a shell crash must not leave an
                // orphaned game window behind.
                _lifetimeJob = CoreProcessJob.TryAssign(started);
            }

            if (OperatingSystem.IsWindows() && _settings.HighPriorityCore)
            {
                try
                {
                    started.PriorityClass = ProcessPriorityClass.High;
                    Log.Information("The core runs at high process priority.");
                }
                catch (Exception exception) when (exception is System.ComponentModel.Win32Exception
                                                      or InvalidOperationException
                                                      or NotSupportedException)
                {
                    Log.Warning(exception, "The core process priority could not be raised");
                }
            }

            // Record the code from the exit event: a Process handle can be
            // released between a wait and a later read, and the shell reports
            // the code in its log.
            started.EnableRaisingEvents = true;
            started.Exited += (_, _) => RecordExit(started);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Error(exception, "The core could not be started");
            throw new XemuConfigurationException("The core could not be started: " + exception.Message, exception);
        }
    }

    /// <summary>
    /// Returns the core's window if it exists yet, without blocking. The window
    /// is created on the core's own thread a second or two after start, so a
    /// shell polls this instead of waiting on its UI thread.
    /// </summary>
    /// <returns>The window handle, or <see cref="IntPtr.Zero"/>.</returns>
    public IntPtr TryFindWindow()
    {
        if (!XemuHostWindow.IsSupported)
        {
            return IntPtr.Zero;
        }

        if (_window != IntPtr.Zero && OperatingSystem.IsWindows()
            && !Win32Window.IsWindow(_window))
        {
            // The core recreated its window during start-up; look again.
            _window = IntPtr.Zero;
        }
        if (_window != IntPtr.Zero && OperatingSystem.IsLinux()
            && !X11Window.TryGetSize(_window, out _, out _))
        {
            _window = IntPtr.Zero;
        }

        if (_window == IntPtr.Zero && IsRunning)
        {
            // The primary core titles its console window Console and Core2
            // titles its window Console2; fall back to the largest visible
            // window for an older core.
            string title = XemuWindowLocator.TitleFor(_settings.IsXBased);
            _window = XemuWindowLocator.FindTitled(ProcessId, title);
            if (_window == IntPtr.Zero)
            {
                _window = XemuWindowLocator.Find(ProcessId, title);
            }
        }

        return _window;
    }

    /// <summary>
    /// Asks the core to power off by closing its window, without waiting. The
    /// caller observes the exit through <see cref="IsRunning"/> or the shell's
    /// liveness poll.
    /// </summary>
    public void RequestClose()
    {
        if (!IsRunning)
        {
            return;
        }

        if (OperatingSystem.IsWindows() && XemuHostWindow.IsSupported)
        {
            // A headless launch hides its window, so the cached handle may be
            // missing. Find it now: a close request is the core's power-off
            // path, and skipping it lets the session kill the process instead.
            IntPtr window = _window;
            if (window == IntPtr.Zero || !Win32Window.IsWindow(window))
            {
                window = TryFindWindow();
                if (window == IntPtr.Zero)
                {
                    window = XemuWindowLocator.FindAnyWindow(
                        ProcessId, XemuWindowLocator.TitleFor(_settings.IsXBased));
                }

                _window = window;
            }

            if (window != IntPtr.Zero)
            {
                _ = Win32Window.PostMessageW(window, Win32Window.WmClose, IntPtr.Zero, IntPtr.Zero);
            }

            return;
        }

        // The core owns its window off Windows, so there is no host window
        // handle to close. QEMU handles SIGTERM as a shutdown request, which is
        // the core's own power-off path and flushes storage.
        Process? process = _process;
        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                _ = KillUnix(process.Id, SigTerm);
            }
        }
        catch (InvalidOperationException exception)
        {
            Log.Debug(exception, "The core exited before the stop signal was sent");
        }
    }

    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int KillUnix(int processId, int signal);

    /// <summary>Terminates the core process immediately (after a failed graceful stop).</summary>
    public void Kill()
    {
        Process? process = _process;
        if (process is null || process.HasExited)
        {
            return;
        }

        try
        {
            process.Kill(entireProcessTree: true);
            _ = process.WaitForExit(TimeSpan.FromSeconds(5));
            DrainOutput(process);
        }
        catch (InvalidOperationException exception)
        {
            Log.Debug(exception, "The core was already gone when it was killed");
        }
        finally
        {
            RecordExit(process);
        }
    }

    /// <summary>
    /// Shuts the core down. A window close is the core's own power-off path
    /// (it flushes storage and saves its settings), so the process is asked to
    /// close first and only killed when it does not exit in time.
    /// </summary>
    /// <param name="grace">How long to wait for a graceful exit.</param>
    /// <returns>True when the process exited within the grace period.</returns>
    public bool Stop(TimeSpan grace)
    {
        Process? process = _process;
        if (process is null)
        {
            return true;
        }

        if (process.HasExited)
        {
            RecordExit(process);
            DrainOutput(process);
            return true;
        }

        RequestStop();

        try
        {
            if (process.WaitForExit(grace))
            {
                RecordExit(process);
                DrainOutput(process);
                _stoppedAt = Stopwatch.GetTimestamp();
                return true;
            }

            process.Kill(entireProcessTree: true);
            bool killed = process.WaitForExit(TimeSpan.FromSeconds(5));
            RecordExit(process);
            DrainOutput(process);
            _stoppedAt = Stopwatch.GetTimestamp();
            return killed;
        }
        catch (InvalidOperationException exception)
        {
            Log.Debug(exception, "The core exited between the stop checks");
            RecordExit(process);
            _stoppedAt = Stopwatch.GetTimestamp();
            return true;
        }
    }

    private void RecordExit(Process process)
    {
        _stoppedAt = _stoppedAt == 0 ? Stopwatch.GetTimestamp() : _stoppedAt;
        if (_exitCode is not null)
        {
            return;
        }

        try
        {
            _exitCode = process.ExitCode;
        }
        catch (InvalidOperationException exception)
        {
            Log.Debug(exception, "The core exit code could not be recorded yet");
        }
    }

    /// <summary>
    /// Waits for the redirected output readers to finish. Call after the
    /// process has exited and before reading the log tail, so the crash
    /// handler's last lines reach the file.
    /// </summary>
    public void WaitForOutput()
    {
        Process? process = _process;
        if (process is not null)
        {
            DrainOutput(process);
        }
    }

    private void DrainOutput(Process process)
    {
        try
        {
            // Wait for the process, then give the asynchronous output readers a
            // bounded chance to raise their final EOF callbacks so the last
            // crash lines reach the log before ReadLogTail. A stuck descendant
            // holding the pipes must not hang stop or dispose forever.
            if (!process.HasExited && !process.WaitForExit(TimeSpan.FromSeconds(5)))
            {
                Log.Debug("The core process did not exit while draining output");
                return;
            }

            long deadline = Environment.TickCount64 + 5000;
            WaitForClosed(_outputClosed, deadline, "stdout");
            WaitForClosed(_errorClosed, deadline, "stderr");
        }
        catch (InvalidOperationException exception)
        {
            Log.Debug(exception, "The core process was already released");
        }
    }

    private static void WaitForClosed(ManualResetEventSlim signal, long deadline, string stream)
    {
        int remaining = (int)Math.Clamp(deadline - Environment.TickCount64, 0, 5000);
        if (!signal.Wait(remaining))
        {
            Log.Debug("The core {Stream} reader did not finish draining in time", stream);
        }
    }

    private void ResetLogFile()
    {
        try
        {
            Directory.CreateDirectory(_settings.WorkingDirectory);
            File.WriteAllText(LogPath, string.Empty);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or ArgumentException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not reset the core log file");
        }
    }

    private void AppendLogLine(string? line)
    {
        if (string.IsNullOrEmpty(line))
        {
            return;
        }

        lock (_logGate)
        {
            try
            {
                File.AppendAllText(LogPath, line + Environment.NewLine);
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or ArgumentException
                                                  or NotSupportedException)
            {
                Log.Debug(exception, "Could not append to the core log file");
            }
        }
    }

    /// <summary>Reads the tail of the core log for diagnostics.</summary>
    /// <param name="maxChars">Maximum characters to return.</param>
    /// <returns>The log tail, or an empty string when no log exists yet.</returns>
    public string ReadLogTail(int maxChars)
    {
        try
        {
            if (!File.Exists(LogPath))
            {
                return string.Empty;
            }

            using var stream = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            long start = Math.Max(0, stream.Length - maxChars);
            _ = stream.Seek(start, SeekOrigin.Begin);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (IOException exception)
        {
            Log.Debug(exception, "Could not read the core output stream");
            return string.Empty;
        }
        catch (UnauthorizedAccessException exception)
        {
            Log.Debug(exception, "The core output stream is not accessible");
            return string.Empty;
        }
    }

    /// <summary>Stops the core (if running) and releases the process handle.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _ = Stop(TimeSpan.FromSeconds(5));
        Process? process = _process;
        if (process is not null)
        {
            try
            {
                process.CancelOutputRead();
                process.CancelErrorRead();
            }
            catch (InvalidOperationException exception)
            {
                Log.Debug(exception, "The core output readers were already closed");
            }
        }

        _lifetimeJob?.Dispose();
        _lifetimeJob = null;
        _control.Dispose();
        process?.Dispose();
        _process = null;
        _outputClosed.Dispose();
        _errorClosed.Dispose();
    }

    private static string Quote(string value)
    {
        return "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }
}
