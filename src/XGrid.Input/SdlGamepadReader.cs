using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace XGrid.Input;

/// <summary>
/// Reads a gamepad through SDL3 and exposes it as an Xbox pad report.
/// The shell prefers this backend on every host: SDL3 reads XInput/Xbox
/// controllers and DirectInput/HID PlayStation controllers (DualShock and
/// DualSense) through one normalized gamepad API. On non-Windows hosts it is
/// the only backend; on Windows it is used when the bundled SDL3 runtime is
/// available and XInput remains the fallback.
/// </summary>
/// <remarks>
/// One reader represents one player slot, which is the index into SDL's
/// connected-gamepad list at the time the slot first found a device. The
/// device's SDL GUID is remembered, so unplugging and reconnecting the same pad
/// keeps the player assignment even when the list order changes. A reader that
/// has never found a device keeps looking for the pad at its configured index.
/// Polling, construction and disposal must stay on the UI thread.
/// </remarks>
public sealed class SdlGamepadReader : IHostPadReader
{
    private const uint GamepadSubsystem = 0x00002000;
    private const int GamepadButtonCount = 15;
    private const int AxisLeftX = 0;
    private const int AxisLeftY = 1;
    private const int AxisRightX = 2;
    private const int AxisRightY = 3;
    private const int AxisLeftTrigger = 4;
    private const int AxisRightTrigger = 5;
    private const int RumbleRefreshMilliseconds = 500;

    private static readonly Lock LoadLock = new();
    private static readonly Lock OwnerLock = new();
    private static readonly HashSet<int> OwnedInstances = [];
    private static SdlApi? s_api;
    private static string? s_loadProblem;
    private static bool s_loadTried;

    private readonly SdlApi? _api;
    private readonly bool _initialized;
    private IntPtr _handle;
    private int _instanceId = -1;
    private string? _guid;
    private string? _deviceName;
    private int _assignedSlot = -1;
    private int _lastLeft = -1;
    private int _lastRight = -1;
    private long _lastRumbleAt;
    private bool _disposed;

    /// <summary>Creates a reader for one player slot.</summary>
    /// <param name="slot">SDL gamepad index, 0 to <see cref="HostPadReaders.MaxSlots"/> - 1.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> is outside the slots.</exception>
    public SdlGamepadReader(int slot)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slot, HostPadReaders.MaxSlots);
        Slot = slot;

        if (!TryLoadApi(out SdlApi? api, out string? problem) || api is null)
        {
            Problem = problem;
            return;
        }

        _api = api;
        _initialized = api.InitSubSystem(GamepadSubsystem);
        if (!_initialized)
        {
            Problem = "SDL could not start the gamepad subsystem: " + api.GetError();
        }
    }

    /// <inheritdoc />
    public bool IsAvailable => _initialized;

    /// <inheritdoc />
    public int Slot { get; }

    /// <inheritdoc />
    public int AssignedSlot => _guid is null ? -1 : _assignedSlot;

    /// <inheritdoc />
    public string BackendName => "SDL";

    /// <inheritdoc />
    public string? DeviceName => _deviceName;

    /// <inheritdoc />
    public string? Problem { get; }

    /// <inheritdoc />
    public bool TryRead(out HostPad pad, GamepadMappingOptions? options = null)
    {
        pad = HostPad.Neutral;
        if (_disposed || !_initialized || _api is null)
        {
            return false;
        }

        _api.UpdateGamepads();
        if (!EnsureOpen())
        {
            return false;
        }

        SdlPadButton buttons = SdlPadButton.None;
        for (int i = 0; i < GamepadButtonCount; i++)
        {
            if (_api.GetButton(_handle, i))
            {
                buttons |= (SdlPadButton)(1 << i);
            }
        }

        pad = SdlPadMapping.Map(
            buttons,
            _api.GetAxis(_handle, AxisLeftX),
            _api.GetAxis(_handle, AxisLeftY),
            _api.GetAxis(_handle, AxisRightX),
            _api.GetAxis(_handle, AxisRightY),
            _api.GetAxis(_handle, AxisLeftTrigger),
            _api.GetAxis(_handle, AxisRightTrigger),
            options);
        return true;
    }

    /// <inheritdoc />
    public bool TrySetVibration(int left, int right)
    {
        if (_disposed || !_initialized || _api is null || _handle == IntPtr.Zero)
        {
            return false;
        }

        int clampedLeft = Math.Clamp(left, 0, ushort.MaxValue);
        int clampedRight = Math.Clamp(right, 0, ushort.MaxValue);
        long now = Stopwatch.GetTimestamp();
        bool changed = clampedLeft != _lastLeft || clampedRight != _lastRight;
        long refreshTicks = Stopwatch.Frequency * RumbleRefreshMilliseconds / 1_000;
        if (!changed && now - _lastRumbleAt < refreshTicks)
        {
            return true;
        }

        _lastLeft = clampedLeft;
        _lastRight = clampedRight;
        _lastRumbleAt = now;
        uint duration = clampedLeft == 0 && clampedRight == 0 ? 0u : 1_000u;
        return _api.Rumble(_handle, (ushort)clampedLeft, (ushort)clampedRight, duration);
    }

    /// <inheritdoc />
    public void StopVibration()
    {
        _ = TrySetVibration(0, 0);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Close();
        if (_initialized)
        {
            _api?.QuitSubSystem(GamepadSubsystem);
        }
    }

    /// <summary>Lists connected SDL gamepads without opening them.</summary>
    /// <returns>The pads in SDL slot order, or an empty list when SDL is unavailable.</returns>
    internal static IReadOnlyList<HostPadDevice> EnumerateDevices()
    {
        return TryEnumerateDevices(out IReadOnlyList<HostPadDevice> devices) ? devices : [];
    }

    /// <summary>
    /// Lists connected SDL gamepads without opening them and reports whether
    /// the SDL backend loaded and initialized.
    /// </summary>
    /// <param name="devices">The pads in SDL slot order, or an empty list.</param>
    /// <returns><c>true</c> when SDL initialized the gamepad subsystem.</returns>
    internal static bool TryEnumerateDevices(out IReadOnlyList<HostPadDevice> devices)
    {
        devices = [];
        if (!TryLoadApi(out SdlApi? api, out _) || api is null)
        {
            return false;
        }

        if (!api.InitSubSystem(GamepadSubsystem))
        {
            return false;
        }

        try
        {
            api.UpdateGamepads();
            int[] ids = api.Enumerate();
            var found = new List<HostPadDevice>(ids.Length);
            for (int i = 0; i < ids.Length; i++)
            {
                string name = api.GetNameForId(ids[i]) ?? $"SDL pad {i + 1}";
                found.Add(new HostPadDevice(i, name, "SDL"));
            }

            devices = found;
            return true;
        }
        finally
        {
            api.QuitSubSystem(GamepadSubsystem);
        }
    }

    private bool EnsureOpen()
    {
        if (_api is null)
        {
            return false;
        }

        if (_handle != IntPtr.Zero)
        {
            if (_api.GamepadConnected(_handle))
            {
                return true;
            }

            Close();
        }

        int[] pads = _api.Enumerate();
        if (pads.Length == 0)
        {
            return false;
        }

        string?[] guids = new string?[pads.Length];
        for (int i = 0; i < pads.Length; i++)
        {
            guids[i] = _api.GetGuid(pads[i]);
        }

        HashSet<int> owned;
        lock (OwnerLock)
        {
            owned = [.. OwnedInstances];
        }

        int chosen = ChoosePad(pads, guids, _guid, Slot, owned);
        if (chosen < 0)
        {
            return false;
        }

        IntPtr handle = _api.Open(pads[chosen]);
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        lock (OwnerLock)
        {
            if (!OwnedInstances.Add(pads[chosen]))
            {
                _api.Close(handle);
                return false;
            }
        }

        _handle = handle;
        _instanceId = pads[chosen];
        _deviceName = _api.GetName(handle);
        _guid = guids[chosen] ?? _api.GetGuid(pads[chosen]);
        _assignedSlot = chosen;
        _lastLeft = -1;
        _lastRight = -1;
        return true;
    }

    internal static int ChoosePad(
        IReadOnlyList<int> instanceIds,
        IReadOnlyList<string?> guids,
        string? rememberedGuid,
        int configuredSlot,
        IReadOnlySet<int> ownedInstances)
    {
        ArgumentNullException.ThrowIfNull(instanceIds);
        ArgumentNullException.ThrowIfNull(guids);
        ArgumentNullException.ThrowIfNull(ownedInstances);
        if (instanceIds.Count != guids.Count)
        {
            throw new ArgumentException("Instance and GUID lists must have the same length.");
        }

        if (!string.IsNullOrEmpty(rememberedGuid))
        {
            for (int i = 0; i < instanceIds.Count; i++)
            {
                if (!ownedInstances.Contains(instanceIds[i])
                    && string.Equals(guids[i], rememberedGuid, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            if (configuredSlot >= 0
                && configuredSlot < instanceIds.Count
                && !ownedInstances.Contains(instanceIds[configuredSlot]))
            {
                return configuredSlot;
            }

            // The remembered controller is gone; reclaim any pad another slot
            // does not own so two readers never open the same controller.
            for (int i = 0; i < instanceIds.Count; i++)
            {
                if (!ownedInstances.Contains(instanceIds[i]))
                {
                    return i;
                }
            }

            return -1;
        }

        if (configuredSlot >= 0
            && configuredSlot < instanceIds.Count
            && !ownedInstances.Contains(instanceIds[configuredSlot]))
        {
            return configuredSlot;
        }

        return -1;
    }

    private void Close()
    {
        if (_api is null || _handle == IntPtr.Zero)
        {
            return;
        }

        _api.Rumble(_handle, 0, 0, 0);
        _api.Close(_handle);
        _handle = IntPtr.Zero;
        if (_instanceId >= 0)
        {
            lock (OwnerLock)
            {
                _ = OwnedInstances.Remove(_instanceId);
            }

            _instanceId = -1;
        }
    }

    private static bool TryLoadApi(out SdlApi? api, out string? problem)
    {
        lock (LoadLock)
        {
            if (s_loadTried)
            {
                api = s_api;
                problem = s_loadProblem;
                return api is not null;
            }

            s_loadTried = true;
            s_api = SdlApi.Load(out s_loadProblem);
            api = s_api;
            problem = s_loadProblem;
            return api is not null;
        }
    }

    private sealed class SdlApi
    {
        private SdlApi(
            InitSubSystemDelegate initSubSystem,
            QuitSubSystemDelegate quitSubSystem,
            GetGamepadsDelegate getGamepads,
            OpenGamepadDelegate openGamepad,
            CloseGamepadDelegate closeGamepad,
            GamepadConnectedDelegate gamepadConnected,
            GetGamepadNameDelegate getGamepadName,
            GetGamepadNameForIDDelegate getGamepadNameForId,
            GetGamepadGUIDForIDDelegate getGamepadGuidForId,
            GuidToStringDelegate guidToString,
            GetGamepadButtonDelegate getGamepadButton,
            GetGamepadAxisDelegate getGamepadAxis,
            RumbleGamepadDelegate rumbleGamepad,
            UpdateGamepadsDelegate updateGamepads,
            FreeDelegate free,
            GetErrorDelegate getError)
        {
            InitSubSystem = initSubSystem;
            QuitSubSystem = quitSubSystem;
            GetGamepads = getGamepads;
            OpenGamepad = openGamepad;
            CloseGamepad = closeGamepad;
            GamepadConnected = gamepadConnected;
            GetGamepadName = getGamepadName;
            GetGamepadNameForId = getGamepadNameForId;
            GetGamepadGuidForId = getGamepadGuidForId;
            GuidToString = guidToString;
            GetGamepadButton = getGamepadButton;
            GetGamepadAxis = getGamepadAxis;
            RumbleGamepad = rumbleGamepad;
            UpdateGamepadsInternal = updateGamepads;
            Free = free;
            GetErrorInternal = getError;
        }

        public InitSubSystemDelegate InitSubSystem { get; }

        public QuitSubSystemDelegate QuitSubSystem { get; }

        public GetGamepadsDelegate GetGamepads { get; }

        public OpenGamepadDelegate OpenGamepad { get; }

        public CloseGamepadDelegate CloseGamepad { get; }

        public GamepadConnectedDelegate GamepadConnected { get; }

        public GetGamepadNameDelegate GetGamepadName { get; }

        public GetGamepadNameForIDDelegate GetGamepadNameForId { get; }

        public GetGamepadGUIDForIDDelegate GetGamepadGuidForId { get; }

        public GuidToStringDelegate GuidToString { get; }

        public GetGamepadButtonDelegate GetGamepadButton { get; }

        public GetGamepadAxisDelegate GetGamepadAxis { get; }

        public RumbleGamepadDelegate RumbleGamepad { get; }

        public UpdateGamepadsDelegate UpdateGamepadsInternal { get; }

        public FreeDelegate Free { get; }

        public GetErrorDelegate GetErrorInternal { get; }

        public void UpdateGamepads()
        {
            UpdateGamepadsInternal();
        }

        public bool GetButton(IntPtr gamepad, int button)
        {
            return GetGamepadButton(gamepad, button);
        }

        public short GetAxis(IntPtr gamepad, int axis)
        {
            return GetGamepadAxis(gamepad, axis);
        }

        public bool Rumble(IntPtr gamepad, ushort left, ushort right, uint duration)
        {
            return RumbleGamepad(gamepad, left, right, duration);
        }

        public IntPtr Open(int instanceId)
        {
            return OpenGamepad(instanceId);
        }

        public void Close(IntPtr gamepad)
        {
            CloseGamepad(gamepad);
        }

        public string? GetName(IntPtr gamepad)
        {
            IntPtr text = GetGamepadName(gamepad);
            return text == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(text);
        }

        public string? GetNameForId(int instanceId)
        {
            IntPtr text = GetGamepadNameForId(instanceId);
            return text == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(text);
        }

        public int[] Enumerate()
        {
            IntPtr array = GetGamepads(out int count);
            if (array == IntPtr.Zero || count <= 0)
            {
                if (array != IntPtr.Zero)
                {
                    Free(array);
                }

                return [];
            }

            try
            {
                var ids = new int[count];
                for (int i = 0; i < count; i++)
                {
                    ids[i] = Marshal.ReadInt32(array, i * sizeof(int));
                }

                return ids;
            }
            finally
            {
                Free(array);
            }
        }

        public string? GetGuid(int instanceId)
        {
            SdlGuid guid = GetGamepadGuidForId(instanceId);
            IntPtr buffer = Marshal.AllocHGlobal(33);
            try
            {
                GuidToString(guid, buffer, 33);
                return Marshal.PtrToStringUTF8(buffer);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        public string GetError()
        {
            IntPtr text = GetErrorInternal();
            return text == IntPtr.Zero ? "unknown error" : Marshal.PtrToStringUTF8(text) ?? "unknown error";
        }

        public static SdlApi? Load(out string? problem)
        {
            foreach (string candidate in Candidates())
            {
                if (!NativeLibrary.TryLoad(candidate, out IntPtr library))
                {
                    continue;
                }

                if (TryBind(library, out SdlApi? api, out problem))
                {
                    return api;
                }

                NativeLibrary.Free(library);
                if (problem is not null)
                {
                    return null;
                }
            }

            problem = "SDL3 was not found; shell gamepads need SDL3 beside the app or on the system path.";
            return null;
        }

        private static bool TryBind(IntPtr library, out SdlApi? api, out string? problem)
        {
            api = null;
            problem = null;
            if (!NativeLibrary.TryGetExport(library, "SDL_InitSubSystem", out IntPtr initSubSystem)
                || !NativeLibrary.TryGetExport(library, "SDL_QuitSubSystem", out IntPtr quitSubSystem)
                || !NativeLibrary.TryGetExport(library, "SDL_GetGamepads", out IntPtr getGamepads)
                || !NativeLibrary.TryGetExport(library, "SDL_OpenGamepad", out IntPtr openGamepad)
                || !NativeLibrary.TryGetExport(library, "SDL_CloseGamepad", out IntPtr closeGamepad)
                || !NativeLibrary.TryGetExport(library, "SDL_GamepadConnected", out IntPtr gamepadConnected)
                || !NativeLibrary.TryGetExport(library, "SDL_GetGamepadName", out IntPtr getGamepadName)
                || !NativeLibrary.TryGetExport(library, "SDL_GetGamepadNameForID", out IntPtr getGamepadNameForId)
                || !NativeLibrary.TryGetExport(library, "SDL_GetGamepadGUIDForID", out IntPtr getGamepadGuidForId)
                || !NativeLibrary.TryGetExport(library, "SDL_GUIDToString", out IntPtr guidToString)
                || !NativeLibrary.TryGetExport(library, "SDL_GetGamepadButton", out IntPtr getGamepadButton)
                || !NativeLibrary.TryGetExport(library, "SDL_GetGamepadAxis", out IntPtr getGamepadAxis)
                || !NativeLibrary.TryGetExport(library, "SDL_RumbleGamepad", out IntPtr rumbleGamepad)
                || !NativeLibrary.TryGetExport(library, "SDL_UpdateGamepads", out IntPtr updateGamepads)
                || !NativeLibrary.TryGetExport(library, "SDL_free", out IntPtr free)
                || !NativeLibrary.TryGetExport(library, "SDL_GetError", out IntPtr getError))
            {
                problem = "The loaded SDL3 library is missing the gamepad entry points this build needs.";
                return false;
            }

            api = new SdlApi(
                Marshal.GetDelegateForFunctionPointer<InitSubSystemDelegate>(initSubSystem),
                Marshal.GetDelegateForFunctionPointer<QuitSubSystemDelegate>(quitSubSystem),
                Marshal.GetDelegateForFunctionPointer<GetGamepadsDelegate>(getGamepads),
                Marshal.GetDelegateForFunctionPointer<OpenGamepadDelegate>(openGamepad),
                Marshal.GetDelegateForFunctionPointer<CloseGamepadDelegate>(closeGamepad),
                Marshal.GetDelegateForFunctionPointer<GamepadConnectedDelegate>(gamepadConnected),
                Marshal.GetDelegateForFunctionPointer<GetGamepadNameDelegate>(getGamepadName),
                Marshal.GetDelegateForFunctionPointer<GetGamepadNameForIDDelegate>(getGamepadNameForId),
                Marshal.GetDelegateForFunctionPointer<GetGamepadGUIDForIDDelegate>(getGamepadGuidForId),
                Marshal.GetDelegateForFunctionPointer<GuidToStringDelegate>(guidToString),
                Marshal.GetDelegateForFunctionPointer<GetGamepadButtonDelegate>(getGamepadButton),
                Marshal.GetDelegateForFunctionPointer<GetGamepadAxisDelegate>(getGamepadAxis),
                Marshal.GetDelegateForFunctionPointer<RumbleGamepadDelegate>(rumbleGamepad),
                Marshal.GetDelegateForFunctionPointer<UpdateGamepadsDelegate>(updateGamepads),
                Marshal.GetDelegateForFunctionPointer<FreeDelegate>(free),
                Marshal.GetDelegateForFunctionPointer<GetErrorDelegate>(getError));
            return true;
        }

        private static IEnumerable<string> Candidates()
        {
            string[] names = OperatingSystem.IsWindows()
                ? ["SDL3.dll"]
                : OperatingSystem.IsMacOS()
                    ? ["libSDL3.dylib", "libSDL3.0.dylib", "SDL3"]
                    : ["libSDL3.so.0", "libSDL3.so", "SDL3"];

            foreach (string name in names)
            {
                yield return name;

                string baseDirectory = AppContext.BaseDirectory;
                foreach (string directory in new[]
                         {
                             Path.Combine(baseDirectory, "core", "xgrid", "libs"),
                             Path.Combine(baseDirectory, "core", "xgrid"),
                             Path.Combine(baseDirectory, "core", "xemu", "libs"),
                             Path.Combine(baseDirectory, "core", "xemu"),
                             baseDirectory,
                         })
                {
                    string path = Path.Combine(directory, name);
                    if (File.Exists(path))
                    {
                        yield return path;
                    }
                }
            }
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.U1)]
        public delegate bool InitSubSystemDelegate(uint flags);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void QuitSubSystemDelegate(uint flags);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate IntPtr GetGamepadsDelegate(out int count);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate IntPtr OpenGamepadDelegate(int instanceId);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void CloseGamepadDelegate(IntPtr gamepad);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.U1)]
        public delegate bool GamepadConnectedDelegate(IntPtr gamepad);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate IntPtr GetGamepadNameDelegate(IntPtr gamepad);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate IntPtr GetGamepadNameForIDDelegate(int instanceId);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate SdlGuid GetGamepadGUIDForIDDelegate(int instanceId);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void GuidToStringDelegate(SdlGuid guid, IntPtr text, int size);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.U1)]
        public delegate bool GetGamepadButtonDelegate(IntPtr gamepad, int button);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate short GetGamepadAxisDelegate(IntPtr gamepad, int axis);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.U1)]
        public delegate bool RumbleGamepadDelegate(IntPtr gamepad, ushort left, ushort right, uint duration);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void UpdateGamepadsDelegate();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void FreeDelegate(IntPtr memory);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate IntPtr GetErrorDelegate();

        [StructLayout(LayoutKind.Sequential)]
        public struct SdlGuid
        {
            public ulong Low;
            public ulong High;
        }
    }
}
