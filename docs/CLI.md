# dv3fc – command-line reference

`dv3fc` (`dv3fc.exe` on Windows) uses exactly the same engine as the desktop application. It runs on Windows and Linux; see [Linux notes](#linux) for the differences.

```
dv3fc <target> [options]
dv3fc <target> --list <file.dv3fr | saved list name> [options]
dv3fc <target> -m regex -f "<find>" -r "<replace>" [-f ... -r ...] [options]
```

## Target

| Option | Meaning |
|---|---|
| `<target>`, `-t`, `--target <path>` | File, folder or archive. |
| `--kind auto\|file\|folder\|archive` | How to treat the target. `auto` (default) picks *folder* for directories, *archive* for `.zip`-family / `.tar` / `.tar.gz` / `.tgz` / `.tar.bz2` / `.gz` / `.bz2` / `.7z` / `.rar` (and anything with a ZIP signature), otherwise *file*. Use `--kind file` to edit e.g. a `.docx` as raw bytes instead of the files inside it. |
| `-i`, `--include "<patterns>"` | Only files (or archive entries) that match, e.g. `"*.config;*settings*.*"`. Default `*`. |
| `-x`, `--exclude "<patterns>"` | Files to skip. A pattern ending in `/` skips folders: `"bin/;obj/"`. |
| `-s`, `--recurse` / `--no-recurse` | Include sub-folders (default on). |
| `--hidden` | Include hidden and system files. |
| `--binary` | Also process binary files in folders/archives (a single file target is always processed). |
| `--max-size <MB>` | Skip larger files (default 512). |

### Patterns

* No slash → matched against the **file name**: `*.config`, `*inthefilename*.*`, `web.?onfig`.
* With a slash → matched against the **relative path**: `conf/*.xml`, `**/web.config`.
* `*.*` matches everything, also names without an extension (like Windows).
* Matching is case-insensitive (on Linux too). Separate patterns with `;`.

## Rules

| Option | Meaning |
|---|---|
| `-l`, `--list <path\|name>` | Use a saved list. Its mode, options and filters are applied (filters only if not given on the command line). |
| `-m`, `--mode standard\|extended\|xpath\|regex` | Engine (default standard, or the list's mode). |
| `-f`, `--find <text>` | Find text. Repeat `-f`/`-r` for more pairs – they run in order. |
| `-r`, `--replace <text>` | Replacement for the preceding `--find` (empty if omitted). |
| `--append` | With `--list`: add the `-f`/`-r` pairs to the list's pairs instead of replacing them. |
| `--match-case` / `--ignore-case` | Case sensitivity (default: match case). |
| `-w`, `--whole-word` | Whole words only. |
| `--no-multiline` | Regex: `^`/`$` only at the start/end of the file. |
| `--dotall` | Regex: `.` also matches line breaks. |
| `--save-list <file>` | Save the rules as a `.dv3fr` list (and add it to the library). Without a target, only saves. |
| `--name <text>` | List name for `--save-list`. |
| `--libraries` | Show the saved lists the library knows about. |

## Output

| Option | Meaning |
|---|---|
| `-o`, `--output <path>` | Write changed copies here; the target is not modified. For a file: the output file (or a folder to put it in). For a folder: a folder that mirrors the relative paths. For an archive: the output archive. |
| `--copy-unchanged` | With `-o`: also copy unchanged files, giving a complete mirror. |
| `--backup changed\|full\|none` | In-place mode. `changed` (default) copies each file just before it is changed; `full` copies the whole folder first; `none` makes no backup. |
| `--no-backup` | Same as `--backup none`. |
| `--touch` | Set "last modified" to now (default: keep the original timestamps). |
| `--encoding <name>` | Force an encoding (`utf-8`, `utf-16`, `utf-16be`, `windows-1252`, `1252`, `iso-8859-1`, …) instead of detecting it. |
| `--7z <path>`, `--rar <path>` | Location of 7-Zip / RAR (normally found automatically: `7z.exe` and `Rar.exe` in Program Files or on `PATH` on Windows; `7zz`, `7z`, `7za` and `rar` on `PATH` on Linux). |

Backup names: `settings.config` → `settings_backup.config`, folder `Site` → `Site_backup`, `app.zip` → `app_backup.zip`.
If the name is taken, a timestamp is appended (`settings_backup_20261218_101500.config`) so an earlier backup is never overwritten.

## Mode of operation

| Option | Meaning |
|---|---|
| `-n`, `--find-only`, `--dry-run` | Report matches; nothing is written. |
| `--json` | Machine-readable output (matches or the replace report). |
| `-q`, `--quiet` / `-v`, `--verbose` | Less / more output. |
| `--no-color` | No ANSI colours. |

## Exit codes

| Code | Meaning |
|---|---|
| 0 | Changes were made (or, with `--find-only`, matches were found). |
| 1 | Nothing matched. |
| 2 | Errors (some files could not be changed) or cancelled with Ctrl+C. |
| 3 | Invalid arguments, invalid pattern, target not found. |

## Examples

```powershell
# Normalise Windows line endings to LF in every log
dv3fc C:\Logs -m extended -f "\r\n" -r "\n" -i "*.log"

# Bump an assembly version in every project file, keep a full backup of the tree
dv3fc C:\src -i "*.csproj" -m xpath -f "//*[local-name()='Version']" -r "2.0.0" --backup full

# Preview a saved list as JSON (for scripts / CI)
dv3fc .\deploy -l "Release config (XPath)" --find-only --json

# Edit inside a NuGet package and write a new one
dv3fc My.Package.1.0.0.nupkg -i "*.nuspec" -m regex -f "<version>[^<]+" -r "<version>1.0.1" -o My.Package.1.0.1.nupkg
```

The desktop application also accepts a target and/or a list on its command line to pre-fill the window:

```powershell
Dv3FileChanger.exe C:\Sites --list "C:\Lists\Server migration.dv3fr"
```

## Linux

* Build or download the `linux-x64` / `linux-arm64` single-file binary; it needs neither the .NET runtime nor libicu.
* Quote patterns so the shell does not expand them: `-i "*.conf"`, not `-i *.conf`.
* Paths are case-sensitive, so `Web.config` and `web.config` are two files that are both processed. Include/exclude patterns still ignore case.
* In-place edits rewrite the same inode, keeping owner, group, permission bits, ACLs, hard links and extended attributes. Backups and `-o` copies get the original permission bits and modification time (not the owner – they belong to whoever runs `dv3fc`).
* `--touch` and the default "keep modification time" work as on Windows. Linux has no settable creation time, so that is not copied.
* `--encoding ansi` means Windows-1252 on Linux (there is no system ANSI code page).
* Saved lists and settings are read from `~/.config/Dv3FileChanger`, or from `$DV3_FILECHANGER_HOME`.
