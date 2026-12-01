using System;

namespace XGrid.Core.Xemu;

/// <summary>
/// Recording and instant replay for the in-process core. The encoder and the
/// replay ring live in the core; this type maps the ABI status codes and
/// error text into the shell's vocabulary.
/// </summary>
public sealed class InProcessRecorder : ICoreRecorder
{
    private readonly XemuInProcessCore _core;

    /// <summary>Creates the service for one loaded core.</summary>
    /// <param name="core">In-process core.</param>
    public InProcessRecorder(XemuInProcessCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        _core = core;
    }

    /// <inheritdoc />
    public string FileExtension => _core.RecordingFileExtension;

    /// <inheritdoc />
    public bool IsRecording => _core.IsRecording;

    /// <inheritdoc />
    public bool IsReplayActive => _core.IsReplayActive;

    /// <inheritdoc />
    public int ReplayFrameCount => _core.ReplayFrameCount;

    /// <inheritdoc />
    public string Error => _core.RecordError;

    /// <inheritdoc />
    public bool TryStart(string path, int fps, int quality, out string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Describe(_core.RecordStart(path, fps, quality), out problem);
    }

    /// <inheritdoc />
    public void Stop()
    {
        _core.RecordStop();
    }

    /// <inheritdoc />
    public bool TryStartReplay(int seconds, int fps, int quality, out string problem)
    {
        return Describe(_core.ReplayStart(seconds, fps, quality), out problem);
    }

    /// <inheritdoc />
    public void StopReplay()
    {
        _core.ReplayStop();
    }

    /// <inheritdoc />
    public bool TrySaveReplay(string path, out string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        int status = _core.ReplaySave(path);
        if (status == 0)
        {
            problem = string.Empty;
            return true;
        }

        problem = DescribeError(status);
        return false;
    }

    private bool Describe(int status, out string problem)
    {
        if (status == 0)
        {
            problem = string.Empty;
            return true;
        }

        problem = status == -2
            ? "Recording supports 1 to 120 frames per second and quality 1 to 100, with up to 120 seconds of replay."
            : status == -1 && !_core.IsRunning
                ? "The emulator is not running."
                : DescribeError(status);
        return false;
    }

    private string DescribeError(int status)
    {
        string error = _core.RecordError;
        if (!string.IsNullOrWhiteSpace(error))
        {
            return error;
        }

        return $"The emulator refused the recording request (status {status}).";
    }
}
