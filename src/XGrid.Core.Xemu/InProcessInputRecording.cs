using System;

namespace XGrid.Core.Xemu;

/// <summary>
/// Input recording and replay for the in-process core. The pad stream, file
/// writer and virtual-time replay clock live in the core; this type maps the
/// ABI status codes and error text into the shell's vocabulary.
/// </summary>
public sealed class InProcessInputRecording : ICoreInputRecording
{
    private readonly XemuInProcessCore _core;

    /// <summary>Creates the service for one loaded core.</summary>
    /// <param name="core">In-process core.</param>
    public InProcessInputRecording(XemuInProcessCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        _core = core;
    }

    /// <inheritdoc />
    public bool IsRecording => _core.IsInputRecording;

    /// <inheritdoc />
    public bool IsPlaying => _core.InputPlayState != CoreInputPlayState.Idle;

    /// <inheritdoc />
    public bool IsFinished => _core.InputPlayState == CoreInputPlayState.Finished;

    /// <inheritdoc />
    public string Error => _core.InputRecordingError;

    /// <inheritdoc />
    public bool TryStartRecording(string path, out string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Describe(_core.InputRecordStart(path), out problem);
    }

    /// <inheritdoc />
    public void StopRecording()
    {
        _core.InputRecordStop();
    }

    /// <inheritdoc />
    public bool TryStartPlayback(string path, out string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Describe(_core.InputPlayStart(path), out problem);
    }

    /// <inheritdoc />
    public void StopPlayback()
    {
        _core.InputPlayStop();
    }

    private bool Describe(int status, out string problem)
    {
        if (status == 0)
        {
            problem = string.Empty;
            return true;
        }

        problem = status switch
        {
            -2 => "Stop the current input recording or replay first.",
            -1 when !_core.IsRunning => "The emulator is not running.",
            _ => DescribeError(status),
        };
        return false;
    }

    private string DescribeError(int status)
    {
        string error = _core.InputRecordingError;
        if (!string.IsNullOrWhiteSpace(error))
        {
            return error;
        }

        return $"The emulator refused the input request (status {status}).";
    }
}
