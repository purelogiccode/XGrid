using System;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>
/// Xbox Live Communicator (XBLC) headset settings. The headset can occupy one
/// controller expansion slot, and its microphone and earpiece can be disabled
/// or have their gain adjusted independently.
/// </summary>
public sealed class CommunicatorSettings
{
    /// <summary>The default microphone and earpiece gain percentage.</summary>
    public const int DefaultGainPercent = 100;

    /// <summary>The largest supported microphone or earpiece gain percentage.</summary>
    public const int MaxGainPercent = 200;

    /// <summary>The slot value that leaves the headset detached.</summary>
    public const int DetachedSlot = -1;

    /// <summary>Gets the number of controller expansion slots.</summary>
    public const int SlotCount = 8;

    /// <summary>
    /// Gets or sets the player-major controller expansion slot, or
    /// <see cref="DetachedSlot"/> when no headset is attached.
    /// </summary>
    public int Slot { get; set; } = DetachedSlot;

    /// <summary>Gets or sets a value indicating whether the microphone is captured.</summary>
    public bool MicrophoneEnabled { get; set; } = true;

    /// <summary>Gets or sets the microphone gain percentage (0 to 200).</summary>
    public int MicrophoneGainPercent { get; set; } = DefaultGainPercent;

    /// <summary>Gets or sets a value indicating whether the earpiece plays voice output.</summary>
    public bool EarpieceEnabled { get; set; } = true;

    /// <summary>Gets or sets the earpiece volume percentage (0 to 200).</summary>
    public int EarpieceVolumePercent { get; set; } = DefaultGainPercent;

    /// <summary>Creates an independent copy of these settings.</summary>
    /// <returns>A cloned headset configuration.</returns>
    public CommunicatorSettings Clone()
    {
        return new CommunicatorSettings
        {
            Slot = Slot,
            MicrophoneEnabled = MicrophoneEnabled,
            MicrophoneGainPercent = MicrophoneGainPercent,
            EarpieceEnabled = EarpieceEnabled,
            EarpieceVolumePercent = EarpieceVolumePercent,
        };
    }

    /// <summary>Repairs values loaded from disk.</summary>
    public void Normalize()
    {
        Slot = Slot is >= 0 and < SlotCount ? Slot : DetachedSlot;
        MicrophoneGainPercent = Math.Clamp(MicrophoneGainPercent, 0, MaxGainPercent);
        EarpieceVolumePercent = Math.Clamp(EarpieceVolumePercent, 0, MaxGainPercent);
    }
}
