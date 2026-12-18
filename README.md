<p align="center">
  <img src="assets/brand/dv3-logo.png" alt="Dv3" width="360">
</p>

<h1 align="center">Dv3 FileChanger <br/><sub>by David McKenzie</sub></h1>

<p align="center">
  <b>Precision find &amp; replace for files, folders and archives.</b><br>
  Standard · Extended · XPath · Regex — with every byte you didn't ask to change left exactly as it was.
</p>

<p align="center">
  <img src="docs/images/regex-folder.png" alt="Dv3 FileChanger main window" width="900">
</p>

---

## Why FileChanger?

Most find & replace tools re-save the whole file. That quietly changes encodings, strips byte-order marks,
normalises line endings, bumps timestamps or – for archives – rebuilds the entire ZIP. For configuration files,
packages and deployment artifacts that is often enough to break them.

FileChanger edits **surgically**:

| What | What FileChanger guarantees |
|---|---|
| **Encoding** | Detected exactly (BOM, UTF-8, UTF-16 LE/BE, UTF-32, declared XML/HTML encodings, ANSI code page) and written back the same way. A file is only decoded with an encoding that reproduces it **byte-for-byte**; if a replacement contains a character the file's encoding cannot store, that file is **refused, not mangled**. |
| **BOM & line endings** | The original BOM bytes are re-written as they were. Line endings are never normalised – only the characters you replace change. |
| **Binary files** | Mapped 1:1 (byte-exact) so a single selected file of *any* type can be edited. |
| **File metadata** | Files are overwritten *in place* (same file object), so ACLs, owner, creation time, alternate data streams and attributes stay. "Last modified" is kept by default. |
| **ZIP archives** | Only the changed entries are rewritten. Every other entry keeps its exact compressed bytes, local header, extra fields and position; the central directory is patched rather than rebuilt; archive comment, self-extractor stubs and Zip64 records are preserved. Same result as extracting a file, editing it and dragging it back in – only less invasive. |
| **XML (XPath mode)** | Only the selected attribute value / element content / text changes. Quotes, whitespace, comments, entities and the XML declaration are untouched – the document is never re-serialised. |

## Features

- **Four engines**
  - **Standard** – literal text.
  - **Extended** – literal text plus escape sequences `\n \r \t \0 \\ \xHH \uHHHH \oNNN \dNNN \bNNNNNNNN` for invisible characters.
  - **XPath** – `//appSettings/add[@key='Server']/@value` → `new-host`. `{value}` inserts the current value; the default namespace is available as `ns:`.
  - **Regex** – .NET regular expressions with `$1`, `${name}`, look-arounds, `\n` in replacements, *^ $ per line* and *dot matches newline* options.
- **Targets**: a single file of any type · a folder (optionally with sub-folders) · an archive: the `.zip` family (incl. `.jar .nupkg .docx .xlsx .apk …`), `.tar`, `.tar.gz`/`.tgz`, `.tar.bz2`, single `.gz`/`.bz2` files, `.7z` and `.rar`.
- **Filters**: `*.config;*settings*.*` style include patterns, excludes, folder excludes (`bin/;obj/`), path patterns (`conf/*.xml`, `**/web.config`).
- **Unlimited Find / Replace pairs** – run top to bottom, each on the result of the previous one. Enable/disable, reorder, duplicate. Invalid regex/XPath is flagged live.
- **Find Next / Find Previous / Find All / Replace / Replace All**, with a results tree (file → matches with the replacement previewed inline) and a syntax-highlighted preview that highlights every match.
- **Saved lists** (`.dv3fr`): the pairs *and* the engine, options and filters are saved together. Saved or loaded lists appear under **Tools › Find & Replace** and on the start screen – selecting one switches the app to the right mode automatically.
- **Safe output**: change in place with an automatic `_backup` (changed files only, or a full copy), or write changed copies to a separate file / folder / archive.
- **Undo** (`Ctrl+Alt+Z`): every Replace and Replace All can be undone, step by step, back to the exact original bytes and timestamps. This works even with backups turned off, and later edits made by other programs are never overwritten without asking.
- **Command line** (`dv3fc`, for Windows **and Linux**) with the same engine – and **Tools › Copy as Command Line** turns what you set up in the window into a ready-to-run command.
- Drag & drop targets and lists, keyboard shortcuts, cancellable background jobs, activity log.

<p align="center">
  <img src="docs/images/xpath-zip.png" alt="XPath replace inside a ZIP archive" width="900">
</p>

## Getting started

### Download / build

Requirements: Windows 10 or 11 (x64) for the desktop application. The command-line tool also runs on Linux (x64 and arm64), see [Linux](#linux). To build: the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
git clone https://github.com/May0rDav3/FileChanger.git
cd FileChanger
.\build.ps1            # runs the tests and publishes self-contained single-file builds to .\dist
```

`dist\Dv3FileChanger.exe` is the desktop application, `dist\dv3fc.exe` the command-line tool. Neither needs the .NET runtime to be installed.

#### Linux

The desktop application is Windows-only, but `dv3fc` runs on Linux with the same engine, rules and saved lists. Download `dv3fc-linux-x64.tar.gz` (or `-arm64`) from the release, or build it with [PowerShell 7](https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-linux):

```bash
pwsh ./build.ps1 -Runtime linux-x64     # or linux-arm64, linux-musl-x64 (Alpine)
sudo install -m 755 dist/dv3fc /usr/local/bin/
dv3fc /etc/myapp -i "*.conf" -f "host=old" -r "host=new" --find-only
```

It is a single file with no dependencies – not even the .NET runtime or libicu – so it also suits minimal containers. On Linux:

* Paths are **case-sensitive**: `Web.config` and `web.config` are separate files. (Include/exclude *patterns* still ignore case.)
* Editing in place keeps the file's inode, so **owner, group, permissions, hard links and extended attributes are unchanged**. Backups and `-o` copies get the original permission bits and modification time.
* For `.7z` install `7zip` (`7zz`) or `p7zip-full` (`7z`); for `.rar`, RARLAB's `rar`. They are found on `PATH`, or pass `--7z` / `--rar`.
* Saved lists live in `~/.config/Dv3FileChanger` (override with `DV3_FILECHANGER_HOME`).

Optional: install [7-Zip](https://www.7-zip.org/) to write back into `.7z` archives and [WinRAR](https://www.win-rar.com/) for `.rar` (a proprietary format). Both are found automatically. ZIP, TAR, `.tar.gz`, `.tar.bz2`, `.gz` and `.bz2` are edited natively and need nothing extra. Without them those archives can still be searched.

### Using the application

1. **Start screen** – *Add Find & Replace pairs* to start a new list, *Load a saved list…*, or pick one of your saved lists.
2. **Target** (left) – choose *File*, *Folder* or *Archive* and browse (or drag it onto the window). For folders and archives set the include / exclude filter and whether sub-folders are included.
3. **Output** – *Change in place* (with a backup) or *Write changed copies to…* another location.
4. **Rules** – pick the mode, type your pairs. Each pair shows how many hits it had after a search.
5. **Find Next (F3)** walks through matches one by one; **Replace (Ctrl+R)** replaces the selected match and moves on; **Find All (F5)** lists everything; **Replace All (Ctrl+Shift+R)** does the lot after a confirmation that tells you exactly what will happen.
6. Changed your mind? **Undo (Ctrl+Alt+Z)** appears next to Replace All and puts the files back exactly as they were.
7. **Save (Ctrl+S)** the list. Next time: *Tools › Find & Replace › your list*.

| Shortcut | Action | Shortcut | Action |
|---|---|---|---|
| `F3` / `Shift+F3` | Find next / previous | `Ctrl+N` | New list |
| `F5` | Find all | `Ctrl+L` | Load list |
| `Ctrl+R` | Replace current | `Ctrl+S` / `Ctrl+Shift+S` | Save / Save as |
| `Ctrl+Shift+R` | Replace all | `Ctrl+Enter` | Add pair |
| `Ctrl+O` | Browse for target | `Esc` | Cancel a running job |
| `Ctrl+Alt+Z` | Undo the last replace | | |

### Command line

```powershell
# simple replace in one file (backup: web_backup.config)
dv3fc C:\Sites\web.config -f "Server=old" -r "Server=new"

# regex over every *.config in a folder tree, preview only
dv3fc C:\Sites -s -i "*.config" -m regex -f "(?<=port=)\d+" -r "8443" --find-only

# XPath inside a ZIP, written to a new archive (original untouched)
dv3fc app.zip -i "*.xml" -m xpath -f "//add[@key='Env']/@value" -r "Prod" -o app-prod.zip

# use a saved list by name or path
dv3fc C:\Data -l "Server migration"
```

Without `-o` the target is changed in place and backed up first (`name_backup.ext`, `<folder>_backup`, `archive_backup.zip`).
See **[docs/CLI.md](docs/CLI.md)** for every option, exit codes and JSON output.

## Documentation

- [docs/CLI.md](docs/CLI.md) – command-line reference
- [docs/MODES.md](docs/MODES.md) – the four engines, escape sequences, XPath rules and regex tips
- [docs/LIST-FORMAT.md](docs/LIST-FORMAT.md) – the `.dv3fr` list file format
- [docs/HOW-IT-WORKS.md](docs/HOW-IT-WORKS.md) – encoding detection, surgical ZIP editing, backups and metadata
- [samples/](samples) – demo files and example lists to try

## Project layout

```
src/Dv3.FileChanger.Core   engine: encodings, matchers, surgical ZIP, archives, jobs (no UI)
src/Dv3.FileChanger.App    WPF desktop application (Dv3FileChanger.exe)
src/Dv3.FileChanger.Cli    command-line tool (dv3fc / dv3fc.exe – Windows and Linux)
tests/                     xUnit tests (encodings, modes, filters, ZIP surgery, 7-Zip round trip)
samples/                   demo data and example .dv3fr lists
tools/make_assets.py       regenerates the logo/icon from assets/brand
```

## License

Copyright © 2026 David McKenzie. Licensed under the **PolyForm Noncommercial License 1.0.0** – see [LICENSE.md](LICENSE.md).

Third-party components: [AvalonEdit](https://github.com/icsharpcode/AvalonEdit) (MIT), [SharpCompress](https://github.com/adamhathcock/sharpcompress) (MIT).
