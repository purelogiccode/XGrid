using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using XGrid.Frontend.Avalonia.Models;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>
/// Loads <c>compatibility.json</c> and matches a library title to its render
/// smoke-test result. The catalog is looked up in the environment override,
/// the repository/application <c>docs</c> folder and the shell data folder (a
/// cached hosted copy); a stale cache is refreshed in the background from the
/// published GitHub Pages build. Matching prefers the XBE title id, then the
/// image file name, then the catalog display name.
/// </summary>
public sealed class RenderTestCatalog
{
    /// <summary>The published catalog used when no local copy is available.</summary>
    public const string HostedCatalogUrl =
        "https://purelogiccode.github.io/XGrid/compatibility.json";

    /// <summary>The environment variable that overrides catalog discovery.</summary>
    public const string OverrideEnvironmentVariable = "XGRID_COMPATIBILITY_JSON";

    private const int MaxWalkDepth = 8;

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    private readonly Dictionary<uint, RenderTestResult> _byTitleId = [];
    private readonly Dictionary<string, RenderTestResult> _byFileName =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RenderTestResult> _byName =
        new(StringComparer.OrdinalIgnoreCase);

    private RenderTestCatalog()
    {
    }

    /// <summary>Gets an empty catalog; every lookup returns null.</summary>
    public static RenderTestCatalog Empty { get; } = new();

    /// <summary>Gets the number of loaded results.</summary>
    public int Count => Math.Max(_byTitleId.Count, _byName.Count);

    /// <summary>Gets the file the catalog was loaded from, or null.</summary>
    public string? SourcePath { get; private set; }

    /// <summary>Loads the first available local catalog, or the empty catalog.</summary>
    /// <param name="dataDirectory">Shell data folder used for the cached hosted copy.</param>
    /// <returns>The loaded catalog, never null.</returns>
    public static RenderTestCatalog LoadDefault(string? dataDirectory = null)
    {
        string? path = FindDefaultPath(dataDirectory);
        return string.IsNullOrWhiteSpace(path) ? Empty : Load(path);
    }

    /// <summary>Loads a catalog from an explicit JSON file.</summary>
    /// <param name="path">Catalog file path.</param>
    /// <returns>The loaded catalog, or <see cref="Empty"/> when the file is unreadable.</returns>
    public static RenderTestCatalog Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            using FileStream stream = File.OpenRead(path);
            using JsonDocument document = JsonDocument.Parse(stream);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("games", out JsonElement games)
                || games.ValueKind != JsonValueKind.Array)
            {
                Log.Debug("The compatibility catalog has no games array: {Path}", path);
                return Empty;
            }

            string directory = Path.GetDirectoryName(Path.GetFullPath(path)) ?? string.Empty;
            var catalog = new RenderTestCatalog { SourcePath = path };

            foreach (JsonElement game in games.EnumerateArray())
            {
                if (game.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var result = new RenderTestResult
                {
                    Status = ReadString(game, "status"),
                    Rendered = game.TryGetProperty("render", out JsonElement render)
                               && render.ValueKind == JsonValueKind.True,
                    ScreenshotPath = ResolveScreenshot(game, directory),
                };

                if (TryReadTitleId(game, out uint titleId))
                {
                    catalog._byTitleId[titleId] = result;
                }

                string name = ReadString(game, "name");
                if (name.Length > 0)
                {
                    catalog._byName.TryAdd(name, result);
                }

                string relative = ReadString(game, "relativePath");
                if (relative.Length > 0)
                {
                    catalog._byFileName.TryAdd(LeafName(relative), result);
                }
            }

            return catalog;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or JsonException
                                              or ArgumentException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not read the render-test catalog: {Path}", path);
            return Empty;
        }
    }

    /// <summary>Finds the result for a library title.</summary>
    /// <param name="titleId">XBE title id, or 0 when unknown.</param>
    /// <param name="path">Image path.</param>
    /// <param name="title">Display title.</param>
    /// <returns>The matching result, or null when the title was not scanned.</returns>
    public RenderTestResult? Find(uint titleId, string? path, string? title)
    {
        if (titleId != 0 && _byTitleId.TryGetValue(titleId, out RenderTestResult? byId))
        {
            return byId;
        }

        if (!string.IsNullOrWhiteSpace(path)
            && _byFileName.TryGetValue(LeafName(path), out RenderTestResult? byFile))
        {
            return byFile;
        }

        if (!string.IsNullOrWhiteSpace(title)
            && _byName.TryGetValue(title.Trim(), out RenderTestResult? byName))
        {
            return byName;
        }

        if (!string.IsNullOrWhiteSpace(path))
        {
            string stem = Path.GetFileNameWithoutExtension(LeafName(path));
            foreach (KeyValuePair<string, RenderTestResult> pair in _byFileName)
            {
                if (string.Equals(
                        Path.GetFileNameWithoutExtension(pair.Key),
                        stem,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return pair.Value;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Returns the file name of a catalog path regardless of whether it uses
    /// Windows or Unix separators. Catalog entries can carry either form.
    /// </summary>
    private static string LeafName(string path)
    {
        return Path.GetFileName(path.Replace('\\', '/'));
    }

    /// <summary>
    /// Downloads the hosted catalog into <c>&lt;data&gt;/compatibility.json</c>
    /// when the cached copy is missing or older than seven days.
    /// </summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True when a fresh catalog was written.</returns>
    public static async Task<bool> RefreshCachedAsync(
        string dataDirectory,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory))
        {
            return false;
        }

        string target = Path.Combine(dataDirectory, "compatibility.json");
        try
        {
            if (File.Exists(target)
                && DateTime.UtcNow - File.GetLastWriteTimeUtc(target) < TimeSpan.FromDays(7))
            {
                return false;
            }

            using HttpResponseMessage response = await Http
                .GetAsync(HostedCatalogUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return false;
            }

            string json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json) || json.Length < 64)
            {
                return false;
            }

            _ = Directory.CreateDirectory(dataDirectory);
            string temporary = target + ".tmp";
            await File.WriteAllTextAsync(temporary, json, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, target, overwrite: true);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException exception)
        {
            Log.Debug(exception, "The hosted render-test catalog request timed out");
            return false;
        }
        catch (Exception exception) when (exception is HttpRequestException
                                              or IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            Log.Debug(exception, "Could not refresh the hosted render-test catalog");
            return false;
        }
    }

    /// <summary>Returns the first catalog path that exists.</summary>
    /// <param name="dataDirectory">Shell data folder used for the cached copy.</param>
    /// <returns>The catalog path, or null.</returns>
    internal static string? FindDefaultPath(string? dataDirectory)
    {
        string? overridePath = Environment.GetEnvironmentVariable(OverrideEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
        {
            return overridePath;
        }

        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            string? found = FindInParents(start);
            if (found is not null)
            {
                return found;
            }
        }

        if (!string.IsNullOrWhiteSpace(dataDirectory))
        {
            string cached = Path.Combine(dataDirectory, "compatibility.json");
            if (File.Exists(cached))
            {
                return cached;
            }
        }

        return null;
    }

    private static string? FindInParents(string start)
    {
        if (string.IsNullOrWhiteSpace(start))
        {
            return null;
        }

        try
        {
            var directory = new DirectoryInfo(Path.GetFullPath(start));
            for (int depth = 0; depth < MaxWalkDepth && directory is not null; depth++)
            {
                string candidate = Path.Combine(directory.FullName, "docs", "compatibility.json");
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }
        }
        catch (Exception exception) when (exception is ArgumentException
                                              or NotSupportedException
                                              or PathTooLongException)
        {
            Log.Debug(exception, "Could not search for the render-test catalog from {Start}", start);
        }

        return null;
    }

    private static bool TryReadTitleId(JsonElement game, out uint titleId)
    {
        titleId = 0;
        string text = ReadString(game, "titleId");
        if (text.Length == 0)
        {
            return false;
        }

        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            text = text[2..];
        }

        return uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out titleId)
               && titleId != 0;
    }

    private static string ReadString(JsonElement element, string property)
    {
        return element.TryGetProperty(property, out JsonElement value)
               && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() ?? string.Empty
            : string.Empty;
    }

    private static string? ResolveScreenshot(JsonElement game, string catalogDirectory)
    {
        string relative = ReadString(game, "screenshot");
        if (relative.Length == 0)
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(Path.Combine(
                catalogDirectory,
                relative.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception exception) when (exception is ArgumentException
                                              or NotSupportedException
                                              or PathTooLongException)
        {
            Log.Debug(exception, "The render-test screenshot path is not valid: {Path}", relative);
            return null;
        }
    }
}
