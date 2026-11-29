using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Guards the accessibility rule that every interactive control explains itself.</summary>
public sealed class TooltipCoverageTests
{
    private static readonly HashSet<string> InteractiveElements = new(StringComparer.Ordinal)
    {
        "AutoCompleteBox",
        "Button",
        "CheckBox",
        "ComboBox",
        "DatePicker",
        "HyperlinkButton",
        "MenuItem",
        "NumericUpDown",
        "RadioButton",
        "Slider",
        "TabItem",
        "TextBox",
        "TimePicker",
        "ToggleSwitch",
    };

    [Fact]
    public void EveryInteractiveViewControl_HasATooltip()
    {
        var missing = new List<string>();
        foreach (FileInfo file in ViewFiles())
        {
            XDocument document = XDocument.Load(file.FullName);
            foreach (XElement element in document.Descendants())
            {
                if (!InteractiveElements.Contains(element.Name.LocalName))
                {
                    continue;
                }

                string? tip = element.Attributes()
                    .FirstOrDefault(attribute =>
                        string.Equals(attribute.Name.LocalName, "ToolTip.Tip", StringComparison.Ordinal))
                    ?.Value.Trim();
                if (string.IsNullOrEmpty(tip))
                {
                    string name = element.Attributes()
                        .FirstOrDefault(attribute =>
                            string.Equals(attribute.Name.LocalName, "Name", StringComparison.Ordinal))
                        ?.Value ?? element.Name.LocalName;
                    missing.Add($"{file.Name}: {name} ({element.Name.LocalName})");
                }
            }
        }

        Assert.True(
            missing.Count == 0,
            "Interactive view controls missing a tooltip:"
            + Environment.NewLine
            + string.Join(Environment.NewLine, missing.OrderBy(item => item, StringComparer.Ordinal)));
    }

    private static IEnumerable<FileInfo> ViewFiles()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "XGrid.sln")))
        {
            directory = directory.Parent;
        }

        if (directory is null)
        {
            throw new DirectoryNotFoundException("The XGrid repository root could not be located.");
        }

        return new DirectoryInfo(Path.Combine(directory.FullName, "src", "XGrid.Frontend.Avalonia"))
            .EnumerateFiles("*.axaml", SearchOption.AllDirectories)
            .OrderBy(file => file.FullName, StringComparer.Ordinal);
    }
}
