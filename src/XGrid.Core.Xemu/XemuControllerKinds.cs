using System.Collections.Generic;

namespace XGrid.Core.Xemu;

/// <summary>
/// The emulated controller kinds selectable for each of the four Xbox ports
/// and their QEMU USB XID driver names.
/// </summary>
public static class XemuControllerKinds
{
    /// <summary>The Xbox Controller (Duke) gamepad.</summary>
    public const string Gamepad = "gamepad";

    /// <summary>The smaller Xbox Controller S gamepad.</summary>
    public const string ControllerS = "controller_s";

    /// <summary>An Xbox steering-wheel controller (XID subtype 0x10).</summary>
    public const string SteeringWheel = "steering_wheel";

    /// <summary>An Xbox light gun (XID subtype 0x50).</summary>
    public const string LightGun = "light_gun";

    /// <summary>A Capcom Steel Battalion controller (XID type 0x80).</summary>
    public const string SteelBattalion = "steel_battalion";

    /// <summary>The number of controller ports (and entries in a port array).</summary>
    public const int PortCount = 4;

    private static readonly string[] KindList =
    [
        Gamepad,
        ControllerS,
        SteeringWheel,
        LightGun,
        SteelBattalion,
    ];

    /// <summary>Every controller kind, in the order the settings UI lists them.</summary>
    public static IReadOnlyList<string> All { get; } = KindList;

    /// <summary>Returns a fresh four-port default array using the Duke gamepad.</summary>
    public static string[] Defaults()
    {
        return [Gamepad, Gamepad, Gamepad, Gamepad];
    }

    /// <summary>Normalizes one stored controller kind, falling back to the Duke gamepad.</summary>
    /// <param name="kind">Stored key.</param>
    /// <returns>A canonical key.</returns>
    public static string Normalize(string? kind)
    {
        string value = kind?.Trim().ToLowerInvariant() ?? string.Empty;
        return value switch
        {
            Gamepad => Gamepad,
            ControllerS => ControllerS,
            SteeringWheel => SteeringWheel,
            LightGun => LightGun,
            SteelBattalion => SteelBattalion,
            _ => Gamepad,
        };
    }

    /// <summary>Returns true when a stored key names a supported controller kind.</summary>
    /// <param name="kind">Stored key.</param>
    public static bool IsValid(string? kind)
    {
        string value = kind?.Trim().ToLowerInvariant() ?? string.Empty;
        return value is Gamepad or ControllerS or SteeringWheel or LightGun or SteelBattalion;
    }

    /// <summary>Normalizes a four-entry port array, filling missing entries with the Duke gamepad.</summary>
    /// <param name="kinds">Stored controller kinds, or null.</param>
    /// <returns>A four-entry canonical array.</returns>
    public static string[] NormalizePorts(string[]? kinds)
    {
        var result = Defaults();
        if (kinds is null)
        {
            return result;
        }

        for (int port = 0; port < result.Length && port < kinds.Length; port++)
        {
            result[port] = Normalize(kinds[port]);
        }

        return result;
    }

    /// <summary>Returns the QEMU USB XID driver name for one controller kind.</summary>
    /// <param name="kind">Controller kind key.</param>
    /// <returns>The QEMU device type name.</returns>
    public static string DriverName(string? kind)
    {
        return Normalize(kind) switch
        {
            ControllerS => "usb-xbox-gamepad-s",
            SteeringWheel => "usb-xbox-wheel",
            LightGun => "usb-xbox-lightgun",
            SteelBattalion => "usb-xbox-steel-battalion",
            _ => "usb-xbox-gamepad",
        };
    }
}
