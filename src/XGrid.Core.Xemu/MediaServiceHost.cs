using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace XGrid.Core.Xemu;

/// <summary>
/// Runs the core in its machine-less media service mode for library scans and
/// pre-launch identity. The service answers <c>MEDIA PROBE</c> and
/// <c>MEDIA BROWSE</c> over the same token-authenticated control channel as a
/// session, without creating a guest, a display or a window.
/// </summary>
/// <remarks>
/// One host process serves many probes. Start it lazily, keep it for the shell
/// lifetime and dispose it on exit; a failed start is reported once and the
/// caller falls back to the managed reader.
/// </remarks>
public sealed class MediaServiceHost : IDisposable
{
    private readonly string _corePath;
    private readonly string _workingDirectory;
    private readonly Lock _gate = new();
    private readonly Lock _logGate = new();
    private readonly System.Collections.Generic.Queue<string> _logLines = new();
    private Process? _process;
    private CoreControlClient? _client;
    private RemoteMedia? _media;
    private string _portFile = string.Empty;
    private string _token = string.Empty;
    private bool _started;
    private bool _disposed;

    /// <summary>Creates a host for one core executable.</summary>
    /// <param name="corePath">Path to the XGrid core.</param>
    /// <param name="workingDirectory">Directory for the port file and logs.</param>
    public MediaServiceHost(string corePath, string workingDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(corePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        _corePath = Path.GetFullPath(corePath);
        _workingDirectory = Path.GetFullPath(workingDirectory);
    }

    /// <summary>Gets a value indicating whether the service has started.</summary>
    public bool IsStarted
    {
        get
        {
            lock (_gate)
            {
                return _started;
            }
        }
    }

    /// <summary>Starts the service process and connects to its control channel.</summary>
    /// <param name="problem">Receives the reason the service could not start.</param>
    /// <returns>True when the control channel is ready.</returns>
    public bool TryStart(out string problem)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return StartLocked(out problem);
        }
    }

    private bool StartLocked(out string problem)
    {
        if (_started)
        {
            if (ProcessAliveLocked())
            {
                problem = string.Empty;
                return true;
            }

            // The service process died. Drop the stale control client and
            // start a fresh one instead of failing every later probe.
            _client?.Dispose();
            _client = null;
            _media = null;
            DisposeProcess();
            DeleteControlFiles();
            _started = false;
        }

        if (!File.Exists(_corePath))
        {
            problem = "The emulator binary was not found: " + _corePath;
            return false;
        }

        try
        {
            Directory.CreateDirectory(_workingDirectory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problem = "The media service folder could not be created: " + exception.Message;
            return false;
        }

        _portFile = Path.Combine(_workingDirectory, "media-service.port");
        _token = Guid.NewGuid().ToString("N");
        DeleteControlFiles();

        var startInfo = new ProcessStartInfo(_corePath)
        {
            WorkingDirectory = _workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        startInfo.ArgumentList.Add("-media-service");
        startInfo.Environment[XemuMediaService.ControlFileVariable] = _portFile;
        startInfo.Environment[XemuMediaService.TokenVariable] = _token;

        try
        {
            _process = Process.Start(startInfo);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidOperationException)
        {
            problem = "The media service could not start: " + exception.Message;
            return false;
        }

        if (_process is null)
        {
            problem = "The media service did not start.";
            return false;
        }

        _process.ErrorDataReceived += (_, args) => RememberLog(args.Data);
        _process.OutputDataReceived += (_, args) => RememberLog(args.Data);
        _process.BeginErrorReadLine();
        _process.BeginOutputReadLine();

        bool portReady = false;
        var deadline = Environment.TickCount64 + 15_000;
        while (Environment.TickCount64 < deadline)
        {
            if (_process.HasExited)
            {
                problem = "The media service exited with code "
                    + _process.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + " before it was ready."
                    + DescribeLog();
                _process.Dispose();
                _process = null;
                return false;
            }

            if (File.Exists(_portFile))
            {
                try
                {
                    string text = File.ReadAllText(_portFile).Trim();
                    if (int.TryParse(
                            text,
                            System.Globalization.NumberStyles.Integer,
                            System.Globalization.CultureInfo.InvariantCulture,
                            out int port)
                        && port is > 0 and <= 65535)
                    {
                        portReady = true;
                        break;
                    }
                }
                catch (IOException)
                {
                    // The core is still writing the file; retry.
                }
            }

            Thread.Sleep(50);
        }

        if (!portReady)
        {
            problem = "The media service did not open its control channel.";
            DisposeProcess();
            return false;
        }

        _client = new CoreControlClient(_portFile, _token);
        _media = new RemoteMedia(_client);
        _started = true;
        problem = string.Empty;
        return true;
    }

    /// <summary>Identifies a disc image or loose executable through the service.</summary>
    /// <param name="path">Image path.</param>
    /// <param name="info">Receives the probe result.</param>
    /// <param name="problem">Receives why the probe could not be completed.</param>
    /// <returns>True when the service returned a successful probe.</returns>
    public bool TryProbe(string path, out CoreMediaInfo? info, out string problem)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!StartLocked(out problem))
            {
                info = null;
                return false;
            }

            return _media!.TryProbe(path, out info, out problem);
        }
    }

    /// <summary>Lists one directory of a disc or FATX memory-unit image.</summary>
    /// <param name="path">Image path.</param>
    /// <param name="indices">Directory indices from the previous listing; empty for the root.</param>
    /// <param name="listing">Receives the listing.</param>
    /// <param name="problem">Receives why the browse could not be completed.</param>
    /// <returns>True when the service returned a successful listing.</returns>
    public bool TryBrowse(
        string path,
        System.Collections.Generic.IReadOnlyList<int> indices,
        out CoreMediaListing? listing,
        out string problem)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!StartLocked(out problem))
            {
                listing = null;
                return false;
            }

            return _media!.TryBrowse(path, indices, out listing, out problem);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _client?.Dispose();
            _client = null;
            _media = null;
            DisposeProcess();
            DeleteControlFiles();
            TryDeleteEmptyDirectory();
        }
    }

    private bool ProcessAliveLocked()
    {
        if (_process is null)
        {
            return false;
        }

        try
        {
            return !_process.HasExited;
        }
        catch (Exception exception) when (exception is InvalidOperationException
                                              or System.ComponentModel.Win32Exception)
        {
            // The process handle was released or the process cannot be
            // queried; treat it as dead so the next start recreates it.
            return false;
        }
    }

    private void DisposeProcess()
    {
        if (_process is null)
        {
            return;
        }

        try
        {
            if (!_process.HasExited)
            {
                _process.Kill();
                _process.WaitForExit(5000);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException
                                              or System.ComponentModel.Win32Exception
                                              or NotSupportedException)
        {
            // The process already exited, or this host cannot terminate it.
        }
        finally
        {
            _process.Dispose();
            _process = null;
        }
    }

    private void RememberLog(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        lock (_logGate)
        {
            _logLines.Enqueue(line);
            while (_logLines.Count > 20)
            {
                _logLines.Dequeue();
            }
        }
    }

    private string DescribeLog()
    {
        lock (_logGate)
        {
            return _logLines.Count == 0
                ? string.Empty
                : ": " + string.Join(" / ", _logLines);
        }
    }

    private void DeleteControlFiles()
    {
        if (_portFile.Length != 0)
        {
            TryDelete(_portFile);
            TryDelete(_portFile + ".http");
        }
    }

    private void TryDeleteEmptyDirectory()
    {
        try
        {
            Directory.Delete(_workingDirectory, recursive: false);
        }
        catch (IOException)
        {
            // The folder is shared or still has files; leave it alone.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Names shared by the shell and the core's machine-less media mode.</summary>
internal static class XemuMediaService
{
    /// <summary>Environment variable that receives the control port file.</summary>
    internal const string ControlFileVariable = "XGRID_CONTROL_FILE";

    /// <summary>Environment variable that receives the per-launch token.</summary>
    internal const string TokenVariable = "XGRID_CONTROL_TOKEN";
}
