# Translating wiina

Each language is one JSON file in [`src/IinaWindows/Localization`](src/IinaWindows/Localization). No code to change: wiina
finds the files by itself, lists them in Preferences > General, and picks the one that matches the Windows language.

## Adding a language

1. Copy `en.json` and name the copy after the language code: `es.json`, `de.json`, or `pt-BR.json` for a regional variant.
2. Translate the text on the right of each colon. Never change the key on the left.
3. Check the file from the project folder:

   ```powershell
   powershell -ExecutionPolicy Bypass -File tools\check-translations.ps1
   ```

4. Build and run wiina to see it in place (see [README.md](README.md)), then open a pull request.

## Good to know

- Keep `{0}` and `{1}`: wiina replaces them with a value (a file name, a number). You may move them within the sentence.
- A missing text is shown in English, so a partial translation already works.
- Buttons and shortcut names have little room: keep them about as short as in English.
- In `key.*`, use the names printed on your country's keyboards.
- Save the file as UTF-8.
- Right-to-left languages such as Arabic and Hebrew can be translated, but the layout is not mirrored yet.

## Changing an existing text

When a text is added or removed, do it in `en.json` first, then in the other files. The check lists what is missing.

The installer has its own few sentences, in `installer/wiina.iss` (`[Languages]` and `[CustomMessages]`). Translating them is optional.
