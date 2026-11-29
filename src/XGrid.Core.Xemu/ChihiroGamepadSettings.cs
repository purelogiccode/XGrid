using System;

namespace XGrid.Core.Xemu;

/// <summary>
/// Gamepad selection and digital button mappings for the Chihiro cabinet.
/// Analog controls (steering, gas/brake, gun aim) stay on their SDL axes; these
/// values remap the buttons and triggers. A binding is one of the
/// <c>Binding*</c> constants, or zero for unbound.
/// </summary>
public sealed class ChihiroGamepadSettings
{
    /// <summary>No binding.</summary>
    public const int BindingNone = 0;

    /// <summary>SDL gamepad A.</summary>
    public const int BindingA = 1;

    /// <summary>SDL gamepad B.</summary>
    public const int BindingB = 2;

    /// <summary>SDL gamepad X.</summary>
    public const int BindingX = 3;

    /// <summary>SDL gamepad Y.</summary>
    public const int BindingY = 4;

    /// <summary>SDL gamepad Back.</summary>
    public const int BindingBack = 5;

    /// <summary>SDL gamepad Guide.</summary>
    public const int BindingGuide = 6;

    /// <summary>SDL gamepad Start.</summary>
    public const int BindingStart = 7;

    /// <summary>SDL gamepad left-stick click.</summary>
    public const int BindingLeftStick = 8;

    /// <summary>SDL gamepad right-stick click.</summary>
    public const int BindingRightStick = 9;

    /// <summary>SDL gamepad left shoulder.</summary>
    public const int BindingLeftShoulder = 10;

    /// <summary>SDL gamepad right shoulder.</summary>
    public const int BindingRightShoulder = 11;

    /// <summary>SDL gamepad D-pad up.</summary>
    public const int BindingDpadUp = 12;

    /// <summary>SDL gamepad D-pad down.</summary>
    public const int BindingDpadDown = 13;

    /// <summary>SDL gamepad D-pad left.</summary>
    public const int BindingDpadLeft = 14;

    /// <summary>SDL gamepad D-pad right.</summary>
    public const int BindingDpadRight = 15;

    /// <summary>SDL gamepad right trigger (analog, used as a button).</summary>
    public const int BindingRightTrigger = 100;

    /// <summary>SDL gamepad left trigger (analog, used as a button).</summary>
    public const int BindingLeftTrigger = 101;

    /// <summary>
    /// Gets or sets player 1's gamepad: 0 for automatic, or 1 to 4 for the
    /// first to fourth available SDL gamepad.
    /// </summary>
    public int Player1 { get; set; }

    /// <summary>
    /// Gets or sets player 2's gamepad: 0 for automatic (the next available
    /// pad), or 1 to 4.
    /// </summary>
    public int Player2 { get; set; }

    /// <summary>Gets or sets the steering stick dead zone, 0 to 50 percent.</summary>
    public int DeadZonePercent { get; set; }

    /// <summary>
    /// Gets or sets player 2's gun-aim dead zone, 0 to 50 percent. The default
    /// matches the cabinet's original aim stick.
    /// </summary>
    public int AimDeadZonePercent { get; set; } = 12;

    /// <summary>
    /// Gets or sets the analog-trigger press threshold, 0 to 100 percent. The
    /// default matches the cabinet's original trigger point.
    /// </summary>
    public int TriggerThresholdPercent { get; set; } = 25;

    /// <summary>Gets or sets the Start button.</summary>
    public int Start { get; set; } = BindingStart;

    /// <summary>Gets or sets the Service button.</summary>
    public int Service { get; set; } = BindingLeftStick;

    /// <summary>Gets or sets the Coin button.</summary>
    public int Coin { get; set; } = BindingBack;

    /// <summary>Gets or sets the Test button.</summary>
    public int Test { get; set; } = BindingRightStick;

    /// <summary>Gets or sets the gun trigger or other primary action.</summary>
    public int Trigger { get; set; } = BindingRightTrigger;

    /// <summary>Gets or sets the gun body action or other primary button.</summary>
    public int Body { get; set; } = BindingA;

    /// <summary>Gets or sets the weapon change, pedal or secondary button.</summary>
    public int Change { get; set; } = BindingB;

    /// <summary>Gets or sets the reload button.</summary>
    public int Reload { get; set; } = BindingLeftTrigger;

    /// <summary>Gets or sets the card-insert button.</summary>
    public int Card { get; set; } = BindingX;

    /// <summary>Gets or sets the view-change button.</summary>
    public int View { get; set; } = BindingY;

    /// <summary>Gets or sets the gear-up button.</summary>
    public int GearUp { get; set; } = BindingDpadUp;

    /// <summary>Gets or sets the gear-down button.</summary>
    public int GearDown { get; set; } = BindingDpadDown;

    /// <summary>Gets or sets Ollie King's left grab.</summary>
    public int GrabLeft { get; set; } = BindingA;

    /// <summary>Gets or sets Ollie King's right grab.</summary>
    public int GrabRight { get; set; } = BindingB;

    /// <summary>Gets or sets Ollie King's board-front action.</summary>
    public int BoardFront { get; set; } = BindingRightTrigger;

    /// <summary>Gets or sets Ollie King's board-rear action.</summary>
    public int BoardRear { get; set; } = BindingLeftTrigger;

    /// <summary>Gets or sets Gundam's left trigger.</summary>
    public int LeftTrigger { get; set; } = BindingRightTrigger;

    /// <summary>Gets or sets Gundam's left button.</summary>
    public int LeftButton { get; set; } = BindingA;

    /// <summary>Gets or sets Gundam's right trigger.</summary>
    public int RightTrigger { get; set; } = BindingLeftTrigger;

    /// <summary>Gets or sets Gundam's right button.</summary>
    public int RightButton { get; set; } = BindingB;

    /// <summary>Gets or sets Gundam's pedal.</summary>
    public int Pedal { get; set; } = BindingLeftTrigger;

    /// <summary>Creates an independent copy.</summary>
    /// <returns>The copy.</returns>
    public ChihiroGamepadSettings Clone()
    {
        return (ChihiroGamepadSettings)MemberwiseClone();
    }

    /// <summary>Clamps values loaded from disk.</summary>
    public void Normalize()
    {
        Player1 = Math.Clamp(Player1, 0, 4);
        Player2 = Math.Clamp(Player2, 0, 4);
        DeadZonePercent = Math.Clamp(DeadZonePercent, 0, 50);
        AimDeadZonePercent = Math.Clamp(AimDeadZonePercent, 0, 50);
        TriggerThresholdPercent = Math.Clamp(TriggerThresholdPercent, 0, 100);
        Start = Clamp(Start);
        Service = Clamp(Service);
        Coin = Clamp(Coin);
        Test = Clamp(Test);
        Trigger = Clamp(Trigger);
        Body = Clamp(Body);
        Change = Clamp(Change);
        Reload = Clamp(Reload);
        Card = Clamp(Card);
        View = Clamp(View);
        GearUp = Clamp(GearUp);
        GearDown = Clamp(GearDown);
        GrabLeft = Clamp(GrabLeft);
        GrabRight = Clamp(GrabRight);
        BoardFront = Clamp(BoardFront);
        BoardRear = Clamp(BoardRear);
        LeftTrigger = Clamp(LeftTrigger);
        LeftButton = Clamp(LeftButton);
        RightTrigger = Clamp(RightTrigger);
        RightButton = Clamp(RightButton);
        Pedal = Clamp(Pedal);
    }

    /// <summary>Returns true for an unbound, button or trigger binding.</summary>
    /// <param name="value">Candidate binding.</param>
    /// <returns>True when the core can use it.</returns>
    public static bool IsValidBinding(int value)
    {
        return value == BindingNone
               || value is >= BindingA and <= BindingDpadRight
               || value is BindingRightTrigger or BindingLeftTrigger;
    }

    private static int Clamp(int value)
    {
        return IsValidBinding(value) ? value : BindingNone;
    }
}
