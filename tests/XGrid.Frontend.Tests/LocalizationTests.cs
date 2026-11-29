using System;
using System.IO;
using System.Linq;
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
