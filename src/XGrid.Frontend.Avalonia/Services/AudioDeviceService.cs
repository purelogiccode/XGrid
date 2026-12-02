using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>One host playback device the shell can offer.</summary>
/// <param name="Id">Stable id (a DirectSound GUID string on Windows).</param>
/// <param name="Name">Friendly name shown in the settings page.</param>
public sealed record AudioDeviceInfo(string Id, string Name);

/// <summary>
/// Enumerates the host's playback devices for the settings page. DirectSound is
/// the only backend this shell can enumerate natively; the other QEMU backends
/// take a free-form device name from the user.
/// </summary>
public static class AudioDeviceService
{
    private delegate bool EnumerateCallback(
        IntPtr guid,
        IntPtr description,
        IntPtr module,
        IntPtr context);

    [DllImport("dsound.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.StdCall)]
    private static extern int DirectSoundEnumerateW(EnumerateCallback callback, IntPtr context);

    /// <summary>Returns the DirectSound playback devices, or an empty list.</summary>
    public static IReadOnlyList<AudioDeviceInfo> Enumerate()
    {
        if (!OperatingSystem.IsWindows())
        {
            return Array.Empty<AudioDeviceInfo>();
        }

        var devices = new List<AudioDeviceInfo>();
        try
        {
            EnumerateCallback callback = (guid, description, _, _) =>
            {
                if (guid == IntPtr.Zero)
                {
                    return true;
                }

                Guid id = Marshal.PtrToStructure<Guid>(guid);
                if (id == Guid.Empty)
                {
                    // The primary/default entry is represented by the
                    // "System default" choice in the UI.
                    return true;
                }

                string name = description == IntPtr.Zero
                    ? string.Empty
                    : Marshal.PtrToStringUni(description) ?? string.Empty;
                if (name.Length == 0)
                {
                    name = id.ToString("B");
                }

                devices.Add(new AudioDeviceInfo(id.ToString("B"), name));
                return true;
            };

            _ = DirectSoundEnumerateW(callback, IntPtr.Zero);
        }
        catch (Exception exception) when (exception is DllNotFoundException
                                              or EntryPointNotFoundException
                                              or BadImageFormatException)
        {
            Log.Debug(exception, "DirectSound devices could not be enumerated");
        }

        devices.Sort(static (left, right) =>
            string.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase));
        return devices;
    }

    /// <summary>
    /// Returns the active WASAPI render endpoints, or an empty list. The id is
    /// the endpoint string the core passes to <c>GetDevice</c>.
    /// </summary>
    public static IReadOnlyList<AudioDeviceInfo> EnumerateWasapi()
    {
        if (!OperatingSystem.IsWindows())
        {
            return Array.Empty<AudioDeviceInfo>();
        }

        var devices = new List<AudioDeviceInfo>();
        IMMDeviceCollection? collection = null;
        IMMDeviceEnumerator? enumerator = null;
        try
        {
            // The COM coclass is declared separately from the interface; the
            // runtime supplies the enumerator implementation on activation.
            // ReSharper disable once SuspiciousTypeConversion.Global
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            if (enumerator.EnumAudioEndpoints(ERender, DeviceStateActive, out collection) != 0
                || collection is null
                || collection.GetCount(out uint count) != 0)
            {
                return devices;
            }

            for (uint index = 0; index < count; index++)
            {
                IMMDevice? device = null;
                try
                {
                    if (collection.Item(index, out device) != 0 || device is null)
                    {
                        continue;
                    }

                    if (device.GetId(out string endpointId) != 0
                        || string.IsNullOrWhiteSpace(endpointId))
                    {
                        continue;
                    }

                    string name = ReadFriendlyName(device);
                    devices.Add(new AudioDeviceInfo(
                        endpointId,
                        name.Length == 0 ? endpointId : name));
                }
                finally
                {
                    if (device is not null)
                    {
                        _ = Marshal.ReleaseComObject(device);
                    }
                }
            }
        }
        catch (Exception exception) when (exception is COMException
                                              or InvalidCastException
                                              or DllNotFoundException
                                              or EntryPointNotFoundException)
        {
            Log.Debug(exception, "WASAPI endpoints could not be enumerated");
        }
        finally
        {
            if (collection is not null)
            {
                _ = Marshal.ReleaseComObject(collection);
            }

            if (enumerator is not null)
            {
                _ = Marshal.ReleaseComObject(enumerator);
            }
        }

        devices.Sort(static (left, right) =>
            string.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase));
        return devices;
    }

    [SupportedOSPlatform("windows")]
    private static string ReadFriendlyName(IMMDevice device)
    {
        IPropertyStore? store = null;
        try
        {
            if (device.OpenPropertyStore(StgmRead, out store) != 0 || store is null)
            {
                return string.Empty;
            }

            PropertyKey key = FriendlyNameKey;
            if (store.GetValue(ref key, out PropVariant value) != 0)
            {
                return string.Empty;
            }

            try
            {
                return value.vt == VariantLpwstr && value.pointerValue != IntPtr.Zero
                    ? Marshal.PtrToStringUni(value.pointerValue) ?? string.Empty
                    : string.Empty;
            }
            finally
            {
                _ = PropVariantClear(ref value);
            }
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException)
        {
            Log.Debug(exception, "A WASAPI endpoint name could not be read");
            return string.Empty;
        }
        finally
        {
            if (store is not null)
            {
                _ = Marshal.ReleaseComObject(store);
            }
        }
    }

    /// <summary>COM data flow for playback endpoints.</summary>
    private const int ERender = 0;

    /// <summary>DEVICE_STATE_ACTIVE.</summary>
    private const uint DeviceStateActive = 0x1;

    /// <summary>STGM_READ, the property-store access mode.</summary>
    private const uint StgmRead = 0;

    /// <summary>VT_LPWSTR.</summary>
    private const ushort VariantLpwstr = 31;

    private static readonly PropertyKey FriendlyNameKey = new()
    {
        FormatId = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        PropertyId = 14,
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    // PROPVARIANT is 24 bytes on x64 and ARM64. Only the type and the string
    // pointer are read; PropVariantClear releases the allocated string.
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)]
        public ushort vt;

        [FieldOffset(8)]
        public IntPtr pointerValue;
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject
    {
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection? devices);

        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? endpoint);

        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice? device);

        int RegisterEndpointNotificationCallback(IntPtr client);

        int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        int GetCount(out uint count);

        int Item(uint index, out IMMDevice? device);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid interfaceId, uint classContext, IntPtr activationParams, out IntPtr instance);

        int OpenPropertyStore(uint access, out IPropertyStore? properties);

        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);

        int GetState(out uint state);
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        int GetCount(out uint count);

        int GetAt(uint index, out PropertyKey key);

        int GetValue(ref PropertyKey key, out PropVariant value);

        int SetValue(ref PropertyKey key, ref PropVariant value);

        int Commit();
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);
}
