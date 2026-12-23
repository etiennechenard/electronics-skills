// The mech/ layout and the Python runner: where every input and output
// lives, the project's venv (build123d pinned in requirements.txt), and
// running a geometry script or pac.py's fit stage with the right paths.
//
// Library file for #:include — types only, no top-level statements.

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Mech;

/// mech/ and its folders. Root is the folder holding tools/, parts/ and
/// requirements.txt; the tools find it from their own location.
public sealed record Layout(string Root)
{
    public string Tools => Path.Combine(Root, "tools");
    public string Parts => Path.Combine(Root, "parts");
    public string Build => Path.Combine(Root, "build");
    public string Renders => Path.Combine(Build, "renders");
    public string Out => Path.Combine(Root, "out");
    public string Sheet => Path.Combine(Root, "params.xlsx");
    public string Params => Path.Combine(Build, "params.json");
    public string FitReport => Path.Combine(Build, "fit.json");
    public string StrengthReport => Path.Combine(Build, "strength.json");
    /// The same, where a build does not empty it (beside make.cs's stamps).
    public string StrengthKept => Path.Combine(Root, ".stamps", "strength", "solved.json");
    public string Requirements => Path.Combine(Root, "requirements.txt");
    public string Venv => Path.Combine(Root, ".venv");
    public string Pac => Path.Combine(Tools, "pac.py");

    /// The strength solver and its own environment: NGSolve brings an
    /// OpenCascade that must not meet build123d's.
    public string PacFea => Path.Combine(Tools, "pac_fea.py");
    public string FeaRequirements => Path.Combine(Root, "requirements-fea.txt");
    public string FeaVenv => Path.Combine(Root, ".venv-fea");

    public string Step(string body) => Path.Combine(Build, body + ".step");
    public string Stl(string body) => Path.Combine(Build, body + ".stl");
    public string AsmStl(string body) => Path.Combine(Build, "asm", body + ".stl");
    public string Assembly => Path.Combine(Build, "assembly.step");

    /// kicad-cli's exports of a board: part "board" (the bare board) or "parts"
    /// (its components' 3D models), in the board's own frame.
    public string Boards => Path.Combine(Build, "boards");
    public string BoardStep(string board, string part) => Path.Combine(Boards, $"{board}-{part}.step");
    /// A board's placed meshes: asm/<board>.stl and asm/<board>-parts.stl.
    public string BoardStl(string board, string part) => AsmStl(part == "board" ? board : $"{board}-parts");
    /// A view's cut body: asm/views/<view>/<body>.stl.
    public string ViewStl(string view, string body) => Path.Combine(Build, "asm", "views", view, body + ".stl");

    /// The probe file a script writes (pac.finish: probe-<script stem>.json).
    public string Probe(string script) => Path.Combine(Build, $"probe-{Path.GetFileNameWithoutExtension(script)}.json");

    /// The layout of the running tool: `--mech <dir>` in args wins, else the
    /// parent of the entry file's folder (mech/tools/x.cs → mech/). Outside
    /// a file-based app (the test suite) it walks up from the assembly to the
    /// first folder holding tools/part.cs, so part.cs can find files
    /// relative to mech/ either way (`Layout.Here([]).Root`).
    public static Layout Here(string[] args)
    {
        var i = Array.IndexOf(args, "--mech");
        if (i >= 0 && i + 1 < args.Length)
            return new(Path.GetFullPath(args[i + 1]));
        if (AppContext.GetData("EntryPointFileDirectoryPath") is string dir)
            return new(Path.GetFullPath(Path.Combine(dir, "..")));
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "tools", "part.cs")))
                return new(d.FullName);
        return new(Directory.GetCurrentDirectory());
    }

    /// The template libraries that never shape the build's outputs (raster.cs
    /// draws the renders, which make.cs's render stage tracks through its
    /// tool's includes), and the pipeline's own files (make.cs's stage list
    /// and runner).
    public static readonly string[] NotInputs =
        ["stl.cs", "raster.cs", "checks.cs", "partedit.cs", "paramsheet.cs", "pipeline.cs", "stages.cs", "fea.cs", "direction.cs", "snap.cs", "pac_fea.py"];

    /// Every file the outputs derive from: everything build.cs pulls in with
    /// `#:include`, transitively — so a file outside mech/ (the board
    /// project's case.cs) counts, and a helper only another tool includes
    /// does not, as for make.cs's build stage — (without a build.cs, every
    /// library .cs in tools/ and its closure), less the entry tools (the
    /// files with a `#:sdk` line) and NotInputs; then pac.py,
    /// the geometry scripts, requirements.txt, and the model's extra inputs
    /// (mech-relative: board files, imported STEPs).
    public IEnumerable<string> Inputs(IEnumerable<string>? extra = null)
    {
        var sep = Path.DirectorySeparatorChar;
        IEnumerable<string> Files(string dir, string pattern, SearchOption o) =>
            Directory.Exists(dir) ? Directory.EnumerateFiles(dir, pattern, o)
                .Where(f => !f.Contains($"{sep}obj{sep}") && !f.Contains($"{sep}bin{sep}")) : [];
        static bool Entry(string f) => File.Exists(f) && File.ReadLines(f).Any(line => line.StartsWith("#:sdk"));
        var build = Path.Combine(Tools, "build.cs");
        var libs = IncludeClosure(File.Exists(build) ? [build] : Files(Tools, "*.cs", SearchOption.TopDirectoryOnly))
            .Where(f => !NotInputs.Contains(Path.GetFileName(f)) && !Entry(f));
        return libs.Concat(Files(Tools, "*.py", SearchOption.TopDirectoryOnly).Where(f => !NotInputs.Contains(Path.GetFileName(f))))
            .Concat(Files(Parts, "*.py", SearchOption.AllDirectories))
            .Concat(File.Exists(Requirements) ? [Requirements] : [])
            .Concat((extra ?? []).Select(e => Path.GetFullPath(Path.Combine(Root, e))));
    }

    /// The files and everything their `#:include` lines name, transitively
    /// (an include is relative to the file naming it), as full paths.
    public static List<string> IncludeClosure(IEnumerable<string> files)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        var todo = new Queue<string>(files.Select(f => Path.GetFullPath(f)));
        while (todo.Count > 0)
        {
            var f = todo.Dequeue();
            if (!seen.Add(f))
                continue;
            order.Add(f);
            if (!File.Exists(f))
                continue;
            foreach (var line in File.ReadLines(f))
            {
                var t = line.TrimStart();
                if (t.StartsWith("#:include ", StringComparison.Ordinal))
                    todo.Enqueue(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(f)!, t["#:include ".Length..].Trim())));
            }
        }
        return order;
    }
}

/// A flat face: a point on it, its outward normal, its area (mm2).
public sealed record Flat((double X, double Y, double Z) At, (double X, double Y, double Z) Normal, double Area);

/// A round face: a point on its axis, midway along, the axis, its radius and length (mm),
/// how far round it goes (degrees), whether it is a hole, and the probe that
/// measured it, if one did.
public sealed record Round((double X, double Y, double Z) At, (double X, double Y, double Z) Axis, double Radius, double Length,
    double Turn, bool Hole, string? Probe);

/// What pac.finish wrote about a printed body beside its probes, off the exact
/// solid: which way is up on the printer, and its flat and round faces.
public sealed record BodyFacts((double X, double Y, double Z) Up, IReadOnlyList<Flat> Flats, IReadOnlyList<Round> Rounds)
{
    /// Null when the body's script has not been built, or by an older pac.py.
    public static BodyFacts? Load(Layout l, string script, string body)
    {
        if (!File.Exists(l.Probe(script)))
            return null;
        using var doc = JsonDocument.Parse(File.ReadAllText(l.Probe(script)));
        if (!doc.RootElement.TryGetProperty("bodies", out var all) || !all.TryGetProperty(body, out var b) || !b.TryGetProperty("up", out var up))
            return null;
        static (double, double, double) P(JsonElement e) => (e[0].GetDouble(), e[1].GetDouble(), e[2].GetDouble());
        static double D(JsonElement e, string name) => e.GetProperty(name).GetDouble();
        return new(P(up),
            [.. b.GetProperty("flats").EnumerateArray().Select(f => new Flat(P(f.GetProperty("at")), P(f.GetProperty("normal")), D(f, "area")))],
            [.. b.GetProperty("rounds").EnumerateArray().Select(r => new Round(P(r.GetProperty("at")), P(r.GetProperty("axis")), D(r, "radius"),
                D(r, "length"), D(r, "turn"), r.GetProperty("hole").GetBoolean(), r.GetProperty("probe").GetString()))]);
    }
}

/// The deliverables in out/, written only when their content changes, so an
/// export of an unchanged build leaves no diff in git.
public static class Deliverables
{
    /// Copy `fresh` to `dst` unless the file there has the same content
    /// (Same). True when written.
    public static bool Publish(string fresh, string dst)
    {
        if (File.Exists(dst) && Same(fresh, dst))
            return false;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dst))!);
        File.Copy(fresh, dst, overwrite: true);
        return true;
    }

    /// The same content: a STEP file compared by StepCanonical, any other
    /// file byte for byte.
    public static bool Same(string a, string b) =>
        Path.GetExtension(a).Equals(".step", StringComparison.OrdinalIgnoreCase)
            ? StepCanonical(File.ReadAllText(a, Encoding.Latin1)) == StepCanonical(File.ReadAllText(b, Encoding.Latin1))
            : File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));

    static readonly Regex Entity = new(@"^#(\d+)\s*=\s*([A-Z0-9_]*)(.*?);[ \t]*$",
        RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.CultureInvariant);
    static readonly Regex Ref = new(@"#\d+", RegexOptions.CultureInvariant);
    static readonly Regex Stamp = new(@"'\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d[^']*'", RegexOptions.CultureInvariant);

    /// A STEP file's text as two writes of the same model agree on it.
    /// OpenCASCADE stamps the clock in the header, numbers the entities in
    /// an order that can change from run to run, and attaches an assembly's
    /// colours to equivalent solids in a different order each time (the
    /// styling block comes out permuted). Kept: the header without its
    /// timestamp, every geometry entity in file order with its references
    /// renumbered by first use, and the colours used (sorted). Dropped:
    /// which solid each colour is attached to.
    public static string StepCanonical(string text)
    {
        text = text.Replace("\r\n", "\n");
        int data = text.IndexOf("\nDATA;", StringComparison.Ordinal);
        var head = Stamp.Replace(data < 0 ? text : text[..data], "''");
        if (data < 0)
            return head;
        var geometry = new StringBuilder();
        var colours = new List<string>();
        var number = new Dictionary<string, int>();
        string Renumber(Match r) =>
            "#" + (number.TryGetValue(r.Value, out var n) ? n : number[r.Value] = number.Count + 1);
        foreach (Match m in Entity.Matches(text, data))
        {
            var type = m.Groups[2].Value;
            if (type.Contains("STYLE") || type.Contains("PRESENTATION") || type.Contains("CURVE_FONT"))
                continue;
            if (type.Contains("COLOUR"))
            {
                colours.Add(type + m.Groups[3].Value);
                continue;
            }
            geometry.Append(Ref.Replace($"#{m.Groups[1].Value}={type}{m.Groups[3].Value}", Renumber)).Append('\n');
        }
        colours.Sort(StringComparer.Ordinal);
        return head + "\n" + geometry + string.Join("\n", colours);
    }
}

/// kicad-cli, for the boards a model shows (PartModel.Board).
public static class KiCad
{
    /// KICAD_CLI wins (`env` stands in for it in the tests); then PATH; then
    /// the newest install in the usual places. Null when none is found.
    public static string? Find(string? env = null)
    {
        env ??= Environment.GetEnvironmentVariable("KICAD_CLI");
        if (!string.IsNullOrEmpty(env))
            return env;
        var exe = OperatingSystem.IsWindows() ? "kicad-cli.exe" : "kicad-cli";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var p = Path.Combine(dir, exe);
            if (File.Exists(p))
                return p;
        }
        if (OperatingSystem.IsWindows())
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "KiCad");
            if (Directory.Exists(root))
                return Directory.EnumerateDirectories(root)
                    .Select(d => (Dir: d, Version: Version.TryParse(Path.GetFileName(d), out var v) ? v : new Version(0, 0)))
                    .OrderByDescending(d => d.Version)
                    .Select(d => Path.Combine(d.Dir, "bin", exe))
                    .FirstOrDefault(File.Exists);
            return null;
        }
        return new[] { "/Applications/KiCad/KiCad.app/Contents/MacOS/kicad-cli", "/usr/bin/kicad-cli", "/usr/local/bin/kicad-cli" }
            .FirstOrDefault(File.Exists);
    }

    /// The STEP export of one part of a board: "board" is the bare board with
    /// its silkscreen and mask, "parts" its components' 3D models. Origin is
    /// the KiCad page point (mm) that becomes the STEP's zero.
    public static string[] ExportArgs(string pcb, string step, string part, (double X, double Y) origin)
    {
        var o = FormattableString.Invariant($"{origin.X}x{origin.Y}mm");
        string[] what = part == "board"
            ? ["--no-components", "--include-silkscreen", "--include-soldermask"]
            : ["--no-board-body", "--subst-models"];
        return ["pcb", "export", "step", "-f", "--user-origin", o, .. what, "-o", step, pcb];
    }

    /// Export both parts of a board into build/boards/. A board with no 3D
    /// models gives no parts file (that is not a failure). Returns the
    /// problems and the number of 3D model files kicad-cli could not find.
    public static (List<string> Problems, int MissingModels) Export(string cli, Layout l, string name, string pcb,
        (double X, double Y) origin)
    {
        var bad = new List<string>();
        var missing = 0;
        Directory.CreateDirectory(l.Boards);
        var path = Path.GetFullPath(Path.Combine(l.Root, pcb));
        if (!File.Exists(path))
            return ([$"board {name}: {pcb} not found"], 0);
        if (!ExecutableExists(cli))
            return ([$"board {name}: kicad-cli not found: {cli}"], 0);
        foreach (var part in new[] { "board", "parts" })
        {
            var step = l.BoardStep(name, part);
            if (File.Exists(step))
                File.Delete(step);
            var r = Python.Run(cli, ExportArgs(path, step, part, origin));
            var text = r.Stdout + r.Stderr;
            missing += text.Split('\n').Count(line => line.Contains("File not found", StringComparison.OrdinalIgnoreCase));
            if (part == "board" && (r.Rc != 0 || !File.Exists(step)))
                bad.Add($"board {name}: kicad-cli failed (exit {r.Rc}): {text.Trim()}");
        }
        return (bad, missing);
    }

    /// Process.Start with UseShellExecute = false resolves a bare name on the
    /// PATH (appending .exe on Windows); anything carrying a directory must
    /// be a real file.
    internal static bool ExecutableExists(string exe) =>
        Path.IsPathRooted(exe) || exe.Contains(Path.DirectorySeparatorChar) || exe.Contains(Path.AltDirectorySeparatorChar)
            ? File.Exists(exe)
            : (Environment.GetEnvironmentVariable("PATH") ?? "")
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(d => Path.Combine(d, OperatingSystem.IsWindows() && !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe + ".exe" : exe))
                .Any(File.Exists);
}

public static class Python
{
    /// The interpreter: PAC_PYTHON wins (tests, a shared venv), else the
    /// project's .venv.
    public static string Find(Layout l)
    {
        var env = Environment.GetEnvironmentVariable("PAC_PYTHON");
        if (!string.IsNullOrEmpty(env))
            return env;
        return In(l.Venv);
    }

    static string In(string venv) => OperatingSystem.IsWindows()
        ? Path.Combine(venv, "Scripts", "python.exe") : Path.Combine(venv, "bin", "python");

    /// The interpreter, creating the venv and installing requirements.txt
    /// on first use. build123d wheels lag new Pythons, so the venv is made
    /// from the tested 3.12 (`py -3.12` on Windows, `python3.12` elsewhere)
    /// unless PAC_PYTHON_VERSION names another X.Y.
    public static string Ensure(Layout l)
    {
        var py = Find(l);
        // PAC_PYTHON may name this project's own venv before it exists (the
        // mech tests want it set): create that one; any other path is a mistake
        var own = string.Equals(Path.GetFullPath(py), Path.GetFullPath(In(l.Venv)), StringComparison.OrdinalIgnoreCase);
        if (own ? Ready(l.Venv) : File.Exists(py))
            return py;
        if (!own)
            throw new FileNotFoundException($"PAC_PYTHON points at {py}, which does not exist");
        return Make(l.Venv, l.Requirements);
    }

    /// The strength solver's interpreter: PAC_FEA_PYTHON wins, else the
    /// project's .venv-fea, made on first use (a download of about 380 MB).
    public static string EnsureFea(Layout l)
    {
        if (Environment.GetEnvironmentVariable("PAC_FEA_PYTHON") is { Length: > 0 } env)
            return File.Exists(env) ? env : throw new FileNotFoundException($"PAC_FEA_PYTHON points at {env}, which does not exist");
        return Ready(l.FeaVenv) ? In(l.FeaVenv) : Make(l.FeaVenv, l.FeaRequirements);
    }

    /// In a venv from before Make until its last package is in. An install that
    /// failed or was stopped leaves it, and the next run starts over.
    internal const string Unfinished = ".unfinished";

    internal static bool Ready(string venv) => File.Exists(In(venv)) && !File.Exists(Path.Combine(venv, Unfinished));

    /// A new venv with the requirements installed.
    static string Make(string venv, string requirements)
    {
        if (!File.Exists(requirements))
            throw new FileNotFoundException($"{requirements} is missing: copy it from the skill's templates");
        var ver = Environment.GetEnvironmentVariable("PAC_PYTHON_VERSION") is { Length: > 0 } v ? v : "3.12";
        Console.WriteLine($"creating {venv} (Python {ver}) and installing {Path.GetFileName(requirements)}");
        var (exe, pre) = OperatingSystem.IsWindows() ? ("py", new[] { "-" + ver }) : ("python" + ver, Array.Empty<string>());
        var mark = Path.Combine(venv, Unfinished);
        if (File.Exists(mark))
            Directory.Delete(venv, recursive: true);
        if (!Directory.Exists(venv))
        {
            Directory.CreateDirectory(venv);
            File.WriteAllText(mark, "");
        }
        Check(Run(exe, [.. pre, "-m", "venv", venv]), "creating the venv");
        Check(Run(In(venv), ["-m", "pip", "install", "--disable-pip-version-check", "-q", "-r", requirements]),
            $"pip install -r {Path.GetFileName(requirements)}");
        File.Delete(mark);
        return In(venv);
    }

    /// Run a geometry script the way pac.load() expects.
    public static (int Rc, string Stdout, string Stderr) Script(Layout l, string python, string script) =>
        Run(python, [Path.Combine(l.Root, script), "--params", l.Params, "--out", l.Build, "--script", script], l);

    /// pac.py's assembly stage → build/assembly.step, every body in place.
    public static (int Rc, string Stdout, string Stderr) Assembly(Layout l, string python) =>
        Run(python, [l.Pac, "assembly", "--params", l.Params, "--out", l.Build], l);

    /// pac.py's fit stage → build/fit.json. `snaps`: where the clips are
    /// (SnapGate.Request), when there are any.
    public static (int Rc, string Stdout, string Stderr) Fit(Layout l, string python, string? snaps = null) =>
        Run(python, [l.Pac, "fit", "--params", l.Params, "--out", l.Build, .. snaps is null ? Array.Empty<string>() : ["--snaps", snaps]], l);

    /// Run without throwing; pac.py is importable (PYTHONPATH = tools/).
    public static (int Rc, string Stdout, string Stderr) Run(string exe, IEnumerable<string> args, Layout? l = null)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        if (l is not null)
        {
            psi.Environment["PYTHONPATH"] = l.Tools;
            psi.WorkingDirectory = l.Root;
        }
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        return (p.ExitCode, o.GetAwaiter().GetResult(), e.GetAwaiter().GetResult());
    }

    /// Throw with the interpreter's own output (a traceback's last lines
    /// name the failing line of the geometry script).
    public static string Check((int Rc, string Stdout, string Stderr) r, string what)
    {
        if (r.Rc != 0)
            throw new InvalidOperationException($"{what} failed (exit {r.Rc}):\n{r.Stdout}{r.Stderr}");
        return r.Stdout;
    }
}
