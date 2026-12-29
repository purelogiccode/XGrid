using System;
using System.Collections.Generic;
using Avalonia.Input;
using XGrid.Core.Xemu;
using XGrid.Input;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>Steel Battalion control bits in the 39-button report order.</summary>
internal enum SteelBattalionButton
{
    MainWeapon = 0,
    SubWeapon = 1,
    LockOn = 2,
    Eject = 3,
    CockpitHatch = 4,
    Ignition = 5,
    Start = 6,
    OpenClose = 7,
    MapZoom = 8,
    ModeSelect = 9,
    SubMonitor = 10,
    ZoomIn = 11,
    ZoomOut = 12,
    Fss = 13,
    Manipulator = 14,
    LineColorChange = 15,
    Washing = 16,
    Extinguisher = 17,
    Chaff = 18,
    TankDetach = 19,
    Override = 20,
    NightScope = 21,
    FunctionF1 = 22,
    FunctionF2 = 23,
    FunctionF3 = 24,
    WeaponControlMain = 25,
    WeaponControlSub = 26,
    WeaponControlMagazine = 27,
    Comm1 = 28,
    Comm2 = 29,
    Comm3 = 30,
    Comm4 = 31,
    Comm5 = 32,
    SightChange = 33,
    ToggleFilterControl = 34,
    ToggleOxygenSupply = 35,
    ToggleFuelFlowRate = 36,
    ToggleBufferMaterial = 37,
    ToggleVtLocation = 38,
}

/// <summary>One Steel Battalion control driven by the keyboard or gamepad.</summary>
internal enum SteelBattalionControl
{
    MainWeapon,
    SubWeapon,
    LockOn,
    Eject,
    CockpitHatch,
    Ignition,
    Start,
    OpenClose,
    MapZoom,
    ModeSelect,
    SubMonitor,
    ZoomIn,
    ZoomOut,
    Fss,
    Manipulator,
    LineColorChange,
    Washing,
    Extinguisher,
    Chaff,
    TankDetach,
    Override,
    NightScope,
    FunctionF1,
    FunctionF2,
    FunctionF3,
    WeaponControlMain,
    WeaponControlSub,
    WeaponControlMagazine,
    Comm1,
    Comm2,
    Comm3,
    Comm4,
    Comm5,
    SightChange,
    ToggleFilterControl,
    ToggleOxygenSupply,
    ToggleFuelFlowRate,
    ToggleBufferMaterial,
    ToggleVtLocation,
    RotateLeft,
    RotateRight,
    SightUp,
    SightDown,
    SightLeft,
    SightRight,
    Slide,
    Brake,
    Accelerate,
    GearUp,
    GearDown,
    TunerLeft,
    TunerRight,
}

/// <summary>
/// Translates the shell's keyboard and mapped gamepad into Steel Battalion
/// controller state with the fixed default layout from the input guide.
/// </summary>
/// <remarks>
/// Keyboard controls need the shell window focused, as with the standard
/// keyboard map. The default layout avoids the shell's reserved shortcuts
/// (Space fast-forward, P pause, F5-F10 and Escape). Gamepad aiming uses the
/// right stick; when it is centred the core lets the pointer aim the aiming
/// lever. The five system toggles, the hatch and ignition latch on a press;
/// the gear and tuner step on a press.
/// </remarks>
internal sealed class SteelBattalionInputState
{
    private const int DefaultDeadZonePercent = 15;
    private const ulong ToggleMask =
        (1ul << (int)SteelBattalionButton.CockpitHatch)
        | (1ul << (int)SteelBattalionButton.Ignition)
        | (1ul << (int)SteelBattalionButton.ToggleFilterControl)
        | (1ul << (int)SteelBattalionButton.ToggleOxygenSupply)
        | (1ul << (int)SteelBattalionButton.ToggleFuelFlowRate)
        | (1ul << (int)SteelBattalionButton.ToggleBufferMaterial)
        | (1ul << (int)SteelBattalionButton.ToggleVtLocation);

    private static readonly Dictionary<Key, SteelBattalionControl> DefaultKeyboard =
        new()
        {
            [Key.J] = SteelBattalionControl.MainWeapon,
            [Key.K] = SteelBattalionControl.SubWeapon,
            [Key.L] = SteelBattalionControl.LockOn,
            [Key.End] = SteelBattalionControl.Eject,
            [Key.H] = SteelBattalionControl.CockpitHatch,
            [Key.I] = SteelBattalionControl.Ignition,
            [Key.Enter] = SteelBattalionControl.Start,
            [Key.O] = SteelBattalionControl.OpenClose,
            [Key.OemOpenBrackets] = SteelBattalionControl.MapZoom,
            [Key.OemCloseBrackets] = SteelBattalionControl.ModeSelect,
            [Key.OemPipe] = SteelBattalionControl.SubMonitor,
            [Key.PageUp] = SteelBattalionControl.ZoomIn,
            [Key.PageDown] = SteelBattalionControl.ZoomOut,
            [Key.B] = SteelBattalionControl.Fss,
            [Key.M] = SteelBattalionControl.Manipulator,
            [Key.OemComma] = SteelBattalionControl.LineColorChange,
            [Key.Z] = SteelBattalionControl.Washing,
            [Key.X] = SteelBattalionControl.Extinguisher,
            [Key.C] = SteelBattalionControl.Chaff,
            [Key.Delete] = SteelBattalionControl.TankDetach,
            [Key.OemPeriod] = SteelBattalionControl.Override,
            [Key.N] = SteelBattalionControl.NightScope,
            [Key.T] = SteelBattalionControl.FunctionF1,
            [Key.Y] = SteelBattalionControl.FunctionF2,
            [Key.U] = SteelBattalionControl.FunctionF3,
            [Key.Q] = SteelBattalionControl.WeaponControlMain,
            [Key.E] = SteelBattalionControl.WeaponControlSub,
            [Key.G] = SteelBattalionControl.WeaponControlMagazine,
            [Key.D1] = SteelBattalionControl.Comm1,
            [Key.D2] = SteelBattalionControl.Comm2,
            [Key.D3] = SteelBattalionControl.Comm3,
            [Key.D4] = SteelBattalionControl.Comm4,
            [Key.D5] = SteelBattalionControl.Comm5,
            [Key.V] = SteelBattalionControl.SightChange,
            [Key.D6] = SteelBattalionControl.ToggleFilterControl,
            [Key.D7] = SteelBattalionControl.ToggleOxygenSupply,
            [Key.D8] = SteelBattalionControl.ToggleFuelFlowRate,
            [Key.D9] = SteelBattalionControl.ToggleBufferMaterial,
            [Key.D0] = SteelBattalionControl.ToggleVtLocation,
            [Key.A] = SteelBattalionControl.RotateLeft,
            [Key.D] = SteelBattalionControl.RotateRight,
            [Key.Up] = SteelBattalionControl.SightUp,
            [Key.Down] = SteelBattalionControl.SightDown,
            [Key.Left] = SteelBattalionControl.SightLeft,
            [Key.Right] = SteelBattalionControl.SightRight,
            [Key.LeftShift] = SteelBattalionControl.Slide,
            [Key.S] = SteelBattalionControl.Brake,
            [Key.W] = SteelBattalionControl.Accelerate,
            [Key.R] = SteelBattalionControl.GearUp,
            [Key.F] = SteelBattalionControl.GearDown,
            [Key.Insert] = SteelBattalionControl.TunerLeft,
            [Key.Home] = SteelBattalionControl.TunerRight,
        };

    private readonly Dictionary<SteelBattalionControl, bool> _held = [];
    private ulong _previousMomentary;
    private ulong _latched;
    private bool _previousGearUp;
    private bool _previousGearDown;
    private bool _previousTunerLeft;
    private bool _previousTunerRight;
    private sbyte _gear = -1;
    private byte _tuner;

    /// <summary>Gets the default Steel Battalion keyboard mapping.</summary>
    public static Dictionary<Key, SteelBattalionControl> KeyboardDefaults => DefaultKeyboard;

    /// <summary>Gets the current gear lever state (-2 R, -1 N, 1 to 5).</summary>
    public sbyte Gear => _gear;

    /// <summary>Gets the current tuner dial state (0 to 15).</summary>
    public byte Tuner => _tuner;

    /// <summary>Clears latched switches, gear steps and edge state.</summary>
    public void Reset()
    {
        _held.Clear();
        _previousMomentary = 0;
        _latched = 0;
        _previousGearUp = false;
        _previousGearDown = false;
        _previousTunerLeft = false;
        _previousTunerRight = false;
        _gear = -1;
        _tuner = 0;
    }

    /// <summary>Builds one Steel Battalion report state from the current host input.</summary>
    /// <param name="pad">Mapped gamepad report.</param>
    /// <param name="keys">Pressed shell keys, or null when the port has no keyboard.</param>
    /// <returns>The Steel Battalion controller state.</returns>
    public SbcPadState Update(HostPad pad, IEnumerable<Key>? keys)
    {
        _held.Clear();
        if (keys is not null)
        {
            foreach (Key key in keys)
            {
                if (DefaultKeyboard.TryGetValue(key, out SteelBattalionControl control))
                {
                    _held[control] = true;
                }
            }
        }

        byte analogA = pad.Analog.Length > 0 ? pad.Analog[0] : (byte)0;
        byte analogB = pad.Analog.Length > 1 ? pad.Analog[1] : (byte)0;
        byte analogX = pad.Analog.Length > 2 ? pad.Analog[2] : (byte)0;
        byte analogY = pad.Analog.Length > 3 ? pad.Analog[3] : (byte)0;
        byte analogBlack = pad.Analog.Length > 4 ? pad.Analog[4] : (byte)0;
        byte analogWhite = pad.Analog.Length > 5 ? pad.Analog[5] : (byte)0;
        byte leftTrigger = pad.Analog.Length > 6 ? pad.Analog[6] : (byte)0;
        byte rightTrigger = pad.Analog.Length > 7 ? pad.Analog[7] : (byte)0;
        bool dpadUp = (pad.Buttons & 0x0001) != 0;
        bool dpadDown = (pad.Buttons & 0x0002) != 0;
        bool dpadLeft = (pad.Buttons & 0x0004) != 0;
        bool dpadRight = (pad.Buttons & 0x0008) != 0;
        bool start = (pad.Buttons & 0x0010) != 0;
        bool back = (pad.Buttons & 0x0020) != 0;
        bool leftStickClick = (pad.Buttons & 0x0040) != 0;
        bool rightStickClick = (pad.Buttons & 0x0080) != 0;

        ulong momentary = 0;
        AddFlag(ref momentary, SteelBattalionControl.MainWeapon, analogA > 127);
        AddFlag(ref momentary, SteelBattalionControl.SubWeapon, analogB > 127);
        AddFlag(ref momentary, SteelBattalionControl.LockOn, analogX > 127);
        AddFlag(ref momentary, SteelBattalionControl.SightChange, analogY > 127);
        AddFlag(ref momentary, SteelBattalionControl.Start, start);
        AddFlag(ref momentary, SteelBattalionControl.CockpitHatch, back);
        AddFlag(ref momentary, SteelBattalionControl.Ignition, rightStickClick);
        foreach ((SteelBattalionControl control, bool down) in _held)
        {
            if (down && (int)control < (int)SteelBattalionControl.ToggleVtLocation + 1)
            {
                AddFlag(ref momentary, control, true);
            }
        }

        ulong pressed = momentary & ~_previousMomentary;
        _latched ^= pressed & ToggleMask;
        _previousMomentary = momentary;

        bool gearUp = analogWhite > 127 || IsHeld(SteelBattalionControl.GearUp);
        bool gearDown = analogBlack > 127 || IsHeld(SteelBattalionControl.GearDown);
        if (gearUp && !_previousGearUp)
        {
            _gear = _gear switch
            {
                -2 => -1,
                -1 => 1,
                < 5 => (sbyte)(_gear + 1),
                _ => _gear,
            };
        }

        if (gearDown && !_previousGearDown)
        {
            _gear = _gear switch
            {
                1 => -1,
                -1 => -2,
                > 1 => (sbyte)(_gear - 1),
                _ => _gear,
            };
        }

        _previousGearUp = gearUp;
        _previousGearDown = gearDown;

        bool tunerLeft = IsHeld(SteelBattalionControl.TunerLeft);
        bool tunerRight = IsHeld(SteelBattalionControl.TunerRight);
        if (tunerLeft && !_previousTunerLeft)
        {
            _tuner = (byte)((_tuner + 15) & 15);
        }

        if (tunerRight && !_previousTunerRight)
        {
            _tuner = (byte)((_tuner + 1) & 15);
        }

        _previousTunerLeft = tunerLeft;
        _previousTunerRight = tunerRight;

        int rotation = 0;
        if (IsHeld(SteelBattalionControl.RotateLeft))
        {
            rotation = -32767;
        }
        else if (IsHeld(SteelBattalionControl.RotateRight))
        {
            rotation = 32767;
        }
        else if (pad.Sticks.Length >= 4)
        {
            rotation = Math.Clamp(pad.Sticks[0], (short)-32767, (short)32767);
        }

        int sightX = 0;
        if (dpadLeft || IsHeld(SteelBattalionControl.SightLeft))
        {
            sightX = -32767;
        }
        else if (dpadRight || IsHeld(SteelBattalionControl.SightRight))
        {
            sightX = 32767;
        }

        int sightY = 0;
        if (dpadUp || IsHeld(SteelBattalionControl.SightUp))
        {
            sightY = -32767;
        }
        else if (dpadDown || IsHeld(SteelBattalionControl.SightDown))
        {
            sightY = 32767;
        }

        ushort leftPedal = leftStickClick || IsHeld(SteelBattalionControl.Slide)
            ? (ushort)65535
            : (ushort)0;
        ushort middlePedal = Math.Max(
            (ushort)(leftTrigger * 257),
            IsHeld(SteelBattalionControl.Brake) ? (ushort)65535 : (ushort)0);
        ushort rightPedal = Math.Max(
            (ushort)(rightTrigger * 257),
            IsHeld(SteelBattalionControl.Accelerate) ? (ushort)65535 : (ushort)0);

        byte aimX = 128;
        byte aimY = 128;
        byte flags = 0;
        if (pad.Sticks.Length >= 4)
        {
            short stickX = pad.Sticks[2];
            short stickY = pad.Sticks[3];
            int deadZone = (int)Math.Round(short.MaxValue * DefaultDeadZonePercent / 100.0);
            long magnitudeSquared = ((long)stickX * stickX) + ((long)stickY * stickY);
            if (magnitudeSquared > (long)deadZone * deadZone)
            {
                aimX = (byte)Math.Clamp(128 + (int)Math.Round(stickX * 127.0 / short.MaxValue), 0, 255);
                aimY = (byte)Math.Clamp(128 - (int)Math.Round(stickY * 127.0 / short.MaxValue), 0, 255);
                flags |= SbcPadState.PadAimFlag;
            }
        }

        return new SbcPadState
        {
            Buttons = (momentary & ~ToggleMask) | _latched,
            AimX = aimX,
            AimY = aimY,
            Rotation = (short)rotation,
            SightX = (short)sightX,
            SightY = (short)sightY,
            LeftPedal = leftPedal,
            MiddlePedal = middlePedal,
            RightPedal = rightPedal,
            Tuner = _tuner,
            Gear = _gear,
            Flags = flags,
        };
    }

    private static void AddFlag(ref ulong mask, SteelBattalionControl control, bool down)
    {
        if (down)
        {
            mask |= 1ul << (int)control;
        }
    }

    private bool IsHeld(SteelBattalionControl control)
    {
        return _held.TryGetValue(control, out bool down) && down;
    }
}
