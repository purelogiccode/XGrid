using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using XGrid.Core.Xemu;

namespace XGrid.Testing;

/// <summary>One core-owned screenshot requested at an elapsed time or guest flip.</summary>
internal sealed record TestCapture
{
    public string Label { get; init; } = string.Empty;

    public double? AtSeconds { get; init; }

    public long? AtGuestFrame { get; init; }
}

/// <summary>One scripted pad press.</summary>
internal sealed record TestPress
{
    public string Button { get; init; } = string.Empty;

    [JsonIgnore]
    public uint Buttons { get; init; }

    public double? AtSeconds { get; init; }

    public long? AtGuestFrame { get; init; }

    public int HoldMilliseconds { get; init; } = 150;

    public int Pad { get; init; } = -1;
}

/// <summary>
/// One core-side recording window inside a headless scenario. The core encodes
/// the picture and audio; the runner only sends the destination path and
/// settings over the control channel.
/// </summary>
internal sealed record TestRecording
{
    public double? StartAtSeconds { get; init; }

    public long? StartAtGuestFrame { get; init; }

    public double DurationSeconds { get; init; } = 20;

    public int Fps { get; init; } = 60;

    public int Quality { get; init; } = 80;

    public string Encoder { get; init; } = RecordingEncoders.Auto;
}

/// <summary>One validated scripted test scenario.</summary>
internal sealed record TestScenario
{
    internal const string BuiltInName = TestRunRequest.RenderSmokeScenario;

    internal const string GameplayProofName = TestRunRequest.GameplayProofScenario;

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        IncludeFields = true,
    };

    public string Name { get; init; } = BuiltInName;

    public string Description { get; init; } = string.Empty;

    public string Renderer { get; init; } = "OPENGL";

    public int SurfaceScale { get; init; } = 1;

    public string Filtering { get; init; } = "nearest";

    public string PresentationFilter { get; init; } = XemuPresentationFilter.Nearest;

    public string Audio { get; init; } = "none";

    public string AudioDevice { get; init; } = string.Empty;

    public string StartupSize { get; init; } = "640x480";

    public double MaxSeconds { get; init; } = 120;

    public bool StopAfterLastCapture { get; init; } = true;

    public bool RequireRendered { get; init; } = true;

    public long? StopAtGuestFrame { get; init; }

    public IReadOnlyList<TestCapture> Captures { get; init; } = [];

    public IReadOnlyList<TestPress> Presses { get; init; } = [];

    public IReadOnlyList<TestCapture> RetryCaptures { get; init; } = [];

    public TestRecording? Recording { get; init; }

    internal static TestScenario RenderSmoke { get; } = new()
    {
        Name = BuiltInName,
        Description = "Render smoke test: OpenGL, 1x, nearest filtering, no audio, core screenshots at 20s and 30s with 45s/60s retry captures.",
        Renderer = "OPENGL",
        SurfaceScale = 1,
        Filtering = "nearest",
        PresentationFilter = XemuPresentationFilter.Nearest,
        Audio = "none",
        MaxSeconds = 120,
        Captures =
        [
            new TestCapture { Label = "20s", AtSeconds = 20 },
            new TestCapture { Label = "30s", AtSeconds = 30 },
        ],
        RetryCaptures =
        [
            new TestCapture { Label = "45s", AtSeconds = 45 },
            new TestCapture { Label = "60s", AtSeconds = 60 },
        ],
    };

    internal static TestScenario GameplayProof { get; } = new()
    {
        Name = GameplayProofName,
        Description = "Gameplay proof: headless OpenGL, 1x, nearest filtering, scripted inputs, one core-encoded 3-minute video from 18s to 198s, and core screenshots at 200s and 202s.",
        Renderer = "OPENGL",
        SurfaceScale = 1,
        Filtering = "nearest",
        PresentationFilter = XemuPresentationFilter.Nearest,
        Audio = "none",
        MaxSeconds = 240,
        Captures =
        [
            new TestCapture { Label = "200s", AtSeconds = 200 },
            new TestCapture { Label = "202s", AtSeconds = 202 },
        ],
        Presses =
        [
            new TestPress { Button = "start", Buttons = 1u << 9, AtSeconds = 21, HoldMilliseconds = 250 },
            new TestPress { Button = "a", Buttons = 1u << 0, AtSeconds = 23.5, HoldMilliseconds = 200 },
            new TestPress { Button = "a", Buttons = 1u << 0, AtSeconds = 26, HoldMilliseconds = 200 },
            new TestPress { Button = "start", Buttons = 1u << 9, AtSeconds = 28.5, HoldMilliseconds = 250 },
            new TestPress { Button = "a", Buttons = 1u << 0, AtSeconds = 31, HoldMilliseconds = 200 },
            new TestPress { Button = "a", Buttons = 1u << 0, AtSeconds = 33.5, HoldMilliseconds = 200 },
            new TestPress { Button = "dright", Buttons = 1u << 6, AtSeconds = 36, HoldMilliseconds = 250 },
            new TestPress { Button = "a", Buttons = 1u << 0, AtSeconds = 38.5, HoldMilliseconds = 200 },
            new TestPress { Button = "start", Buttons = 1u << 9, AtSeconds = 41, HoldMilliseconds = 250 },
        ],
        Recording = new TestRecording
        {
            StartAtSeconds = 18,
            DurationSeconds = 180,
            Fps = 60,
            Quality = 80,
            Encoder = RecordingEncoders.Auto,
        },
    };

    internal static TestScenario Load(string spec)
    {
        if (string.IsNullOrWhiteSpace(spec)
            || string.Equals(spec.Trim(), BuiltInName, StringComparison.OrdinalIgnoreCase))
        {
            return RenderSmoke;
        }

        if (string.Equals(spec.Trim(), GameplayProofName, StringComparison.OrdinalIgnoreCase))
        {
            return GameplayProof;
        }

        string path;
        try
        {
            path = Path.GetFullPath(spec.Trim());
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ScenarioException($"The scenario path is not valid: {spec}");
        }

        if (!File.Exists(path))
        {
            throw new ScenarioException(
                $"The scenario was not found: {spec}. Use '{BuiltInName}', '{GameplayProofName}' or a JSON scenario file.");
        }

        ScenarioFile? file;
        try
        {
            file = JsonSerializer.Deserialize<ScenarioFile>(File.ReadAllText(path), ReadOptions);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or JsonException
                                              or NotSupportedException)
        {
            throw new ScenarioException($"The scenario could not be read: {exception.Message}");
        }

        if (file is null)
        {
            throw new ScenarioException("The scenario file is empty.");
        }

        return Validate(file);
    }

    internal TestScenario WithOverrides(TestRunRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        TestRecording? recording = Recording;
        if (recording is not null)
        {
            recording = recording with
            {
                StartAtSeconds = request.RecordingStartSeconds ?? recording.StartAtSeconds,
                StartAtGuestFrame = request.RecordingStartSeconds is not null
                    ? null
                    : recording.StartAtGuestFrame,
                DurationSeconds = request.RecordingDurationSeconds ?? recording.DurationSeconds,
                Fps = request.RecordingFps ?? recording.Fps,
                Quality = request.RecordingQuality ?? recording.Quality,
                Encoder = request.RecordingEncoder is { } encoder
                    ? encoder.Trim().ToLowerInvariant()
                    : recording.Encoder,
            };
        }

        var scenario = this with
        {
            Renderer = request.Renderer ?? Renderer,
            SurfaceScale = request.SurfaceScale ?? SurfaceScale,
            Filtering = request.Filtering ?? Filtering,
            PresentationFilter = request.PresentationFilter ?? PresentationFilter,
            Audio = request.AudioBackend ?? Audio,
            AudioDevice = request.AudioDevice ?? AudioDevice,
            MaxSeconds = request.MaxSeconds ?? MaxSeconds,
            Recording = recording,
        };
        var errors = ValidateScenario(scenario);
        if (errors.Count > 0)
        {
            throw new ScenarioException(string.Join(" ", errors));
        }

        return scenario;
    }

    private static TestScenario Validate(ScenarioFile file)
    {
        var scenario = new TestScenario
        {
            Name = string.IsNullOrWhiteSpace(file.Name) ? "custom" : file.Name.Trim(),
            Description = file.Description?.Trim() ?? string.Empty,
            Renderer = file.Renderer ?? "OPENGL",
            SurfaceScale = file.SurfaceScale ?? 1,
            Filtering = file.Filtering ?? "nearest",
            PresentationFilter = file.PresentationFilter ?? XemuPresentationFilter.Nearest,
            Audio = file.Audio ?? "none",
            AudioDevice = file.AudioDevice ?? string.Empty,
            StartupSize = file.StartupSize ?? "640x480",
            MaxSeconds = file.MaxSeconds ?? 120,
            StopAfterLastCapture = file.StopAfterLastCapture ?? true,
            RequireRendered = file.RequireRendered ?? true,
            StopAtGuestFrame = file.StopAtGuestFrame,
            Captures = ParseCaptures(file.Captures, "captures", 0),
            Presses = ParsePresses(file.Presses),
            RetryCaptures = ParseCaptures(file.RetryCaptures, "retryCaptures", 0),
            Recording = ParseRecording(file.Recording),
        };

        var errors = ValidateScenario(scenario);
        if (errors.Count > 0)
        {
            throw new ScenarioException(string.Join(" ", errors));
        }

        return scenario;
    }

    private static List<TestCapture> ParseCaptures(List<CaptureFile>? source, string field, int startIndex)
    {
        var captures = new List<TestCapture>();
        if (source is null)
        {
            return captures;
        }

        for (int index = 0; index < source.Count; index++)
        {
            CaptureFile? item = source[index];
            if (item is null)
            {
                throw new ScenarioException($"{field}[{startIndex + index}] must be an object.");
            }

            double? seconds = item.AtSeconds;
            long? frame = item.AtGuestFrame;
            var triggerErrors = new List<string>();
            ValidateTrigger(seconds, frame, $"{field}[{startIndex + index}]", triggerErrors);
            if (triggerErrors.Count > 0)
            {
                throw new ScenarioException(string.Join(" ", triggerErrors));
            }

            string label = string.IsNullOrWhiteSpace(item.Label)
                ? seconds is { } s
                    ? s.ToString("0.###", CultureInfo.InvariantCulture) + "s"
                    : frame!.Value.ToString(CultureInfo.InvariantCulture) + "f"
                : SafeLabel(item.Label);
            captures.Add(new TestCapture
            {
                Label = label,
                AtSeconds = seconds,
                AtGuestFrame = frame,
            });
        }

        return captures;
    }

    private static List<TestPress> ParsePresses(List<PressFile>? source)
    {
        var presses = new List<TestPress>();
        if (source is null)
        {
            return presses;
        }

        for (int index = 0; index < source.Count; index++)
        {
            PressFile? item = source[index];
            if (item is null)
            {
                throw new ScenarioException($"presses[{index}] must be an object.");
            }

            ValidateTrigger(item.AtSeconds, item.AtGuestFrame, $"presses[{index}]");
            presses.Add(new TestPress
            {
                Button = item.Button?.Trim() ?? string.Empty,
                Buttons = XboxButtons.ParseOrZero(item.Button),
                AtSeconds = item.AtSeconds,
                AtGuestFrame = item.AtGuestFrame,
                HoldMilliseconds = item.HoldMs ?? 150,
                Pad = item.Pad ?? -1,
            });
        }

        return presses;
    }

    private static TestRecording? ParseRecording(RecordingFile? file)
    {
        if (file is null || file.Enabled == false)
        {
            return null;
        }

        if (file.StartAtSeconds is not null && file.StartAtGuestFrame is not null)
        {
            throw new ScenarioException(
                "recording must use only one of startAtSeconds or startAtGuestFrame.");
        }

        return new TestRecording
        {
            StartAtSeconds = file.StartAtSeconds,
            StartAtGuestFrame = file.StartAtGuestFrame,
            DurationSeconds = file.DurationSeconds ?? 20,
            Fps = file.Fps ?? 60,
            Quality = file.Quality ?? 80,
            Encoder = string.IsNullOrWhiteSpace(file.Encoder)
                ? RecordingEncoders.Auto
                : file.Encoder.Trim().ToLowerInvariant(),
        };
    }

    private static List<string> ValidateScenario(TestScenario scenario)
    {
        var errors = new List<string>();
        string renderer = scenario.Renderer.Trim().ToUpperInvariant();
        if (renderer is not ("AUTO" or "OPENGL" or "VULKAN" or "NULL"))
        {
            errors.Add($"The scenario renderer '{scenario.Renderer}' is not AUTO, OPENGL, VULKAN or NULL.");
        }

        if (scenario.SurfaceScale is < 1 or > 8)
        {
            errors.Add("The scenario surfaceScale must be between 1 and 8.");
        }

        if (!string.Equals(scenario.Filtering, "linear", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(scenario.Filtering, "nearest", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("The scenario filtering must be 'linear' or 'nearest'.");
        }

        if (XemuPresentationFilter.ToCoreValue(scenario.PresentationFilter) < 0)
        {
            errors.Add($"The scenario presentationFilter '{scenario.PresentationFilter}' is not a known filter.");
        }

        if (double.IsNaN(scenario.MaxSeconds)
            || double.IsInfinity(scenario.MaxSeconds)
            || scenario.MaxSeconds is < 1 or > 3600)
        {
            errors.Add("The scenario maxSeconds must be between 1 and 3600.");
        }

        if (scenario.StopAtGuestFrame is <= 0)
        {
            errors.Add("The scenario stopAtGuestFrame must be a positive guest frame count.");
        }

        if (scenario.Captures.Count == 0 && (scenario.RequireRendered || scenario.RetryCaptures.Count > 0))
        {
            errors.Add("The scenario needs at least one entry in captures.");
        }

        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (TestCapture capture in scenario.Captures.Concat(scenario.RetryCaptures))
        {
            ValidateTrigger(capture.AtSeconds, capture.AtGuestFrame, $"capture '{capture.Label}'", errors);
            if (string.IsNullOrWhiteSpace(capture.Label)
                || capture.Label is "." or ".."
                || capture.Label.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                errors.Add("Each capture label must be a non-empty file-name-safe token.");
            }
            else if (!labels.Add(capture.Label))
            {
                errors.Add($"The capture label '{capture.Label}' is repeated; labels must be unique.");
            }
        }

        for (int index = 0; index < scenario.Presses.Count; index++)
        {
            TestPress press = scenario.Presses[index];
            ValidateTrigger(press.AtSeconds, press.AtGuestFrame, $"presses[{index}]", errors);
            if (press.Buttons == 0)
            {
                errors.Add($"presses[{index}] button '{press.Button}' is not a recognized button.");
            }

            if (press.HoldMilliseconds is < 1 or > 2_000)
            {
                errors.Add($"presses[{index}] holdMs must be between 1 and 2000.");
            }

            if (press.Pad is < -1 or > 3)
            {
                errors.Add($"presses[{index}] pad must be -1 (all pads) or 0 to 3.");
            }
        }

        foreach (TestCapture capture in scenario.Captures.Concat(scenario.RetryCaptures))
        {
            ValidateTriggerBounds(
                capture.AtSeconds,
                capture.AtGuestFrame,
                $"capture '{capture.Label}'",
                scenario,
                errors);
        }

        for (int index = 0; index < scenario.Presses.Count; index++)
        {
            TestPress press = scenario.Presses[index];
            ValidateTriggerBounds(
                press.AtSeconds,
                press.AtGuestFrame,
                $"presses[{index}]",
                scenario,
                errors);
        }

        if (scenario.Recording is { } recording)
        {
            ValidateRecording(recording, scenario, errors);
        }

        return errors;
    }

    private static void ValidateRecording(
        TestRecording recording,
        TestScenario scenario,
        List<string> errors)
    {
        if (!RecordingEncoders.IsKnown(recording.Encoder))
        {
            errors.Add($"The recording encoder '{recording.Encoder}' is not a known encoder preference.");
        }

        if (recording.Fps is < 1 or > 120)
        {
            errors.Add("The recording fps must be between 1 and 120.");
        }

        if (recording.Quality is < 1 or > 100)
        {
            errors.Add("The recording quality must be between 1 and 100.");
        }

        if (double.IsNaN(recording.DurationSeconds)
            || double.IsInfinity(recording.DurationSeconds)
            || recording.DurationSeconds is < 0.5 or > 3600)
        {
            errors.Add("The recording durationSeconds must be between 0.5 and 3600.");
        }

        if (recording.StartAtSeconds is { } startSeconds)
        {
            if (double.IsNaN(startSeconds)
                || double.IsInfinity(startSeconds)
                || startSeconds <= 0
                || startSeconds > 3600)
            {
                errors.Add("The recording startAtSeconds must be greater than 0 and at most 3600.");
            }
            else if (startSeconds + recording.DurationSeconds > scenario.MaxSeconds)
            {
                errors.Add(
                    $"The recording startAtSeconds plus durationSeconds must not exceed maxSeconds ({scenario.MaxSeconds}).");
            }
        }
        else if (recording.StartAtGuestFrame is { } startFrame)
        {
            if (startFrame <= 0)
            {
                errors.Add("The recording startAtGuestFrame must be a positive guest frame count.");
            }

            if (scenario.StopAtGuestFrame is { } stopFrame && startFrame > stopFrame)
            {
                errors.Add($"The recording startAtGuestFrame must not be after stopAtGuestFrame ({stopFrame}).");
            }

            if (recording.DurationSeconds > scenario.MaxSeconds)
            {
                errors.Add("The recording durationSeconds must not exceed maxSeconds.");
            }
        }
        else if (recording.DurationSeconds > scenario.MaxSeconds)
        {
            errors.Add("The recording durationSeconds must not exceed maxSeconds.");
        }
    }

    private static void ValidateTriggerBounds(
        double? seconds,
        long? frame,
        string context,
        TestScenario scenario,
        List<string> errors)
    {
        if (seconds is { } value && value >= scenario.MaxSeconds)
        {
            errors.Add($"{context} must be before maxSeconds ({scenario.MaxSeconds}).");
        }

        if (scenario.StopAtGuestFrame is { } stopFrame
            && frame is { } guestFrame
            && guestFrame > stopFrame)
        {
            errors.Add($"{context} must not be after stopAtGuestFrame ({stopFrame}).");
        }
    }

    private static void ValidateTrigger(double? seconds, long? frame, string context, List<string>? errors = null)
    {
        if (seconds is null && frame is null)
        {
            AddError(errors, $"{context} needs atSeconds or atGuestFrame.");
            return;
        }

        if (seconds is not null && frame is not null)
        {
            AddError(errors, $"{context} must use only one of atSeconds or atGuestFrame.");
        }

        if (seconds is { } value
            && (double.IsNaN(value) || double.IsInfinity(value) || value <= 0 || value > 3600))
        {
            AddError(errors, $"{context} atSeconds must be greater than 0 and at most 3600.");
        }

        if (frame is <= 0)
        {
            AddError(errors, $"{context} atGuestFrame must be a positive integer.");
        }
    }

    private static void AddError(List<string>? errors, string message)
    {
        if (errors is not null)
        {
            errors.Add(message);
        }
    }

    private static string SafeLabel(string text)
    {
        string trimmed = text.Trim();
        var result = new System.Text.StringBuilder(trimmed.Length);
        foreach (char character in trimmed)
        {
            if (char.IsLetterOrDigit(character) || character is '-' or '_')
            {
                result.Append(character);
            }
            else if (result.Length > 0 && result[^1] != '-')
            {
                result.Append('-');
            }
        }

        return result.Length == 0 ? "capture" : result.ToString().Trim('-');
    }

#pragma warning disable CS0649 // Populated by JSON deserialization.
    private sealed class ScenarioFile
    {
        public string? Name;

        public string? Description;

        public string? Renderer;

        public int? SurfaceScale;

        public string? Filtering;

        public string? PresentationFilter;

        public string? Audio;

        public string? AudioDevice;

        public string? StartupSize;

        public double? MaxSeconds;

        public bool? StopAfterLastCapture;

        public bool? RequireRendered;

        public long? StopAtGuestFrame;

        public List<CaptureFile>? Captures;

        public List<PressFile>? Presses;

        public List<CaptureFile>? RetryCaptures;

        public RecordingFile? Recording;
    }

    private sealed class RecordingFile
    {
        public bool? Enabled;

        public double? StartAtSeconds;

        public long? StartAtGuestFrame;

        public double? DurationSeconds;

        public int? Fps;

        public int? Quality;

        public string? Encoder;
    }

    private sealed class CaptureFile
    {
        public string? Label;

        public double? AtSeconds;

        public long? AtGuestFrame;
    }

    private sealed class PressFile
    {
        public string? Button;

        public double? AtSeconds;

        public long? AtGuestFrame;

        public int? HoldMs;

        public int? Pad;
    }
#pragma warning restore CS0649
}

internal static class XboxButtons
{
    public static uint ParseOrZero(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        uint buttons = 0;
        foreach (string part in text.Split(['+', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            uint mask = part.ToLowerInvariant() switch
            {
                "a" => 1u << 0,
                "b" => 1u << 1,
                "x" => 1u << 2,
                "y" => 1u << 3,
                "dleft" or "left" => 1u << 4,
                "dup" or "up" => 1u << 5,
                "dright" or "right" => 1u << 6,
                "ddown" or "down" => 1u << 7,
                "back" => 1u << 8,
                "start" => 1u << 9,
                "white" => 1u << 10,
                "black" => 1u << 11,
                "l3" or "leftthumb" => 1u << 12,
                "r3" or "rightthumb" => 1u << 13,
                "lt" or "lefttrigger" => 1u << 30,
                "rt" or "righttrigger" => 1u << 31,
                _ => 0u,
            };
            if (mask == 0)
            {
                return 0;
            }

            buttons |= mask;
        }

        return buttons;
    }
}

internal sealed class ScenarioException(string message) : Exception(message);
