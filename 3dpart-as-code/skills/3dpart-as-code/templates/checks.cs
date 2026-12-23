// The gates: dimensions probed off the solids vs part.cs (DIM), where the
// critical numbers came from (in reproduce mode, part of DIM), the printed
// meshes (MESH), the fit and sweep results (FIT), and staleness — every
// input as it was when the last good build started (by content), every
// output written since. Each gate returns its problems;
// Report prints them with the one greppable `<GATE> PROBLEMS: n` line.
// Console text stays ASCII: Windows pipes default to the OEM code page.
//
// Library file for #:include — types only, no top-level statements.
// Needs partmodel.cs, mech.cs and stl.cs.

using System.Globalization;
using System.Text.Json;
using Mech;
using Mesh;
using PartModel;

namespace Checks;

public static class Probes
{
    /// Every probe of every script (build/probe-*.json), merged. A probe
    /// name recorded by two scripts is an error, not a silent overwrite.
    public static Dictionary<string, double> Load(Layout l)
    {
        var all = new Dictionary<string, double>();
        if (!Directory.Exists(l.Build))
            return all;
        foreach (var f in Directory.EnumerateFiles(l.Build, "probe-*.json").Order())
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(f));
            foreach (var p in doc.RootElement.GetProperty("probes").EnumerateObject())
                if (!all.TryAdd(p.Name, p.Value.GetDouble()))
                    throw new InvalidDataException($"probe '{p.Name}' recorded by more than one script ({Path.GetFileName(f)})");
        }
        return all;
    }
}

public static class Poses
{
    /// The direction that points up on the printer, length 1, in assembly
    /// coordinates. For a body laid on a face it is the built solid that
    /// knows (pac.py writes it beside the probes).
    public static (double X, double Y, double Z) Up(Body b, Layout l) => b.Bed is null ? Board.Axis(b.Up)
        : BodyFacts.Load(l, b.Script, b.Name)?.Up ?? throw new InvalidDataException($"{b.Name}: no print direction in {Path.GetFileName(l.Probe(b.Script))} (run build.cs)");
}

public static class Gates
{
    static string F(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);

    /// Each expected dimension against its probe.
    public static List<string> Dims(Model m, IReadOnlyDictionary<string, double> probes)
    {
        var bad = new List<string>();
        foreach (var d in m.Dims)
        {
            if (!probes.TryGetValue(d.Probe, out var v))
                bad.Add($"{d.Probe}: never probed (the geometry script records it)");
            else if (Math.Abs(v - d.Nominal) > d.Tol + 1e-9)
                bad.Add($"{d.Probe}: {F(v)} mm, expected {F(d.Nominal)} +/- {F(d.Tol)} ({(v - d.Nominal).ToString("+0.####;-0.####", CultureInfo.InvariantCulture)})");
        }
        return bad;
    }

    /// Reproduce mode: no critical number is a guess. A critical parameter
    /// is measured or from a maker drawing/datasheet, or derived from ones
    /// that are (its Ref names them).
    public static List<string> Sources(Model m)
    {
        if (m.Mode != Mode.Reproduce)
            return [];
        return [.. m.Params.Where(p => p.Critical && p.Source == Source.Chosen)
            .Select(p => $"{p.Name}: critical but chosen; measure it (or cite the maker's drawing)")
            .Concat(m.Params.Where(p => p.Critical && p.Source is Source.Measured or Source.Datasheet && p.Ref.Length == 0)
                .Select(p => $"{p.Name}: {p.Source.ToString().ToLowerInvariant()} without a Ref (measurement id or drawing)"))
            .Concat(m.Params.Where(p => p.Critical && p.Source == Source.Derived && p.Ref.Length == 0)
                .Select(p => $"{p.Name}: derived without a Ref (its formula)"))];
    }

    /// Every declared body was built: its STEP, and its print STL when printed.
    public static List<string> Outputs(Model m, Layout l)
    {
        var bad = new List<string>();
        foreach (var b in m.Bodies)
        {
            if (!File.Exists(l.Step(b.Name)))
                bad.Add($"{b.Name}: {Path.GetFileName(l.Step(b.Name))} missing (run build.cs)");
            if (b.Printed && !File.Exists(l.Stl(b.Name)))
                bad.Add($"{b.Name}: {Path.GetFileName(l.Stl(b.Name))} missing (run build.cs)");
        }
        return bad;
    }

    /// The printed STLs: mesh soundness, the envelope, and the mesh volume
    /// against the solid's (a tessellation that lost material), then the
    /// body's own limits: its thinnest wall and largest overhang, measured
    /// on the assembly mesh so positions are in assembly coordinates.
    /// `lines` collects each body's summary, limits set or not.
    public static List<string> Meshes(Model m, Layout l, IReadOnlyDictionary<string, double> probes, List<string> lines,
        double overhangDeg = 45)
    {
        var bad = new List<string>();
        foreach (var b in m.Bodies.Where(b => b.Printed))
        {
            var path = l.Stl(b.Name);
            if (!File.Exists(path))
            {
                bad.Add($"{b.Name}: no STL");
                continue;
            }
            var r = MeshCheck.Analyze(Stl.Load(path), overhangDeg);
            bad.AddRange(r.Problems().Select(p => $"{b.Name}: {p}"));
            var s = r.Bounds.Size;
            var e = m.Envelope;
            if (!MeshCheck.FitsEnvelope(r.Bounds, e.X, e.Y, e.Z))
                bad.Add($"{b.Name}: {F(s.X)} x {F(s.Y)} x {F(s.Z)} mm ({b.Pose}) does not fit the {F(e.X)} x {F(e.Y)} x {F(e.Z)} envelope; split it or turn it");
            if (probes.TryGetValue($"{b.Name}.volume", out var vol) && vol > 0
                && Math.Abs(r.Volume - vol) > 0.01 * vol + 0.5)
                bad.Add($"{b.Name}: mesh volume {F(r.Volume)} mm3 vs solid {F(vol)} mm3; the tessellation lost material");
            lines.Add($"{b.Name}: {r.Triangles} triangles, {r.Shells} shell, {F(s.X)} x {F(s.Y)} x {F(s.Z)} mm {b.Pose}, " +
                      $"{F(r.Volume / 1000)} cm3, overhang beyond {overhangDeg:0} deg: {F(r.OverhangArea)} mm2" +
                      (m.Estimate is { } pe ? $", about {MeshCheck.Grams(r, pe.ShellMm, pe.Infill, pe.DensityGcm3).ToString("0.#", CultureInfo.InvariantCulture)} g (estimate)" : ""));
            bad.AddRange(Limits(m, b, l, lines, overhangDeg));
        }
        return bad;
    }

    static string At(V3 p) => string.Create(CultureInfo.InvariantCulture, $"({p.X:0.#}, {p.Y:0.#}, {p.Z:0.#})");

    static List<string> Limits(Model m, Body b, Layout l, List<string> lines, double overhangDeg)
    {
        var bad = new List<string>();
        var path = l.AsmStl(b.Name);
        if (!File.Exists(path))
        {
            lines.Add($"{b.Name}: walls and overhangs not measured (no {Path.GetFileName(path)} in build/asm)");
            if ((b.MinWall ?? b.MaxOverhang) is not null)
                bad.Add($"{b.Name}: wall and overhang limits not checked, no assembly STL (run build.cs)");
            return bad;
        }
        var mesh = Stl.Load(path);
        static V3 V((double X, double Y, double Z) p) => new(p.X, p.Y, p.Z);

        // a curved face's facets cut inside the true surface by up to the
        // tessellation tolerance, and a wall has two faces: one drawn at the
        // limit must pass
        var floor = (b.MinWall ?? 0) - 2 * m.Tolerance - 1e-3;
        var w = WallCheck.Measure(mesh, floor, [.. m.ThinSpots.Where(t => t.Body == b.Name).Select(t => new Box3(V(t.Lo), V(t.Hi)))]);
        var wallLimit = b.MinWall is { } mw ? $"limit {F(mw)}" : "no limit";
        lines.Add(w.Thinnest is { } thin
            ? $"{b.Name}: thinnest wall {thin.ToString("0.##", CultureInfo.InvariantCulture)} mm at {At(w.At)}, {wallLimit}"
            : w.Samples == 0 ? $"{b.Name}: walls all in declared thin spots, {wallLimit}"
            : $"{b.Name}: no wall found (nothing faces anything), {wallLimit}");
        if (b.MinWall is { } min)
        {
            if (w.Lost > 0)
                bad.Add($"{b.Name}: wall check incomplete, {w.Lost} of {w.Samples} rays never left the solid (is the mesh closed?)");
            if (w.Thinnest is { } t && t < floor)
                bad.Add($"{b.Name}: wall {F(Math.Round(t, 3))} mm at {At(w.At)}, needs >= {F(min)} (about {w.ThinArea.ToString("0.#", CultureInfo.InvariantCulture)} mm2 of surface is on walls this thin)");
        }

        var (ux, uy, uz) = Poses.Up(b, l);
        var o = MeshCheck.LargestOverhang(mesh, new(ux, uy, uz), overhangDeg);
        var overLimit = b.MaxOverhang is { } mo ? $"limit {F(mo)}" : "no limit";
        lines.Add(o is { } big
            ? $"{b.Name}: largest overhang {F(Math.Round(big.Area, 1))} mm2 at {At(big.At)}, {overLimit}"
            : $"{b.Name}: no overhang, {overLimit}");
        if (b.MaxOverhang is { } max && o is { } over && over.Area > max + 1e-3)
            bad.Add($"{b.Name}: overhang {F(Math.Round(over.Area, 1))} mm2 at {At(over.At)}, limit {F(max)}");
        return bad;
    }

    // What a fit's real gap must be, mm per side, by its use (references/fits.md).
    const double SlideNeeds = 0.05, SnugRattles = 0.15, FusesUnder = 0.40;

    /// Every clearance that names its fit, judged on the model's tight,
    /// usual and loose printer: the drawn gap less the printer's error on
    /// each printed side. These are expected gaps, from the fit as drawn; Fit
    /// checks the solids themselves. `lines` collects one line per pair, its
    /// warnings under it; only the returned problems count.
    public static List<string> PrintedFits(Model m, List<string>? lines = null)
    {
        var bad = new List<string>();
        foreach (var c in m.Clearances.Where(c => c.Fit is not null))
        {
            var f = m.F(c.Fit!);
            var sides = new[] { c.A, c.B }.Count(n => m.B(n).Printed);
            // rounded, so slip on a tight printer is 0.00 and not a hair under
            double Real(double error) => Math.Round(f.Gap - error * sides, 6) + 0.0;
            double tight = Real(m.Printer.Tight), usual = Real(m.Printer.Usual), loose = Real(m.Printer.Loose);
            var fails = new List<string>();
            var warns = new List<string>();
            switch (f.Use)
            {
                case FitUse.Slide:
                    if (usual < SlideNeeds) fails.Add($"must slide, and a usual printer leaves {G(usual)} mm (needs {G(SlideNeeds)})");
                    else if (tight < 0) warns.Add("may bind on a tight printer");
                    break;
                case FitUse.Snug:
                    if (usual < 0) fails.Add($"does not go in on a usual printer ({G(usual)} mm)");
                    else if (tight < 0) warns.Add("may need force, or not go in, on a tight printer");
                    if (usual > SnugRattles) warns.Add($"loose for a snug fit on a usual printer (over {G(SnugRattles)} mm)");
                    break;
                case FitUse.Together:
                    if (f.Gap < FusesUnder - 1e-9) fails.Add($"printed together, a drawn gap under {G(FusesUnder)} mm may fuse");
                    break;
            }
            var verdict = fails.Count > 0 ? "PROBLEM" : warns.Count > 0 ? "WARNING" : f.Use == FitUse.Other ? "not judged" : "OK";
            lines?.Add($"fit {f.Name}, {c.A} in {c.B}: drawn {G(f.Gap)}, " + (f.Use == FitUse.Together ? "printed together"
                : $"{(sides == 2 ? "both" : "one")} printed: tight {G(tight)}, usual {G(usual)}, loose {G(loose)}") + $": {verdict}");
            lines?.AddRange(warns.Select(w => $"  warning: {w}"));
            bad.AddRange(fails.Select(p => $"fit {f.Name}, {c.A} in {c.B}: {p}"));
        }
        return bad;

        static string G(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);
    }

    /// The named fits, then the fit report (pac.py fit) against the declared
    /// clearances, sweeps and joints.
    public static List<string> Fit(Model m, Layout l)
    {
        var bad = PrintedFits(m);
        if (!m.HasFitChecks)
            return bad;
        if (!File.Exists(l.FitReport))
            return [.. bad, $"{Path.GetFileName(l.FitReport)} missing (run fit.cs)"];
        using var doc = JsonDocument.Parse(File.ReadAllText(l.FitReport));
        List<JsonElement> Results(string kind) =>
            doc.RootElement.TryGetProperty(kind, out var a) ? [.. a.EnumerateArray()] : [];
        var cl = Results("clearances");
        var sw = Results("sweeps");
        var jo = Results("joints");
        bool Judge(string what, JsonElement r, double min)
        {
            var ov = r.GetProperty("overlap").GetDouble();
            var gap = r.GetProperty("gap").GetDouble();
            if (ov > 1e-3)
                bad.Add($"{what}: overlap {F(ov)} mm3");
            else if (gap < min - 1e-6)
                bad.Add($"{what}: gap {F(gap)} mm, needs >= {F(min)}");
            else
                return true;
            return false;
        }
        // a path or a travel: the worst position found, then whether the
        // positions between the samples are covered too
        void JudgeMotion(string what, string at, JsonElement r, double min, bool allowSampled)
        {
            if (!Judge($"{what} ({at})", r, min))
                return;
            var result = r.TryGetProperty("result", out var v) ? v.GetString() : null;
            if (result == "sampled" && !allowSampled)
                bad.Add($"{what}: only sampled, not proven clear all the way (too close a guide for the step limit); widen the gap, lower MinGap, or set AllowSampled");
            else if (result is not ("proven" or "sampled"))
                bad.Add($"{what}: no verdict in the fit report (re-run fit.cs)");
        }
        foreach (var c in m.Clearances)
        {
            var r = cl.FirstOrDefault(e => e.GetProperty("a").GetString() == c.A && e.GetProperty("b").GetString() == c.B);
            if (r.ValueKind == JsonValueKind.Undefined)
                bad.Add($"clearance {c.A}/{c.B}: not in the fit report (re-run fit.cs)");
            else
                Judge($"clearance {c.A}/{c.B}", r, c.MinGap);
        }
        foreach (var s in m.Sweeps)
            foreach (var a in s.Against)
            {
                var r = sw.FirstOrDefault(e => e.GetProperty("moving").GetString() == s.Moving && e.GetProperty("against").GetString() == a);
                if (r.ValueKind == JsonValueKind.Undefined)
                    bad.Add($"sweep {s.Moving} vs {a}: not in the fit report (re-run fit.cs)");
                else
                    JudgeMotion($"sweep {s.Moving} vs {a}", $"at {F(r.GetProperty("at").GetDouble())} of the path", r, s.MinGap, s.AllowSampled);
            }
        foreach (var j in m.Joints)
            foreach (var mv in j.Moving)
                foreach (var a in j.Against)
                {
                    var r = jo.FirstOrDefault(e => e.GetProperty("joint").GetString() == j.Name
                        && e.GetProperty("moving").GetString() == mv && e.GetProperty("against").GetString() == a);
                    var what = $"joint {j.Name}, {mv} vs {a}";
                    if (r.ValueKind == JsonValueKind.Undefined)
                        bad.Add($"{what}: not in the fit report (re-run fit.cs)");
                    else
                        JudgeMotion(what, $"at {F(r.GetProperty("at").GetDouble())} {(j.Kind == JointKind.Turn ? "deg" : "mm")}", r, j.MinGap, j.AllowSampled);
                }
        return bad;
    }

    /// What build.cs writes: every body's STEP and assembly STL, the printed
    /// bodies' STLs, the probe files, assembly.step, each board's placed mesh
    /// (its parts' mesh is optional: a board may have no 3D models) and each
    /// view's cut body.
    public static IEnumerable<string> BuildOutputs(Model m, Layout l) =>
        m.Bodies.SelectMany(b => b.Printed ? new[] { l.Step(b.Name), l.AsmStl(b.Name), l.Stl(b.Name) } : [l.Step(b.Name), l.AsmStl(b.Name)])
            .Concat(m.Bodies.Select(b => l.Probe(b.Script)).Distinct())
            .Append(l.Assembly)
            .Concat(m.Boards.Select(b => l.AsmStl(b.Name)))
            .Concat(m.Views.Where(v => v.Cut is not null).Select(v => l.ViewStl(v.Name, v.Cut!.Value.Body)));

    /// The build is current when every input still has the content it had
    /// when the last good build started (BuildRecord: sha256, so a git
    /// checkout that leaves the bytes alone changes nothing), params.json is
    /// what part.cs writes now, and every output exists and was written after
    /// that build started (fit.json and the renders come after build.cs; one
    /// from before the build is stale). `outputs` are the files about to be
    /// trusted.
    public static List<string> Stale(Model m, Layout l, IEnumerable<string> outputs)
    {
        var bad = new List<string>();
        if (!File.Exists(l.Params) || File.ReadAllText(l.Params) != m.ToJsonText())
            bad.Add("params.json differs from part.cs (run build.cs)");
        var inputs = l.Inputs(m.AllInputs).ToList();
        foreach (var missing in inputs.Where(f => !File.Exists(f)))
            bad.Add($"input {Path.GetRelativePath(l.Root, missing)} missing");
        var rec = BuildRecord.Load(l);
        if (rec is null)
        {
            bad.Add("no record of a good build (run build.cs)");
            return bad;
        }
        var now = BuildRecord.Hash(l, inputs.Where(File.Exists));
        foreach (var (f, h) in now)
            if (!rec.Inputs.TryGetValue(f, out var was))
                bad.Add($"{f} is new since the build");
            else if (was != h)
                bad.Add($"{f} changed since the build");
        var listedMissing = inputs.Where(f => !File.Exists(f)).Select(f => Path.GetFullPath(f)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in rec.Inputs.Keys.Where(f => !now.ContainsKey(f)))
            if (File.Exists(Path.Combine(l.Root, f)))
                bad.Add($"{f} is no longer an input");
            else if (!listedMissing.Contains(Path.GetFullPath(Path.Combine(l.Root, f))))
                bad.Add($"{f} is gone since the build");   // a listed input already reported as missing
        foreach (var o in outputs)
            if (!File.Exists(o))
                bad.Add($"{Path.GetRelativePath(l.Root, o)} missing");
            else if (File.GetLastWriteTimeUtc(o) < rec.Started)
                bad.Add($"{Path.GetRelativePath(l.Root, o)} is older than the build");
        return bad;
    }

    /// Print the problems, then `<GATE> PROBLEMS: n`; returns n.
    public static int Report(string gate, IReadOnlyList<string> problems)
    {
        foreach (var p in problems)
            Console.WriteLine($"  {p}");
        Console.WriteLine($"{gate} PROBLEMS: {problems.Count}");
        return problems.Count;
    }
}

/// What the last good build was made from: build/inputs.json, the time the
/// build started and the sha256 of every input (paths relative to mech/).
/// build.cs writes it last, only when the build has no problems; a build
/// that runs starts by emptying build/, so a failed build leaves no record
/// (a MODEL refusal stops before that and leaves the last good one).
public sealed record BuildRecord(DateTime Started, IReadOnlyDictionary<string, string> Inputs)
{
    public static string PathOf(Layout l) => Path.Combine(l.Build, "inputs.json");

    /// {mech-relative path -> sha256} of existing files.
    public static Dictionary<string, string> Hash(Layout l, IEnumerable<string> files) =>
        files.Select(f => Path.GetFullPath(f)).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(f => Path.GetRelativePath(l.Root, f).Replace(Path.DirectorySeparatorChar, '/'), f =>
            {
                using var s = File.OpenRead(f);
                return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s)).ToLowerInvariant();
            }, StringComparer.OrdinalIgnoreCase);

    public void Save(Layout l)
    {
        Directory.CreateDirectory(l.Build);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("started", Started.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            w.WriteStartObject("inputs");
            foreach (var (k, v) in Inputs.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                w.WriteString(k, v);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        File.WriteAllBytes(PathOf(l), ms.ToArray());
    }

    public static BuildRecord? Load(Layout l)
    {
        var p = PathOf(l);
        if (!File.Exists(p))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(p));
            var r = doc.RootElement;
            var started = DateTime.Parse(r.GetProperty("started").GetString()!, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
            return new(started, r.GetProperty("inputs").EnumerateObject()
                .ToDictionary(e => e.Name, e => e.Value.GetString() ?? "", StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            return null;
        }
    }
}
