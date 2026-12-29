using System;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>A host facility that keeps the display and system awake.</summary>
internal interface IDisplaySleepBackend : IDisposable
{
    /// <summary>Starts the wake request; false when the host cannot provide one.</summary>
    /// <returns>True when the request is active.</returns>
    bool TryAcquire();

    /// <summary>Ends the wake request.</summary>
    void Release();
}

/// <summary>
/// Keeps the host display awake while a console session runs and releases the
/// request when the session ends, the option is turned off or the shell closes.
/// The platform calls follow the approach rpcs3 uses in its
/// <c>display_sleep_control.cpp</c> (GPL-2.0), implemented here for the shell
/// with the native host facilities and D-Bus on Linux.
/// </summary>
public sealed class DisplaySleepGuard : IDisposable
{
    private readonly IDisplaySleepBackend _backend;
    private bool _held;
    private bool _unavailable;
    private bool _disposed;

    /// <summary>Creates a guard backed by the current host platform.</summary>
    public DisplaySleepGuard()
        : this(DisplaySleepBackend.CreateDefault())
    {
    }

    internal DisplaySleepGuard(IDisplaySleepBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        _backend = backend;
    }

    /// <summary>Gets a value indicating whether the wake request is active.</summary>
    public bool IsActive => _held;

    /// <summary>Updates the request for the current session state.</summary>
    /// <param name="active">True while a console session runs and the option is on.</param>
    public void Update(bool active)
    {
        if (_disposed)
        {
            return;
        }

        if (!active)
        {
            _unavailable = false;
            Release();
            return;
        }

        if (_held || _unavailable)
        {
            return;
        }

        if (_backend.TryAcquire())
        {
            _held = true;
        }
        else
        {
            // Do not retry (and fail) on every UI tick; the next session or
            // settings change tries again.
            _unavailable = true;
            Log.Debug("Display sleep prevention is not available on this host");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Release();
        _disposed = true;
        _backend.Dispose();
    }

    private void Release()
    {
        if (!_held)
        {
            return;
        }

        _held = false;
        _backend.Release();
    }
}
