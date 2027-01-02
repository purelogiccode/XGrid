using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace XGrid.Testing;

/// <summary>Result of writing one per-title Core value into <c>settings.json</c>.</summary>
/// <param name="Status"><c>applied</c>, <c>unchanged</c>, <c>kept-existing</c> or <c>error</c>.</param>
/// <param name="PreviousCore">The Core value that was stored before the write, or null.</param>
/// <param name="Error">A readable error for <c>error</c>, otherwise null.</param>
internal sealed record CoreSelectApplyResult(string Status, string? PreviousCore, string? Error);

/// <summary>
/// Updates only the per-title <c>Core</c> member in <c>settings.json</c> so the
/// automated chooser preserves every other setting and unknown field. The file
/// is replaced atomically through a temporary file.
/// </summary>
internal static class CoreSelectSettingsWriter
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
    };

    public static CoreSelectApplyResult Apply(
        string settingsPath,
        string overrideKey,
        string core,
        bool overwrite)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(overrideKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(core);

        JsonObject root;
        try
        {
            if (File.Exists(settingsPath))
            {
                string text = File.ReadAllText(settingsPath);
                JsonNode? parsed = JsonNode.Parse(
                    text,
                    nodeOptions: null,
                    documentOptions: new JsonDocumentOptions
                    {
                        AllowTrailingCommas = true,
                        CommentHandling = JsonCommentHandling.Skip,
                    });
                if (parsed is not JsonObject parsedObject)
                {
                    return new CoreSelectApplyResult("error", null, "settings.json does not contain a JSON object.");
                }

                root = parsedObject;
            }
            else
            {
                root = new JsonObject();
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or JsonException
                                              or NotSupportedException)
        {
            return new CoreSelectApplyResult("error", null, "settings.json could not be read: " + exception.Message);
        }

        if (!TryGetOrCreateObject(root, "TitleOverrides", out JsonObject overrides, out string? error))
        {
            return new CoreSelectApplyResult("error", null, error);
        }

        if (!TryGetOrCreateObject(overrides, overrideKey, out JsonObject title, out error))
        {
            return new CoreSelectApplyResult("error", null, error);
        }

        string? previousCore = null;
        string corePropertyName = "Core";
        if (TryGetProperty(title, "Core", out string existingName, out JsonNode? existingValue))
        {
            corePropertyName = existingName;
            if (existingValue is JsonValue value && value.TryGetValue(out string? existingText))
            {
                previousCore = string.IsNullOrWhiteSpace(existingText) ? null : existingText;
            }
        }

        if (previousCore is not null
            && !string.Equals(previousCore, core, StringComparison.OrdinalIgnoreCase)
            && !overwrite)
        {
            return new CoreSelectApplyResult("kept-existing", previousCore, null);
        }

        string status = previousCore is not null
                        && string.Equals(previousCore, core, StringComparison.OrdinalIgnoreCase)
            ? "unchanged"
            : "applied";
        title[corePropertyName] = core;

        string? directory = Path.GetDirectoryName(settingsPath);
        string temporaryPath = settingsPath + ".tmp";
        try
        {
            if (!string.IsNullOrEmpty(directory))
            {
                _ = Directory.CreateDirectory(directory);
            }

            File.WriteAllText(temporaryPath, root.ToJsonString(WriteOptions) + Environment.NewLine);
            File.Move(temporaryPath, settingsPath, overwrite: true);
            return new CoreSelectApplyResult(status, previousCore, null);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                // The stale temporary file is harmless; the live settings file was not replaced.
            }

            return new CoreSelectApplyResult("error", previousCore, "settings.json could not be written: " + exception.Message);
        }
    }

    private static bool TryGetOrCreateObject(
        JsonObject parent,
        string name,
        out JsonObject value,
        out string? error)
    {
        error = null;
        if (TryGetProperty(parent, name, out string propertyName, out JsonNode? existing))
        {
            if (existing is JsonObject existingObject)
            {
                value = existingObject;
                return true;
            }

            if (existing is null)
            {
                value = new JsonObject();
                parent[propertyName] = value;
                return true;
            }

            value = new JsonObject();
            error = "settings.json property '" + propertyName + "' is not an object.";
            return false;
        }

        value = new JsonObject();
        parent[name] = value;
        return true;
    }

    private static bool TryGetProperty(
        JsonObject parent,
        string name,
        out string propertyName,
        out JsonNode? value)
    {
        foreach (KeyValuePair<string, JsonNode?> property in parent)
        {
            if (string.Equals(property.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                propertyName = property.Key;
                value = property.Value;
                return true;
            }
        }

        propertyName = name;
        value = null;
        return false;
    }
}
