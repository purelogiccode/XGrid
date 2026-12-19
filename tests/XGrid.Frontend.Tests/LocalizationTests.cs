using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using XGrid.Frontend.Avalonia.Localization;
using XGrid.Localization;
using Xunit;

namespace XGrid.Frontend.Tests;

/// <summary>Groups tests that change the process-wide active locale.</summary>
[CollectionDefinition("Localization", DisableParallelization = true)]
public sealed class LocalizationTestGroup
{
}

/// <summary>Pins the embedded locale catalogs and the Avalonia translation pass.</summary>
[Collection("Localization")]
public sealed class LocalizationTests
{
    private static readonly string[] Locales =
        ["de", "en", "es", "fr", "it", "ja", "ko", "pt-br", "zh"];

    [Fact]
    public void EmbeddedCatalogs_IncludeEveryShippedLocale()
    {
        LocalizationCatalog english = GetCatalog("en");
        foreach (string locale in Locales)
        {
            LocalizationCatalog catalog = GetCatalog(locale);
            Assert.Equal(locale, catalog.Locale);
            Assert.False(string.IsNullOrWhiteSpace(catalog.DisplayName));
            Assert.Equal(english.Count, catalog.Count);
            Assert.True(catalog.Count > 500);
        }

        Assert.Equal(Locales.Length, Localizer.Available.Count);
        Assert.Equal("Deutsch", GetCatalog("de").DisplayName);
        Assert.Equal("English", GetCatalog("en").DisplayName);
        Assert.Equal("Português (Brasil)", GetCatalog("pt-br").DisplayName);
        Assert.Equal("日本語", GetCatalog("ja").DisplayName);
        Assert.Equal("한국어", GetCatalog("ko").DisplayName);
        Assert.Equal("简体中文", GetCatalog("zh").DisplayName);
    }

    [Fact]
    public void EveryLocale_CoversEveryEnglishKey()
    {
        LocalizationCatalog english = GetCatalog("en");
        foreach (LocalizationCatalog catalog in Localizer.Available)
        {
            var missing = english.Strings.Keys
                .Where(key => !catalog.Strings.ContainsKey(key))
                .OrderBy(key => key, StringComparer.Ordinal)
                .ToArray();
            Assert.True(
                missing.Length == 0,
                $"Locale '{catalog.Locale}' is missing keys: {string.Join(", ", missing)}");
            Assert.All(catalog.Strings, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value)));
        }
    }

    [Fact]
    public void EveryLocale_PreservesEveryFormatPlaceholder()
    {
        LocalizationCatalog english = GetCatalog("en");
        var placeholder = new Regex(
            @"\{(?<index>\d+)(?:[^}]*)\}",
            RegexOptions.NonBacktracking | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);
        foreach (LocalizationCatalog catalog in Localizer.Available)
        {
            if (catalog.IsBaseline)
            {
                continue;
            }

            foreach (KeyValuePair<string, string> pair in english.Strings)
            {
                string expected = string.Join(
                    ",",
                    placeholder.Matches(pair.Value)
                        .Select(match => match.Groups["index"].Value)
                        .OrderBy(value => value, StringComparer.Ordinal));
                string actual = string.Join(
                    ",",
                    placeholder.Matches(catalog.Strings[pair.Key])
                        .Select(match => match.Groups["index"].Value)
                        .OrderBy(value => value, StringComparer.Ordinal));
                Assert.True(
                    string.Equals(expected, actual, StringComparison.Ordinal),
                    $"Locale '{catalog.Locale}' key '{pair.Key}' has placeholders [{actual}], expected [{expected}].");
            }
        }
    }

    [Fact]
    public void EveryLiteralResourceKey_ExistsInTheEnglishCatalog()
    {
        LocalizationCatalog english = GetCatalog("en");
        var literalKey = new Regex(
            "\"(?<key>ui\\.[a-z0-9_]+)\"",
            RegexOptions.NonBacktracking | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);
        string source = Path.Combine(FindRepositoryRoot(), "src");
        var missing = new List<string>();
        foreach (string file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories))
        {
            if (HasGeneratedPathSegment(file))
            {
                continue;
            }

            foreach (Match match in literalKey.Matches(File.ReadAllText(file)))
            {
                string key = match.Groups["key"].Value;
                if (!english.Strings.ContainsKey(key))
                {
                    missing.Add($"{Path.GetFileName(file)}: {key}");
                }
            }
        }

        Assert.True(
            missing.Count == 0,
            "Literal resource keys missing from Locales/en.json: "
            + string.Join(", ", missing.Distinct(StringComparer.Ordinal).OrderBy(item => item, StringComparer.Ordinal)));
    }

    [Fact]
    public void NonEnglishFallback_MatchesTheReviewedBaseline()
    {
        LocalizationCatalog english = GetCatalog("en");
        string baselinePath = Path.Combine(
            FindRepositoryRoot(),
            "src",
            "XGrid.Localization",
            "localization-fallback-baseline.json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(baselinePath));
        JsonElement root = document.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());

        var shared = new HashSet<string>(
            root.GetProperty("sharedFallback").EnumerateArray().Select(item => item.GetString()!),
            StringComparer.Ordinal);
        JsonElement localeExtras = root.GetProperty("localeFallback");
        string[] baselineLocales = localeExtras.EnumerateObject()
            .Select(property => property.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        string[] expectedLocales = Locales
            .Where(locale => !string.Equals(locale, "en", StringComparison.Ordinal))
            .OrderBy(locale => locale, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expectedLocales, baselineLocales);

        foreach (string locale in expectedLocales)
        {
            LocalizationCatalog catalog = GetCatalog(locale);
            var allowed = new HashSet<string>(shared, StringComparer.Ordinal);
            allowed.UnionWith(localeExtras.GetProperty(locale).EnumerateArray().Select(item => item.GetString()!));
            var actual = new HashSet<string>(
                catalog.Strings
                    .Where(pair => english.Strings.TryGetValue(pair.Key, out string? value)
                                   && string.Equals(value, pair.Value, StringComparison.Ordinal))
                    .Select(pair => pair.Key),
                StringComparer.Ordinal);
            string[] unreviewed = actual.Except(allowed, StringComparer.Ordinal)
                .OrderBy(key => key, StringComparer.Ordinal)
                .ToArray();
            string[] stale = allowed.Except(actual, StringComparer.Ordinal)
                .OrderBy(key => key, StringComparer.Ordinal)
                .ToArray();
            Assert.True(
                unreviewed.Length == 0,
                $"Locale '{locale}' has unreviewed English fallback keys (translate them, or review and update the baseline): "
                + string.Join(", ", unreviewed));
            Assert.True(
                stale.Length == 0,
                $"Locale '{locale}' baseline contains stale fallback keys (run python scripts/localization-audit.py --update-baseline): "
                + string.Join(", ", stale));
        }
    }

    [Fact]
    public void SwitchingLocales_RetranslatesAndRestoresEnglish()
    {
        using var locale = new ActiveLocale("de");
        Assert.Equal("Einstellungen", Localizer.TranslateText("Settings"));

        Assert.True(Localizer.TryUse("pt-br"));
        Assert.Equal("Configurações", Localizer.TranslateText("Settings"));

        Assert.True(Localizer.TryUse(Localizer.DefaultLocale));
        Assert.Equal("Settings", Localizer.TranslateText("Settings"));
    }

    [Fact]
    public void UnknownText_IsReturnedUnchanged()
    {
        using var locale = new ActiveLocale("de");
        Assert.Equal("A game-specific status line", Localizer.TranslateText("A game-specific status line"));
        Assert.Equal("missing.key", Localizer.Translate("missing.key"));
    }

    [Fact]
    public void EnglishLocale_ReturnsSourceTextUnchanged()
    {
        using var locale = new ActiveLocale("en");
        Assert.False(Localizer.IsTranslated);
        Assert.Equal("Settings", Localizer.TranslateText("Settings"));
        Assert.Equal("Settings", Localizer.Translate("ui.settings"));
    }

    [Fact]
    public void RegionAndLanguageVariants_ResolveToAShippedCatalog()
    {
        using var locale = new ActiveLocale("en");
        Assert.True(Localizer.TryUse("DE-de"));
        Assert.Equal("de", Localizer.Locale);
        Assert.True(Localizer.TryUse("pt"));
        Assert.Equal("pt-br", Localizer.Locale);
        Assert.True(Localizer.TryUse("pt-PT"));
        Assert.Equal("pt-br", Localizer.Locale);
        Assert.False(Localizer.TryUse("zz-ZZ"));
        Assert.Equal("pt-br", Localizer.Locale);
    }

    [Fact]
    public void SystemLocale_ResolvesToASupportedCatalog()
    {
        using var locale = new ActiveLocale("en");
        LocalizationCatalog selected = Localizer.Use(Localizer.SystemLocale);
        Assert.Contains(
            Localizer.Available,
            catalog => string.Equals(catalog.Locale, selected.Locale, StringComparison.Ordinal));
    }

    [Fact]
    public void Parse_RejectsMalformedCatalogs()
    {
        Assert.Throws<InvalidDataException>(() => LocalizationCatalog.Parse("not json", "bad"));
        Assert.Throws<InvalidDataException>(() => LocalizationCatalog.Parse("{}", "bad"));
        Assert.Throws<InvalidDataException>(() => LocalizationCatalog.Parse(
            """{"locale":"en","strings":{}}""",
            "empty"));
        Assert.Throws<InvalidDataException>(() => LocalizationCatalog.Parse(
            """{"locale":"en","strings":{"a":"x","a":"y"}}""",
            "duplicate"));
        Assert.Throws<InvalidDataException>(() => LocalizationCatalog.Parse(
            """{"locale":"en","strings":{"a":""}}""",
            "blank"));
        Assert.Throws<InvalidDataException>(() => LocalizationCatalog.Parse(
            """{"locale":"en","strings":{"a":1}}""",
            "number"));
    }

    [Fact]
    public void UiLocalizer_RetranslatesAndRestoresEnglish()
    {
        var original = Localizer.Locale;
        try
        {
            Assert.True(Localizer.TryUse("de"));
            var block = new TextBlock { Text = "Settings" };
            UiLocalizer.ApplySelf(block);
            Assert.Equal("Einstellungen", block.Text);

            Assert.True(Localizer.TryUse(Localizer.DefaultLocale));
            UiLocalizer.ApplySelf(block);
            Assert.Equal("Settings", block.Text);
        }
        finally
        {
            _ = Localizer.TryUse(original);
        }
    }

    [Fact]
    public void UiLocalizer_RetranslatesAndRestoresToolTips()
    {
        var original = Localizer.Locale;
        try
        {
            Assert.True(Localizer.TryUse("de"));
            var block = new TextBlock();
            ToolTip.SetTip(block, "Browse");
            UiLocalizer.ApplySelf(block);
            Assert.Equal("Durchsuchen", ToolTip.GetTip(block));

            Assert.True(Localizer.TryUse(Localizer.DefaultLocale));
            UiLocalizer.ApplySelf(block);
            Assert.Equal("Browse", ToolTip.GetTip(block));
        }
        finally
        {
            _ = Localizer.TryUse(original);
        }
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

    private static bool HasGeneratedPathSegment(string path)
    {
        return path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(segment => string.Equals(segment, "bin", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(segment, "obj", StringComparison.OrdinalIgnoreCase));
    }

    private static LocalizationCatalog GetCatalog(string locale)
    {
        return Assert.Single(
            Localizer.Available,
            catalog => string.Equals(catalog.Locale, locale, StringComparison.Ordinal));
    }

    private sealed class ActiveLocale : IDisposable
    {
        private readonly string _original;

        internal ActiveLocale(string locale)
        {
            _original = Localizer.Locale;
            if (!Localizer.TryUse(locale))
            {
                throw new InvalidOperationException($"Locale '{locale}' is not embedded.");
            }
        }

        public void Dispose()
        {
            _ = Localizer.TryUse(_original);
        }
    }
}
