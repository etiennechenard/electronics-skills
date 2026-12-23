// The strength solver from C#: cases out (JSON), pac_fea.py run, results
// back, and the verdict. Only what runs on the mesh is Python, because
// NGSolve has no other interface: the solve, and which points are wall, infill
// or layer. What those are worth, and every limit, is set and judged here.
//
// How far to trust it: fed with a filament's tensile strengths it promised 62
// to 88% of the average load at which 24 kinds of published PLA bars broke
// (notched, and 10 to 90% infill printed three ways), and never more than the
// weaker of two infill patterns bore. PETG, buckling of infilled prints and
// loads that last have no such check. PrintedStrengthTests.cs has the data.
//
// Library file for #:include — types only, no top-level statements.
// Needs partmodel.cs, mech.cs, stl.cs and checks.cs.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mech;
using PartModel;

namespace Fea;

/// Young's modulus, Poisson's ratio and the stress the material bears (MPa);
/// Layers is what it bears between layers, if less. ReadAt is how far from a
/// sharp corner or a hold's rim its stress is read (mm), 0 for right at it.
public sealed record Material(double E, double Nu, double Strength, double? Layers = null, double ReadAt = 0)
{
    /// A filament as printed; `lasting` for a load that stays for weeks.
    public static Material Of(Filament f, bool lasting = false)
    {
        var share = lasting ? f.LastingShare : 1;
        return new(f.E * (lasting ? f.LastingStiffness : 1), f.Nu, f.InPlane * share, f.Layers * share, f.CriticalMm / 2);
    }
}

/// How a part is printed: the way up, the depth of its walls and of its top
/// and bottom skin (mm), the share of infill between them, 0 to 1, and how
/// wide the nozzle lays the plastic.
public sealed record Printed((double X, double Y, double Z) Up, double Wall, double Skin, double Infill, double Bead = 0.4)
{
    /// Up as a direction of length 1.
    internal (double X, double Y, double Z) Upright => Math.Sqrt(Up.X * Up.X + Up.Y * Up.Y + Up.Z * Up.Z) is > 0 and var l
        ? (Up.X / l, Up.Y / l, Up.Z / l) : throw new InvalidOperationException("a print needs a way up, not (0, 0, 0)");

    /// The infill's stiffness as a share of solid plastic: 0.6 p^2, fitted to
    /// pulled PLA bars of 10 to 90% infill (Ahmed and Susmel 2018, table 1).
    /// Even 90% infill is far from solid; at 100% slicers fill it solid.
    public double Core => Infill >= 1 ? 1 : Math.Max(0.001, 0.6 * Infill * Infill);

    /// The stress in the infill's struts, as a share of what solid plastic would
    /// feel if it were stretched as much: 3 x the mean stress / density, as in
    /// a lattice whose struts are pulled and pressed, not bent (Gibson and Ashby).
    public double Strut => Math.Min(1, 3 * Core / Math.Clamp(Infill, 0.01, 1));
}

/// One part under one load, and its limits: how many times the load it must
/// bear before the material gives (MinFactor) or it bows sideways
/// (MinBuckling), and how far it may move (mm). Read: points in the part whose
/// von Mises stress the result lists, as if the plastic there were solid and
/// equally strong every way; not to be held against Strength in a print.
public sealed record Case(string Name, string Step, Material Material, Hold[] Hold, Push[] Push,
    Printed? Print = null, double MinFactor = 2, double MinBuckling = 3, double? MaxMove = null,
    (double X, double Y, double Z)[]? Read = null)
{
    /// Buckling is searched up to here; a part that bears more cannot fail it.
    public double BucklingTo => Math.Max(10 * MinBuckling, BowingMatters);

    /// Bowing this far off takes at most 5% from a stress factor of MinFactor
    /// (Result.Together): no more than a settled figure may still move.
    double BowingMatters => 5 * MinFactor;

    public JsonObject ToJson()
    {
        // where the exact value of a figure matters: from half its limit to twice it
        static JsonArray Around(double limit) => new(limit / 2, limit * 2);
        var limits = new JsonObject
        {
            ["peak"] = Around(Material.Strength / MinFactor),
            ["buckling"] = new JsonArray(MinBuckling / 2, Math.Max(2 * MinBuckling, BowingMatters)),
        };
        if (MaxMove is { } most)
            limits["move"] = Around(most);
        static JsonArray P((double X, double Y, double Z) p) => new(p.X, p.Y, p.Z);
        var o = new JsonObject
        {
            ["name"] = Name,
            ["step"] = Step,
            ["material"] = new JsonObject { ["e"] = Material.E, ["nu"] = Material.Nu, ["weak"] = Material.Strength / (Material.Layers ?? Material.Strength) },
            ["read_at"] = Material.ReadAt,
            ["hold"] = new JsonArray([.. Hold.Select(h => new JsonObject { ["at"] = P(h.At), ["axes"] = h.Axes })]),
            ["push"] = new JsonArray([.. Push.Select(p =>
            {
                var j = new JsonObject { ["at"] = P(p.At) };
                if (p.Newtons is { } n) j["newtons"] = P(n);
                if (p.Pressure is { } mpa) j["pressure"] = mpa;
                if (p.Torque is { } t) j["torque"] = P(t);
                return p.HasOneLoad ? j : throw new InvalidOperationException(
                    $"case '{Name}': a push needs exactly one of Newtons, Pressure and Torque");
            })]),
            ["buckling_to"] = BucklingTo, ["limits"] = limits,
        };
        if (Print is { } p)
            o["print"] = new JsonObject { ["up"] = P(p.Upright), ["wall"] = p.Wall, ["skin"] = p.Skin, ["core"] = p.Core, ["strut"] = p.Strut, ["bead"] = p.Bead };
        if (Read is not null)
            o["read"] = new JsonArray([.. Read.Select(P)]);
        return o;
    }
}

/// A figure with the place it was found. Settled: finer meshes stopped changing
/// it, or it stays so far from its limit that its exact value decides nothing.
public sealed record Figure(double Value, string At, bool Settled);

public enum Verdict
{
    Holds,      // every limit is met and every figure has settled
    Weak,       // a settled figure misses its limit
    Unsettled,  // nothing missed, but a figure never settled: not known
}

/// What the solver measured: Peak in MPa, to hold against the material's
/// Strength (it counts a pull between weaker layers for more), Move in mm,
/// Buckling as a factor on the load (infinite: none up to BucklingTo).
public sealed record Result(string Name, Figure Peak, Figure Move, Figure Buckling, double[] Read, double Seconds)
{
    /// How many times the load the material bears.
    public double Factor(Case c) => c.Material.Strength / Math.Max(1e-12, Peak.Value);

    /// How many times the load it bears while it bows as well: a stubby part
    /// gives way before either figure alone says so (Johnson's parabola).
    public double Together(Case c) => Factor(c) is var k && Buckling.Value > k / 2 ? k * (1 - k / (4 * Buckling.Value)) : Buckling.Value;

    /// The verdict and its reasons. A miss that has settled outranks a figure
    /// that has not: the part is weak whatever that one would have been.
    public (Verdict Verdict, List<string> Why) Judge(Case c)
    {
        List<string> weak = [], open = [];
        void Check(Figure f, string what, Func<double, string?> miss)
        {
            if (!f.Settled)
                open.Add($"{what} has not settled, it still changes as the mesh gets finer");
            else if (miss(f.Value) is { } why)
                weak.Add(why);
        }
        Check(Peak, $"the stress at {Peak.At}", _ => Factor(c) < c.MinFactor
            ? $"stress factor {F(Factor(c), "0.00")} under {F(c.MinFactor)} at {Peak.At}" : null);
        Check(Buckling, "the buckling factor", v => v < c.MinBuckling
            ? $"buckles at {F(v, "0.00")} times the load, under {F(c.MinBuckling)}"
            : Peak.Settled && Factor(c) >= c.MinFactor && Together(c) < c.MinFactor
                ? $"stress and bowing together: gives way at {F(Together(c), "0.00")} times the load, under {F(c.MinFactor)}" : null);
        if (c.MaxMove is { } most && !Move.Settled && Move.Value > most)
            // a mesh is stiffer than the part: a finer one only adds to this
            weak.Add($"moves {F(Move.Value, "0.00")} mm or more, over {F(most)}, at {Move.At}");
        else if (c.MaxMove is not null)
            Check(Move, $"the movement at {Move.At}", v => v > c.MaxMove
            ? $"moves {F(v, "0.00")} mm, over {F(c.MaxMove.Value)}, at {Move.At}" : null);
        return weak.Count > 0 ? (Verdict.Weak, weak) : open.Count > 0 ? (Verdict.Unsettled, open) : (Verdict.Holds, []);
    }

    static string F(double v, string format = "0.###") => v.ToString(format, CultureInfo.InvariantCulture);

    internal static Result Of(JsonObject found)
    {
        using var doc = JsonDocument.Parse(found.ToJsonString());
        var e = doc.RootElement;
        var settled = e.GetProperty("settled");
        Figure Fig(string key)
        {
            var v = e.GetProperty(key);
            var at = e.TryGetProperty(key + "_at", out var p)
                ? "(" + string.Join(", ", p.EnumerateArray().Select(x => F(x.GetDouble(), "0.##"))) + ")" : "";
            return new(v.ValueKind == JsonValueKind.Null ? double.PositiveInfinity : v.GetDouble(), at, settled.GetProperty(key).GetBoolean());
        }
        return new(e.GetProperty("name").GetString()!, Fig("peak"), Fig("move"), Fig("buckling"),
            e.TryGetProperty("read", out var r) ? [.. r.EnumerateArray().Select(x => x.GetDouble())] : [],
            e.GetProperty("seconds").GetDouble());
    }
}

public static class Solver
{
    /// Solve the cases; their STEP files are relative to `folder`, where each
    /// case leaves <name>-<number>-case.json and -result.json. Every case has
    /// its own process: one that brings the mesher down starts again with a
    /// finer mesh and takes nothing with it. Throws with the solver's own
    /// words when a case cannot be set up.
    public static List<Result> Run(string python, string solver, string folder, string name, IReadOnlyList<Case> cases) =>
        [.. Each(python, solver, folder, name, cases).Select(r => Result.Of(r.Found ?? throw new InvalidOperationException(r.Error)))];

    /// Run, but a case that cannot be set up says so in its own place, and
    /// what was found is still the solver's JSON (Result.Of reads it).
    public static (JsonObject? Found, string Error)[] Each(string python, string solver, string folder, string name, IReadOnlyList<Case> cases)
    {
        // two at a time; with exactly two threads NGSolve 6.2.2608 crawls
        // (Windows: a one second case took over 15), so then each gets one
        const int atOnce = 2;
        var threads = Math.Max(1, Environment.ProcessorCount / Math.Min(atOnce, Math.Max(1, cases.Count)));
        if (threads == 2)
            threads = 1;
        var results = new (JsonObject?, string)[cases.Count];
        Parallel.For(0, cases.Count, new() { MaxDegreeOfParallelism = atOnce }, i =>
        {
            try { results[i] = (One(python, solver, folder, $"{name}-{i + 1}", cases[i], threads), ""); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or JsonException) { results[i] = (null, e.Message); }
        });
        return results;
    }

    const int NoMesh = 3;

    static JsonObject One(string python, string solver, string folder, string stem, Case c, int threads)
    {
        var ask = Path.Combine(folder, stem + "-case.json");
        var answer = Path.Combine(folder, stem + "-result.json");
        File.Delete(answer);
        File.WriteAllText(ask, new JsonObject { ["cases"] = new JsonArray(c.ToJson()) }.ToJsonString());
        foreach (var fine in new[] { 1, 2, 4 })
        {
            var run = Python.Run(python, [solver, "--cases", ask, "--out", answer, "--threads", $"{threads}", "--fine", $"{fine}"]);
            // a crash without a word of Python, or its time running out, is the mesher's too
            if (run.Rc == NoMesh || run.Stderr.Contains("Timeout (") || (run.Rc is < 0 or >= 128 && !run.Stderr.Contains("Traceback")))
                continue;
            Python.Check(run, $"the strength solver on '{c.Name}'");
            return JsonNode.Parse(File.ReadAllText(answer))!["cases"]![0]!.DeepClone().AsObject();
        }
        throw new InvalidOperationException($"case '{c.Name}': {c.Step} cannot be meshed within a minute, not even finely; look for slivers and faces that almost touch");
    }
}

/// The STRENGTH gate: the model's loads solved into build/strength.json, and
/// that report judged. A case is known by its Key, so one whose body, load and
/// solver are what they were is not solved again, and a report that is about
/// anything else is not trusted.
public static class Strength
{
    /// What every report must say.
    public const string Estimate =
        "An estimate, not a test: 24 kinds of published PLA bars bore 1.1 to 1.6 times what it promised; PETG, loads that last"
        + " and bowing of infilled parts were never compared. Left out: impact, heat, vibration, repeated loads, screws, glue, friction, parts pushing on each other, the part's own weight.";

    public static Case Of(Model m, Layout l, LoadCase c) => Of(m, c, Checks.Poses.Up(m.B(c.Body), l));

    /// The same load with the part printed another way up.
    public static Case Of(Model m, LoadCase c, (double X, double Y, double Z) up)
    {
        var e = m.Estimate!;
        return new(c.Name, $"../{c.Body}.step", Material.Of(c.Filament ?? m.Filament!, c.Lasting), c.Hold, c.Push,
            new(up, e.ShellMm, e.ShellMm, e.Infill), c.MinFactor, c.MinBuckling, c.MaxMove);
    }

    /// Everything the figures depend on, as one hash: the case, the solid (its
    /// STEP without the clock) and the solver.
    internal static string Key(Layout l, Case c)
    {
        var all = string.Join("\n", c.ToJson().ToJsonString(), Deliverables.StepCanonical(File.ReadAllText(Path.Combine(Folder(l), c.Step))),
            File.ReadAllText(l.PacFea), File.Exists(l.FeaRequirements) ? File.ReadAllText(l.FeaRequirements) : "");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(all)));
    }

    internal static string Folder(Layout l) => Path.Combine(l.Build, "strength");

    /// name -> its entry (key, found) in a report; empty if there is none to read.
    internal static Dictionary<string, JsonObject> Load(string path)
    {
        try
        {
            return File.Exists(path) && JsonNode.Parse(File.ReadAllText(path))?["loads"] is JsonArray a
                ? a.OfType<JsonObject>().ToDictionary(e => (string)e["name"]!) : [];
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException)
        {
            return [];
        }
    }

    /// Solve what is not known yet and write the report. `python` is asked for
    /// only then: it may have to be installed first. Returns the cases that
    /// could not be solved.
    public static List<string> Solve(Model m, Layout l, Func<string> python, Action<string> say)
    {
        Directory.CreateDirectory(Folder(l));
        // build.cs empties build/, so what was solved is also kept outside it
        var known = Load(l.StrengthKept);
        var cases = m.Loads.Select(c => Of(m, l, c)).ToList();
        var keys = cases.Select(c => Key(l, c)).ToList();
        var todo = Enumerable.Range(0, cases.Count).Where(i => !(known.TryGetValue(cases[i].Name, out var e) && (string?)e["key"] == keys[i])).ToList();
        List<string> bad = [];
        if (todo.Count > 0)
        {
            var exe = python();
            say($"solving {string.Join(", ", todo.Select(i => cases[i].Name))}: up to a minute or two each");
            var found = Solver.Each(exe, l.PacFea, Folder(l), "load", [.. todo.Select(i => cases[i])]);
            foreach (var (i, (result, error)) in todo.Zip(found))
            {
                known.Remove(cases[i].Name);
                if (result is null)
                    bad.Add(error.Trim());
                else
                    known[cases[i].Name] = new JsonObject { ["name"] = cases[i].Name, ["key"] = keys[i], ["found"] = result };
            }
        }
        var report = new JsonObject { ["loads"] = new JsonArray([.. cases.Where(c => known.ContainsKey(c.Name)).Select(c => (JsonNode)known[c.Name].DeepClone())]) }
            .ToJsonString(new() { WriteIndented = true });
        foreach (var path in new[] { l.StrengthReport, l.StrengthKept })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, report);
        }
        return bad;
    }

    public static string Heading(Model m, LoadCase c) =>
        $"load {c.Name} on {c.Body}, {(c.Filament ?? m.Filament!).Name}{(c.Lasting ? ", for weeks" : "")}";

    /// The report against the model's loads. `lines` gets what was found, the
    /// faces that were held and pushed first: the wrong ones are the likeliest
    /// mistake, and nothing but reading them finds it.
    public static List<string> Check(Model m, Layout l, List<string>? lines = null)
    {
        List<string> bad = [];
        var known = Load(l.StrengthReport);
        foreach (var load in m.Loads)
        {
            var c = Of(m, l, load);
            if (!File.Exists(Path.Combine(Folder(l), c.Step)) || !known.TryGetValue(c.Name, out var e) || (string?)e["key"] != Key(l, c))
            {
                bad.Add($"{c.Name}: not solved for this build (run strength.cs)");
                continue;
            }
            var found = e["found"]!.AsObject();
            var r = Result.Of(found);
            var (verdict, why) = r.Judge(c);
            var allowed = false;
            if (verdict == Verdict.Unsettled && load.AllowUnsettled)
            {
                // as if they had settled where they are
                var (then, missed) = (r with { Peak = r.Peak with { Settled = true }, Move = r.Move with { Settled = true }, Buckling = r.Buckling with { Settled = true } }).Judge(c);
                (allowed, why) = (then == Verdict.Holds, [.. why, .. missed]);
            }
            var word = allowed ? "holds, not settled (allowed)" : verdict.ToString().ToLowerInvariant();
            lines?.Add($"{Heading(m, load)}: {word}");
            foreach (var how in new[] { "held", "pushed" })
                foreach (var face in found[how]!.AsArray())
                    lines?.Add($"  {how}: {F(face!["area"]!)} mm2, {P(face["lo"]!)} to {P(face["hi"]!)}");
            static string Open(Figure f) => f.Settled ? "" : ", not settled";
            lines?.Add($"  bears {r.Factor(c).ToString("0.00", CultureInfo.InvariantCulture)} x the load, needs {F(c.MinFactor)}{Open(r.Peak)}; most stress at {r.Peak.At}");
            lines?.Add($"  bows at {(double.IsInfinity(r.Buckling.Value) ? "over " + F(c.BucklingTo) : F(r.Buckling.Value))} x the load, needs {F(c.MinBuckling)}{Open(r.Buckling)}");
            lines?.Add($"  moves about {F(r.Move.Value)} mm{(c.MaxMove is { } most ? $", at most {F(most)}" : "")}{Open(r.Move)}, at {r.Move.At}");
            if (allowed)
                lines?.AddRange(why.Select(w => $"  warning: {w}"));
            else
                bad.AddRange(why.Select(w => $"{c.Name}: {w}"));
        }
        return bad;

        static string F(object v) => Convert.ToDouble(v is JsonNode n ? n.GetValue<double>() : v) is var d && Math.Abs(d) < 0.005 ? "0" : d.ToString("0.##", CultureInfo.InvariantCulture);
        static string P(JsonNode p) => "(" + string.Join(", ", p.AsArray().Select(x => F(x!))) + ")";
    }
}
