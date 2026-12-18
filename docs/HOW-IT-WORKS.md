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

## Other archive formats

| Format | Search | Replace |
|---|---|---|
| `.7z`, `.tar`, `.wim` | ✓ (SharpCompress) | ✓ with 7-Zip (`7z a` replaces the changed entries) |
| `.rar` | ✓ (SharpCompress) | ✓ with WinRAR's `Rar.exe` |
| `.gz`, `.tgz`, `.bz2`, `.xz` | ✓ | – single compressed streams cannot be updated in place |

The changed entries are staged with their original relative paths (and timestamps), the tool updates a working copy of the archive,
and the result is copied back into the original file in place.

## Interactive replace

*Find Next* and *Replace* work on the results of the last search. *Replace* re-reads the file, verifies that the selected match is still
at the same position with the same text, replaces only that occurrence and rescans the file. If anything changed in between, nothing is
written and the results are refreshed instead.
