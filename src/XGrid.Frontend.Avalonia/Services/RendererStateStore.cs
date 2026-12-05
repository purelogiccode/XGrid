using System;
using System.IO;
using System.Text.Json;
using Serilog;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// The last known Vulkan launch result for this host. AUTO uses it to avoid
/// retrying a device that just failed; an explicit Vulkan launch that reaches
/// the running state clears the marker again.
/// </summary>
/// <param name="VulkanFailed">True when the last Vulkan launch fell back.</param>
/// <param name="Reason">The core's fallback message, or an empty string.</param>
public sealed record RendererState(bool VulkanFailed, string Reason)
{
    /// <summary>Gets the state used when no result has been recorded yet.</summary>
    public static RendererState Unknown { get; } = new(false, string.Empty);
}

/// <summary>
/// Persists the last Vulkan launch result beside <c>settings.json</c>. The file
/// is small and host-local: moving the user data folder starts AUTO fresh.
/// </summary>
internal static class RendererStateStore
{
    private const int CurrentVersion = 1;
    private const string FileName = "renderer-state.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Loads the state from the per-user data folder.</summary>
    public static RendererState Load()
    {
        return Load(SettingsStore.ResolveDirectory());
    }

    /// <summary>Loads the state from an explicit folder (tests and tools).</summary>
    internal static RendererState Load(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        string path = Path.Combine(directory, FileName);
        try
        {
            if (!File.Exists(path))
            {
                return RendererState.Unknown;
            }

            StateFile? state = JsonSerializer.Deserialize<StateFile>(
                File.ReadAllText(path), JsonOptions);
            if (state is null || state.Version < 1)
            {
                return RendererState.Unknown;
            }

            return new RendererState(
                state.VulkanFailed,
                state.Reason ?? string.Empty);
        }
        catch (Exception exception) when (exception is IOException
                                              or JsonException
                                              or UnauthorizedAccessException)
        {
            Log.Debug(exception, "The renderer state could not be read");
            return RendererState.Unknown;
        }
    }

    /// <summary>Records that a Vulkan launch reached the running state.</summary>
    public static void MarkVulkanReady()
    {
        Save(SettingsStore.ResolveDirectory(), false, string.Empty);
    }

    /// <summary>Records that a Vulkan launch fell back.</summary>
    /// <param name="reason">The core's fallback message.</param>
    public static void MarkVulkanFailed(string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        Save(SettingsStore.ResolveDirectory(), true, reason);
    }

    /// <summary>Saves the state into an explicit folder (tests and tools).</summary>
    internal static void Save(string directory, bool vulkanFailed, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        try
        {
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, FileName);
            string temporary = path + ".tmp";
            var state = new StateFile
            {
                Version = CurrentVersion,
                VulkanFailed = vulkanFailed,
                Reason = reason,
                UpdatedUtc = DateTimeOffset.UtcNow,
            };
            File.WriteAllText(
                temporary,
                JsonSerializer.Serialize(state, JsonOptions));
            File.Move(temporary, path, true);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException)
        {
            Log.Warning(exception, "The renderer state could not be written");
        }
    }

    private sealed class StateFile
    {
        public int Version { get; set; }

        public bool VulkanFailed { get; set; }

        public string? Reason { get; set; }

        public DateTimeOffset UpdatedUtc { get; set; }
    }
}
