using System;
using System.Runtime.InteropServices;
using Serilog;

namespace XGrid.Input;

/// <summary>
/// Reads a gamepad through the Windows XInput runtime and exposes it as an Xbox
/// pad report. Windows uses the SDL3 backend when it is available (which also
/// covers DirectInput/HID PlayStation controllers) and falls back to this
/// native XInput reader otherwise. On other platforms, or when no XInput
/// runtime is installed, <see cref="IsAvailable"/> is <c>false</c> and
/// <see cref="TryRead"/> always fails, so callers need no platform checks.
/// </summary>
/// <remarks>
/// Polling is cheap but it is not thread-safe by design: construct and poll the
/// reader on one thread (the UI thread). The XInput runtime is loaded lazily
/// from <c>xinput1_4.dll</c> with fallbacks to <c>xinput1_3.dll</c> and
/// <c>xinput9_1_0.dll</c>, because which one exists depends on the Windows
/// version. Nothing here throws when the platform cannot provide it.
/// </remarks>
public sealed class XInputGamepadReader : IHostPadReader
{
    private const uint ErrorSuccess = 0;

    /// <summary>The number of XInput user slots.</summary>
    public const int MaxUsers = 4;

    private delegate uint XInputGetState(uint userIndex, out XInputState state);

    private delegate uint XInputSetState(uint userIndex, ref XInputVibration vibration);

    private readonly XInputGetState? _getState;
    private readonly XInputSetState? _setState;
    private readonly int _fixedUser;
    private IntPtr _library;
    private bool _disposed;

    /// <summary>Creates a reader, loading the XInput runtime if the platform has one.</summary>
    public XInputGamepadReader()
    {
        _fixedUser = -1;
        (_getState, _setState, _library) = Load();
    }

    /// <summary>Creates a reader pinned to one XInput user slot.</summary>
    /// <param name="userIndex">User slot, 0 to <see cref="MaxUsers"/> - 1.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="userIndex"/> is outside the slots.</exception>
    public XInputGamepadReader(int userIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(userIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(userIndex, MaxUsers);
        _fixedUser = userIndex;
        (_getState, _setState, _library) = Load();
    }

    /// <summary>Gets whether an XInput runtime was loaded.</summary>
    public bool IsAvailable => _getState is not null && _library != IntPtr.Zero;

    /// <inheritdoc />
    public string BackendName => "XInput";

    /// <inheritdoc />
    public string? DeviceName => null;

    /// <inheritdoc />
    public string? Problem => IsAvailable ? null : "The XInput runtime is not installed.";

    /// <inheritdoc />
    public int Slot => _fixedUser;

    /// <summary>Gets the user slot of the last connected controller, or -1.</summary>
    public int UserIndex { get; private set; } = -1;

    /// <summary>Gets the user slot this reader polls, or -1 when it scans.</summary>
    public int AssignedSlot => _fixedUser >= 0 ? _fixedUser : UserIndex;

    /// <summary>
    /// Polls for controller state.
    /// </summary>
    /// <param name="pad">Receives the translated pad report when a controller is connected.</param>
    /// <param name="options">Bindings and axis options, or null for defaults.</param>
    /// <returns><c>true</c> when a controller reported state, <c>false</c> otherwise.</returns>
    public bool TryRead(out HostPad pad, GamepadMappingOptions? options = null)
    {
        pad = HostPad.Neutral;
        if (_disposed || _getState is null)
        {
            return false;
        }

        if (_fixedUser >= 0)
        {
            if (!TryPoll(_fixedUser, out pad, options))
            {
                pad = HostPad.Neutral;
                return false;
            }

            UserIndex = _fixedUser;
            return true;
        }

        // Stick to the first slot that answered: re-scanning every poll would
        // make two connected controllers fight over slot order.
        if (UserIndex >= 0 && TryPoll(UserIndex, out pad, options))
        {
            return true;
        }

        for (int user = 0; user < MaxUsers; user++)
        {
            if (!TryPoll(user, out pad, options))
            {
                continue;
            }

            UserIndex = user;
            return true;
        }

        UserIndex = -1;
        pad = HostPad.Neutral;
        return false;
    }

    /// <summary>Sets the two XInput rumble motors on the connected slot.</summary>
    /// <param name="left">Left motor strength, 0..65535.</param>
    /// <param name="right">Right motor strength, 0..65535.</param>
    /// <returns><c>true</c> when the runtime accepted the update.</returns>
    public bool TrySetVibration(int left, int right)
    {
        if (_disposed || _setState is null)
        {
            return false;
        }

        int user = _fixedUser >= 0 ? _fixedUser : UserIndex;
        if (user < 0)
        {
            return false;
        }

        var vibration = new XInputVibration
        {
            LeftMotorSpeed = (ushort)Math.Clamp(left, 0, ushort.MaxValue),
            RightMotorSpeed = (ushort)Math.Clamp(right, 0, ushort.MaxValue),
        };

        try
        {
            return _setState((uint)user, ref vibration) == ErrorSuccess;
        }
        catch (DllNotFoundException exception)
        {
            Log.Debug(exception, "The XInput runtime disappeared before a rumble update");
            return false;
        }
        catch (EntryPointNotFoundException exception)
        {
            Log.Debug(exception, "The XInput runtime has no rumble entry point");
            return false;
        }
    }

    /// <summary>Stops both rumble motors on the connected slot.</summary>
    public void StopVibration()
    {
        _ = TrySetVibration(0, 0);
    }

    private bool TryPoll(int user, out HostPad pad, GamepadMappingOptions? options)
    {
        pad = HostPad.Neutral;
        if (_getState is null)
        {
            return false;
        }

        try
        {
            if (_getState((uint)user, out XInputState state) != ErrorSuccess)
            {
                return false;
            }

            pad = XInputPadMapping.Map(
                state.Gamepad.Buttons,
                state.Gamepad.LeftTrigger,
                state.Gamepad.RightTrigger,
                state.Gamepad.LeftThumbX,
                state.Gamepad.LeftThumbY,
                state.Gamepad.RightThumbX,
                state.Gamepad.RightThumbY,
                options);
            return true;
        }
        catch (DllNotFoundException exception)
        {
            Log.Debug(exception, "The XInput runtime disappeared between load and poll");
            return false;
        }
        catch (EntryPointNotFoundException exception)
        {
            Log.Debug(exception, "The XInput runtime has no expected entry point");
            return false;
        }
    }

    private static (XInputGetState? GetState, XInputSetState? SetState, IntPtr Library) Load()
    {
        if (!OperatingSystem.IsWindows())
        {
            return (null, null, IntPtr.Zero);
        }

        string[] candidates = ["xinput1_4.dll", "xinput1_3.dll", "xinput9_1_0.dll"];
        foreach (string name in candidates)
        {
            if (!NativeLibrary.TryLoad(name, out IntPtr library))
            {
                continue;
            }

            if (NativeLibrary.TryGetExport(library, "XInputGetState", out IntPtr getStateExport))
            {
                NativeLibrary.TryGetExport(library, "XInputSetState", out IntPtr setStateExport);
                XInputSetState? setState = setStateExport == IntPtr.Zero
                    ? null
                    : Marshal.GetDelegateForFunctionPointer<XInputSetState>(setStateExport);
                return (
                    Marshal.GetDelegateForFunctionPointer<XInputGetState>(getStateExport),
                    setState,
                    library);
            }

            NativeLibrary.Free(library);
        }

        return (null, null, IntPtr.Zero);
    }

    /// <summary>Releases the loaded XInput runtime handle.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        StopVibration();
        _disposed = true;
        if (_library != IntPtr.Zero)
        {
            NativeLibrary.Free(_library);
            _library = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint PacketNumber;
        public XInputGamepad Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputGamepad
    {
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short LeftThumbX;
        public short LeftThumbY;
        public short RightThumbX;
        public short RightThumbY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputVibration
    {
        public ushort LeftMotorSpeed;
        public ushort RightMotorSpeed;
    }
}
