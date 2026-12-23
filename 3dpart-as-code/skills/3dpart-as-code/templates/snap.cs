// The SNAP gate: a clip is a straight arm that bends aside, hooks over its
// catch and springs back. The arm is measured on the built mesh, slice by
// slice from its root to its hook, then bent as a beam as thick and as wide as
// it was measured, so a taper or a rounded root counts for what it is.
//
// How far to trust it. The stretch: it gives the worked example of Bayer's
// "Snap-Fit Joints for Plastics", and bars their makers bent until they gave
// did so at 2 or more times the limits set here. The push: within 0.5 to 2
// times what 16 printed clips took (Manan and Zahid 2025). The pull it takes
// to open one is not given: the same formula promised those clips 1 to 5 times
// what they held. SnapTests.cs has the data.
//
// Library file for #:include — types only, no top-level statements.
// Needs partmodel.cs, mech.cs, stl.cs and checks.cs.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Checks;
using Mech;
using Mesh;
using PartModel;

namespace Snaps;

/// A slice across the arm, X mm from Root: how far its faces are from the line
/// Root to Tip, on the hook's side (Inner), away from it (Outer) and sideways.
public readonly record struct Slice(double X, double Inner, double Outer, double Left, double Right)
{
    public double Thick => Inner + Outer;
    public double Wide => Left + Right;
}

/// An arm bent by `bend` at its hook: the most it stretches, as a share of its
/// length, how thick it is there, the force on the hook (N), and how far each
/// slice has moved (mm).
public sealed record Bent(double Stretch, double ThickThere, double Newtons, IReadOnlyList<double> Moved, double Slope)
{
    /// The slices run from the root to where the force is.
    public static Bent Of(IReadOnlyList<Slice> arm, double bend, double e)
    {
        var end = arm[^1].X;
        // under 1 N: how sharply each slice curves, then the slope and the way
        var curve = arm.Select(s => 12 * (end - s.X) / (e * s.Wide * Math.Pow(s.Thick, 3))).ToArray();
        var moved = new double[arm.Count];
        var slope = 0.0;
        for (var i = 1; i < arm.Count; i++)
        {
            var d = arm[i].X - arm[i - 1].X;
            var next = slope + (curve[i] + curve[i - 1]) / 2 * d;
            moved[i] = moved[i - 1] + (slope + next) / 2 * d;
            slope = next;
        }
        var newtons = bend / moved[^1];
        var most = Enumerable.Range(0, arm.Count).MaxBy(i => curve[i] * arm[i].Thick);
        return new(newtons * curve[most] * arm[most].Thick / 2, arm[most].Thick, newtons, [.. moved.Select(m => m * newtons)], slope * newtons);
    }

    /// The push along the arm that bends it this far over a slope of `lead`
    /// degrees; infinite when friction locks it.
    public double Push(double lead, double friction)
    {
        var t = Math.Tan(lead * Math.PI / 180);
        return friction * t >= 1 ? double.PositiveInfinity : Newtons * (friction + t) / (1 - friction * t);
    }
}

/// The arm as it was built. A runs along it to the tip, B the way it bends (Bends, squared to the arm), W
/// across both. Slices go from the root (Wall) past the hook to its End; the
/// force acts at Shoulder, where the hook starts.
public sealed record ArmShape(V3 Origin, V3 A, V3 B, V3 W, IReadOnlyList<Slice> Slices, double Wall, double Shoulder,
    double Top, double End, double Hook, double Lead, double Nose, (double Left, double Right) HookSides, double? Rounding)
{
    const double Step = 0.05, OnIt = 0.05;
    const double Far = 25;      // mm past Root or Tip: where the arm is given up on

    public double Length => Shoulder - Wall;
    /// The arm's own slices, without the hook.
    public IReadOnlyList<Slice> Arm => [.. Slices.Where(s => s.X <= Shoulder + 1e-9)];
    public double Base => Arm[^1].Inner;
    public V3 At(double x, double b = 0, double w = 0) => Origin + A * x + B * b + W * w;

    public static (V3 Origin, V3 A, V3 B, V3 W, double Length) Axes(Snap s)
    {
        V3 root = new(s.Root.X, s.Root.Y, s.Root.Z), tip = new(s.Tip.X, s.Tip.Y, s.Tip.Z);
        var (x, y, z) = Board.Axis(s.Bends);
        V3 b = new(x, y, z);
        var a = (tip - root).Unit;
        b = (b - a * b.Dot(a)).Unit;
        return (root, a, b, b.Cross(a), (tip - root).Length);
    }

    /// The arm of `s` on its body's mesh, or why there is none to judge.
    public static (ArmShape? Arm, string Why) Measure(Stl mesh, Snap s)
    {
        var (o, a, b, w, long_) = Axes(s);
        // a hair off the points given, so no line runs along an edge or in a face
        var at = o + a * 1.3e-5 + w * 1.7e-5;
        var near = mesh.Tris.Where(t => Math.Max(t.A.Dot(a), Math.Max(t.B.Dot(a), t.C.Dot(a))) - o.Dot(a) is var hi
            && Math.Min(t.A.Dot(a), Math.Min(t.B.Dot(a), t.C.Dot(a))) - o.Dot(a) is var lo && hi > -Far - 1 && lo < long_ + Far + 1).ToList();
        var known = new Dictionary<double, Slice?>();
        Slice? Cut(double x)
        {
            if (known.TryGetValue(x, out var was))
                return was;
            Slice? found = null;
            var p = at + a * x;
            if (Through(near, p, b) is { } up && Through(near, p + b * ((up.From + up.To) / 2), w) is { } side)
                found = new(x, -up.From, up.To, -side.From, side.To);
            return known[x] = found;
        }

        static string P((double X, double Y, double Z) p) => string.Create(CultureInfo.InvariantCulture, $"({p.X:0.##}, {p.Y:0.##}, {p.Z:0.##})");
        if (long_ < 1)
            return (null, $"Root {P(s.Root)} and Tip {P(s.Tip)} are under 1 mm apart: no arm is that short");
        if (Cut(0) is null)
            return (null, $"Root {P(s.Root)} is not on {s.Arm}");
        if (Cut(long_) is null)
            return (null, $"Tip {P(s.Tip)} is not on {s.Arm}");
        var mid = long_ / 2;
        string Leaves(double x) => $"the line from Root to Tip leaves {s.Arm} at {PV(o + a * x)}: the arm must be straight and in one piece";
        if (Cut(mid) is not { } middle)
            return (null, Leaves(mid));

        // back to where the arm is suddenly far thicker or wider: its root
        var arm = new List<Slice> { middle };
        double? wall = null;
        bool Grown(Slice from, Slice to) => to.Thick > 1.5 * from.Thick || to.Wide > 1.5 * from.Wide || to.Thick > 3 * middle.Thick || to.Wide > 3 * middle.Wide;
        for (var x = mid - Step; x > -Far; x -= Step)
        {
            if (Cut(x) is not { } here)
                return (null, x > 0 ? Leaves(x) : $"the arm ends {F(-x)} mm behind Root {P(s.Root)} with nothing holding it");
            if (Grown(arm[^1], here))
            {
                double thin = arm[^1].X, thick = x;
                while (thin - thick > 1e-3)
                {
                    var half = (thin + thick) / 2;
                    if (Cut(half) is { } h && !Grown(arm[^1], h))
                        thin = half;
                    else
                        thick = half;
                }
                if (arm[^1].X - thin > 1e-6)
                    arm.Add(Cut(thin)!.Value);
                wall = thin;
                break;
            }
            arm.Add(here);
        }
        if (wall is not { } root)
            return (null, $"no root found: {s.Arm} is no thicker or wider {F(Far)} mm behind Root {P(s.Root)}");
        if (Math.Abs(root) > Math.Max(1, middle.Thick))
            return (null, $"Root {P(s.Root)} is {F(Math.Abs(root))} mm from where the arm meets the rest of {s.Arm}, at {PV(o + a * root)}");
        arm.Reverse();

        // on to the end, and the hook: what stands out most near the tip
        for (var x = mid + Step; x < long_ + Far && Cut(x) is { } here; x += Step)
            arm.Add(here);
        var end = arm[^1].X;
        if (end < long_ - Step)
            return (null, Leaves(end + Step));
        var tail = arm.Where(c => c.X >= Math.Max(mid, long_ - 2 * s.Hook - 1)).ToList();
        var most = tail.Max(c => c.Inner);
        var top = arm.FindIndex(c => c.X >= tail[0].X && c.Inner >= most - 0.01);
        var start = top;
        while (start > 0 && arm[start].Inner - arm[start - 1].Inner > 0.1 * Step + 1e-4)
            start--;
        // a square shoulder starts between two slices: find it
        if (start < top && arm[start + 1].Inner - arm[start].Inner > 0.5 * (most - arm[start].Inner))
        {
            double before = arm[start].X, after = arm[start + 1].X, level = (arm[start].Inner + arm[start + 1].Inner) / 2;
            while (after - before > 1e-3)
                if ((before + after) / 2 is var half && Cut(half) is { } h && h.Inner < level)
                    before = half;
                else
                    after = half;
            if (before > arm[start].X)
            {
                arm.Insert(++start, Cut(before)!.Value);
                top++;
            }
        }
        var hook = most - arm[start].Inner;
        if (hook < 0.5 * s.Hook)
            return (null, $"no hook of {F(s.Hook)} mm at Tip {P(s.Tip)}, on the side away from {s.Bends}");
        if (Math.Abs(arm[start].X - long_) > Math.Max(1, 1.5 * s.Hook))
            return (null, $"Tip {P(s.Tip)} is {F(Math.Abs(arm[start].X - long_))} mm from where the hook starts, at {PV(o + a * arm[start].X)}");
        // the beam is as thick across its whole width: a rib or a groove is not in it
        for (var i = 1; i < 8; i++)
        {
            var x = root + (arm[start].X - root) * i / 8;
            if (Cut(x) is not { } c)
                return (null, Leaves(x));
            foreach (var aside in new[] { -0.7, -0.35, 0.35, 0.7 }.Select(k => (c.Right - c.Left + k * c.Wide) / 2))
                if ((Through(near, at + a * x + w * aside + b * ((c.Outer - c.Inner) / 2), b) is { } t ? t.To - t.From : 0) is var there && Math.Abs(there - c.Thick) > 0.15 * c.Thick)
                    return (null, $"the arm is not a plain bar at {PV(o + a * x)}: {F(c.Thick)} mm thick in the middle, {F(there)} near its side; ribbed, grooved and round arms cannot be judged");
        }
        var last = arm.FindLastIndex(c => c.Inner >= most - 0.01);
        var lead = end - arm[last].X < Step ? 90 : Math.Atan2(arm[last].Inner - arm[^1].Inner, end - arm[last].X) * 180 / Math.PI;
        var side = Through(near, at + a * arm[top].X - b * (arm[start].Inner + hook / 2), w);
        return (new(o, a, b, w, arm, root, arm[start].X, arm[top].X, end, hook, lead, arm[^1].Inner - arm[start].Inner,
            side is { } hs ? (-hs.From, hs.To) : (arm[top].Left, arm[top].Right), Round(arm, middle.Thick, Cut)), "");

        static (double X, double Y, double Z) P3(V3 v) => (v.X, v.Y, v.Z);
        string PV(V3 v) => P(P3(v));
    }

    /// How round the corner at the root is, on the face the bend pulls; at the
    /// sides when the arm was cut out of a wall as thick as itself. Null when
    /// there is no corner.
    static double? Round(IReadOnlyList<Slice> arm, double thick, Func<double, Slice?> cut)
    {
        if (cut(arm[0].X - Step) is not { } behind)
            return null;
        double? Of(Func<Slice, double> face)
        {
            var plain = arm.TakeWhile(s => s.X <= arm[0].X + 2 * thick).Min(face);
            if (face(behind) - plain < 0.2 * thick)
                return null;
            // a quarter circle rises as much as it is away from the wall at
            // 0.293 of its radius
            var spare = arm.TakeWhile(s => s.X <= arm[0].X + 2 * thick).Select(s => (Away: s.X - arm[0].X, Over: face(s) - plain - (s.X - arm[0].X))).ToList();
            var n = spare.FindLastIndex(p => p.Over >= 0);
            if (n < 0)
                return 0;
            var d = n + 1 < spare.Count ? spare[n].Away + (spare[n + 1].Away - spare[n].Away) * spare[n].Over / (spare[n].Over - spare[n + 1].Over) : spare[n].Away;
            return d / (1 - Math.Sqrt(0.5));
        }
        return Of(s => s.Inner) ?? (Of(s => s.Left), Of(s => s.Right)) switch
        {
            ({ } l, { } r) => Math.Min(l, r),
            var (l, r) => l ?? r,
        };
    }

    /// The stretch of solid that the line through p along d has p in, or within
    /// a few hundredths of a millimetre.
    static (double From, double To)? Through(List<Tri> tris, V3 p, V3 d)
    {
        var hits = new List<(double T, bool In)>();
        foreach (var t in tris)
        {
            V3 u = t.B - t.A, v = t.C - t.A, q = d.Cross(v);
            var det = u.Dot(q);
            if (Math.Abs(det) < 1e-12 * u.Length * v.Length)
                continue;
            var s = p - t.A;
            var i = s.Dot(q) / det;
            if (i is < -1e-9 or > 1 + 1e-9)
                continue;
            var c = s.Cross(u);
            var j = d.Dot(c) / det;
            if (j < -1e-9 || i + j > 1 + 1e-9)
                continue;
            hits.Add((v.Dot(c) / det, det > 0));
        }
        hits.Sort((x, y) => x.T.CompareTo(y.T));
        double? open = null;
        foreach (var (t, enters) in hits)
            if (enters)
                open ??= t;
            else if (open is { } from)
            {
                if (from <= OnIt && t >= -OnIt && t - from > 1e-4)
                    return (from, t);
                open = null;
            }
        return null;
    }

    internal static string F(double v, string format = "0.##") => v.ToString(format, CultureInfo.InvariantCulture);
}

/// What was found out about one clip.
public sealed record SnapReport(Snap Snap, ArmShape? Arm, Bent? Bent, IReadOnlyList<string> Lines, IReadOnlyList<string> Problems);

public static class SnapGate
{
    /// What every report must say.
    public const string Estimate =
        "An estimate, not a test: made for one careful bend and its repeats, with no figure for how many openings a printed clip takes."
        + " The force to open a clip is left out on purpose: the usual formula promised 1 to 5 times what 16 printed clips held.";

    /// An arm shorter than this many times its thickness does not bend like a beam.
    public const double ShortestArm = 5;

    const double SameSize = 0.1;        // mm: a hook this close to the size in part.cs is it
    const double SameAngle = 5;         // degrees
    const double Reach = 3;             // mm above the hook where its catch is looked for
    const double Rattles = 1;           // mm: more than this between the two is worth a word

    static string F(double v, string format = "0.##") => ArmShape.F(v, format);
    static string Pc(double v) => F(100 * v, "0.0") + "%";
    static string P(V3 p) => $"({F(p.X, "0.#")}, {F(p.Y, "0.#")}, {F(p.Z, "0.#")})";

    static Filament Plastic(Model m, Snap s) => s.Filament ?? m.Filament!;

    /// How much of the arm runs across the layers when `up` points up on the printer.
    static double Across(V3 along, V3 up) => Math.Min(1, Math.Abs(along.Dot(up.Unit)));

    /// How far the arm must move: the hook, and what a tight printer adds to it.
    static double Bend(Model m, Snap s, ArmShape arm) => Math.Max(s.Hook, arm.Hook) + Math.Max(0, m.Printer.Tight);

    /// For orient.cs: each clip on the body, how much its arm stretches and how
    /// much it may with the body printed this way up. One that cannot be
    /// measured is fit.cs's to report.
    public static List<(string Name, double Stretch, Func<V3, double> Limit)> Stretches(Model m, string body, Stl mesh)
    {
        List<(string, double, Func<V3, double>)> all = [];
        foreach (var s in m.Snaps.Where(s => s.Arm == body))
            if (ArmShape.Measure(mesh, s).Arm is { } arm && Bent.Of(arm.Arm, Bend(m, s, arm), Plastic(m, s).E) is var bent && arm.Length >= ShortestArm * bent.ThickThere)
                all.Add((s.Name, bent.Stretch, up => Plastic(m, s).MaxStretch(s.Reuse, Across(arm.A, up))));
        return all;
    }

    /// Every check but "at rest", which needs the exact solids (pac.py fit).
    /// `mesh` gives a body's mesh, in assembly coordinates.
    public static SnapReport Judge(Model m, Snap s, V3 up, Func<string, Stl> mesh)
    {
        List<string> lines = [], bad = [], warn = [];
        var own = mesh(s.Arm);
        var (arm, why) = ArmShape.Measure(own, s);
        if (arm is null)
            return new(s, null, null, [], [why]);
        var plastic = Plastic(m, s);
        var bend = Bend(m, s, arm);
        var bent = Bent.Of(arm.Arm, bend, plastic.E);
        lines.Add($"  measured: arm {F(arm.Length, "0.#")} mm long, {F(bent.ThickThere)} mm thick where it bends most, {F(arm.Arm[^1].Thick)} at the hook, "
            + $"{F(arm.Arm[^1].Wide, "0.#")} wide; hook {F(arm.Hook)} mm, lead {F(arm.Lead, "0")} deg");

        if (Math.Abs(arm.Hook - s.Hook) > SameSize)
            bad.Add($"the hook stands out {F(arm.Hook)} mm on the part, {F(s.Hook)} in part.cs");
        if (Math.Abs(arm.Lead - s.Lead) > SameAngle)
            bad.Add($"the hook's lead is {F(arm.Lead, "0")} degrees on the part, {F(s.Lead, "0")} in part.cs");

        // breaks
        var across = Across(arm.A, up);
        var limit = plastic.MaxStretch(s.Reuse, across);
        var way = across > 0.98 ? "across the layers" : across < 0.17 ? "along the layers" : $"{F(Math.Asin(across) * 180 / Math.PI, "0")} degrees to the layers";
        var how = $"{plastic.Name}, {(s.Reuse ? "opened again and again" : "closed once")}, {way}";
        var beam = arm.Length >= ShortestArm * bent.ThickThere;
        if (!beam)
            bad.Add($"the arm is {F(arm.Length, "0.#")} mm long and {F(bent.ThickThere)} thick: under {ShortestArm:0} times as long as thick it does not bend, and nothing here can judge it");
        else
        {
            lines.Add($"  stretch {Pc(bent.Stretch)}, limit {Pc(limit)} ({how})");
            if (plastic.Yield is null)
                lines.Add($"  no Yield for {plastic.Name} in part.cs: its strength over its stiffness was used, which is strict");
            if (bent.Stretch > limit)
            {
                var others = Filaments.All.Where(f => f.Name != plastic.Name && f.MaxStretch(s.Reuse, across) >= bent.Stretch).Select(f => f.Name).ToList();
                List<string> fixes = [$"long enough at {F(Math.Ceiling(10 * LongEnough(arm, bend, plastic.E, limit)) / 10, "0.#")} mm, now {F(arm.Length, "0.#")}"];
                if (across > 0.17 && plastic.MaxStretch(s.Reuse, 0) >= bent.Stretch)
                    fixes.Add("fine printed lying down");
                if (others.Count > 0)
                    fixes.Add($"fine in {string.Join(", ", others)}");
                bad.Add($"the arm breaks: it stretches {Pc(bent.Stretch)}, limit {Pc(limit)} ({how}); {string.Join("; ", fixes)}");
            }
        }
        // a radius drawn at half reads a little less on the mesh's flat facets
        if (arm.Rounding is { } r && r < 0.45 * bent.ThickThere)
            warn.Add($"the root is rounded {F(r, "0.#")} mm, under half the arm's thickness ({F(bent.ThickThere / 2, "0.#")}): a sharp corner there is where clips snap");

        // holds
        var other = new RayTree(Inside(mesh(s.Catch)));
        var fit = m.F(s.Fit);
        var sides = 1 + (m.B(s.Catch).Printed ? 1 : 0);
        var play = fit.Gap - m.Printer.Loose * sides;
        if (Ledge(arm, new RayTree(own.Tris), other) is not { } ledge)
            bad.Add($"nothing of {s.Catch} is over the hook: it holds nothing");
        else
        {
            // drawn, less what a loose printer takes off, less the play on one side
            var grip = Math.Min(arm.Hook - fit.Gap, ledge.Over) - (play - fit.Gap) - play;
            lines.Add($"  grip: {F(Math.Max(0, grip))} mm of the hook left on a loose printer with all the play on one side, needs {F(s.MinGrip)}");
            if (grip < s.MinGrip - 1e-6)
                bad.Add($"the hook can slip off: {F(Math.Max(0, grip))} mm of it left on a loose printer with all the play on one side, needs {F(s.MinGrip)} (a longer hook, or a tighter fit than {s.Fit})");
            if (ledge.Gap > Rattles)
                warn.Add($"{F(ledge.Gap, "0.#")} mm between the hook and its catch: {s.Arm} can move that much when closed");
        }

        // goes in
        var push = Bent.Of(arm.Arm, s.Hook, plastic.E).Push(s.Lead, plastic.Friction);
        if (double.IsInfinity(push))
            bad.Add($"it does not go in: at a lead of {F(s.Lead)} degrees friction locks it");
        else if (beam)
        {
            lines.Add($"  push to close: about {F(push, "0")} N, between {F(push / 2, "0")} and {F(2 * push, "0")}, at most {F(s.MaxPush, "0")}");
            if (push > s.MaxPush)
                bad.Add($"too hard to close: about {F(push, "0")} N, at most {F(s.MaxPush, "0")} (a thinner, narrower or longer arm, or a gentler lead)");
        }
        if (arm.Nose > fit.Gap + 0.05)
            warn.Add($"the hook's end stands out {F(arm.Nose)} mm, more than the {F(fit.Gap)} mm of play: it lands on the rim unless {s.Catch} has a slope there too");

        // room to bend
        if (Room(m, s, arm, own, bent, mesh) is not { } tightest)
            lines.Add("  room to bend: nothing in the way");
        else
        {
            var text = $"{F(Math.Max(0, tightest.Room))} mm to {tightest.Body} at {P(tightest.At)} on a tight printer, needs {F(tightest.Needs)}";
            lines.Add($"  room to bend: {text}");
            if (tightest.Room < tightest.Needs - 1e-6)
                bad.Add($"no room to bend: {text}");
        }
        lines.AddRange(warn.Select(x => $"  warning: {x}"));
        return new(s, arm, bent, lines, bad);
    }

    /// How long the arm must be to stretch no more than `limit`: everything
    /// past its root made longer, the rounding there left as it is.
    static double LongEnough(ArmShape arm, double bend, double e, double limit)
    {
        var slices = arm.Arm;
        var root = arm.Wall + Math.Min(slices[0].Thick, arm.Length / 4);
        double Stretch(double k) => Bent.Of([.. slices.Select(s => s.X <= root ? s : s with { X = root + (s.X - root) * k })], bend, e).Stretch;
        double low = 1, high = 2;
        while (Stretch(high) > limit)
            high *= 2;
        while (high - low > 1e-3)
            (low, high) = Stretch((low + high) / 2) > limit ? ((low + high) / 2, high) : (low, (low + high) / 2);
        return root - arm.Wall + (arm.Shoulder - root) * high;
    }

    /// The solid seen from outside: rays then find where they enter it.
    static List<Tri> Inside(Stl s) => [.. s.Tris.Select(t => new Tri(t.A, t.C, t.B))];

    /// How much of the hook has its catch over it, mm, and how far above.
    static (double Over, double Gap)? Ledge(ArmShape arm, RayTree own, RayTree other)
    {
        (double Over, double Gap)? best = null;
        foreach (var w in new[] { 0, -0.7 * arm.HookSides.Left, 0.7 * arm.HookSides.Right })
            for (var up = 0.01; up < arm.Hook; up += 0.02)
            {
                var p = arm.At(arm.Top + 0.01, -(arm.Base + up), w + 1.7e-5);
                if (own.Exit(p, arm.A * -1) is not { } leaves || other.Exit(p, arm.A * -1, leaves.T + Reach) is not { } meets || meets.T < leaves.T - 0.05)
                    continue;
                if (best is null || arm.Hook - up > best.Value.Over)
                    best = (arm.Hook - up + 0.01, Math.Max(0, meets.T - leaves.T));
                break;
            }
        return best;
    }

    /// The tightest spot in front of the arm as it bends: every point of its
    /// leading faces looks ahead, at its own body too, and must see farther
    /// than it moves. Null when nothing is within reach.
    static (string Body, double Room, double Needs, V3 At)? Room(Model m, Snap s, ArmShape arm, Stl own, Bent bent, Func<string, Stl> mesh)
    {
        const double back = 0.01;   // start inside the arm, so a wall it touches is seen
        var slices = arm.Slices;
        Slice Near(double x) => slices[Math.Clamp((int)Math.Round((x - slices[1].X) / (slices[2].X - slices[1].X)) + 1, 0, slices.Count - 1)];
        double Moves(double x)
        {
            if (x >= arm.Shoulder)
                return bent.Moved[^1] + bent.Slope * (x - arm.Shoulder);
            var i = Math.Clamp((int)Math.Round((x - slices[1].X) / (slices[2].X - slices[1].X)) + 1, 0, bent.Moved.Count - 1);
            return bent.Moved[i];
        }
        bool Of(V3 p, double slack)
        {
            var d = p - arm.Origin;
            double x = d.Dot(arm.A), b = d.Dot(arm.B), w = d.Dot(arm.W);
            if (x < arm.Wall - slack || x > arm.End + slack)
                return false;
            var n = Near(x);
            return b >= -n.Inner - slack && b <= n.Outer + slack && w >= -Math.Max(n.Left, arm.HookSides.Left) - slack && w <= Math.Max(n.Right, arm.HookSides.Right) + slack;
        }

        var leading = own.Tris.Where(t => t.Normal.Dot(arm.B) > 0.1).SelectMany(t => WallCheck.Points(t, 0.25)).Where(p => Of(p, 0.06))
            .Select(p => (P: p, Moves: Moves((p - arm.Origin).Dot(arm.A)))).Where(p => p.Moves > 0.05).ToList();
        var bodies = m.Bodies.Where(b => b.Name == s.Arm || b.Name == s.Catch || (b.Kind != BodyKind.Coupon && m.B(s.Arm).Kind != BodyKind.Coupon));
        (string Body, double Room, double Needs, V3 At)? worst = null;
        foreach (var body in bodies)
        {
            var mine = body.Name == s.Arm;
            var tree = new RayTree(Inside(mine ? own : mesh(body.Name)));
            var lost = m.Printer.Tight * (body.Printed ? 2 : 1);
            foreach (var (p, moves) in leading)
            {
                if (tree.Exit(p - arm.B * back, arm.B, moves + lost + 5) is not { } hit || (mine && Of(p + arm.B * (hit.T - back), 0.06)))
                    continue;
                var room = hit.T - back - lost;
                if (worst is null || room - moves < worst.Value.Room - worst.Value.Needs)
                    worst = (mine ? $"{s.Arm} itself" : body.Name, room, moves, p);
            }
        }
        return worst;
    }

    static V3 Up(Model m, Layout l, Snap s) => Poses.Up(m.B(s.Arm), l) is var (x, y, z) ? new V3(x, y, z) : default;

    /// Two boxes for pac.py, along the arm's axes: the whole arm, whose exact
    /// solid is held against the catch, and the hook alone, which the paths and
    /// joints of these two bodies leave out: it bends out of the way there.
    static JsonObject Boxes(Snap s, ArmShape arm)
    {
        const double e = 0.02;
        var left = Math.Max(arm.HookSides.Left, arm.Slices.Max(c => c.Left)) + e;
        var right = Math.Max(arm.HookSides.Right, arm.Slices.Max(c => c.Right)) + e;
        var inner = arm.Base + arm.Hook + e;
        static JsonArray V(V3 v) => new(v.X, v.Y, v.Z);
        JsonObject Box(double x0, double x1, double b0, double b1) => new()
        {
            ["at"] = V(arm.At((x0 + x1) / 2, (b0 + b1) / 2, (right - left) / 2)), ["x"] = V(arm.A), ["z"] = V(arm.B),
            ["size"] = new JsonArray(x1 - x0, left + right, b1 - b0),
        };
        var o = new JsonObject
        {
            ["name"] = s.Name, ["arm"] = s.Arm, ["catch"] = s.Catch,
            ["arm_box"] = Box(arm.Wall, arm.End + e, -inner, arm.Arm.Max(c => c.Outer) + e),
            ["hook_box"] = Box(arm.Shoulder - e, arm.End + e, -inner, -arm.Base),
        };
        o["key"] = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(o.ToJsonString())))[..16];
        return o;
    }

    /// Write what pac.py needs to know of the clips; null when there are none.
    public static string? Request(Model m, Layout l)
    {
        if (m.Snaps.Count == 0)
            return null;
        var path = Path.Combine(l.Build, "snaps.json");
        var all = m.Snaps.Select(s => (s, ArmShape.Measure(Stl.Load(l.AsmStl(s.Arm)), s).Arm)).Where(x => x.Arm is not null);
        File.WriteAllText(path, new JsonArray([.. all.Select(x => (JsonNode)Boxes(x.s, x.Arm!))]).ToJsonString());
        return path;
    }

    /// The clips as built, with pac.py's part of the answer from fit.json.
    /// `lines` gets what was found.
    public static List<string> Check(Model m, Layout l, List<string>? lines = null)
    {
        List<string> bad = [];
        if (m.Snaps.Count == 0)
            return bad;
        Dictionary<string, (string Key, double Overlap)> solids = [];
        if (File.Exists(l.FitReport))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(l.FitReport));
            if (doc.RootElement.TryGetProperty("snaps", out var found))
                foreach (var e in found.EnumerateArray())
                    solids[e.GetProperty("name").GetString()!] = (e.GetProperty("key").GetString()!, e.GetProperty("overlap").GetDouble());
        }
        var meshes = new Dictionary<string, Stl>();
        Stl Mesh(string n) => meshes.TryGetValue(n, out var was) ? was : meshes[n] = Stl.Load(l.AsmStl(n));
        foreach (var s in m.Snaps)
        {
            var r = Judge(m, s, Up(m, l, s), Mesh);
            List<string> all = [.. r.Problems], said = [.. r.Lines];
            if (r.Arm is { } arm)
                if (!solids.TryGetValue(s.Name, out var solid) || solid.Key != (string?)Boxes(s, arm)["key"])
                    all.Add("not in the fit report as it is now (re-run fit.cs)");
                else if (solid.Overlap > 1e-3)
                    all.Add($"closed, the arm presses into {s.Catch} by {F(solid.Overlap, "0.###")} mm3: it must be at rest, or it goes slack");
                else
                    said.Add("  at rest when closed: yes");
            lines?.Add($"snap {s.Name}, {s.Arm} on {s.Catch}: {(all.Count > 0 ? "PROBLEM" : said.Any(x => x.StartsWith("  warning")) ? "WARNING" : "OK")}");
            lines?.AddRange(said);
            bad.AddRange(all.Select(p => $"snap {s.Name}: {p}"));
        }
        foreach (var gone in solids.Keys.Where(k => m.Snaps.All(s => s.Name != k)))
            bad.Add($"snap {gone}: in the fit report but no longer in part.cs (re-run fit.cs)");
        return bad;
    }

    /// The arm for a picture: at rest, or bent as far as it must go.
    public static Stl Picture(Model m, Snap s, ArmShape arm, bool rest = false)
    {
        var bent = Bent.Of(arm.Arm, rest ? 0 : Bend(m, s, arm), Plastic(m, s).E);
        var slices = arm.Arm;
        var moving = new Stl();
        double Moves(double x) => x >= arm.Shoulder ? bent.Moved[^1] + bent.Slope * (x - arm.Shoulder)
            : bent.Moved[Math.Clamp((int)Math.Round((x - slices[1].X) / (slices[2].X - slices[1].X)) + 1, 0, slices.Count - 1)];
        // bands of the outline as measured: its triangles are too long to bend
        List<Slice> all = [.. arm.Slices.Where((_, i) => i % 5 == 0), arm.Slices[^1]];
        V3 C(Slice c, int i)
        {
            var hook = c.X > arm.Shoulder;
            var (left, right) = hook ? arm.HookSides : (c.Left, c.Right);
            return arm.At(c.X, (i is 0 or 1 ? -c.Inner : c.Outer) + Moves(c.X), i is 0 or 3 ? -left : right);
        }
        void Quad(V3 p, V3 q, V3 r, V3 t) => moving.Tris.AddRange([new(p, q, r), new(p, r, t)]);
        for (var n = 1; n < all.Count; n++)
            for (var i = 0; i < 4; i++)
                Quad(C(all[n - 1], i), C(all[n], i), C(all[n], (i + 1) % 4), C(all[n - 1], (i + 1) % 4));
        Quad(C(all[^1], 0), C(all[^1], 3), C(all[^1], 2), C(all[^1], 1));
        Quad(C(all[0], 0), C(all[0], 1), C(all[0], 2), C(all[0], 3));
        return moving;
    }
}
