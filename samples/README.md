# Samples

Try the application safely on these files (use *Write changed copies to…* or work on a copy – in-place mode will change them).

| Path | What it is |
|---|---|
| `demo/` | A small "site": `web.config` (XML), `conf/app.properties`, `conf/settings.json` |
| `demo-package.zip` | The same files inside a ZIP archive |
| `lists/Server migration.dv3fr` | **Regex** – renames `old-sql-NN.corp.local` hosts, Staging → Production, DEBUG → INFO |
| `lists/Release config (XPath).dv3fr` | **XPath** – sets `appSettings` values in `web.config` |
| `lists/Line endings to LF.dv3fr` | **Extended** – converts CRLF to LF and tabs to four spaces |

```powershell
# preview from the command line
dv3fc samples\demo -l "samples\lists\Server migration.dv3fr" --find-only
dv3fc samples\demo-package.zip -l "samples\lists\Release config (XPath).dv3fr" -o "$env:TEMP\demo-changed.zip"
```
