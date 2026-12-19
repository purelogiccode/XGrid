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
2. Keep the same key and format placeholders in every locale catalog.
   `LocalizationTests` checks key coverage, placeholder parity, literal
   `Localizer` keys and the reviewed English-fallback baseline; every static
   string keeps its existing English reverse-map entry.
3. Translate the new value in all eight non-English catalogs in the same change.
   Copying the English string into another locale is only acceptable for proper
   names, technical identifiers and acronyms after reviewing it as part of the
   fallback baseline.
4. For generated text, use `Localizer.Translate` or `Localizer.Format` at the
   view-model/status source instead of interpolating English fragments.
5. Run the audit and normal quality gates:

   ```powershell
   python scripts/localization-audit.py
   dotnet test tests/XGrid.Frontend.Tests/XGrid.Frontend.Tests.csproj -c Release
   ```

   `--list-fallback` prints every key still equal to its English value and
   `--list-orphans` prints catalog keys with no static or literal source text.
   `--update-baseline` rewrites the reviewed fallback baseline after intentional
   proper-name additions or after translating keys and pruning the baseline.

The key names are stable. Renaming a key is not needed when improving a
translation; when an English source string is removed or replaced, delete the
old key from every catalog so no orphaned entries accumulate. The initial
non-English catalogs combine exact 5DO strings and machine-assisted
translations. Review and improve entries in place; do not change emulation,
input or picture behavior through locale data.

## Audit snapshot and baseline

`src/XGrid.Localization/localization-fallback-baseline.json` is the reviewed
list of keys allowed to fall back to English. It currently has:

| Check | Result |
| --- | --- |
| Shipped catalogs | 9 (`de`, `en`, `es`, `fr`, `it`, `ja`, `ko`, `pt-br`, `zh`) |
| English keys | 1,308 (same keys and non-empty values in every catalog) |
| Format-placeholder mismatches | 0 |
| Static view strings missing from English | 0 (1,236 normalized strings) |
| Literal C# resource keys missing from English | 0 (52 keys) |
| Orphaned catalog keys | 0 |
| English fallback per non-English locale | 496–519 keys (37.9–39.7%) |

The fallback share grew because post-0.7.0 library, per-title, save-state,
patch, diagnostics, memory, TAS and update screens added hundreds of new keys
as English placeholders in every catalog. This audit removed 37 obsolete keys
and froze the remaining fallback (493 shared keys plus per-locale extras) in the
baseline. New untranslated keys fail `LocalizationTests` until translated or
explicitly reviewed into the baseline; the baseline is expected to shrink as
translations land, not grow.

The static view path is fully covered: labels, headers, placeholders and
tooltips are translated through `UiLocalizer`. A remaining known gap is generated
view-model text: older/newer screens with many English status and validation
strings (notably Settings validation, Save states, Memory workbench, Netplay,
TAS studio and Updates) still build some sentences directly in code instead of
using `Localizer` keys. Pretranslated keys are also still partly English
fallback. Both are maintenance backlog, not reasons to add more languages.

## Maintenance plan and adding locales

**Adding a locale: no-go for now.** The nine shipped catalogs do not yet have a
reviewer/owner per language or a completed translation pass for the post-0.7.0
strings. Do not add a language by copying `en.json`; that only adds another
half-English catalog.

A new locale may be added only when all of the following exist and are reviewed
in the change:

- a named maintainer/reviewer for the locale and a plan to keep it current with
  new UI strings;
- a complete, natively reviewed catalog (not machine-translation-only) with the
  same keys and format placeholders as `en.json`;
- inclusion in the languages table above, the `LocalizationTests.Locales` list
  and the editor/user docs;
- a fallback baseline that is empty or lists only reviewed proper names and
  acronyms, plus passing audit, frontend tests, tooltip coverage and a UI smoke
  pass for menus, dialogs and settings;
- removal of any temporary machine-translation marker before enabling the
  locale in Settings.

Priority for existing catalogs: translate the shared post-0.7.0 library,
couch/navigation, per-title settings, save-state and diagnostics strings first;
then migrate generated view-model text from English literals to stable `ui.*`
keys. The fallback baseline is the progress tracker: each translation batch
removes its keys with `--update-baseline` in the same change.
