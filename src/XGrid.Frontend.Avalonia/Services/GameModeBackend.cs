using System;
using System.Runtime.InteropServices;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>Selects the host GameMode backend.</summary>
internal static class GameModeBackend
{
    /// <summary>Creates the backend for the current operating system.</summary>
    /// <returns>The Linux GameMode backend, or a no-op backend elsewhere.</returns>
    internal static IGameModeBackend CreateDefault()
    {
        return OperatingSystem.IsLinux() ? new LinuxGameModeBackend() : new NullBackend();
    }

    private sealed class NullBackend : IGameModeBackend
    {
        public bool TryStart()
        {
            return false;
        }

        public void Stop()
        {
        }

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// Loads the Feral GameMode client library and calls its request entry
    /// points. A missing library or daemon is a silent no-op outside debug
    /// logging, so the option is safe on every Linux desktop.
    /// </summary>
    private sealed class LinuxGameModeBackend : IGameModeBackend
    {
        private const string Library0 = "libgamemode.so.0";
        private const string Library = "libgamemode.so";

        private IntPtr _library;
        private GameModeRequestDelegate? _start;
        private GameModeRequestDelegate? _end;

        public LinuxGameModeBackend()
        {
            if (!TryLoad(Library0, out _library) && !TryLoad(Library, out _library))
            {
                Log.Debug("Feral GameMode library is not installed");
                return;
            }

            if (NativeLibrary.TryGetExport(_library, "gamemode_request_start", out IntPtr start)
                && NativeLibrary.TryGetExport(_library, "gamemode_request_end", out IntPtr end))
            {
                _start = Marshal.GetDelegateForFunctionPointer<GameModeRequestDelegate>(start);
                _end = Marshal.GetDelegateForFunctionPointer<GameModeRequestDelegate>(end);
                return;
            }

            Log.Warning("The Feral GameMode library does not expose the request entry points");
            NativeLibrary.Free(_library);
            _library = IntPtr.Zero;
        }

        public bool TryStart()
        {
            if (_start is null)
            {
                return false;
            }

            int status = _start();
            if (status == 0)
            {
                return true;
            }

            Log.Debug("Feral GameMode request was refused with status {Status}", status);
            return false;
        }

        public void Stop()
        {
            if (_end is null)
            {
                return;
            }

            int status = _end();
            if (status != 0)
            {
                Log.Debug("Feral GameMode release returned status {Status}", status);
            }
        }

        public void Dispose()
        {
            _start = null;
            _end = null;
            if (_library != IntPtr.Zero)
            {
                NativeLibrary.Free(_library);
                _library = IntPtr.Zero;
            }
        }

        private static bool TryLoad(string name, out IntPtr handle)
        {
            return NativeLibrary.TryLoad(name, out handle);
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GameModeRequestDelegate();
    }
}
