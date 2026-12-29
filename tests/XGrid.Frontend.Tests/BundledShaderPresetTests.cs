using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using XGrid.Frontend.Avalonia.Models;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>
/// Pins the bundled shader preset list to the files staged beside the core so a
/// typo or missing pass cannot ship as a broken preset.
/// </summary>
public sealed class BundledShaderPresetTests
{
    [Fact]
    public void BundledPresets_ExistAndResolveTheirPassFiles()
    {
        string presetsRoot = Path.Combine(
            FindRepositoryRoot(),
            "core",
            "xgrid-core",
            "presets");

        foreach (string expected in new[]
                 {
                     "signal/ntsc-composite.slangp",
                     "signal/ntsc-svideo.slangp",
                     "signal/ntsc-rf.slangp",
                     "signal/pal-composite.slangp",
                 })
        {
            Assert.Contains(
                GraphicsSettings.BundledShaderPresets,
                item => string.Equals(item, expected, StringComparison.Ordinal));
        }

        foreach (string relative in GraphicsSettings.BundledShaderPresets)
        {
            string presetPath = Path.Combine(presetsRoot, relative.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(presetPath), $"Missing bundled preset: {relative}");

            Dictionary<string, string> values = ReadPreset(presetPath);
            Assert.True(values.ContainsKey("shaders"), $"Preset {relative} has no shader count.");
            Assert.True(
                int.TryParse(values["shaders"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int count)
                && count > 0,
                $"Preset {relative} lists no passes.");
            for (int pass = 0; pass < count; pass++)
            {
                bool found = values.TryGetValue($"shader{pass}", out string? shader)
                             && !string.IsNullOrEmpty(shader);
                Assert.True(found, $"Preset {relative} has no shader{pass}.");
                string passPath = Path.Combine(
                    Path.GetDirectoryName(presetPath)!,
                    shader!.Replace('/', Path.DirectorySeparatorChar));
                Assert.True(File.Exists(passPath), $"Preset {relative} references a missing pass: {shader}");
            }
        }
    }

    [Theory]
    [InlineData("signal/ntsc-composite.slangp", "0.0", "0.0", "1.0")]
    [InlineData("signal/ntsc-svideo.slangp", "0.0", "0.0", "2.0")]
    [InlineData("signal/ntsc-rf.slangp", "0.0", "0.0", "0.0")]
    [InlineData("signal/pal-composite.slangp", "1.0", "1.0", "1.0")]
    public void SignalPresets_SelectTheCableAndPalParameters(
        string relative,
        string expectedMode,
        string expectedPal,
        string expectedCable)
    {
        string presetPath = Path.Combine(
            FindRepositoryRoot(),
            "core",
            "xgrid-core",
            "presets",
            relative.Replace('/', Path.DirectorySeparatorChar));

        Dictionary<string, string> values = ReadPreset(presetPath);

        Assert.Equal("shaders/ntsc-simple.slang", values["shader0"]);
        Assert.Equal(expectedMode, values["u_mode"]);
        Assert.Equal(expectedPal, values["u_pal"]);
        Assert.Equal(expectedCable, values["u_cable"]);
    }

    private static Dictionary<string, string> ReadPreset(string path)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string rawLine in File.ReadLines(path))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            int equals = line.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                continue;
            }

            string key = line[..equals].Trim();
            string value = line[(equals + 1)..].Trim().Trim('"');
            values[key] = value;
        }

        return values;
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "XGrid.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
               ?? throw new DirectoryNotFoundException("The XGrid repository root could not be located.");
    }
}
