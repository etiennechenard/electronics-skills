// The strength solver from C#: cases out (JSON), pac_fea.py run, results
// back, and the verdict. Only the solve itself is Python, because NGSolve
// has no other interface; it measures, and every limit is judged here.
//
// Library file for #:include — types only, no top-level statements.
// Needs partmodel.cs and mech.cs.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mech;

namespace Fea;

/// Young's modulus, Poisson's ratio and the stress the material bears; MPa.
public sealed record Material(double E, double Nu, double Strength);

/// A face that is held: a point on it, or in a hole for its wall, and the
/// directions it cannot move in.
public sealed record Hold((double X, double Y, double Z) At, string Axes = "xyz");

/// A load on a face; exactly one of Newtons (a total, spread evenly),
/// Pressure (MPa, into the face) and Torque (N mm about the face's centre).
public sealed record Push((double X, double Y, double Z) At, (double X, double Y, double Z)? Newtons = null,
    double? Pressure = null, (double X, double Y, double Z)? Torque = null);

/// One part under one load, and its limits: how many times the load it must
/// bear before the material gives (MinFactor) or it bows sideways
/// (MinBuckling), and how far it may move (mm). Read: points whose stress
/// the result lists.
public sealed record Case(string Name, string Step, Material Material, Hold[] Hold, Push[] Push,
    double MinFactor = 2, double MinBuckling = 3, double? MaxMove = null, (double X, double Y, double Z)[]? Read = null)
{
    /// Buckling is searched up to here; a part that bears more cannot fail it.
    public double BucklingTo => 10 * MinBuckling;

    public JsonObject ToJson()
    {
        static JsonArray P((double X, double Y, double Z) p) => new(p.X, p.Y, p.Z);
        var o = new JsonObject
        {
            ["name"] = Name,
            ["step"] = Step,
            ["material"] = new JsonObject { ["e"] = Material.E, ["nu"] = Material.Nu },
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
            ["buckling_to"] = BucklingTo,
        };
        if (Read is not null)
            o["read"] = new JsonArray([.. Read.Select(P)]);
        return o;
    }
}

/// A figure with the place it was found, and whether finer meshes stopped
/// changing it.
public sealed record Figure(double Value, string At, bool Settled);

public enum Verdict
{
    Holds,      // every limit is met and every figure has settled
    Weak,       // a settled figure misses its limit
    Unsettled,  // nothing missed, but a figure never settled: not known
}

/// What the solver measured: stresses in MPa, Move in mm, Buckling as a
/// factor on the load (infinite: none up to the case's BucklingTo). Rim is
/// the stress beside the holds, Peak the highest anywhere else.
public sealed record Result(string Name, Figure Peak, Figure Rim, Figure Move, Figure Buckling, double[] Read, double Seconds)
{
    /// How many times the load the material bears, at the worst settled place.
    public double Factor(Case c) => c.Material.Strength / Math.Max(1e-12, Math.Max(Peak.Value, Rim.Settled ? Rim.Value : 0));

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
        string? Stress(double mpa, string at) => c.Material.Strength / Math.Max(1e-12, mpa) is var k && k < c.MinFactor
            ? $"stress factor {F(k, "0.00")} under {F(c.MinFactor)} at {at}" : null;
        Check(Peak, $"the stress at {Peak.At}", v => Stress(v, Peak.At));
        Check(Rim, $"the stress at a hold's rim, {Rim.At},", v => Stress(v, $"a hold's rim, {Rim.At}"));
        Check(Buckling, "the buckling factor", v => v < c.MinBuckling
            ? $"buckles at {F(v, "0.00")} times the load, under {F(c.MinBuckling)}" : null);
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
        return new(e.GetProperty("name").GetString()!, Fig("peak"), Fig("rim"), Fig("move"), Fig("buckling"),
            e.TryGetProperty("read", out var r) ? [.. r.EnumerateArray().Select(x => x.GetDouble())] : [],
            e.GetProperty("seconds").GetDouble());
    }
}

public static class Solver
{
    /// Solve the cases; their STEP files are relative to `folder`, where
    /// <name>-cases.json and <name>-results.json are left. Throws with the
    /// solver's own words when a case cannot be set up.
    public static List<Result> Run(string python, string solver, string folder, string name, IReadOnlyList<Case> cases)
    {
        var ask = Path.Combine(folder, name + "-cases.json");
        var answer = Path.Combine(folder, name + "-results.json");
        File.Delete(answer);
        File.WriteAllText(ask, new JsonObject { ["cases"] = new JsonArray([.. cases.Select(c => c.ToJson())]) }.ToJsonString());
        // with exactly two threads NGSolve 6.2.2608 crawls (Windows: a one
        // second case took over 15), so a two-core machine gets one
        var threads = Environment.ProcessorCount == 2 ? 1 : Environment.ProcessorCount;
        Python.Check(Python.Run(python, [solver, "--cases", ask, "--out", answer, "--threads", $"{threads}"]), "the strength solver");
        using var doc = JsonDocument.Parse(File.ReadAllText(answer));
        return [.. doc.RootElement.GetProperty("cases").EnumerateArray().Select(Result.Of)];
    }
}
