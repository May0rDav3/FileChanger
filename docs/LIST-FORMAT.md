# The `.dv3fr` list format

A Find & Replace list is a UTF-8 JSON file with the extension `.dv3fr`. It stores the pairs **together with the engine
(mode), its options and optionally the file filters**, so loading a list restores the complete setup.

```json
{
  "formatVersion": 1,
  "name": "Server migration",
  "description": "Moves the apps from the old SQL cluster to the new one",
  "mode": "Regex",
  "options": {
    "matchCase": true,
    "wholeWord": false,
    "multiline": true,
    "dotMatchesNewline": false,
    "regexReplacementEscapes": true
  },
  "pairs": [
    { "enabled": true, "find": "old-sql-(\\d+)\\.corp\\.local", "replace": "new-sql-$1.corp.local" },
    { "enabled": true, "find": "Staging", "replace": "Production", "note": "environment name" },
    { "enabled": false, "find": "DEBUG", "replace": "INFO" }
  ],
  "defaults": {
    "include": "*.config;*.json;*.properties",
    "exclude": "bin/;obj/",
    "recurse": true
  },
  "created": "2026-12-18T09:00:00-05:00",
  "modified": "2026-12-18T09:30:00-05:00"
}
```

| Field | Meaning |
|---|---|
| `formatVersion` | Always `1` for this version. Newer formats are refused with a clear message. |
| `name` | Shown in the title, the menus and the start screen. |
| `description` | Optional free text. |
| `mode` | `Standard`, `Extended`, `XPath` or `Regex`. |
| `options` | Matching options (see [MODES.md](MODES.md)). `wholeWord`/`matchCase` do not apply to XPath. |
| `pairs` | In execution order. `enabled: false` keeps a pair in the list without running it. `note` is optional. |
| `defaults` | Optional include/exclude/recurse filters that are applied when the list is selected. The desktop app saves the current filters automatically. |

Comments (`//`) and trailing commas are tolerated when reading, so lists can be edited by hand.

## The library

Every list you save or load (in the app or with `dv3fc --list/--save-list`) is remembered in
`%APPDATA%\Dv3FileChanger\library.json` and offered under **Tools › Find & Replace**, the **Saved** button and the start screen.
The library only stores the *path*; the list file stays where you saved it (by default `Documents\Dv3 FileChanger\Lists`).
Remove entries with **Tools › Find & Replace › Manage Saved Lists…** – the file itself is not deleted.

Set the environment variable `DV3_FILECHANGER_HOME` to keep settings and the library somewhere else (e.g. a portable install).
