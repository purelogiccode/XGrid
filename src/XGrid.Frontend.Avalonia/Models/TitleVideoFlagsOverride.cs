using System;

namespace XGrid.Frontend.Avalonia.Models;

/// <summary>
/// Nullable EEPROM video flags for one title. A null member inherits the global
/// console profile; a set member replaces that flag for this launch only.
/// </summary>
public sealed class TitleVideoFlagsOverride
{
    /// <summary>
    /// Gets or sets the per-title video aspect: <c>normal</c>,
    /// <c>widescreen</c> or <c>letterbox</c>.
    /// </summary>
    public string? Aspect { get; set; }

    /// <summary>Gets or sets a value indicating whether 480p is reported to the game.</summary>
    public bool? Hdtv480p { get; set; }

    /// <summary>Gets or sets a value indicating whether 720p is reported to the game.</summary>
    public bool? Hdtv720p { get; set; }

    /// <summary>Gets or sets a value indicating whether 1080i is reported to the game.</summary>
    public bool? Hdtv1080i { get; set; }

    /// <summary>Gets or sets a value indicating whether PAL-60 is reported to the game.</summary>
    public bool? Pal60 { get; set; }

    /// <summary>Creates an independent copy of this delta.</summary>
    public TitleVideoFlagsOverride Clone()
    {
        return new TitleVideoFlagsOverride
        {
            Aspect = Aspect,
            Hdtv480p = Hdtv480p,
            Hdtv720p = Hdtv720p,
            Hdtv1080i = Hdtv1080i,
            Pal60 = Pal60,
        };
    }

    /// <summary>Returns true when this delta carries no value at all.</summary>
    public bool IsEmpty =>
        Aspect is null
        && Hdtv480p is null
        && Hdtv720p is null
        && Hdtv1080i is null
        && Pal60 is null;

    /// <summary>Drops values this build does not implement.</summary>
    public void Normalize()
    {
        Aspect = NullSafe.Text(Aspect).Trim().ToLowerInvariant() switch
        {
            EepromSettings.VideoAspectNormal => EepromSettings.VideoAspectNormal,
            EepromSettings.VideoAspectWidescreen => EepromSettings.VideoAspectWidescreen,
            EepromSettings.VideoAspectLetterbox => EepromSettings.VideoAspectLetterbox,
            _ => null,
        };
    }

    /// <summary>Applies every set flag to a target EEPROM profile.</summary>
    /// <param name="target">Destination EEPROM profile.</param>
    public void ApplyTo(EepromSettings target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (Aspect is { } aspect)
        {
            target.VideoAspect = aspect;
        }

        if (Hdtv480p is { } hdtv480p)
        {
            target.Video480p = hdtv480p ? EepromSettings.FlagOn : EepromSettings.FlagOff;
        }

        if (Hdtv720p is { } hdtv720p)
        {
            target.Video720p = hdtv720p ? EepromSettings.FlagOn : EepromSettings.FlagOff;
        }

        if (Hdtv1080i is { } hdtv1080i)
        {
            target.Video1080i = hdtv1080i ? EepromSettings.FlagOn : EepromSettings.FlagOff;
        }

        if (Pal60 is { } pal60)
        {
            target.VideoPal60 = pal60 ? EepromSettings.FlagOn : EepromSettings.FlagOff;
        }
    }
}
