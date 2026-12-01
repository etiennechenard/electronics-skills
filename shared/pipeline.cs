// The incremental pipeline: each stage of a project's toolchain declared as
// data (its tool, inputs, outputs and gate), content-hash stamps of what a
// stage last ran on, and a runner that re-runs only the stale stages, in
// order, stopping at the first failed gate. Plus WriteIfChanged, the one
// write path for generated files, so a regenerated file that came out the
// same keeps its bytes and its timestamp.
//
// Shared by pcb-as-code and 3dpart-as-code. The canonical copy is
// electronics-skills/shared/pipeline.cs; the templates/ copies must stay
// byte-identical (a test in each suite holds that).
//
// Library file for #:include — types only, no top-level statements, no
// dependencies beyond the BCL.

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Pipeline;

/// How long a stage takes: Slow ones (an autorouter) are flagged in --status.
public enum Cost { Fast, Slow }

/// One stage: `dotnet run <Tool> -- <Args>`. Every path is relative to the
/// plan's Root, with forward slashes; Inputs and Outputs are globs (`*` within
/// a folder, `**` across folders). The tool's own file and everything its
/// `#:include` lines pull in (transitively) are inputs without being listed.
/// Outputs are never inputs of their own stage (a tool may read its last
/// result, as a router reads the copper it keeps).
public sealed record Stage(string Name, string Tool)
{
    public string[] Args { get; init; } = [];
    public string[] Inputs { get; init; } = [];
    public string[] Outputs { get; init; } = [];
    /// A regex the tool's output (stdout + stderr) must match, besides exit 0:
    /// `TOTAL PROBLEMS: 0\b`.
    public string? Gate { get; init; }
    public Cost Cost { get; init; } = Cost.Fast;
    /// The working directory, Root-relative; default Root.
    public string? Cwd { get; init; }
}

/// A project's pipeline. Stages run in list order; a stage may only consume
/// what an earlier one produces. StampDir (Root-relative, gitignored) holds
/// one stamp per stage, its log and the run lock. Downstream lists other
/// pipelines' make.cs (Root-relative) run after this one when present: the
/// board pipeline hands over to the case pipeline that reads its boards.
public sealed record Plan(string Root, string StampDir, IReadOnlyList<Stage> Stages)
{
    public IReadOnlyList<string> Downstream { get; init; } = [];
}

/// What a stage last ran on: sha256 of every input and output, and the gate
/// line it passed with.
/// `Recipe` is the stage's arguments, gate pattern, output globs and folder as they were (null in a
/// stamp written before it was recorded: taken as unchanged).
public sealed record Stamp(IReadOnlyDictionary<string, string> Inputs, IReadOnlyDictionary<string, string> Outputs,
    string? Gate, DateTime At, string? Recipe = null)
{
    public static Stamp? Load(string path)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var r = doc.RootElement;
            static Dictionary<string, string> Map(JsonElement e) =>
                e.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "", StringComparer.OrdinalIgnoreCase);
            return new(Map(r.GetProperty("inputs")), Map(r.GetProperty("outputs")),
                r.TryGetProperty("gate", out var g) ? g.GetString() : null,
                r.GetProperty("at").GetDateTime(),
                r.TryGetProperty("recipe", out var rc) ? rc.GetString() : null);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            return null; // a damaged stamp is no stamp: the stage re-runs
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("at", At);
            if (Gate is not null)
                w.WriteString("gate", Gate);
            if (Recipe is not null)
                w.WriteString("recipe", Recipe);
            foreach (var (name, map) in new[] { ("inputs", Inputs), ("outputs", Outputs) })
            {
                w.WriteStartObject(name);
                foreach (var (k, v) in map.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                    w.WriteString(k, v);
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        File.WriteAllBytes(path, ms.ToArray());
    }
}

public static class Hashes
{
    /// The value recorded for an input that does not exist (yet).
    public const string Missing = "missing";

    /// sha256 of a file's bytes, lower-case hex; Missing when absent.
    public static string Of(string path)
    {
        if (!File.Exists(path))
            return Missing;
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
    }

    /// {Root-relative path -> hash} for files given Root-relative.
    public static Dictionary<string, string> Map(string root, IEnumerable<string> rel) =>
        rel.Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(f => f, f => Of(Path.Combine(root, f)), StringComparer.OrdinalIgnoreCase);
}

/// Root-relative globs: `*` and `?` stay within a folder, `**` crosses them.
public static class Glob
{
    /// Folders a `**` walk never enters: build trees, VCS, venvs, stamp dirs.
    static bool Skip(string dirName) =>
        dirName.StartsWith('.') || dirName is "bin" or "obj" or "node_modules" or "__pycache__";

    public static bool IsPattern(string glob) => glob.IndexOfAny(['*', '?']) >= 0;

    public static Regex ToRegex(string glob)
    {
        var sb = new StringBuilder("^");
        for (var i = 0; i < glob.Length; i++)
        {
            var c = glob[i];
            if (c == '*' && i + 1 < glob.Length && glob[i + 1] == '*')
            {
                i++;
                if (i + 1 < glob.Length && glob[i + 1] == '/')
                {
                    i++;
                    sb.Append("(?:.*/)?");
                }
                else
                    sb.Append(".*");
            }
            else if (c == '*')
                sb.Append("[^/]*");
            else if (c == '?')
                sb.Append("[^/]");
            else
                sb.Append(Regex.Escape(c.ToString()));
        }
        return new Regex(sb.Append('$').ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public static bool Matches(string glob, string rel) => ToRegex(glob).IsMatch(Norm(rel));

    /// The existing files a glob names, Root-relative with forward slashes,
    /// sorted. A plain path names itself when it exists.
    public static List<string> Expand(string root, string glob)
    {
        glob = Norm(glob);
        if (!IsPattern(glob))
            return File.Exists(Path.Combine(root, glob)) ? [glob] : [];
        var segs = glob.Split('/');
        var lit = segs.TakeWhile(s => !IsPattern(s)).ToArray();
        var baseRel = string.Join('/', lit);
        var baseAbs = Path.Combine(root, baseRel);
        if (!Directory.Exists(baseAbs))
            return [];
        var rx = ToRegex(glob);
        var deep = glob.Contains("**") || segs.Length - lit.Length > 1;
        var found = new List<string>();
        void Walk(string dir)
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                var rel = Norm(Path.GetRelativePath(root, f));
                if (rx.IsMatch(rel))
                    found.Add(rel);
            }
            if (deep)
                foreach (var d in Directory.EnumerateDirectories(dir))
                    if (!Skip(Path.GetFileName(d)))
                        Walk(d);
        }
        Walk(baseAbs);
        found.Sort(StringComparer.OrdinalIgnoreCase);
        return found;
    }

    public static string Norm(string p) => p.Replace('\\', '/');
}

public static class Includes
{
    /// The file and every file its `#:include` lines pull in, transitively,
    /// as full paths (an include is relative to the file that names it).
    public static List<string> Closure(string file)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        void Visit(string f)
        {
            f = Path.GetFullPath(f);
            if (!seen.Add(f))
                return;
            order.Add(f);
            if (!File.Exists(f))
                return;
            foreach (var line in File.ReadLines(f))
            {
                var t = line.TrimStart();
                if (t.StartsWith("#:include ", StringComparison.Ordinal))
                    Visit(Path.Combine(Path.GetDirectoryName(f)!, t["#:include ".Length..].Trim()));
            }
        }
        Visit(file);
        return order;
    }
}

public static class Files
{
    /// Write `text` to `path` only when the result differs from what is
    /// there. `normalize` runs on the freshly written copy first (a resave by
    /// the file's own tool), so the comparison is on the final bytes. The copy
    /// has the target's file name, in a scratch folder next to it, so a tool
    /// that names side files after it leaves them there. Returns true when
    /// the file was (re)written.
    public static bool WriteIfChanged(string path, string text, Action<string>? normalize = null)
    {
        path = Path.GetFullPath(path);
        var scratch = Path.Combine(Path.GetDirectoryName(path)!, ".~new-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(scratch);
        try
        {
            var tmp = Path.Combine(scratch, Path.GetFileName(path));
            File.WriteAllText(tmp, text);
            normalize?.Invoke(tmp);
            if (File.Exists(path) && Same(tmp, path))
                return false;
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        finally
        {
            try { Directory.Delete(scratch, recursive: true); } catch (IOException) { }
        }
    }

    static bool Same(string a, string b)
    {
        var fa = new FileInfo(a);
        var fb = new FileInfo(b);
        return fa.Length == fb.Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
    }
}

/// The runner. `Exec` runs one stage and returns (exit code, output); the
/// default is `dotnet run`, echoing each line; tests substitute their own.
public sealed class Runner
{
    public delegate (int Rc, string Output) Executor(Stage stage, string toolPath, string cwd);

    readonly Plan _plan;
    readonly TextWriter _out;
    public Executor Exec { get; init; }

    public Runner(Plan plan, TextWriter? output = null)
    {
        _plan = plan;
        _out = output ?? Console.Out;
        Exec = DotnetRun;
        var names = plan.Stages.GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (names.Count > 0)
            throw new ArgumentException($"duplicate stage name(s): {string.Join(", ", names)}");
    }

    string Abs(string rel) => Path.GetFullPath(Path.Combine(_plan.Root, rel));
    string Rel(string abs) => Glob.Norm(Path.GetRelativePath(_plan.Root, abs));
    string StampPath(Stage s) => Path.Combine(Abs(_plan.StampDir), s.Name + ".json");
    string LogPath(Stage s) => Path.Combine(Abs(_plan.StampDir), s.Name + ".log");
    string LockPath => Path.Combine(Abs(_plan.StampDir), "make.lock");

    /// The stage's inputs, Root-relative: its tool's include closure plus its
    /// Inputs globs (a plain path that does not exist yet is kept: it hashes
    /// as Missing), minus its own outputs.
    public List<string> InputFiles(Stage s)
    {
        var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Includes.Closure(Abs(s.Tool)))
            set.Add(Rel(f));
        foreach (var g in s.Inputs)
        {
            if (!Glob.IsPattern(g))
                set.Add(Glob.Norm(g));
            else
                foreach (var f in Glob.Expand(_plan.Root, g))
                    set.Add(f);
        }
        var outs = s.Outputs.Select(Glob.ToRegex).ToList();
        return [.. set.Where(f => !outs.Any(r => r.IsMatch(f)))];
    }

    public List<string> OutputFiles(Stage s) =>
        [.. s.Outputs.SelectMany(g => Glob.Expand(_plan.Root, g)).Distinct(StringComparer.OrdinalIgnoreCase)];

    static string Recipe(Stage s) => string.Join(" ", s.Args) + " | " + s.Gate + " | " + string.Join(",", s.Outputs) + " | " + s.Cwd;

    /// Why the stage must run, or null when its stamp still holds.
    public string? Reason(Stage s)
    {
        var stamp = Stamp.Load(StampPath(s));
        if (stamp is null)
            return "never run";
        if (stamp.Recipe is { } recipe && recipe != Recipe(s))
            return "arguments, gate, outputs or folder changed";
        var now = Hashes.Map(_plan.Root, InputFiles(s));
        foreach (var (f, h) in now)
        {
            if (!stamp.Inputs.TryGetValue(f, out var old))
                return $"new input {f}";
            if (old != h)
                return h == Hashes.Missing ? $"input {f} missing" : $"{f} changed";
        }
        foreach (var f in stamp.Inputs.Keys)
            if (!now.ContainsKey(f))
                return $"input {f} gone";
        foreach (var (f, h) in stamp.Outputs)
        {
            var cur = Hashes.Of(Abs(f));
            if (cur == Hashes.Missing)
                return $"output {f} missing";
            if (cur != h)
                return $"output {f} edited";
        }
        return null;
    }

    /// The earlier stages whose outputs this one reads.
    public List<Stage> Upstream(Stage s)
    {
        var i = IndexOf(s);
        var ins = InputFiles(s);
        return [.. _plan.Stages.Take(i).Where(u =>
            u.Outputs.Any(g => s.Inputs.Contains(g, StringComparer.OrdinalIgnoreCase)
                || ins.Any(f => Glob.Matches(g, f))))];
    }

    int IndexOf(Stage s) => _plan.Stages.ToList().FindIndex(x => x.Name.Equals(s.Name, StringComparison.OrdinalIgnoreCase));

    /// Each stage with its reason to run: its own, or "after X" when an
    /// upstream stage will run first (it may or may not change this one's
    /// inputs). Null = fresh.
    public List<(Stage Stage, string? Reason)> Status()
    {
        var res = new List<(Stage, string?)>();
        var stale = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in _plan.Stages)
        {
            var r = Reason(s);
            if (r is null)
            {
                var up = Upstream(s).FirstOrDefault(u => stale.Contains(u.Name));
                if (up is not null)
                    r = $"after {up.Name}";
            }
            if (r is not null)
                stale.Add(s.Name);
            res.Add((s, r));
        }
        return res;
    }

    /// The live make running on this StampDir, if any (its pid).
    public int? Running()
    {
        if (!File.Exists(LockPath))
            return null;
        if (!int.TryParse(File.ReadAllText(LockPath).Trim(), out var pid) || pid == Environment.ProcessId)
            return null;
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return p.HasExited ? null : pid;
        }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
        catch (System.ComponentModel.Win32Exception) { return null; }   // another user's process: not this user's make
    }

    /// Run the stale stages (or `only`), re-judging each one when its turn
    /// comes, so a stage whose inputs came out unchanged is skipped. Returns
    /// 0, or 1 at the first failure (no stamp written for it).
    public int Make(ISet<string>? only = null, ISet<string>? force = null, bool dryRun = false)
    {
        var pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ran = 0;
        foreach (var s in _plan.Stages)
        {
            if (only is { Count: > 0 } && !only.Contains(s.Name))
                continue;
            var reason = force is not null && (force.Contains(s.Name) || force.Contains("all")) ? "forced" : Reason(s);
            if (reason is null && dryRun && Upstream(s).FirstOrDefault(u => pending.Contains(u.Name)) is { } up)
                reason = $"after {up.Name}";
            if (reason is null)
            {
                _out.WriteLine($"fresh: {s.Name}");
                continue;
            }
            pending.Add(s.Name);
            if (dryRun)
            {
                _out.WriteLine($"would run: {s.Name} ({reason}){(s.Cost == Cost.Slow ? " [slow]" : "")}");
                continue;
            }
            _out.WriteLine($"RUN: {s.Name} ({reason}){(s.Cost == Cost.Slow ? " [slow]" : "")}");
            var inputs = Hashes.Map(_plan.Root, InputFiles(s));
            var sw = Stopwatch.StartNew();
            var (rc, text) = Exec(s, Abs(s.Tool), Abs(s.Cwd ?? "."));
            Directory.CreateDirectory(Abs(_plan.StampDir));
            File.WriteAllText(LogPath(s), text);
            string? gate = null;
            if (rc == 0 && s.Gate is not null)
            {
                var m = Regex.Match(text, s.Gate, RegexOptions.Multiline);
                if (m.Success)
                    gate = m.Value.Trim();
                else
                    rc = -1;
            }
            if (rc != 0)
            {
                File.Delete(StampPath(s));
                _out.WriteLine(rc == -1 ? $"FAILED: {s.Name}: gate /{s.Gate}/ not met" : $"FAILED: {s.Name}: exit {rc}");
                foreach (var line in text.TrimEnd().Split('\n').TakeLast(15))
                    _out.WriteLine($"  | {line.TrimEnd()}");
                _out.WriteLine($"  log: {Rel(LogPath(s))}");
                return 1;
            }
            var outputs = OutputFiles(s);
            if (s.Outputs.Length > 0 && outputs.Count == 0)
                _out.WriteLine($"warning: {s.Name} wrote none of its Outputs ({string.Join(", ", s.Outputs)}): check the globs");
            new Stamp(inputs, Hashes.Map(_plan.Root, outputs), gate, DateTime.UtcNow, Recipe(s)).Save(StampPath(s));
            ran++;
            _out.WriteLine($"ok: {s.Name} ({sw.Elapsed.TotalSeconds:0}s){(gate is null ? "" : $" — {gate}")}");
        }
        if (!dryRun)
            _out.WriteLine($"MAKE OK: {ran} stage(s) run");
        return 0;
    }

    public (int Rc, string Output) DotnetRun(Stage s, string tool, string cwd) =>
        RunProcess("dotnet", ["run", tool, .. s.Args.Length > 0 ? ["--", .. s.Args] : Array.Empty<string>()], cwd, _out);

    /// Run a process, echoing each line (indented) and returning all of it.
    public static (int Rc, string Output) RunProcess(string exe, IEnumerable<string> args, string cwd, TextWriter? echo)
    {
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        var sb = new StringBuilder();
        var gate = new object();
        using var p = new System.Diagnostics.Process { StartInfo = psi };
        void Line(string? l)
        {
            if (l is null)
                return;
            lock (gate)
            {
                sb.AppendLine(l);
                echo?.WriteLine($"    {l}");
            }
        }
        p.OutputDataReceived += (_, e) => Line(e.Data);
        p.ErrorDataReceived += (_, e) => Line(e.Data);
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        p.WaitForExit();
        return (p.ExitCode, sb.ToString());
    }

    /// What make and --status print while another make holds the lock.
    public string RunningLine(int pid) =>
        $"MAKE RUNNING (pid {pid}): wait for it to finish (no make running? that pid is another program's now: delete {Rel(LockPath)})";

    /// Hold the run lock for the duration of `body`.
    public int Locked(Func<int> body)
    {
        if (Running() is { } pid)
        {
            _out.WriteLine(RunningLine(pid));
            return 3;
        }
        Directory.CreateDirectory(Abs(_plan.StampDir));
        File.WriteAllText(LockPath, Environment.ProcessId.ToString());
        try { return body(); }
        finally { try { File.Delete(LockPath); } catch (IOException) { } }
    }
}

/// make.cs's command line:
///   (none)            run every stale stage, then the downstream pipelines
///   --status          read-only: `STALE: <stage> (<why>)` lines, `STALE STAGES: n`
///   --dry-run         what a run would do
///   --only a,b        just these stages (no downstream)
///   --force a,b|all   run these even when fresh
///   --list            the stages with their inputs and outputs
///   --no-downstream   this pipeline only
public static class Make
{
    public static int Run(string[] args, Plan plan, TextWriter? output = null)
    {
        var o = output ?? Console.Out;
        bool status = false, dry = false, list = false, nested = false, downstream = true;
        var only = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var force = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--status": status = true; break;
                case "--dry-run": dry = true; break;
                case "--list": list = true; break;
                case "--nested": nested = true; break;
                case "--no-downstream": downstream = false; break;
                case "--only" when i + 1 < args.Length:
                    only.UnionWith(args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries)); break;
                case "--force" when i + 1 < args.Length:
                    force.UnionWith(args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries)); break;
                default:
                    o.WriteLine($"usage: make.cs [--status | --dry-run | --list] [--only a,b] [--force a,b|all] [--no-downstream] (got '{args[i]}')");
                    return 2;
            }
        }
        bool Known(string n) => plan.Stages.Any(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase));
        var unknown = only.Where(n => !Known(n)).Concat(force.Where(n => n != "all" && !Known(n))).ToList();
        if (unknown.Count > 0)
        {
            o.WriteLine($"unknown stage(s): {string.Join(", ", unknown)}; stages: {string.Join(", ", plan.Stages.Select(s => s.Name))}");
            return 2;
        }
        var r = new Runner(plan, o);
        if (list)
        {
            foreach (var s in plan.Stages)
            {
                o.WriteLine($"{s.Name}: dotnet run {s.Tool}{(s.Args.Length > 0 ? " -- " + string.Join(' ', s.Args) : "")}{(s.Cost == Cost.Slow ? " [slow]" : "")}");
                o.WriteLine($"  after: {string.Join(", ", r.Upstream(s).Select(u => u.Name).DefaultIfEmpty("-"))}");
                o.WriteLine($"  inputs: {string.Join(", ", r.InputFiles(s))}");
                o.WriteLine($"  outputs: {string.Join(", ", s.Outputs)}");
                if (s.Gate is not null)
                    o.WriteLine($"  gate: /{s.Gate}/");
            }
            return 0;
        }
        if (status)
        {
            if (r.Running() is { } pid)
            {
                o.WriteLine(r.RunningLine(pid));
                return 0;
            }
            var n = 0;
            foreach (var (s, why) in r.Status().Where(x => x.Reason is not null))
            {
                o.WriteLine($"STALE: {s.Name} ({why}){(s.Cost == Cost.Slow ? " [slow]" : "")}");
                n++;
            }
            if (downstream)
                n += Downstream(plan, ["--status", "--nested"], o, countStale: true);
            o.WriteLine(nested ? $"NESTED STALE: {n}" : $"STALE STAGES: {n}");
            return 0;
        }
        var rc = r.Locked(() => r.Make(only, force, dry));
        if (rc != 0 || !downstream || only.Count > 0)
            return rc;
        return Downstream(plan, dry ? ["--dry-run"] : [], o, countStale: false);
    }

    /// Run each downstream make.cs that exists. With countStale, returns the
    /// sum of their stale counts; otherwise the first non-zero exit code.
    static int Downstream(Plan plan, string[] args, TextWriter o, bool countStale)
    {
        var total = 0;
        foreach (var d in plan.Downstream)
        {
            var path = Path.GetFullPath(Path.Combine(plan.Root, d));
            if (!File.Exists(path))
                continue;
            o.WriteLine($"downstream: {Glob.Norm(d)}");
            var (rc, text) = Runner.RunProcess("dotnet", ["run", path, "--", .. args], plan.Root, countStale ? null : o);
            if (countStale)
            {
                var counted = false;
                foreach (var line in text.Split('\n').Select(l => l.TrimEnd()))
                {
                    var m = Regex.Match(line, @"^NESTED STALE: (\d+)");
                    if (m.Success)
                    {
                        total += int.Parse(m.Groups[1].Value);
                        counted = true;
                    }
                    else if (line.StartsWith("STALE:"))
                        o.WriteLine(line);
                    else if (line.TrimStart().StartsWith("MAKE RUNNING") || Regex.IsMatch(line, @"^\s+\S+: MAKE RUNNING"))
                    {
                        // its make is running: no count to read, not a failure; indented,
                        // so the Stop hook's ^MAKE RUNNING (this make's own lock) stays unmatched
                        o.WriteLine($"  {Glob.Norm(d)}: {line.Trim()}");
                        counted = true;
                    }
                }
                // a downstream whose status cannot be read (it does not
                // compile, it crashed) is not fresh: count it as one stale
                if (rc != 0 || !counted)
                {
                    o.WriteLine($"STALE: {Glob.Norm(d)} (its --status exited {rc}{(counted ? "" : " with no count")})");
                    total++;
                }
            }
            else if (rc != 0)
                return rc;
        }
        return total;
    }
}
