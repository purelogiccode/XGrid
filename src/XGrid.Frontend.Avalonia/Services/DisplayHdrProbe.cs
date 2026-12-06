using System;
using System.Runtime.InteropServices;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>Windows advanced-colour state for the primary display.</summary>
public enum DisplayHdrState
{
    /// <summary>The platform or display path did not report a state.</summary>
    Unknown = 0,

    /// <summary>The display does not advertise HDR support.</summary>
    Unsupported = 1,

    /// <summary>The display supports HDR, but Windows HDR is off.</summary>
    Disabled = 2,

    /// <summary>Windows HDR is enabled for the display.</summary>
    Enabled = 3,
}

/// <summary>
/// Advanced-colour state and the Windows SDR white level for the primary
/// display. The SDR white level is the paper-white reference Windows uses in
/// HDR mode, so it is the natural default for the core's paper-white setting.
/// </summary>
/// <param name="State">Advanced-colour state.</param>
/// <param name="SdrWhiteLevelNits">SDR white level in nits, or null when unavailable.</param>
internal sealed record DisplayHdrInfo(DisplayHdrState State, int? SdrWhiteLevelNits);

/// <summary>
/// Probes the Windows advanced-colour state for the primary display. Other
/// platforms return <see cref="DisplayHdrState.Unknown"/>; the core still
/// performs its own surface probe and falls back to SDR.
/// </summary>
public static class DisplayHdrProbe
{
    private const int ErrorSuccess = 0;
    private const int ErrorInsufficientBuffer = 122;
    private const uint MonitorDefaultToPrimary = 1;
    private const uint QdcOnlyActivePaths = 2;
    private const int DeviceInfoGetSourceName = 1;
    private const int DeviceInfoGetAdvancedColorInfo = 9;
    private const int DeviceInfoGetSdrWhiteLevel = 11;
    private const uint PathActive = 1;
    private const uint AdvancedColorSupported = 1;
    private const uint AdvancedColorEnabled = 2;

    /// <summary>Returns the current state, or Unknown when it cannot be read.</summary>
    public static DisplayHdrState Probe()
    {
        return ProbeInfo().State;
    }

    /// <summary>Returns the state and SDR white level, or Unknown when they cannot be read.</summary>
    internal static DisplayHdrInfo ProbeInfo()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new DisplayHdrInfo(DisplayHdrState.Unknown, null);
        }

        try
        {
            return ProbeWindows();
        }
        catch (DllNotFoundException)
        {
            return new DisplayHdrInfo(DisplayHdrState.Unknown, null);
        }
        catch (EntryPointNotFoundException)
        {
            return new DisplayHdrInfo(DisplayHdrState.Unknown, null);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Debug(exception, "The display HDR probe failed");
            return new DisplayHdrInfo(DisplayHdrState.Unknown, null);
        }
    }

    /// <summary>Converts the Windows fixed-point SDR white level to nits.</summary>
    /// <param name="value">SDR white level from <c>DISPLAYCONFIG_SDR_WHITE_LEVEL</c>.</param>
    /// <returns>Rounded nits, or null for a zero/missing value.</returns>
    internal static int? SdrWhiteLevelToNits(uint value)
    {
        if (value == 0)
        {
            return null;
        }

        // The Windows field is thousandths of the 80-nit reference white.
        return (int)Math.Round(value / 1000.0 * 80.0, MidpointRounding.AwayFromZero);
    }

    private static DisplayHdrInfo ProbeWindows()
    {
        IntPtr monitor = MonitorFromPoint(default, MonitorDefaultToPrimary);
        var monitorInfo = new MonitorInfoEx
        {
            Size = (uint)Marshal.SizeOf<MonitorInfoEx>(),
            Device = string.Empty,
        };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
        {
            return new DisplayHdrInfo(DisplayHdrState.Unknown, null);
        }

        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (GetDisplayConfigBufferSizes(
                    QdcOnlyActivePaths,
                    out uint pathCount,
                    out uint modeCount) != ErrorSuccess)
            {
                return new DisplayHdrInfo(DisplayHdrState.Unknown, null);
            }

            var paths = new DisplayConfigPathInfo[pathCount];
            var modes = new DisplayConfigModeInfo[modeCount];
            int result = QueryDisplayConfig(
                QdcOnlyActivePaths,
                ref pathCount,
                paths,
                ref modeCount,
                modes,
                IntPtr.Zero);
            if (result == ErrorInsufficientBuffer)
            {
                continue;
            }
            if (result != ErrorSuccess)
            {
                return new DisplayHdrInfo(DisplayHdrState.Unknown, null);
            }

            foreach (DisplayConfigPathInfo path in paths)
            {
                if ((path.Flags & PathActive) == 0)
                {
                    continue;
                }

                var source = new DisplayConfigSourceDeviceName
                {
                    ViewGdiDeviceName = string.Empty,
                    Header = new DisplayConfigDeviceInfoHeader
                    {
                        Type = DeviceInfoGetSourceName,
                        Size = (uint)Marshal.SizeOf<DisplayConfigSourceDeviceName>(),
                        AdapterId = path.SourceInfo.AdapterId,
                        Id = path.SourceInfo.Id,
                    },
                };
                if (DisplayConfigGetDeviceInfo(ref source) != ErrorSuccess
                    || !string.Equals(
                        source.ViewGdiDeviceName,
                        monitorInfo.Device,
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var color = new DisplayConfigGetAdvancedColorInfo
                {
                    Header = new DisplayConfigDeviceInfoHeader
                    {
                        Type = DeviceInfoGetAdvancedColorInfo,
                        Size = (uint)Marshal.SizeOf<DisplayConfigGetAdvancedColorInfo>(),
                        AdapterId = path.TargetInfo.AdapterId,
                        Id = path.TargetInfo.Id,
                    },
                };
                if (DisplayConfigGetDeviceInfo(ref color) != ErrorSuccess)
                {
                    return new DisplayHdrInfo(DisplayHdrState.Unknown, null);
                }

                DisplayHdrState state;
                if ((color.Value & AdvancedColorSupported) == 0)
                {
                    state = DisplayHdrState.Unsupported;
                }
                else
                {
                    state = (color.Value & AdvancedColorEnabled) != 0
                        ? DisplayHdrState.Enabled
                        : DisplayHdrState.Disabled;
                }

                int? sdrWhite = ProbeSdrWhiteLevel(
                    path.TargetInfo.AdapterId,
                    path.TargetInfo.Id);
                return new DisplayHdrInfo(state, sdrWhite);
            }

            return new DisplayHdrInfo(DisplayHdrState.Unknown, null);
        }

        return new DisplayHdrInfo(DisplayHdrState.Unknown, null);
    }

    private static int? ProbeSdrWhiteLevel(Luid adapterId, uint id)
    {
        var request = new DisplayConfigSdrWhiteLevel
        {
            Header = new DisplayConfigDeviceInfoHeader
            {
                Type = DeviceInfoGetSdrWhiteLevel,
                Size = (uint)Marshal.SizeOf<DisplayConfigSdrWhiteLevel>(),
                AdapterId = adapterId,
                Id = id,
            },
        };
        return DisplayConfigGetDeviceInfo(ref request) == ErrorSuccess
            ? SdrWhiteLevelToNits(request.SDRWhiteLevel)
            : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathSourceInfo
    {
        public Luid AdapterId;
        public uint Id;
        public uint ModeInfoIdx;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigRational
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathTargetInfo
    {
        public Luid AdapterId;
        public uint Id;
        public uint ModeInfoIdx;
        public int OutputTechnology;
        public int Rotation;
        public int Scaling;
        public DisplayConfigRational RefreshRate;
        public int ScanLineOrdering;
        public int TargetAvailable;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathInfo
    {
        public DisplayConfigPathSourceInfo SourceInfo;
        public DisplayConfigPathTargetInfo TargetInfo;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct DisplayConfigModeInfo
    {
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigDeviceInfoHeader
    {
        public int Type;
        public uint Size;
        public Luid AdapterId;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayConfigSourceDeviceName
    {
        public DisplayConfigDeviceInfoHeader Header;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string ViewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigGetAdvancedColorInfo
    {
        public DisplayConfigDeviceInfoHeader Header;
        public uint Value;
        public uint ColorEncoding;
        public uint BitsPerColorChannel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigSdrWhiteLevel
    {
        public DisplayConfigDeviceInfoHeader Header;
        public uint SDRWhiteLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public uint Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Device;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(
        uint flags,
        out uint pathCount,
        out uint modeCount);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint pathCount,
        [Out] DisplayConfigPathInfo[] paths,
        ref uint modeCount,
        [Out] DisplayConfigModeInfo[] modes,
        IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(
        ref DisplayConfigSourceDeviceName request);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(
        ref DisplayConfigGetAdvancedColorInfo request);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(
        ref DisplayConfigSdrWhiteLevel request);
}
