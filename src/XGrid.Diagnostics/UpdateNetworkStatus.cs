using System;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace XGrid.Diagnostics;

/// <summary>Reports whether an automatic update check should run on this host.</summary>
public static class UpdateNetworkStatus
{
    private const int ErrorSuccess = 0;
    private const uint RegDword = 0x00000010;
    private const uint ReadRegDword = 0x00000010;

    /// <summary>Gets whether the host has an active network connection.</summary>
    /// <returns><see langword="true"/> when at least one interface is available.</returns>
    public static bool IsOnline()
    {
        try
        {
            return NetworkInterface.GetIsNetworkAvailable();
        }
        catch (NetworkInformationException)
        {
            return false;
        }
    }

    /// <summary>
    /// Gets whether the active Windows connection is marked as metered. Other
    /// platforms report false because they do not expose a portable cost API.
    /// </summary>
    /// <returns><see langword="true"/> for a metered connection.</returns>
    public static bool IsMetered()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            foreach (NetworkInterface networkInterface in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (networkInterface.OperationalStatus != OperationalStatus.Up
                    || networkInterface.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                string? valueName = networkInterface.NetworkInterfaceType switch
                {
                    NetworkInterfaceType.Wireless80211 => "WiFi",
                    NetworkInterfaceType.Ethernet
                        or NetworkInterfaceType.GigabitEthernet
                        or NetworkInterfaceType.FastEthernetT
                        or NetworkInterfaceType.FastEthernetFx => "Ethernet",
                    NetworkInterfaceType.Wman => "3G",
                    NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2 => "4G",
                    _ => null,
                };
                if (valueName is null)
                {
                    continue;
                }

                uint? cost = ReadMediaCost(valueName);
                if (cost == 2)
                {
                    return true;
                }
            }
        }
        catch (NetworkInformationException)
        {
            return false;
        }

        return false;
    }

    [SupportedOSPlatform("windows")]
    private static uint? ReadMediaCost(string valueName)
    {
        uint type;
        uint data;
        uint size = sizeof(uint);
        int result = RegGetValueW(
            new IntPtr(unchecked((int)0x80000002)),
            @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\NetworkList\DefaultMediaCost",
            valueName,
            RegDword,
            out type,
            out data,
            ref size);
        return result == ErrorSuccess && size == sizeof(uint) && type == ReadRegDword
            ? data
            : null;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegGetValueW(
        IntPtr hkey,
        string subKey,
        string valueName,
        uint flags,
        out uint type,
        out uint data,
        ref uint dataSize);
}
