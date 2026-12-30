using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Serilog;
using XGrid.Core.Xemu;

namespace XGrid.Frontend.Avalonia.Services.Trainers;

/// <summary>One valid trainer file discovered for a title.</summary>
internal sealed class TrainerFileEntry
{
    /// <summary>Gets the file name inside the title's trainer folder.</summary>
    public string FileName { get; init; } = string.Empty;

    /// <summary>Gets the absolute path to the trainer file.</summary>
    public string FullPath { get; init; } = string.Empty;

    /// <summary>Gets the parsed trainer metadata.</summary>
    public XboxTrainer Trainer { get; init; } = new();
}

/// <summary>Result of scanning one title's trainer folder.</summary>
internal sealed class TrainerScanResult
{
    /// <summary>Gets the valid trainer files targeting the title.</summary>
    public IReadOnlyList<TrainerFileEntry> Files { get; init; } = [];

    /// <summary>Gets the saved option states keyed by trainer file name.</summary>
    public IReadOnlyDictionary<string, string> States { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets readable warnings for skipped or damaged trainer files.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];
}

/// <summary>
/// Discovers Xbox console trainer files (<c>.etm</c>/<c>.xbtf</c>) under
/// <c>&lt;data&gt;/trainers/&lt;TITLEID&gt;/</c> and persists the option
/// selections in <c>selected.json</c> beside them.
/// </summary>
internal sealed class TrainerCatalog
{
    /// <summary>Largest number of trainer files armed for one launch.</summary>
    internal const int MaxActiveFiles = 8;

    private const int MaxSelectionFileBytes = 1024 * 1024;
    private static readonly string[] Extensions = [".etm", ".xbtf"];

    private readonly string _root;

    /// <summary>Creates a catalog rooted at <c>&lt;data&gt;/trainers</c>.</summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    public TrainerCatalog(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _root = Path.Combine(dataDirectory, "trainers");
    }

    /// <summary>Gets the trainers root folder.</summary>
    public string RootDirectory => _root;

    /// <summary>Returns the title folder path.</summary>
    /// <param name="titleId">XBE certificate title id.</param>
    /// <returns>The path under the trainers root.</returns>
    public string TitleDirectory(uint titleId)
    {
        return Path.Combine(
            _root,
            titleId.ToString("X8", CultureInfo.InvariantCulture));
    }

    /// <summary>Returns the selection file path for one title.</summary>
    /// <param name="titleId">XBE certificate title id.</param>
    /// <returns>The path to <c>selected.json</c> inside the title folder.</returns>
    public string SelectionFile(uint titleId)
    {
        return Path.Combine(TitleDirectory(titleId), "selected.json");
    }

    /// <summary>Scans one title's trainer folder.</summary>
    /// <param name="titleId">XBE certificate title id.</param>
    /// <returns>The valid files, saved states, and any file warnings.</returns>
    public TrainerScanResult ScanTitle(uint titleId)
    {
        if (titleId == 0)
        {
            return new TrainerScanResult();
        }

        string directory = TitleDirectory(titleId);
        if (!Directory.Exists(directory))
        {
            return new TrainerScanResult();
        }

        var problems = new List<string>();
        Dictionary<string, string> saved = LoadSavedStates(titleId, problems);
        var files = new List<TrainerFileEntry>();
        var states = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        string[] paths;
        try
        {
            paths = [.. Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
                .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problems.Add("The trainer folder could not be read: " + exception.Message);
            return new TrainerScanResult { Problems = problems };
        }

        foreach (string path in paths)
        {
            string fileName = Path.GetFileName(path);
            if (!Extensions.Any(extension => fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (!XboxTrainerParser.TryLoad(path, out XboxTrainer? trainer, out string problem)
                || trainer is null)
            {
                problems.Add($"{fileName}: {problem}");
                continue;
            }

            if (!trainer.SupportsTitle(titleId))
            {
                problems.Add($"{fileName}: made for another title id.");
                continue;
            }

            files.Add(new TrainerFileEntry
            {
                FileName = fileName,
                FullPath = path,
                Trainer = trainer,
            });
            string rawStates = saved.TryGetValue(fileName, out string? stored) ? stored : string.Empty;
            states[fileName] = NormalizeStates(rawStates, trainer.Labels.Count);
        }

        return new TrainerScanResult
        {
            Files = files,
            States = states,
            Problems = problems,
        };
    }

    /// <summary>
    /// Saves the selected option states for a title. Files with no enabled
    /// option are omitted; an empty selection deletes <c>selected.json</c>.
    /// </summary>
    /// <param name="titleId">XBE certificate title id.</param>
    /// <param name="statesByFile">Option states keyed by trainer file name.</param>
    /// <param name="problem">Receives a readable failure reason.</param>
    /// <returns>True when the selection file was replaced or removed.</returns>
    public bool SaveSelections(
        uint titleId,
        IReadOnlyDictionary<string, string> statesByFile,
        out string problem)
    {
        problem = string.Empty;
        if (titleId == 0)
        {
            problem = "A title id is required before saving trainer selection.";
            return false;
        }

        var armed = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string fileName, string rawStates) in statesByFile)
        {
            if (!IsPlainFileName(fileName))
            {
                problem = $"The trainer file name '{fileName}' is invalid.";
                return false;
            }

            string states = rawStates ?? string.Empty;
            if (states.Any(static c => c is not ('0' or '1')))
            {
                problem = $"The trainer states for '{fileName}' must contain only 0 and 1.";
                return false;
            }

            if (states.Contains('1'))
            {
                armed[fileName] = states;
            }
        }

        if (armed.Count > MaxActiveFiles)
        {
            problem = string.Create(
                CultureInfo.InvariantCulture,
                $"At most {MaxActiveFiles} trainer files can be active for one title.");
            return false;
        }

        string path = SelectionFile(titleId);
        if (armed.Count == 0)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                problem = "Could not remove the trainer selection: " + exception.Message;
                return false;
            }

            return true;
        }

        string json;
        using (var stream = new MemoryStream())
        {
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteString(
                    "titleId",
                    titleId.ToString("X8", CultureInfo.InvariantCulture));
                writer.WriteStartArray("trainers");
                foreach ((string fileName, string states) in armed)
                {
                    writer.WriteStartObject();
                    writer.WriteString("file", fileName);
                    writer.WriteString("states", states);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            json = Encoding.UTF8.GetString(stream.ToArray()) + Environment.NewLine;
        }

        try
        {
            _ = Directory.CreateDirectory(TitleDirectory(titleId));
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problem = "Could not save the trainer selection: " + exception.Message;
            return false;
        }

        return true;
    }

    /// <summary>
    /// Loads the armed trainer selections for a launch. The shell passes them
    /// to Core2 as <c>xcheat=</c> options and writes the primary core's
    /// <c>xgrid-trainers.txt</c> file.
    /// </summary>
    /// <param name="dataDirectory">Shell data folder.</param>
    /// <param name="titleId">Running or launching title id.</param>
    /// <returns>The armed trainer selections in file-name order.</returns>
    internal static IReadOnlyList<XemuTrainerSelection> LoadSelectionsForLaunch(
        string dataDirectory,
        uint titleId)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory) || titleId == 0)
        {
            return [];
        }

        var catalog = new TrainerCatalog(dataDirectory);
        TrainerScanResult scan = catalog.ScanTitle(titleId);
        foreach (string problem in scan.Problems)
        {
            Log.Warning("Trainer: {Problem}", problem);
        }

        var selections = new List<XemuTrainerSelection>(Math.Min(scan.Files.Count, MaxActiveFiles));
        foreach (TrainerFileEntry file in scan.Files)
        {
            if (selections.Count >= MaxActiveFiles)
            {
                break;
            }

            string states = scan.States.TryGetValue(file.FileName, out string? saved)
                ? saved
                : string.Empty;
            if (!states.Contains('1'))
            {
                continue;
            }

            if (file.FullPath.Contains('|')
                || file.FullPath.Contains('\n')
                || file.FullPath.Contains('\r'))
            {
                Log.Warning("Trainer '{File}' has a path the cores cannot pass on the command line.", file.FileName);
                continue;
            }

            selections.Add(new XemuTrainerSelection
            {
                Path = file.FullPath,
                States = states,
            });
        }

        return selections;
    }

    /// <summary>Normalizes an option state string to the expected option count.</summary>
    /// <param name="states">Saved state string.</param>
    /// <param name="count">Number of trainer options.</param>
    /// <returns>A string of exactly <paramref name="count"/> 0/1 characters.</returns>
    internal static string NormalizeStates(string? states, int count)
    {
        if (count <= 0)
        {
            return string.Empty;
        }

        char[] result = new char[count];
        for (int index = 0; index < count; index++)
        {
            char value = states is not null && index < states.Length ? states[index] : '0';
            result[index] = value == '1' ? '1' : '0';
        }

        return new string(result);
    }

    private Dictionary<string, string> LoadSavedStates(uint titleId, List<string> problems)
    {
        var states = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string path = SelectionFile(titleId);
        if (!File.Exists(path))
        {
            return states;
        }

        try
        {
            var info = new FileInfo(path);
            if (info.Length > MaxSelectionFileBytes)
            {
                problems.Add("selected.json is larger than 1 MiB.");
                return states;
            }

            string json = File.ReadAllText(path);
            using JsonDocument document = JsonDocument.Parse(
                json,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("titleId", out JsonElement titleElement)
                || titleElement.ValueKind != JsonValueKind.String)
            {
                problems.Add("selected.json is missing its title id.");
                return states;
            }

            string? parsedTitleText = titleElement.GetString();
            if (!uint.TryParse(
                    parsedTitleText,
                    NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture,
                    out uint parsedTitle)
                || parsedTitle != titleId)
            {
                problems.Add("selected.json targets another title id.");
                return states;
            }

            if (!root.TryGetProperty("trainers", out JsonElement trainersElement)
                || trainersElement.ValueKind != JsonValueKind.Array)
            {
                return states;
            }

            foreach (JsonElement entry in trainersElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object
                    || !entry.TryGetProperty("file", out JsonElement fileElement)
                    || fileElement.ValueKind != JsonValueKind.String
                    || !entry.TryGetProperty("states", out JsonElement statesElement)
                    || statesElement.ValueKind != JsonValueKind.String)
                {
                    problems.Add("selected.json has an invalid trainer entry.");
                    continue;
                }

                string? fileName = fileElement.GetString();
                string? entryStates = statesElement.GetString();
                if (string.IsNullOrWhiteSpace(fileName)
                    || !IsPlainFileName(fileName)
                    || entryStates is null
                    || entryStates.Any(static c => c is not ('0' or '1')))
                {
                    problems.Add("selected.json has an invalid trainer entry.");
                    continue;
                }

                states[fileName] = entryStates;
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or JsonException)
        {
            problems.Add("selected.json could not be read: " + exception.Message);
        }

        return states;
    }

    private static bool IsPlainFileName(string name)
    {
        return !string.IsNullOrWhiteSpace(name)
               && name.IndexOfAny(['/', '\\', ':']) < 0
               && !string.Equals(name, ".", StringComparison.Ordinal)
               && !string.Equals(name, "..", StringComparison.Ordinal);
    }
}
