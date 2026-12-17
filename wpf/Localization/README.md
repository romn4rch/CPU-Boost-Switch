# Translations

The interface text is written in English directly in the code (`Loc.T("Economy")`).
Each file here translates those English strings into one language:

```json
{
  "_language": "Русский",
  "strings": {
    "Economy": "Экономия",
    "Mode “{0}” selected": "Выбран режим «{0}»"
  }
}
```

## Adding a language

1. Copy `Strings.ru-RU.json` to `Strings.<culture>.json`, for example `Strings.de-DE.json`.
2. Set `_language` to the language name written in that language (`Deutsch`).
3. Translate the values. Keep the keys (English text) unchanged.
4. Keep placeholders exactly as they are: `{0}`, `{1}`, `{0:0.0}`, `{0:HH:mm:ss}`.
5. Build the app — the file is embedded automatically and appears in **Settings → Language**.

An empty value falls back to English, so a partial translation never breaks the interface. Every key must still be present:
CI (`tools/check-translations.ps1`) fails when a key used in the code is missing or a placeholder differs.
**Auto (system)** picks the language that matches the Windows display language, otherwise English.
