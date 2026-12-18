using System.Text;
using System.Text.Json;
using Dv3.FileChanger.Core.Engine;
using Dv3.FileChanger.Core.Matching;
using Dv3.FileChanger.Core.Models;
using Dv3.FileChanger.Core.Storage;
using Dv3.FileChanger.Core.Text;

namespace Dv3.FileChanger.Cli;

/// <summary>dv3fc – the command line edition of Dv3 FileChanger.</summary>
internal static class Program
{
    private const int ExitOk = 0, ExitNoMatches = 1, ExitErrors = 2, ExitUsage = 3;

    private static bool _quiet, _verbose, _noColor;

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Options o;
        try
        {
            o = Options.Parse(args);
        }
        catch (UsageException ex)
        {
            Error(ex.Message);
            Console.Error.WriteLine("Run 'dv3fc --help' for usage.");
            return ExitUsage;
        }

        if (o.Help) { PrintHelp(); return ExitOk; }
        if (o.Version) { Console.WriteLine($"dv3fc {typeof(Program).Assembly.GetName().Version?.ToString(3)} – Dv3 FileChanger by David McKenzie"); return ExitOk; }
        _quiet = o.Quiet;
        _verbose = o.Verbose;
        _noColor = o.NoColor || Console.IsOutputRedirected;
        if (o.Json) _quiet = true;

        var library = new ListLibrary();
        if (o.ListLibrary)
        {
            if (library.Entries.Count == 0) Console.WriteLine("No saved lists yet.");
            foreach (var e in library.Entries)
                Console.WriteLine($"{e.Name,-32} {e.Mode,-9} {e.PairCount,3} pair(s)  {e.Path}{(e.Exists ? "" : "  (missing)")}");
            return ExitOk;
        }

        // ---- rules --------------------------------------------------------------------------------
        RuleList rules;
        try
        {
            rules = BuildRules(o, library);
        }
        catch (Exception ex) when (ex is UsageException or IOException or InvalidDataException or JsonException)
        {
            Error(ex.Message);
            return ExitUsage;
        }

        if (o.SaveListPath is not null)
        {
            RuleListStore.Save(rules, o.SaveListPath);
            library.Register(o.SaveListPath, rules);
            Info($"List saved: {Path.GetFullPath(o.SaveListPath)}");
            if (o.Target is null) return ExitOk;
        }

        if (o.Target is null) { Error("No target given. Specify a file, folder or archive."); return ExitUsage; }
        if (!rules.ActivePairs().Any()) { Error("No find/replace pairs. Use --find/--replace or --list."); return ExitUsage; }

        var spec = new JobSpec
        {
            TargetPath = o.Target,
            Kind = o.Kind,
            Include = o.Include ?? rules.Defaults?.Include ?? "*",
            Exclude = o.Exclude ?? rules.Defaults?.Exclude ?? string.Empty,
            Recurse = o.Recurse ?? rules.Defaults?.Recurse ?? true,
            OutputPath = o.Output,
            CopyUnchangedToOutput = o.CopyUnchanged,
            Backup = o.Backup,
            PreserveTimestamps = !o.Touch,
            IncludeBinary = o.Binary,
            IncludeHidden = o.Hidden,
            ForcedEncoding = o.Encoding,
            SevenZipPath = o.SevenZip,
            RarPath = o.Rar,
        };
        if (o.MaxSizeMb is { } mb) spec.MaxFileSizeBytes = mb * 1024L * 1024L;

        ChangeSession session;
        try
        {
            session = new ChangeSession(spec, rules);
        }
        catch (RuleCompileException ex) { Error(ex.Message); return ExitUsage; }
        catch (Exception ex) when (ex is FileNotFoundException or ArgumentException or IOException) { Error(ex.Message); return ExitUsage; }

        session.Logged += e =>
        {
            if (o.Json) return;
            // The CLI prints its own summary; per-file success/info lines only in verbose mode.
            if (e.Level is LogLevel.Info or LogLevel.Success && !_verbose) return;
            WriteLog(e);
        };

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        Info($"{(o.FindOnly ? "Finding" : "Replacing")} in {session.Kind.ToString().ToLowerInvariant()} {session.RootPath}  [{rules.Mode}, {rules.ActivePairs().Count()} pair(s)]");
        if (!o.FindOnly)
            Info(session.OutputRoot is not null ? $"Output → {session.OutputRoot}" : $"In place, backup: {spec.Backup}");

        if (o.FindOnly)
        {
            var report = await session.FindAllAsync(null, cts.Token);
            if (o.Json)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    target = session.RootPath,
                    mode = rules.Mode.ToString(),
                    totalHits = report.TotalHits,
                    filesScanned = report.ItemsScanned,
                    items = report.Items.Select(i => new
                    {
                        file = i.Item.ContainerPath,
                        entry = i.Item.EntryPath,
                        encoding = i.Info.EncodingLabel,
                        hits = i.Hits.Select(h => new { pair = h.PairIndex + 1, line = h.Line, column = h.Column, match = h.MatchText, replacement = h.ReplacementText }),
                    }),
                }, RuleListStore.Json));
            }
            else
            {
                foreach (var item in report.Items)
                {
                    Color(ConsoleColor.Cyan, $"{item.Item.Display}");
                    Console.WriteLine($"  ({item.Hits.Count} match(es), {item.Info.EncodingLabel}, {item.Info.LineEndings})");
                    foreach (var h in item.Hits.Take(o.Verbose ? int.MaxValue : 20))
                        Console.WriteLine($"    {h.Line,6}:{h.Column,-4} #{h.PairIndex + 1}  {EscapeSequences.Visualize(h.MatchText, 60)}  →  {EscapeSequences.Visualize(h.ReplacementText, 60)}");
                    if (!o.Verbose && item.Hits.Count > 20) Console.WriteLine($"    … {item.Hits.Count - 20} more (use --verbose)");
                }
                Summary($"{report.TotalHits:N0} match(es) in {report.Items.Count:N0} of {report.ItemsScanned:N0} file(s) – {report.Elapsed.TotalSeconds:0.00}s");
            }
            return report.Cancelled ? ExitErrors : report.TotalHits > 0 ? ExitOk : ExitNoMatches;
        }
        else
        {
            var report = await session.ReplaceAllAsync(o.Quiet || o.Json ? null : new ConsoleProgress(), cts.Token);
            ConsoleProgress.Clear();
            if (o.Json)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    target = session.RootPath,
                    mode = rules.Mode.ToString(),
                    totalReplacements = report.TotalReplacements,
                    filesChanged = report.Changed.Count,
                    filesScanned = report.ItemsScanned,
                    errors = report.Errors,
                    backups = report.Backups,
                    changed = report.Changed.Select(c => new { file = c.Item.ContainerPath, entry = c.Item.EntryPath, replacements = c.Replacements, writtenTo = c.WrittenTo }),
                    log = report.Log.Where(l => l.Level is LogLevel.Error or LogLevel.Warning).Select(l => new { level = l.Level.ToString(), message = l.Message, item = l.Item?.Display }),
                }, RuleListStore.Json));
            }
            else
            {
                foreach (var c in report.Changed)
                    Console.WriteLine($"  {c.Replacements,6:N0}  {c.Item.Display}");
                foreach (var b in report.Backups) Info($"Backup: {b}");
                Summary($"{report.TotalReplacements:N0} replacement(s) in {report.Changed.Count:N0} file(s) – {report.Elapsed.TotalSeconds:0.00}s" +
                        (report.Errors > 0 ? $" – {report.Errors} error(s)" : ""));
            }
            if (report.Cancelled || report.Errors > 0) return ExitErrors;
            return report.TotalReplacements > 0 ? ExitOk : ExitNoMatches;
        }
    }

    private static RuleList BuildRules(Options o, ListLibrary library)
    {
        RuleList rules;
        if (o.List is not null)
        {
            var path = File.Exists(o.List) ? o.List : library.Find(o.List)?.Path
                ?? throw new UsageException($"List '{o.List}' not found (not a file and not a saved list name).");
            rules = RuleListStore.Load(path);
            library.Register(path, rules);
        }
        else
        {
            rules = new RuleList { Name = "Command line" };
        }

        if (o.Mode is { } m) rules.Mode = m;
        if (o.Pairs.Count > 0)
        {
            if (o.List is not null && !o.AppendPairs) rules.Pairs.Clear();
            rules.Pairs.AddRange(o.Pairs.Select(p => new RulePair(p.Find, p.Replace)));
        }
        if (o.MatchCase is { } mc) rules.Options.MatchCase = mc;
        if (o.WholeWord) rules.Options.WholeWord = true;
        if (o.Multiline is { } ml) rules.Options.Multiline = ml;
        if (o.DotAll) rules.Options.DotMatchesNewline = true;
        if (o.ListName is not null) rules.Name = o.ListName;
        return rules;
    }

    // ---------------------------------------------------------------------------------------------- output

    private static void WriteLog(LogEntry e)
    {
        var where = e.Item is null ? "" : $"{e.Item.Display}: ";
        switch (e.Level)
        {
            case LogLevel.Error: Color(ConsoleColor.Red, $"error   {where}{e.Message}\n", stderr: true); break;
            case LogLevel.Warning: Color(ConsoleColor.Yellow, $"warning {where}{e.Message}\n", stderr: true); break;
            default:
                if (!_quiet) Console.WriteLine($"        {where}{e.Message}");
                break;
        }
    }

    private static void Info(string message)
    {
        if (!_quiet) Color(ConsoleColor.DarkGray, message + "\n");
    }

    private static void Summary(string message)
    {
        if (!_quiet) Color(ConsoleColor.Green, message + "\n");
    }

    private static void Error(string message) => Color(ConsoleColor.Red, "error: " + message + "\n", stderr: true);

    private static void Color(ConsoleColor color, string text, bool stderr = false)
    {
        var w = stderr ? Console.Error : Console.Out;
        if (_noColor) { w.Write(text); return; }
        var old = Console.ForegroundColor;
        Console.ForegroundColor = color;
        w.Write(text);
        Console.ForegroundColor = old;
    }

    private sealed class ConsoleProgress : IProgress<ProgressInfo>
    {
        private static int _lastLen;

        public void Report(ProgressInfo value)
        {
            if (Console.IsOutputRedirected || value.Total == 0) return;
            var line = $"  [{value.Done}/{value.Total}] {value.Current}";
            if (line.Length > Console.WindowWidth - 1) line = line[..Math.Max(10, Console.WindowWidth - 2)];
            lock (typeof(ConsoleProgress))
            {
                Console.Write("\r" + line.PadRight(_lastLen));
                _lastLen = line.Length;
            }
        }

        public static void Clear()
        {
            if (_lastLen == 0 || Console.IsOutputRedirected) return;
            Console.Write("\r" + new string(' ', _lastLen) + "\r");
            _lastLen = 0;
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine(
"""
Dv3 FileChanger by David McKenzie – command line edition

USAGE
  dv3fc <target> [options]
  dv3fc <target> --list <file.dv3fr | saved list name> [options]
  dv3fc <target> -m regex -f "<find>" -r "<replace>" [-f ... -r ...] [options]

TARGET
  <target> / -t, --target <path>   File, folder or archive (.zip family, .7z, .rar, .tar ...)
  --kind auto|file|folder|archive  How to treat the target (default auto; e.g. --kind file
                                   edits a .docx as raw bytes instead of the files inside it)
  -i, --include "<patterns>"       Only files (or archive entries) matching, e.g. "*.config;*settings*.*"
  -x, --exclude "<patterns>"       Skip matching files; a pattern ending in / skips folders ("bin/;obj/")
  -s, --recurse / --no-recurse     Include sub-folders (default: on)
  --hidden                         Include hidden and system files
  --binary                         Also process binary files in folders/archives
  --max-size <MB>                  Skip files larger than this (default 512)

RULES
  -l, --list <path|name>           Use a saved list (.dv3fr). Its mode and options are applied.
  -m, --mode standard|extended|xpath|regex
  -f, --find <text>                Find text (repeat -f/-r for more pairs, in order)
  -r, --replace <text>             Replacement for the preceding --find (default: empty)
  --append                         With --list: add the -f/-r pairs to the list instead of replacing them
  --match-case / --ignore-case     Case sensitivity (default: match case)
  -w, --whole-word                 Whole words only
  --no-multiline                   Regex: ^ and $ only match at the start/end of the file
  --dotall                         Regex: . also matches line breaks
  --save-list <file.dv3fr>         Save the pairs + mode as a list (and add it to the library)
  --name <text>                    Name for --save-list
  --libraries                      Show the saved lists known to the library

OUTPUT
  -o, --output <path>              Write changed copies here (file, folder or archive) – the target
                                   is not touched. Without -o the target is changed in place.
  --copy-unchanged                 With -o: copy unchanged files too, giving a full mirror
  --backup changed|full|none       In place: back up changed files (default) / everything / nothing.
                                   File → name_backup.ext, folder → <folder>_backup, archive → name_backup.zip (site.tar.gz → site_backup.tar.gz)
  --no-backup                      Same as --backup none
  --touch                          Set "modified" to now (default: keep original timestamps)
  --encoding <name>                Force an encoding (utf-8, utf-16, windows-1252, 1252 ...)
  --7z <path> / --rar <path>       Path to 7z.exe / Rar.exe (auto detected)

MODE OF OPERATION
  -n, --find-only, --dry-run       Only report matches (nothing is written)
  --json                           Machine readable output
  -q, --quiet / -v, --verbose      Less / more output
  --no-color                       Plain output

EXIT CODES
  0 changes made / matches found   1 nothing matched   2 errors or cancelled   3 bad arguments

EXAMPLES
  dv3fc C:\Sites\web.config -f "Server=old" -r "Server=new"
  dv3fc C:\Sites -s -i "*.config" -m regex -f "(?<=port=)\d+" -r "8443"
  dv3fc app.zip -i "*.xml" -m xpath -f "//add[@key='Env']/@value" -r "Prod" -o app-prod.zip
  dv3fc C:\Data -l "Release settings" --find-only
  dv3fc C:\Logs -m extended -f "\r\n" -r "\n" -i "*.log"
""");
    }
}

internal sealed class UsageException(string message) : Exception(message);

internal sealed class Options
{
    public string? Target;
    public TargetKind Kind = TargetKind.Auto;
    public string? Include, Exclude, Output, List, Encoding, SevenZip, Rar, SaveListPath, ListName;
    public bool? Recurse, MatchCase, Multiline;
    public ReplaceMode? Mode;
    public readonly List<(string Find, string Replace)> Pairs = new();
    public bool WholeWord, DotAll, FindOnly, Json, Quiet, Verbose, NoColor, Touch, Binary, Hidden, CopyUnchanged, AppendPairs, Help, Version, ListLibrary;
    public BackupMode Backup = BackupMode.Changed;
    public int? MaxSizeMb;

    public static Options Parse(string[] args)
    {
        var o = new Options();
        string? pendingFind = null;
        void FlushFind()
        {
            if (pendingFind is not null) o.Pairs.Add((pendingFind, string.Empty));
            pendingFind = null;
        }

        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            string Value()
            {
                if (i + 1 >= args.Length) throw new UsageException($"{a} needs a value.");
                return args[++i];
            }

            switch (a)
            {
                case "-h" or "--help" or "/?" or "-?": o.Help = true; break;
                case "--version": o.Version = true; break;
                case "-t" or "--target": o.Target = Value(); break;
                case "--kind":
                    o.Kind = Enum.TryParse<TargetKind>(Value(), true, out var k) ? k : throw new UsageException("--kind must be auto, file, folder or archive.");
                    break;
                case "-i" or "--include" or "--filter": o.Include = Value(); break;
                case "-x" or "--exclude": o.Exclude = Value(); break;
                case "-s" or "--recurse" or "--subdirs": o.Recurse = true; break;
                case "--no-recurse": o.Recurse = false; break;
                case "--hidden": o.Hidden = true; break;
                case "--binary": o.Binary = true; break;
                case "--max-size": o.MaxSizeMb = int.TryParse(Value(), out var mb) && mb > 0 ? mb : throw new UsageException("--max-size must be a positive number of MB."); break;
                case "-l" or "--list": o.List = Value(); break;
                case "-m" or "--mode":
                    o.Mode = Value().ToLowerInvariant() switch
                    {
                        "standard" or "normal" or "text" => ReplaceMode.Standard,
                        "extended" or "ext" => ReplaceMode.Extended,
                        "xpath" or "xml" => ReplaceMode.XPath,
                        "regex" or "regexp" or "re" => ReplaceMode.Regex,
                        var v => throw new UsageException($"Unknown mode '{v}'. Use standard, extended, xpath or regex."),
                    };
                    break;
                case "-f" or "--find":
                    FlushFind();
                    pendingFind = Value();
                    break;
                case "-r" or "--replace":
                    if (pendingFind is null) throw new UsageException("--replace must follow a --find.");
                    o.Pairs.Add((pendingFind, Value()));
                    pendingFind = null;
                    break;
                case "--append": o.AppendPairs = true; break;
                case "--match-case": o.MatchCase = true; break;
                case "--ignore-case" or "-I": o.MatchCase = false; break;
                case "-w" or "--whole-word": o.WholeWord = true; break;
                case "--no-multiline": o.Multiline = false; break;
                case "--dotall" or "--singleline": o.DotAll = true; break;
                case "--save-list": o.SaveListPath = Value(); break;
                case "--name": o.ListName = Value(); break;
                case "--libraries" or "--lists": o.ListLibrary = true; break;
                case "-o" or "--output": o.Output = Value(); break;
                case "--copy-unchanged": o.CopyUnchanged = true; break;
                case "--backup":
                    o.Backup = Enum.TryParse<BackupMode>(Value(), true, out var b) ? b : throw new UsageException("--backup must be changed, full or none.");
                    break;
                case "--no-backup": o.Backup = BackupMode.None; break;
                case "--touch": o.Touch = true; break;
                case "--encoding": o.Encoding = Value(); break;
                case "--7z": o.SevenZip = Value(); break;
                case "--rar": o.Rar = Value(); break;
                case "-n" or "--find-only" or "--dry-run": o.FindOnly = true; break;
                case "--json": o.Json = true; break;
                case "-q" or "--quiet": o.Quiet = true; break;
                case "-v" or "--verbose": o.Verbose = true; break;
                case "--no-color": o.NoColor = true; break;
                default:
                    if (a.StartsWith('-') && a.Length > 1 && !File.Exists(a) && !Directory.Exists(a))
                        throw new UsageException($"Unknown option '{a}'.");
                    if (o.Target is not null) throw new UsageException($"Unexpected argument '{a}' (target already set to '{o.Target}').");
                    o.Target = a;
                    break;
            }
        }
        FlushFind();
        return o;
    }
}
