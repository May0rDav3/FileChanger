# How FileChanger keeps files intact

## Encoding detection

Each file is decoded with the first rule that reproduces its bytes **exactly** (decode → encode must give the original bytes):

1. **Byte order mark** – UTF-8, UTF-16 LE/BE, UTF-32 LE/BE. The exact BOM bytes are kept and written back.
2. **UTF-16 without BOM** – recognised by the pattern of zero bytes.
3. **Binary** – content with NUL bytes is mapped byte-for-byte (ISO-8859-1), so nothing can be lost.
4. **UTF-8** (this includes plain ASCII).
5. **Declared encoding** – `<?xml … encoding="windows-1252"?>` or `<meta charset=…>`.
6. **ANSI code page** of the system (e.g. Windows-1252).
7. Otherwise byte-for-byte.

When the result is written, the same encoding and BOM are used with a *strict* encoder: if a replacement contains a character
that the file's encoding cannot represent (say `価格` into a Windows-1252 file) the file is **not changed** and an error is reported.
Line endings are never touched; only the matched characters change. You can force an encoding under *Advanced* or with `--encoding`.

In folder and archive mode, binary files are skipped unless *Process binary files* (`--binary`) is on. A single selected file is
always processed, whatever its type.

## Writing files

* **In place**: the file is overwritten through the existing file handle (not deleted and re-created), so its security descriptor,
  owner, creation time, alternate data streams and attributes are preserved. Read-only files are made writable for the write and
  then restored. "Last modified" and "last accessed" are restored unless *Keep original timestamps* is off (`--touch`).
* **Output mode**: changed files are written to the output location with the original's timestamps and attributes.

## Backups

Before the first change to a file (in place), a copy is made:

| Target | Backup |
|---|---|
| File `settings.config` | `settings_backup.config` next to it |
| Folder `Site` | `Site_backup` next to it – only changed files (mirrored paths), or a full copy with *Everything* / `--backup full` |
| Archive `app.zip` | `app_backup.zip` next to it |

An existing backup is never overwritten – a timestamp is appended instead. A backup is made only once per session, so several
interactive *Replace* clicks still leave you with the true original. The backup and output folders are automatically excluded from scanning.

## Surgical ZIP editing

ZIP-based archives (`.zip`, `.jar`, `.war`, `.apk`, `.nupkg`, `.vsix`, `.docx`, `.xlsx`, `.pptx`, `.odt`, `.epub`, …) are handled natively:

1. The central directory is parsed (including Zip64 and archives with a prefix such as a self-extractor stub).
2. A new archive is written by copying every byte range verbatim, **except** the local records of the entries that changed.
3. A changed entry gets its original local header back (name, extra fields, version, flags) with a new CRC-32 and sizes, followed by
   the new data compressed with the **same method** (Deflate or Stored). Its data descriptor is dropped (sizes are now in the header).
4. The central directory records are copied and *patched* (CRC, sizes, offsets) – comments, external attributes, "version made by" and
   extra fields stay as they were. The end-of-central-directory record, Zip64 records, archive comment and any trailing bytes are kept.
5. The result is copied back into the original archive file in place (keeping its metadata).

Entry order, untouched entries' compressed bytes and all their metadata are therefore identical to the original. The entry timestamp
of a changed entry is kept unless *Keep original timestamps* is off.

Encrypted entries and entries compressed with methods other than Stored/Deflate are reported and left alone.

## Surgical TAR, gzip and bzip2 editing

TAR archives (`.tar`, `.tar.gz`/`.tgz`, `.tar.bz2`/`.tbz2`) and single compressed files (`.gz`, `.bz2`) are handled natively;
no external tool is needed:

* The TAR stream is parsed block by block, including POSIX `ustar` prefixes, GNU long names (`L`) and PAX extended headers (`x`).
* For a changed entry only its 512-byte header is touched: the size field is rewritten in the format it already used (octal, or base-256
  when larger) and the checksum is recomputed. Owner, group, mode, user/group names, link targets and the PAX records are not changed.
  Its data is replaced and padded to the block size.
* Every other byte (other entries, extension headers, directory entries, padding and the end-of-archive blocks) is copied exactly.
* **gzip**: the original header is written back unchanged (file name, modification time, OS byte, extra field and comment). Its header CRC is
  recomputed if it has one. The content is re-deflated at the level the `XFL` byte indicates. A multi-member gzip file is written as a
  single member, which decompresses to the same content.
* **bzip2** is recompressed with the standard block size.
* Entries whose size is stored only in a PAX header (files over 8 GB) can be searched but not changed.

## Other archive formats

| Format | Search | Replace |
|---|---|---|
| `.7z`, `.wim` | ✓ (SharpCompress) | ✓ with 7-Zip (`7z a` replaces the changed entries) |
| `.rar` | ✓ (SharpCompress) | ✓ with WinRAR's `Rar.exe` |
| `.xz`, `.txz`, `.zst`, `.lz` | ✓ | – these can be searched but not changed; extract, change and recompress them instead |

For 7z and RAR, the changed entries are staged with their original relative paths (and timestamps). The tool updates a working copy of
the archive, and the result is copied back into the original file in place.

## Undo

Before the application writes a file (in place, an output copy, or an archive), it saves the file's current bytes to a private folder
under `%TEMP%\Dv3FileChanger\undo`. This happens whatever the backup setting is. After the operation it records a SHA-256 hash of what
was written. **Undo** then:

1. checks that each file still has that hash. If another program changed a file in the meantime, nothing is restored until you confirm.
2. writes the original bytes back in place, keeping the file's identity and security settings, and restores its modification time;
3. deletes output copies that did not exist before the operation.

Up to 25 operations are kept, newest first. The snapshots are deleted when the application closes. Backups (`_backup`) created by
the operation are left in place.

## Interactive replace

*Find Next* and *Replace* work on the results of the last search. *Replace* re-reads the file, verifies that the selected match is still
at the same position with the same text, replaces only that occurrence and rescans the file. If anything changed in between, nothing is
written and the results are refreshed instead.

## Checking the user interface

Besides the unit tests (`dotnet test`), the desktop app has a self-test that drives its real commands:

```powershell
$env:DV3_SELFTEST = "$env:TEMP\dv3-selftest"         # where to write screenshots and selftest.log
$env:DV3_SELFTEST_TARGET = "C:\scratch\web.config"   # optional: a scratch file for a Replace All + Undo round trip
$env:DV3_FILECHANGER_HOME = "$env:TEMP\dv3-home"     # optional: keep your own settings untouched
.\dist\Dv3FileChanger.exe
```

It opens About, Cheat Sheet, Settings and Saved Lists through their menu commands, saves a picture of each, and records any exception
in `selftest.log`. If a target is given, it also runs Replace All (`old` → `NEW`) and Undo and checks that the file comes back
byte for byte. Use a scratch file: it is changed during the test.
