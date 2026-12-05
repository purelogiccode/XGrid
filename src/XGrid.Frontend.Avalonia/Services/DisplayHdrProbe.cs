using System;
using System.Runtime.InteropServices;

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
    private const uint PathActive = 1;
    private const uint AdvancedColorSupported = 1;
    private const uint AdvancedColorEnabled = 2;

    /// <summary>Returns the current state, or Unknown when it cannot be read.</summary>
    public static DisplayHdrState Probe()
    {
        if (!OperatingSystem.IsWindows())
        {
            return DisplayHdrState.Unknown;
        }

        try
        {
            return ProbeWindows();
        }
        catch (DllNotFoundException)
        {
            return DisplayHdrState.Unknown;
        }
        catch (EntryPointNotFoundException)
        {
            return DisplayHdrState.Unknown;
        }
    }

    private static DisplayHdrState ProbeWindows()
    {
        IntPtr monitor = MonitorFromPoint(default, MonitorDefaultToPrimary);
        var monitorInfo = new MonitorInfoEx
        {
            Size = (uint)Marshal.SizeOf<MonitorInfoEx>(),
            Device = string.Empty,
        };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
        {
            return DisplayHdrState.Unknown;
        }

        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (GetDisplayConfigBufferSizes(
                    QdcOnlyActivePaths,
                    out uint pathCount,
                    out uint modeCount) != ErrorSuccess)
            {
                return DisplayHdrState.Unknown;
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
                return DisplayHdrState.Unknown;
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
                    return DisplayHdrState.Unknown;
                }

                if ((color.Value & AdvancedColorSupported) == 0)
                {
                    return DisplayHdrState.Unsupported;
                }
                return (color.Value & AdvancedColorEnabled) != 0
                    ? DisplayHdrState.Enabled
                    : DisplayHdrState.Disabled;
            }

            return DisplayHdrState.Unknown;
        }

        return DisplayHdrState.Unknown;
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
}
