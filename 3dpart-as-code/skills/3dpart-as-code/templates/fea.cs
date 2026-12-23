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
// Needs partmodel.cs and mech.cs.

using System.Globalization;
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

/// A face that is held: a point on it, or in a hole for its wall, and the
/// directions it cannot move in.
public sealed record Hold((double X, double Y, double Z) At, string Axes = "xyz");

/// A load on a face; exactly one of Newtons (a total, spread evenly),
/// Pressure (MPa, into the face) and Torque (N mm about the face's centre).
public sealed record Push((double X, double Y, double Z) At, (double X, double Y, double Z)? Newtons = null,
    double? Pressure = null, (double X, double Y, double Z)? Torque = null);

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
                return j.Count == 2 ? j : throw new InvalidOperationException(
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
        if (c.MaxMove is not null)
            Check(Move, $"the movement at {Move.At}", v => v > c.MaxMove
            ? $"moves {F(v, "0.00")} mm, over {F(c.MaxMove.Value)}, at {Move.At}" : null);
        return weak.Count > 0 ? (Verdict.Weak, weak) : open.Count > 0 ? (Verdict.Unsettled, open) : (Verdict.Holds, []);
    }

    static string F(double v, string format = "0.###") => v.ToString(format, CultureInfo.InvariantCulture);

    internal static Result Of(JsonElement e)
    {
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
    public static List<Result> Run(string python, string solver, string folder, string name, IReadOnlyList<Case> cases)
    {
        // two at a time; with exactly two threads NGSolve 6.2.2608 crawls
        // (Windows: a one second case took over 15), so then each gets one
        const int atOnce = 2;
        var threads = Math.Max(1, Environment.ProcessorCount / Math.Min(atOnce, Math.Max(1, cases.Count)));
        if (threads == 2)
            threads = 1;
        var results = new Result[cases.Count];
        try
        {
            Parallel.For(0, cases.Count, new() { MaxDegreeOfParallelism = atOnce }, i => results[i] = One(python, solver, folder, $"{name}-{i + 1}", cases[i], threads));
        }
        catch (AggregateException e)
        {
            throw e.InnerExceptions[0];
        }
        return [.. results];
    }

    const int NoMesh = 3;

    static Result One(string python, string solver, string folder, string stem, Case c, int threads)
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
            using var doc = JsonDocument.Parse(File.ReadAllText(answer));
            return Result.Of(doc.RootElement.GetProperty("cases")[0]);
        }
        throw new InvalidOperationException($"case '{c.Name}': {c.Step} cannot be meshed within a minute, not even finely; look for slivers and faces that almost touch");
    }
}
