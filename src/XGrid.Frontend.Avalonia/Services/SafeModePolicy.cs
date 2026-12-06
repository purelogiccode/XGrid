using System;
using XGrid.Core.Xemu;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Decides when the shell offers safe mode and applies the launch overrides it
/// promises: OpenGL and null audio for the next start.
/// </summary>
internal static class SafeModePolicy
{
    /// <summary>The consecutive-crash count that triggers the offer.</summary>
    internal const int OfferThreshold = 2;

    /// <summary>Returns true when the shell should offer safe mode.</summary>
    /// <param name="consecutiveCrashes">Unclean core exits counted by the crash guard.</param>
    internal static bool ShouldOffer(int consecutiveCrashes)
    {
        return consecutiveCrashes >= OfferThreshold;
    }

    /// <summary>Applies the safe-mode renderer and audio overrides.</summary>
    /// <param name="settings">Effective launch settings, not the stored configuration.</param>
    internal static void Apply(EmulatorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Graphics.Renderer = GraphicsSettings.RendererOpenGl;
        settings.Audio.Backend = AudioBackends.None;
    }
}
