# plugin.json

`plugin.json` is at the root of your package. It tells DeckHost and the store what your plugin is.

```json
{
  "id": "you.plugin.example",
  "name": "Example",
  "version": "1.0.0",
  "author": "You",
  "description": "What it does, in a sentence.",
  "assembly": "You.Plugin.Example.dll",
  "hostApiVersion": 1,
  "kind": "application",
  "icon": "icon.png",
  "permissions": ["network"],
  "url": "https://example.com/docs",
  "repository": "https://github.com/you/plugin"
}
```

| Field | |
|---|---|
| `id` | 3–64 characters: lowercase letters, digits, `.`, `-`, `_`. Must match the `Id` of your plugin class. Don't change it later: people's keys refer to it. |
| `name`, `author`, `description` | What people see in DeckHost and the store. |
| `version` | `1.2.0` style; the store and updates compare it. |
| `assembly` | The `.dll` at the package root with your plugin class. |
| `hostApiVersion` | The plugin API version you built against (now 1). |
| `kind` | `application` (actions; this is what you get when you leave it out) or `device` (hardware). |
| `platforms` | Optional: the systems it runs on (`windows`, `macos`, `linux`), when it doesn't run everywhere. |
| `icon` | Optional image in the package, shown in the Plugins page and the store. |
| `url`, `repository` | Optional: your website or documentation, and your source code. They're on the plugin's documentation page in DeckHost, which also shows a `README.md` from your package (pictures in the package work) or else the README of a GitHub `repository`. |
| `permissions` | What the plugin does beyond drawing and reacting to input: `network`, `processes` (starts programs), `files`, `input` (presses keys, moves the mouse), `system` (volume, power, displays), `clipboard`. Shown to the user. DeckHost doesn't enforce it. |
