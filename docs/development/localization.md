# Localization

The shell and the command-line locale override share one JSON catalog system.
Catalogs are embedded in `src/XGrid.Localization/Locales/` and selected at
runtime. Locale selection only changes presentation text; it never touches
emulation state, input, audio, the generated core configuration or the picture.

## Languages

The shipped catalogs match the 5DO desktop application:

| Locale | Display name |
| --- | --- |
| `de` | Deutsch |
| `en` | English |
| `es` | Español |
| `fr` | Français |
| `it` | Italiano |
| `ja` | 日本語 |
| `ko` | 한국어 |
| `pt-br` | Português (Brasil) |
| `zh` | 简体中文 |

`en` is the baseline. Every other catalog contains the same keys. A missing
translation falls back to the English text, and an unknown key falls back to the
key itself.

## Runtime lookup

`XGrid.Localization.Localizer` owns the process-wide selection:

- `Use("de")` selects a catalog, with system-locale and regional fallbacks.
- `Translate("ui.key")` returns the active translation.
- `Format("ui.key", args)` formats placeholders with invariant culture.
- `TranslateText("Settings")` translates an existing English UI literal through
  the baseline reverse map.

`XGrid.Frontend.Avalonia.Localization.UiLocalizer` applies the selected locale to
Avalonia controls as they load. It translates static `Text`, `Content`, `Header`,
`PlaceholderText`, `Watermark`, `Title` and `ToolTip.Tip` values, skips bound
values and remembers the English original so switching back to English restores
the source text. `App.ApplyLocale` retranslates open windows and refreshes the
shell's computed status text after a language change.

Game titles, file names, paths, format badges and emulator log lines are not
translated.

## Add or change a string

1. Add the English literal to the Avalonia view or to the key list in
   `Locales/en.json`. Static view strings are checked by
   `LocalizationCoverageTests`, and every interactive control is checked for a
   tooltip by `TooltipCoverageTests`.
2. Keep the same key in every locale catalog. `LocalizationTests` checks key
   coverage and non-empty values.
3. For generated text, use `Localizer.Translate` or `Localizer.Format` at the
   view-model/status source instead of interpolating English fragments.
4. Run the frontend tests and the normal quality gates.

The initial non-English catalogs combine exact strings from the 5DO catalogs
where the English text matched and machine-assisted translations for the
XGrid-specific text. Review and improve individual entries in the JSON files as
needed; the key names are stable.
