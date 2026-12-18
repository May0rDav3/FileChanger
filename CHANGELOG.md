# Changelog

## 1.0.0 – 2026-12-18

First release.

- Desktop application (WPF) with start screen, saved-list library, results tree, syntax-highlighted preview and activity log.
- Four engines: Standard, Extended (escape sequences), XPath (surgical XML edits), Regex (.NET).
- Targets: single file of any type, folders (recursive, include/exclude filters), archives.
- Byte-exact encoding handling (BOM, UTF-8/16/32, declared and ANSI code pages, binary).
- Surgical ZIP editing that leaves untouched entries byte-identical; 7z/TAR via 7-Zip and RAR via WinRAR.
- In-place changes with `_backup` (changed files or full copy) or output to a separate location; timestamps preserved.
- `.dv3fr` list files storing pairs, mode, options and filters; Tools › Find & Replace menu.
- Command-line tool `dv3fc` with JSON output and exit codes; "Copy as Command Line" in the app.
