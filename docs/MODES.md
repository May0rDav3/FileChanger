# The four find & replace engines

The mode belongs to the **list**: every pair of a list uses the same engine, and the mode is saved in the `.dv3fr` file,
so selecting a saved list switches the application to the right mode automatically.

Pairs always run **top to bottom**: pair 2 works on the text produced by pair 1, and so on.

## Standard

Literal text – what you type is exactly what is found and written. `$`, `\`, `.` have no special meaning.
Options: *Match case*, *Whole word*.

## Extended

Literal text plus escape sequences, so you can find and write characters you cannot type:

| Sequence | Character |
|---|---|
| `\n` | line feed (LF) |
| `\r` | carriage return (CR) |
| `\t` | tab |
| `\0` | NUL |
| `\\` | a single backslash |
| `\a` `\f` `\v` `\e` | bell, form feed, vertical tab, escape |
| `\xHH` | character by hex code, e.g. `\x1F` |
| `\uHHHH` | Unicode character, e.g. `\u00E9` (é) |
| `\oNNN` | octal, e.g. `\o101` (A) |
| `\dNNN` | decimal, e.g. `\d065` (A) |
| `\bNNNNNNNN` | binary, e.g. `\b01000001` (A) |

Unknown sequences are kept as typed. Examples: `\r\n` → `\n` (to LF), `\t` → four spaces, `;` → `;\r\n`.

## XPath

For XML files (`.config`, `.xml`, `.csproj`, `.nuspec`, `.xaml`, `.resx`, Office XML inside `.docx`/`.xlsx`, …).
**Find** is an XPath expression that selects nodes, **Replace** is the new value.

| Find selects | What is replaced |
|---|---|
| an attribute – `//add[@key='Server']/@value` | the attribute value (quotes kept; `& < "` escaped for you) |
| an element – `/configuration/appSettings/add[1]` | the element's content. Well-formed XML in the replacement is inserted as markup, anything else as escaped text. A self-closing `<x/>` becomes `<x>…</x>`. |
| a text node – `//name/text()` | the text |
| CDATA / comment – `//comment()` | the content between the delimiters |

* `{value}` in the replacement is replaced with the current value: `{value};extra` appends, `prefix-{value}` prepends.
* **Namespaces**: every prefix declared in the document can be used as-is; the *default* namespace is bound to the prefix `ns`
  (`//ns:PropertyGroup/ns:Version`). Or avoid prefixes with `//*[local-name()='Version']`.
* Expressions that return a value instead of nodes (e.g. `count(//add)`) are rejected.
* Files that are not well-formed XML are skipped (noted in the Activity tab).
* Only the selected characters change – the document is never re-serialised, so formatting, attribute order and quotes,
  comments, entities and the XML declaration are untouched.

## Regex

.NET regular expressions (the same flavour as C# / PowerShell).

* Options: *Match case*, *Whole word*, *^ $ per line* (on by default), *. matches \n*.
* Replacement: `$1`, `${name}`, `$0` (whole match), `$$` (a dollar sign); `\n`, `\r`, `\t`, `\0`, `\\` are turned into the characters.
* Each match has a 15-second time-out per file to protect against catastrophic backtracking.

| Goal | Find | Replace |
|---|---|---|
| Swap "First Last" | `(\w+) (\w+)` | `$2, $1` |
| Change a port | `(?<=port=)\d+` | `8443` |
| Rename a host, keep its number | `old-sql-(\d+)\.corp\.local` | `new-sql-$1.corp.local` |
| Trim trailing spaces | `[ \t]+$` | *(empty)* |
| Remove blank lines | `^\s*\r?\n` | *(empty)* |
