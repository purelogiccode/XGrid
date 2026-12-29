using System;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>A host facility that can request a game performance mode.</summary>
internal interface IGameModeBackend : IDisposable
{
    /// <summary>Starts the performance mode; false when unavailable or refused.</summary>
    /// <returns>True when the request was accepted.</returns>
    bool TryStart();

    /// <summary>Ends the performance mode.</summary>
    void Stop();
}

/// <summary>
/// Requests the Linux Feral GameMode performance profile while a console
/// session runs and releases it when the session ends, the option is turned
/// off or the shell closes. The request sequence follows rpcs3's
/// <c>gamemode_control.cpp</c> (GPL-2.0); the Linux backend loads
/// <c>libgamemode</c> directly.
/// </summary>
public sealed class GameModeGuard : IDisposable
{
    private readonly IGameModeBackend _backend;
    private bool _held;
    private bool _unavailable;
    private bool _disposed;

    /// <summary>Creates a guard backed by the current host platform.</summary>
    public GameModeGuard()
        : this(GameModeBackend.CreateDefault())
    {
    }

    internal GameModeGuard(IGameModeBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        _backend = backend;
    }

    /// <summary>Gets a value indicating whether the GameMode request is active.</summary>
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

        if (_backend.TryStart())
        {
            _held = true;
        }
        else
        {
            // Do not retry (and fail) on every UI tick; the next session or
            // settings change tries again.
            _unavailable = true;
            Log.Debug("Feral GameMode request is not available on this host");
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
        _backend.Stop();
    }
}
