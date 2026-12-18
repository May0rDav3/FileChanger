# Changelog

## Unreleased

### New
- **The command-line tool runs on Linux** (x64, arm64, and Alpine via `linux-musl-x64`): `pwsh ./build.ps1 -Runtime linux-x64`.
  It is a single self-contained file with no dependency on the .NET runtime or libicu. CI tests it on Ubuntu, smoke-tests the binary
  and publishes `dv3fc-linux-x64.tar.gz` and `dv3fc-linux-arm64.tar.gz`.
  - File paths are compared case-sensitively on Linux, so files that differ only in case are processed, backed up and undone separately.
  - Unix permission bits are kept on in-place edits and copied to backups and `-o` copies.
  - 7-Zip and RAR are found on `PATH` (`7zz`, `7z`, `7za`, `rar`).

### Fixed
- Linux only: copying a file's creation time would have overwritten its modification time, because .NET falls back to that on Linux.
  Creation time is now only copied on Windows and macOS.

## 2.0.0 – 2026-12-18

### New
- **Undo** (`Ctrl+Alt+Z`, *Tools › Undo Last Change*, and an Undo button next to Replace All). Each Replace and Replace All can be
  undone in turn, back to the exact original bytes and modification times. It works without backups. It removes output copies that the
  operation created, and it asks before it overwrites a file another program has changed since then.
- **Native TAR, .tar.gz/.tgz, .tar.bz2, .gz and .bz2 editing**. These were search-only (or needed 7-Zip) and can now be changed
  surgically: untouched entries stay byte-identical, the gzip header (name, time, OS) is kept, and GNU long names and PAX headers are
  supported.
- Backups of double-extension archives keep the whole extension: `site.tar.gz` → `site_backup.tar.gz`.

### Fixed
- **Help › About, Help › Cheat Sheet, Settings, Manage Saved Lists and every message box failed to open and could close the
  application.** The shared dialog style set `WindowStartupLocation`, which WPF does not allow in a style. The error handler used the
  same style, so the app closed. The style is fixed, and the error handler now falls back to a plain Windows message box if a themed
  dialog ever fails.
- The cheat-sheet layout no longer wraps the Regex line.
- The status bar shows the real version number.

### Developer
- `DV3_SELFTEST` UI self-test that opens every window through its real command and checks a Replace All + Undo round trip (see docs/HOW-IT-WORKS.md).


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
