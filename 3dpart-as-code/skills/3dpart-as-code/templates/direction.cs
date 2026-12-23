// Which way up to print a part: every direction it can sit in, what each one
// costs (supports and where they touch, holes on their side, strength), and
// a recommendation in words. orient.cs runs it on request; it advises and
// never blocks.
//
// The directions come from the exact solid's flat faces (pac.py's BodyFacts),
// the supports from rays through the mesh: under every overhang beyond 45
// degrees, down to the bed or the part below, unless the gap is closed on
// both sides and narrow enough to bridge. The support figure is the volume
// to be held up: it ranks directions, it does not plan filament.
//
// Library file for #:include — types only, no top-level statements.
// Needs partmodel.cs, mech.cs, stl.cs, checks.cs and fea.cs.

using System.Globalization;
using System.Text.Json.Nodes;
using Checks;
using Fea;
using Mech;
using Mesh;
using PartModel;

namespace Directions;

/// A way to print a body. Bed: the face that lies on the printer, for a
/// direction that is not one of the six Up names.
public sealed record Way(string Name, V3 Up, V3? Bed = null)
{
    /// What to write in part.cs.
    public string InPart => Bed is null ? $"Up: \"{Name}\"" : $"Bed: {Name}";

    /// The turn that brings Up to +Z, as pac.py makes it for the print STL.
    public V3 Turn(V3 p)
    {
        var z = new V3(0, 0, 1);
        var axis = Up.Cross(z);
        var (sin, cos) = (axis.Length, Up.Dot(z));
        if (sin < 1e-12)
            return cos > 0 ? p : new(p.X, -p.Y, -p.Z);
        var k = axis * (1 / sin);
        return p * cos + k.Cross(p) * sin + k * (k.Dot(p) * (1 - cos));
    }
}

/// A surface that meets another body in a named fit, and how much of it
/// (mm2) something happens to; At is a point on it.
public sealed record Touch(string Fit, double Area, V3 At);

/// A round hole or pin in one direction. Fit: the named fit it has, if any;
/// Critical: its size is. One that is neither is mentioned, never weighed.
public sealed record Lying(string Name, bool Hole, string How, string? Fit, bool Critical)
{
    public bool Matters => Fit is not null || Critical;
}

/// The weakest load, or clip, in one direction: how many times over it is borne, and
/// that as a share of what is asked (1: just enough). Asked: the load's MinFactor.
public sealed record Bears(string Load, double Factor, double Asked, double Spare, Verdict Verdict, bool Settled)
{
    /// Past this share the solver stops refining, so the figure is only a
    /// floor, and more of it is worth nothing.
    public const double Plenty = 2;

    /// A clip counts like a load: borne while its arm stretches less than it may.
    public static Bears Clip(string name, double spare) => new($"clip {name}", spare, 1, spare, spare >= 1 ? Verdict.Holds : Verdict.Weak, true);

    internal double Counts => Math.Min(Spare, Plenty);
}

/// One direction, looked at. Dropped: why it cannot be printed that way.
public sealed record Look(Way Way, string? Dropped = null)
{
    public double Height { get; init; }
    /// The base's area (mm2, its outline without the hollows) and its narrowest width.
    public double Base { get; init; }
    public double Narrow { get; init; }
    public double Cm3 { get; init; }
    public IReadOnlyList<Touch> Supported { get; init; } = [];
    public IReadOnlyList<Touch> Bridged { get; init; } = [];
    /// Gaps that count as support here but that a slicer on its default
    /// settings bridges, and lets sag: each at its widest, widest first.
    public IReadOnlyList<(double Width, V3 At)> Sags { get; init; } = [];
    public IReadOnlyList<Lying> Rounds { get; init; } = [];
    public IReadOnlyList<(V3 Top, double Drop, double Area)> Columns { get; init; } = [];
    public Bears? Bears { get; init; }
    /// The solver was asked for this direction and could not do it.
    public bool Unsolved { get; init; }

    public double Slender => Height / Math.Max(Narrow, 1e-6);
    public int OnSide => Rounds.Count(r => r.Matters && r.How != "upright");
}

public enum Answer { Keep, Better, Trade }

/// The recommendation for a body: Best is today's direction for Keep. Gains
/// and Losses are Best's against today's.
public sealed record Advice(Answer Answer, Look Now, Look Best, IReadOnlyList<string> Gains, IReadOnlyList<string> Losses);

public static class Compare
{
    /// Better or worse at each point, +1, 0 or -1, in the order they count:
    /// loads borne, fits and critical holes, support, strength to spare,
    /// steadiness. 0 is "about equal", by the model's DirectionRules.
    public static int[] Points(Look a, Look b, DirectionRules r) =>
    [
        Unknown(a, b) ? 0 : Borne(a).CompareTo(Borne(b)), Fits(a, b), Less(a.Cm3, b.Cm3, r.AlikeCm3), Stronger(a.Bears, b.Bears, r.AlikeStrength),
        // only a tall part on a narrow base is worth a word: lower is not better by itself
        Less(Wobbly(a), Wobbly(b), 0.5),
    ];

    /// Whether the figures leave open which of the two bears its loads: one has
    /// none yet, or one that has not settled stands against one too weak.
    static bool Unknown(Look a, Look b) => a.Dropped is null && b.Dropped is null
        && (a.Bears is null != b.Bears is null || Math.Max(Borne(a), Borne(b)) == 1);

    static int Borne(Look a) => a.Dropped is not null ? -1 : a.Bears?.Verdict switch { Verdict.Weak => 0, Verdict.Unsettled => 1, _ => 2 };

    static double Wobbly(Look a) => Math.Max(3, a.Slender);

    /// +1 when a is less than b by more than `alike` and a tenth.
    static int Less(double a, double b, double alike) =>
        Math.Abs(a - b) <= Math.Max(alike, 0.1 * Math.Max(a, b)) ? 0 : a < b ? 1 : -1;

    static int Fits(Look a, Look b)
    {
        static double Area(IReadOnlyList<Touch> t) => t.Sum(x => x.Area);
        return Less(Area(a.Supported), Area(b.Supported), 1) is var s and not 0 ? s
            : b.OnSide.CompareTo(a.OnSide) is var h and not 0 ? h
            : Less(Area(a.Bridged), Area(b.Bridged), 1);
    }

    static int Stronger(Bears? a, Bears? b, double alike) =>
        // a figure that has not settled, or is not known yet, proves no gain and no loss
        a is not { Settled: true } || b is not { Settled: true } || Math.Abs(a.Counts - b.Counts) <= alike * Math.Max(a.Counts, b.Counts) ? 0
            : a.Counts.CompareTo(b.Counts);

    /// Which comes first: the first point that differs decides, then the lower
    /// and the wider one.
    internal static bool Before(Look a, Look b, DirectionRules r) =>
        Points(a, b, r).FirstOrDefault(p => p != 0) is var first and not 0 ? first > 0
            : Math.Abs(a.Height - b.Height) > 0.1 ? a.Height < b.Height : a.Base > b.Base + 0.1;

    /// The best of `all` against today's direction: one at least as good on
    /// every point and better on one, else one that gains on a point and
    /// loses on another. One that breaks a load is never named.
    public static Advice Advise(Look now, IReadOnlyList<Look> all, DirectionRules r)
    {
        var others = all.Where(x => !ReferenceEquals(x, now) && x.Dropped is null && x.Bears?.Verdict != Verdict.Weak).ToList();
        Look? First(Func<int[], bool> which)
        {
            Look? best = null;
            foreach (var x in others.Where(x => which(Points(x, now, r))))
                if (best is null || Before(x, best, r))
                    best = x;
            return best;
        }
        if (now.Dropped is not null)
            return First(_ => true) is { } any ? new(Answer.Better, now, any, [], []) : new(Answer.Keep, now, now, [], []);
        var (answer, chosen) = First(p => p.All(x => x >= 0) && p.Any(x => x > 0)) is { } better ? (Answer.Better, better)
            : First(p => p.Any(x => x > 0) && p.Any(x => x < 0)) is { } trade ? (Answer.Trade, trade) : (Answer.Keep, now);
        var points = Points(chosen, now, r);
        return new(answer, now, chosen,
            [.. Enumerable.Range(0, points.Length).Where(i => points[i] > 0).Select(i => Say(i, chosen, now))],
            [.. Enumerable.Range(0, points.Length).Where(i => points[i] < 0).Select(i => Say(i, chosen, now))]);
    }

    /// What a does better or worse than b at a point.
    static string Say(int point, Look a, Look b)
    {
        switch (point)
        {
            case 0:
                return Borne(a) > Borne(b) ? $"bears {b.Bears!.Load}, which {b.Way.Name} {(b.Bears.Verdict == Verdict.Weak ? "does not" : "leaves open")}"
                    : $"load {a.Bears!.Load} has not settled there";
            case 1:
                double sa = a.Supported.Sum(t => t.Area), sb = b.Supported.Sum(t => t.Area);
                if (Less(sa, sb, 1) != 0)
                    return sa < 0.05 ? $"no support on the {Fitted(b.Supported)}, where {b.Way.Name} puts {F(sb)} mm2"
                        : $"supports touch {F(sa)} mm2 of the {Fitted(a.Supported)}, {(sb < 0.05 ? "none" : $"{F(sb)} mm2")} in {b.Way.Name}";
                if (a.OnSide != b.OnSide)
                {
                    var worse = a.OnSide > b.OnSide;
                    var kinds = a.Rounds.Zip(b.Rounds).Where(p => p.First.Matters && (p.First.How == "upright") != worse && (p.Second.How == "upright") == worse)
                        .Select(p => p.First).GroupBy(r => (r.How, r.Fit, r.Hole));
                    return string.Join(", ", kinds.Select(g => (g.Count() == 1 ? $"{g.First().Name} prints" : $"{g.Count()} {(g.Key.Hole ? "holes" : "pins")} print") + $" {g.Key.How}"
                        + (g.Key.Fit is { } f ? $" and {(g.Count() == 1 ? "has" : "have")} a {f} fit" : g.Count() == 1 ? " and its size is critical" : " and their size is critical")));
                }
                double ba = a.Bridged.Sum(t => t.Area), bb = b.Bridged.Sum(t => t.Area);
                return ba < bb ? $"{(ba < 0.05 ? "no" : "less of a")} bridge on the {Fitted(b.Bridged)}" : $"{F(ba)} mm2 of the {Fitted(a.Bridged)} is a bridge";
            case 2:
                return a.Cm3 < b.Cm3 ? a.Cm3 < 0.005 ? $"no support, against {F(b.Cm3)} cm3" : $"{F(b.Cm3 - a.Cm3)} cm3 less support" : $"{F(a.Cm3 - b.Cm3)} cm3 more support";
            case 3:
                double na = a.Bears!.Counts, nb = b.Bears!.Counts;
                return $"bears {(Math.Max(na, nb) >= Bears.Plenty ? "at least " : "")}{F(Math.Max(na, nb) / Math.Min(na, nb), "0.0")} times {(na > nb ? "more" : "less")}";
            default:
                return a.Slender < b.Slender ? "stands steadier" : $"stands {F(a.Height, "0")} mm tall on a base {F(a.Narrow, "0")} mm wide";
        }
    }

    static string Fitted(IReadOnlyList<Touch> t) => string.Join(" and ", t.Select(x => x.Fit).Distinct()) + " fit";

    internal static string F(double v, string format = "0.##") => v.ToString(format, CultureInfo.InvariantCulture);
}

/// One body with everything the directions share: its mesh in assembly
/// coordinates, points all over it, and where it meets another body in a fit.
public sealed class Study
{
    /// Slicers bridge gaps up to here on their default settings (Bambu Studio
    /// and OrcaSlicer, "Max bridge length").
    public const double SlicerBridges = 10;

    const double Under = 0.02;      // mm below an overhang: where its gap is measured
    const double OnBed = 0.02;      // mm: a face this close to the lowest point is on the bed
    const double TooSlender = 20;   // times as tall as its base is narrow: nothing holds it up
    static readonly double Opposite30 = -Math.Cos(30 * Math.PI / 180);

    readonly Model _m;
    readonly Stl _mesh;
    readonly BodyFacts _facts;
    readonly (V3 P, double Area, int Fit)[][] _spots;     // per triangle
    readonly RayTree _open;     // the space around the part, seen as the solid
    readonly List<(string Name, double Within, RayTree Tree)> _fits = [];
    readonly List<Lying> _rounds;                         // How is filled in per direction
    readonly V3 _centre;

    public Body Body { get; }
    public Way Now { get; }

    /// The names of the fits this body has, as declared in Clearances.
    public IEnumerable<string> Fits => _fits.Select(f => f.Name).Distinct();

    public static Study Load(Model m, Layout l, Body b) => new(m, b, Stl.Load(l.AsmStl(b.Name)),
        BodyFacts.Load(l, b.Script, b.Name) ?? throw new InvalidDataException($"{b.Name}: {Path.GetFileName(l.Probe(b.Script))} lists no faces (run build.cs)"),
        n => Stl.Load(l.AsmStl(n)));

    public Study(Model m, Body b, Stl mesh, BodyFacts facts, Func<string, Stl> other)
    {
        (_m, Body, _mesh, _facts) = (m, b, mesh, facts);
        foreach (var c in m.Clearances.Where(c => c.Fit is not null && (c.A == b.Name || c.B == b.Name)))
            _fits.Add((c.Fit!, m.F(c.Fit!).Gap + 2 * m.Tolerance + 0.03, new RayTree(other(c.A == b.Name ? c.B : c.A).Tris)));
        _open = new RayTree([.. mesh.Tris.Select(t => new Tri(t.A, t.C, t.B))]);
        // about 40,000 points on a part of any size, 0.25 to 1 mm apart
        var spacing = Math.Clamp(Math.Sqrt(mesh.Tris.Sum(t => t.Area) / 40_000), 0.25, 1);
        _spots = new (V3, double, int)[mesh.Tris.Count][];
        Parallel.For(0, mesh.Tris.Count, i =>
        {
            var t = mesh.Tris[i];
            var points = WallCheck.Points(t, spacing);
            _spots[i] = [.. points.Select(p => (p, t.Area / points.Count, FitAt(p, t.Normal)))];
        });
        var vol = mesh.Tris.Select(t => (V: t.A.Dot(t.B.Cross(t.C)) / 6, C: (t.A + t.B + t.C) * 0.25)).ToList();
        _centre = vol.Aggregate(new V3(0, 0, 0), (s, x) => s + x.C * x.V) * (1 / vol.Sum(x => x.V));
        _rounds = [.. RoundsThatCount().Select(r => r.Lying)];

        var up = b.Bed is null ? Board.Axis(b.Up) : facts.Up;
        Now = b.Bed is { } at ? new(P(new(at.X, at.Y, at.Z)), V(up), new(at.X, at.Y, at.Z)) : new(b.Up, V(up));
    }

    static V3 V((double X, double Y, double Z) p) => new(p.X, p.Y, p.Z);

    static string P(V3 p) => string.Create(CultureInfo.InvariantCulture, $"({p.X:0.##}, {p.Y:0.##}, {p.Z:0.##})").Replace("-0,", "0,").Replace("-0)", "0)");

    /// The fit another body has here, facing this spot at its gap; -1 for none.
    int FitAt(V3 p, V3 normal)
    {
        for (var i = 0; i < _fits.Count; i++)
            if (_fits[i].Tree.Nearest(p, _fits[i].Within) is { } q && (q - p) is var d && (d.Length < 1e-3 || d.Unit.Dot(normal) > 0.5))
                return i;
        return -1;
    }

    /// Whole holes and pins (a fillet is only part of one), with the fit found
    /// on their wall and whether a critical dimension measured them or one alike.
    IEnumerable<(Round Round, Lying Lying)> RoundsThatCount()
    {
        var critical = _facts.Rounds.Where(r => r.Probe is not null && _m.Dims.Any(d => d.Probe == r.Probe
            && _m.Params.Any(p => p.Critical && (p.Name == d.Note || Math.Abs(p.Value - d.Nominal) < 1e-9)))).ToList();
        foreach (var r in _facts.Rounds.Where(r => r.Turn > 300))
        {
            V3 o = V(r.At), d = V(r.Axis);
            string? fit = null;
            foreach (var s in _spots.SelectMany(s => s).Where(s => s.Fit >= 0))
            {
                var along = (s.P - o).Dot(d);
                if (Math.Abs(along) <= r.Length / 2 && Math.Abs((s.P - o - d * along).Length - r.Radius) <= 2 * _m.Tolerance + 1e-3)
                {
                    fit = _fits[s.Fit].Name;
                    break;
                }
            }
            var name = r.Probe ?? string.Create(CultureInfo.InvariantCulture, $"the {2 * r.Radius:0.##} mm {(r.Hole ? "hole" : "pin")} at {P(o)}");
            yield return (r, new(name, r.Hole, "", fit, critical.Any(c => c.Hole == r.Hole && Math.Abs(c.Radius - r.Radius) < 1e-4)));
        }
    }

    double Lowest(V3 up) => _mesh.Tris.Min(t => Math.Min(t.A.Dot(up), Math.Min(t.B.Dot(up), t.C.Dot(up))));

    /// Today's, the six straight ones and every flat face the whole part lies
    /// above, each once.
    public List<Way> Ways()
    {
        List<Way> ways = [Now, .. Model.Ups.Select(u => new Way(u, V(Board.Axis(u))))];
        foreach (var f in _facts.Flats.OrderByDescending(f => f.Area))
        {
            var up = V(f.Normal) * -1;
            if (V(f.At).Dot(up) - Lowest(up) < OnBed)
                ways.Add(new(P(V(f.At)), up, V(f.At)));
        }
        List<Way> once = [];
        foreach (var w in ways)
            if (!once.Any(o => o.Up.Dot(w.Up) > 1 - 1e-6))
                once.Add(w);
        return once;
    }

    /// Everything but the strength.
    public Look See(Way way)
    {
        var up = way.Up;
        var low = Lowest(up);
        var turned = new Stl();
        turned.Tris.AddRange(_mesh.Tris.Select(t => new Tri(way.Turn(t.A), way.Turn(t.B), way.Turn(t.C))));
        var size = turned.Bounds();
        var e = _m.Envelope;
        var height = size.Size.Z;
        Look Drop(string why) => new(way, why) { Height = height };
        if (!MeshCheck.FitsEnvelope(size, e.X, e.Y, e.Z))
            return Drop("too big for the printer");
        if (!_facts.Flats.Any(f => V(f.Normal).Dot(up) < -1 + 1e-6 && V(f.At).Dot(up) - low < OnBed))
            return Drop("no flat face on the bed");
        var floor = turned.Tris.Where(t => t.Normal.Z < -0.999 && Math.Max(t.A.Z, Math.Max(t.B.Z, t.C.Z)) < size.Min.Z + OnBed)
            .SelectMany(t => new[] { t.A, t.B, t.C }).Select(p => (p.X, p.Y)).ToList();
        var hull = Hull(floor);
        var c = way.Turn(_centre);
        if (hull.Count < 3 || !Holds(hull, (c.X, c.Y)))
            return Drop("tips over");
        if (height > TooSlender * Narrowest(hull))
            return Drop($"over {TooSlender} times as tall as its base is wide");

        var e1 = Math.Abs(up.X) < 0.9 ? new V3(1, 0, 0) : new V3(0, 1, 0);
        e1 = (e1 - up * e1.Dot(up)).Unit;
        var e2 = up.Cross(e1);
        var across = Enumerable.Range(0, 12).Select(k => k * Math.PI / 12).Select(a => e1 * Math.Cos(a) + e2 * Math.Sin(a)).ToArray();
        var over = MeshCheck.Overhanging(_mesh, up, 45).ToArray();
        var held = new List<(V3 Top, double Drop, double Area)>[over.Length];
        var touched = new List<(int Fit, bool Bridge, double Area, V3 At)>[over.Length];
        var sags = new (double Width, V3 At)[over.Length];
        Parallel.For(0, over.Length, n =>
        {
            var i = over[n];
            var (columns, touches) = (held[n], touched[n]) = ([], []);
            var flat = -_mesh.Tris[i].Normal.Dot(up);        // its area seen from below
            foreach (var (p, area, fit) in _spots[i])
            {
                var from = p - up * Under;
                var gap = Gap(from, across);
                if (gap <= _m.Directions.Bridge * 1.01)      // the directions tried miss the narrowest by up to 1%
                {
                    if (fit >= 0)
                        touches.Add((fit, true, area, p));
                    continue;
                }
                if (gap <= SlicerBridges && gap > sags[n].Width)
                    sags[n] = (gap, p);
                var below = _open.Exit(from, up * -1);
                var drop = below is { } hit ? hit.T + Under : p.Dot(up) - low;
                columns.Add((p, drop, area * flat));
                if (fit >= 0)
                    touches.Add((fit, false, area, p));
                // a support that stands on the part marks it there as well
                if (below is { } on && p - up * drop is var foot && FitAt(foot, _mesh.Tris[on.Tri].Normal) is var g and >= 0)
                    touches.Add((g, false, area * flat, foot));
            }
        });
        List<Touch> Touches(bool bridge) => [.. touched.SelectMany(t => t).Where(t => t.Bridge == bridge).GroupBy(t => _fits[t.Fit].Name)
            .Select(g => new Touch(g.Key, g.Sum(t => t.Area), g.First().At))];
        var all = held.SelectMany(x => x).ToList();
        return new(way)
        {
            Height = height, Base = Area(hull), Narrow = Narrowest(hull),
            Cm3 = all.Sum(x => x.Drop * x.Area) / 1000,
            Supported = Touches(false), Bridged = Touches(true),
            Sags = Places(over, sags),
            Columns = all,
            Rounds = [.. RoundAxes().Zip(_rounds).Select(r => r.Second with
            {
                How = Math.Abs(r.First.Dot(up)) is var a && a > 0.9998 ? "upright" : a < 0.0175 ? "sideways" : "sloped",
            })],
        };
    }

    /// The widest gap of each stretch of touching triangles.
    List<(double Width, V3 At)> Places(int[] over, (double Width, V3 At)[] sags)
    {
        var root = new Dictionary<(long, long, long), (long, long, long)>();
        (long, long, long) Find((long, long, long) k)
        {
            while (root.TryGetValue(k, out var up) && up != k)
                k = up;
            return k;
        }
        static (long, long, long) Key(V3 p) => ((long)Math.Round(p.X * 1e4), (long)Math.Round(p.Y * 1e4), (long)Math.Round(p.Z * 1e4));
        var wide = Enumerable.Range(0, over.Length).Where(n => sags[n].Width > 0).ToList();
        foreach (var t in wide.Select(n => _mesh.Tris[over[n]]))
            foreach (var p in new[] { t.B, t.C })
                root[Find(Key(p))] = Find(Key(t.A));
        return [.. wide.GroupBy(n => Find(Key(_mesh.Tris[over[n]].A))).Select(g => g.Select(n => sags[n]).MaxBy(s => s.Width)).OrderByDescending(s => s.Width)];
    }

    IEnumerable<V3> RoundAxes() => _facts.Rounds.Where(r => r.Turn > 300).Select(r => V(r.Axis));

    /// How wide the gap under an overhang is where it is narrowest between two
    /// sides that face each other; endless when it is open.
    double Gap(V3 from, V3[] across)
    {
        var best = double.PositiveInfinity;
        foreach (var d in across)
            if (_open.Exit(from, d, SlicerBridges) is { } a && _open.Exit(from, d * -1, SlicerBridges) is { } b && a.T + b.T < best)
            {
                V3 Side(int tri) { var n = _mesh.Tris[tri].Normal; return new V3(n.Dot(across[0]), n.Dot(across[6]), 0).Unit; }
                if (Side(a.Tri).Dot(Side(b.Tri)) < Opposite30)
                    best = a.T + b.T;
            }
        return best;
    }

    /// The outline round some points, counter-clockwise.
    static List<(double X, double Y)> Hull(IEnumerable<(double X, double Y)> points)
    {
        var p = points.Distinct().OrderBy(q => q.X).ThenBy(q => q.Y).ToList();
        if (p.Count < 3)
            return p;
        List<(double X, double Y)> Half(IEnumerable<(double X, double Y)> order)
        {
            List<(double X, double Y)> h = [];
            foreach (var q in order)
            {
                while (h.Count > 1 && Side(h[^2], h[^1], q) <= 1e-9)
                    h.RemoveAt(h.Count - 1);
                h.Add(q);
            }
            h.RemoveAt(h.Count - 1);
            return h;
        }
        return [.. Half(p), .. Half(Enumerable.Reverse(p))];
    }

    static double Side((double X, double Y) a, (double X, double Y) b, (double X, double Y) c) =>
        (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    static bool Holds(List<(double X, double Y)> hull, (double X, double Y) c) =>
        Enumerable.Range(0, hull.Count).All(i => Side(hull[i], hull[(i + 1) % hull.Count], c) > 0);

    static double Area(List<(double X, double Y)> hull) =>
        Enumerable.Range(1, hull.Count - 2).Sum(i => Side(hull[0], hull[i], hull[i + 1])) / 2;

    static double Narrowest(List<(double X, double Y)> hull) => Enumerable.Range(0, hull.Count).Min(i =>
    {
        var (a, b) = (hull[i], hull[(i + 1) % hull.Count]);
        return hull.Max(q => Side(a, b, q)) / Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
    });

    /// The part as it stands on the printer, and its supports, for a picture.
    public (Stl Part, Stl Supports) Standing(Look look)
    {
        var way = look.Way;
        Stl part = new(), supports = new();
        part.Tris.AddRange(_mesh.Tris.Select(t => new Tri(way.Turn(t.A), way.Turn(t.B), way.Turn(t.C))));
        foreach (var (top, drop, area) in look.Columns.Where(c => c.Drop > 0.1))
        {
            var p = way.Turn(top);
            var r = Math.Sqrt(area) / 2;
            V3 C(int i, double z) => new(p.X + (i is 0 or 3 ? -r : r), p.Y + (i < 2 ? -r : r), z);
            for (var i = 0; i < 4; i++)
            {
                var j = (i + 1) % 4;
                supports.Tris.AddRange([new(C(i, p.Z - drop), C(j, p.Z - drop), C(j, p.Z)), new(C(i, p.Z - drop), C(j, p.Z), C(i, p.Z))]);
            }
        }
        var low = part.Bounds().Min;
        return (part.Moved(low * -1), supports.Moved(low * -1));
    }
}

/// How strong the part is in each direction. Every figure is a solve of its
/// own: one solve read for other directions came out up to 50% off, because a
/// wall's depth on a slope or a fillet depends on the way up. So only what
/// can change the answer is solved: today's direction, the others when that
/// one has less than plenty to spare (all the straight ones, and the two best
/// sloped), and always the one that gets recommended. Up and down are alike.
public static class Strengths
{
    const int SlopedAtMost = 2;

    static bool Straight(Way w) => Math.Max(Math.Abs(w.Up.X), Math.Max(Math.Abs(w.Up.Y), Math.Abs(w.Up.Z))) > 1 - 1e-6;

    static bool Alike(Way a, Way b) => Math.Abs(a.Up.Dot(b.Up)) > 1 - 1e-6;

    /// The looks (today's first) with their strength, and the advice on them.
    /// `solve` takes cases to results, null for one that failed: no other
    /// direction is recommended when its strength cannot be found. `clips` is
    /// how the body's weakest clip bears a direction, null without any: one
    /// that breaks settles that direction, and the solver is not asked.
    public static (List<Look> Looks, Advice Advice) Advise(DirectionRules rules, IReadOnlyList<LoadCase> loads, IReadOnlyList<Look> looks,
        Func<Way, LoadCase, Case> of, Func<IReadOnlyList<Case>, Result?[]> solve, Func<Way, Bears?>? clips = null)
    {
        var all = looks.ToList();
        for (var i = 0; i < all.Count; i++)
            if (all[i].Dropped is null && clips?.Invoke(all[i].Way) is { } clip && (loads.Count == 0 || clip.Verdict == Verdict.Weak))
                all[i] = all[i] with { Bears = clip };
        if (loads.Count == 0)
            return (all, Compare.Advise(all[0], all, rules));
        void Solve(IEnumerable<Way> ways)
        {
            // one of each pair of opposites
            List<Way> once = [];
            foreach (var w in ways)
                if (!once.Any(o => Alike(o, w)))
                    once.Add(w);
            var cases = once.SelectMany(w => loads.Select(c => of(w, c))).ToList();
            var results = solve(cases);
            for (var n = 0; n < once.Count; n++)
            {
                var each = Enumerable.Range(n * loads.Count, loads.Count).Select(i => (Case: cases[i], Result: results[i])).ToList();
                var bears = each.All(e => e.Result is not null) ? Worst(each.Select(e => (e.Case, e.Result!))) : null;
                for (var i = 0; i < all.Count; i++)
                    if (all[i].Dropped is null && all[i].Bears is null && Alike(all[i].Way, once[n]))
                        all[i] = all[i] with { Bears = bears is null ? null : Worst(clips?.Invoke(all[i].Way) is { } clip ? [bears, clip] : [bears]), Unsolved = bears is null };
            }
        }

        if (all[0].Dropped is null && all[0].Bears is null)
            Solve([all[0].Way]);
        if (all[0].Bears is not { Verdict: Verdict.Holds, Settled: true, Spare: >= Bears.Plenty })
        {
            var sloped = all.Skip(1).Where(x => x.Dropped is null && x.Bears is null && !Straight(x.Way)).ToList();
            sloped.Sort((a, b) => Compare.Before(a, b, rules) ? -1 : Compare.Before(b, a, rules) ? 1 : 0);
            Solve(all.Skip(1).Where(x => x.Dropped is null && x.Bears is null && Straight(x.Way)).Concat(sloped.Take(SlopedAtMost)).Select(x => x.Way).ToList());
        }
        while (true)
        {
            var advice = Compare.Advise(all[0], [.. all.Where(x => !x.Unsolved || ReferenceEquals(x, all[0]))], rules);
            if (advice.Best.Bears is not null || ReferenceEquals(advice.Best, all[0]))
                return (all, advice);
            Solve([advice.Best.Way]);
        }
    }

    /// One figure for all the loads: the worst verdict, and the least to spare.
    static Bears Worst(IEnumerable<(Case Case, Result Result)> each)
    {
        var all = each.Select(e =>
        {
            var factor = e.Result.Together(e.Case);
            var spare = Math.Min(factor / e.Case.MinFactor, e.Result.Buckling.Value / e.Case.MinBuckling);
            var verdict = e.Result.Judge(e.Case).Verdict;
            return new Bears(e.Case.Name, factor, e.Case.MinFactor, spare, verdict, verdict != Verdict.Unsettled && e.Result.Peak.Settled && e.Result.Buckling.Settled);
        }).ToList();
        return Worst(all);
    }

    static Bears Worst(IEnumerable<Bears> all) =>
        all.OrderBy(b => b.Verdict switch { Verdict.Weak => 0, Verdict.Unsettled => 1, _ => 2 }).ThenBy(b => b.Spare).First();

    /// The solver, with what it found before: here, and in strength.cs's file.
    public static Func<IReadOnlyList<Case>, Result?[]> Kept(Layout l, Func<string> python, Action<string> say) => cases =>
    {
        var path = Path.Combine(Path.GetDirectoryName(l.StrengthKept)!, "directions.json");
        var known = new[] { l.StrengthKept, path }.SelectMany(p => Strength.Load(p).Values).DistinctBy(e => (string?)e["key"] ?? "").ToDictionary(e => (string?)e["key"] ?? "");
        var keys = cases.Select(c => Strength.Key(l, c)).ToList();
        var todo = Enumerable.Range(0, cases.Count).Where(i => !known.ContainsKey(keys[i])).ToList();
        if (todo.Count > 0)
        {
            string Name(int i) => cases[i].Print!.Up is var u ? FormattableString.Invariant($"{cases[i].Name} up ({u.X:0.###}, {u.Y:0.###}, {u.Z:0.###})") : "";
            var exe = python();
            Directory.CreateDirectory(Strength.Folder(l));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            say($"solving {string.Join("; ", todo.Select(Name))}: up to a minute or two each");
            var here = Strength.Load(path);
            foreach (var (i, (found, error)) in todo.Zip(Solver.Each(exe, l.PacFea, Strength.Folder(l), "direction", [.. todo.Select(i => cases[i])])))
                if (found is null)
                    say($"  {Name(i)}: {error.Trim()}");
                else
                    known[keys[i]] = here[Name(i)] = new JsonObject { ["name"] = Name(i), ["key"] = keys[i], ["found"] = found };
            File.WriteAllText(path, new JsonObject { ["loads"] = new JsonArray([.. here.Values.Select(e => (JsonNode)e.DeepClone())]) }.ToJsonString());
        }
        return [.. keys.Select(k => known.TryGetValue(k, out var e) ? Result.Of(e["found"]!.AsObject()) : null)];
    };
}

/// The report's words.
public static class Report
{
    static string F(double v, string format = "0.##") => Compare.F(v, format);

    static string P(V3 p) => $"({F(p.X, "0.#")}, {F(p.Y, "0.#")}, {F(p.Z, "0.#")})";

    static string OnFits(Look a, bool any) =>
        a.Supported.Sum(t => t.Area) is > 0.05 and var s ? $"{F(s, "0.#")} mm2" : a.Bridged.Count > 0 ? "bridge" : any ? "no" : "-";

    static string Holes(Look a) => string.Join(", ", a.Rounds.Where(r => r.Matters).GroupBy(r => r.How).OrderBy(g => g.Key)
        .Select(g => a.Rounds.Count(r => r.Matters) == 1 ? g.Key : $"{g.Count()} {g.Key}")) is { Length: > 0 } s ? s : "-";

    static string Strong(Look a, bool loaded) => a.Bears is not { } b ? a.Unsolved ? "unsolved" : loaded ? "?" : "-"
        : $"{(b.Settled && b.Spare >= Bears.Plenty ? "over " + F(b.Asked * Bears.Plenty, "0.#") : F(b.Factor, "0.0"))} x{(b.Verdict == Verdict.Weak ? " WEAK" : "")}{(b.Settled ? "" : " (not settled)")}";

    public static List<string> Lines(Study study, IReadOnlyList<Look> looks, Advice advice, Model m)
    {
        var name = study.Body.Name;
        var kept = looks.Where(x => x.Dropped is null).ToList();
        var loaded = kept.Any(x => x.Bears is not null);
        List<string[]> rows = [["up", "supports", "on fits", "holes", "bears", "height", ""]];
        rows.AddRange(kept.Select(x => new[]
        {
            x.Way.Bed is null ? x.Way.Name : $"face {x.Way.Name}", x.Cm3 < 0.005 ? "none" : $"{F(x.Cm3)} cm3", OnFits(x, study.Fits.Any()), Holes(x), Strong(x, loaded),
            $"{F(x.Height, "0")} mm", x.Way == study.Now ? "<- now" : "",
        }));
        var widths = Enumerable.Range(0, 7).Select(c => rows.Max(r => r[c].Length)).ToArray();
        List<string> lines = [$"{name}: {kept.Count} direction{(kept.Count == 1 ? "" : "s")}, now {study.Now.Name}"];
        lines.AddRange(rows.Select(r => ("  " + string.Join("  ", r.Select((s, c) => s.PadRight(widths[c])))).TrimEnd()));
        if (kept.Any(x => x.Bears is { Settled: true, Spare: >= Bears.Plenty }))
            lines.Add("  over: twice what the load asks for or more, where the figure is only a floor and more gains nothing");
        if (kept.Any(x => x.Unsolved))
            lines.Add("  unsolved: the solver could not do it (why is above)");
        if (loaded && kept.Any(x => x.Bears is null && !x.Unsolved))
            lines.Add("  ?: not solved: today's has strength to spare, or better candidates were tried first");
        foreach (var g in looks.Where(x => x.Dropped is not null).GroupBy(x => x.Dropped))
            lines.Add($"  dropped, {g.Key}: {string.Join(", ", g.Select(x => x.Way.Name))}");

        var best = advice.Best.Way;
        if (advice.Now.Dropped is { } why)
            lines.Add($"  today's direction cannot be printed: {why}");
        lines.Add(advice.Answer switch
        {
            Answer.Better => $"  clearly better: {best.Name}{(advice.Gains.Count > 0 ? $", {string.Join(", ", advice.Gains)}" : "")} (part.cs: {best.InPart})",
            Answer.Trade => $"  a trade: {best.Name}, {string.Join(", ", advice.Gains)}, but {string.Join(", ", advice.Losses)} (part.cs: {best.InPart})",
            _ when advice.Now.Dropped is not null => "  no other direction can be recommended: change the part",
            _ when advice.Now.Bears is { Verdict: Verdict.Weak } b => $"  nothing beats {best.Name}, but it does not bear {b.Load}, and no other direction is known to: change the part",
            _ when advice.Now.Unsolved => $"  nothing is known to beat {best.Name}, but its own strength could not be solved",
            _ => $"  keep it: nothing beats {best.Name}",
        });
        if (advice.Answer == Answer.Trade && advice.Now.Bears?.Verdict == Verdict.Holds)
            lines.Add($"  everything is borne today, so {study.Now.Name} is fine to keep");

        foreach (var x in new[] { advice.Now, advice.Best }.Distinct().Where(x => x.Dropped is null))
        {
            foreach (var t in x.Supported.Where(t => t.Area > 0.05))
                lines.Add($"  {x.Way.Name}: supports touch the {t.Fit} fit, {F(t.Area, "0.#")} mm2, at {P(t.At)}");
            foreach (var t in x.Bridged)
                lines.Add($"  {x.Way.Name}: part of the {t.Fit} fit is a bridge, {F(t.Area, "0.#")} mm2, at {P(t.At)}: less flat than the rest");
            foreach (var s in x.Sags.Take(3))
                lines.Add($"  {x.Way.Name}: a gap of {F(s.Width, "0.#")} mm at {P(s.At)} needs support, but a slicer bridges up to {F(Study.SlicerBridges)} mm unless told otherwise: set its max bridge length to {F(m.Directions.Bridge)}");
            if (x.Sags.Count > 3)
                lines.Add($"  {x.Way.Name}: {x.Sags.Count - 3} more gaps like that");
            if (x.Rounds.Count(r => !r.Matters && r.How != "upright") is > 0 and var plain)
                lines.Add($"  {x.Way.Name}: {plain} other round hole{(plain == 1 ? "" : "s")} or pin{(plain == 1 ? "" : "s")} not upright, with no fit or critical size, so not counted");
        }
        lines.Add(study.Fits.Any() ? $"  fits looked at: {string.Join(", ", study.Fits)} (Clearances with a Fit in part.cs)"
            : "  no named fit on this body in part.cs, so no surface counts as a mating one");
        return lines;
    }
}
