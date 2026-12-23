// The part model: every number the geometry uses — parameters, named fits,
// bodies and their print limits, expected dimensions, fit, sweep and joint
// checks, the measurement sheet and the largest printable part — in one place. part.cs builds a Model from
// these types; build.cs writes it to params.json for the geometry scripts,
// which hold no numbers of their own.
//
// Library file for #:include — types only, no top-level statements.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PartModel;

/// Design: the part is invented here. Reproduce: it copies an existing part,
/// so every critical dimension must come from a measurement or a drawing.
public enum Mode { Design, Reproduce }

/// Where a number comes from. Chosen and Derived are design decisions;
/// Measured (calipers on the real part) and Datasheet (a maker drawing or
/// STEP) are facts about something that already exists.
public enum Source { Chosen, Derived, Measured, Datasheet }

/// Part: a printed deliverable. Coupon: a printed test slice of a critical
/// feature, printed first. Reference: something the part mates with (an
/// imported board STEP, a keep-out volume) — fit-checked, never printed.
public enum BodyKind { Part, Coupon, Reference }

/// One number. Ref says where it came from: a measurement id (D3), a
/// datasheet URL and page, or the formula it is derived by.
public sealed record Param(string Name, double Value, string Unit = "mm", Source Source = Source.Chosen,
    double Tol = 0, bool Critical = false, string Ref = "", string Note = "");

/// What a fit is for, which decides how the FIT gate judges it on a tight,
/// a usual and a loose printer. Slide: must move freely. Snug: goes in by
/// hand, may need a push. Together: printed in one go, already assembled.
/// Other: reported, never judged.
public enum FitUse { Slide, Snug, Together, Other }

/// A named fit: the drawn gap per side between two mating surfaces, mm (a
/// hole for a slip-fit pin is pin + 2 × gap). The defaults are starting
/// points for an ordinary FDM printer (references/fits.md).
public sealed record Fit(string Name, double Gap, string Note = "", FitUse Use = FitUse.Other);

public static class Fits
{
    public static readonly Fit Snug = new("snug", 0.15, "by hand, may need a push", FitUse.Snug);
    public static readonly Fit Slip = new("slip", 0.20, "slides or turns freely, little play", FitUse.Slide);
    public static readonly Fit Loose = new("loose", 0.35, "drops in, visible play", FitUse.Slide);
    public static readonly Fit Together = new("together", 0.40, "printed assembled: the gap that does not fuse", FitUse.Together);

    public static IReadOnlyList<Fit> Defaults => [Snug, Slip, Loose, Together];
}

/// How far a printed surface lands from the drawing, mm per surface, on a
/// tight, a usual and a loose printer. Positive is extra plastic, so less
/// room: the real gap is the drawn gap less this for each printed side.
public sealed record PrinterError(double Tight, double Usual, double Loose)
{
    public static readonly PrinterError Fdm = new(0.10, 0.05, -0.05);
}

/// A body the geometry scripts produce. Up is the part axis that points up
/// on the printer (+Z, -Z, +X, -X, +Y, -Y): the STL is written in that
/// orientation, sitting on z = 0; the STEP stays in assembly coordinates.
/// Color ("#rrggbb") is the body's colour in the renders; unset, the
/// palette picks one. MinWall (mm) is the thinnest wall the MESH gate lets
/// through, MaxOverhang (mm2) the largest single overhang beyond 45 degrees;
/// unset, both are measured and reported, never judged. Bed, instead of Up,
/// names the flat face that lies on the printer by a point on it (assembly
/// coordinates): the way to print on a sloped face.
public sealed record Body(string Name, string Script, string Up = "+Z", BodyKind Kind = BodyKind.Part, string Note = "",
    string? Color = null, double? MinWall = null, double? MaxOverhang = null, (double X, double Y, double Z)? Bed = null)
{
    public bool Printed => Kind != BodyKind.Reference;

    /// The print direction in words: "up +Z", or "on its face at (0, 12, 3)".
    public string Pose => Bed is { } b
        ? string.Create(CultureInfo.InvariantCulture, $"on its face at ({b.X:0.##}, {b.Y:0.##}, {b.Z:0.##})") : $"up {Up}";
}

/// A place where a wall under the body's MinWall is intended: the box
/// Lo..Hi (assembly coordinates) around both faces of it, and the reason.
public sealed record ThinOk(string Body, (double X, double Y, double Z) Lo, (double X, double Y, double Z) Hi, string Why);

/// The print settings as the slicer has them: ShellMm is the solid skin (walls,
/// top and bottom), Infill the filled share of the rest, 0 to 1. check.cs
/// estimates the filament with them, and strength.cs what the part bears, so
/// with a LoadCase the slicer must be set to at least these.
public sealed record PrintEstimate(double ShellMm, double Infill, double DensityGcm3);

/// What orient.cs compares print directions by. Bridge: the widest gap, mm,
/// that prints between two sides with no support; over about 5 mm it sags.
/// Two directions are alike when their supports differ by under AlikeCm3 (or
/// a tenth), and their strength by under AlikeStrength, a share of it.
public sealed record DirectionRules(double Bridge = 5, double AlikeCm3 = 0.2, double AlikeStrength = 0.1);

/// A filament as printed, for the strength check: E its stiffness, InPlane and
/// Layers what it bears along and between layers (MPa). A load that stays for
/// weeks leaves it LastingShare of its strength and LastingStiffness of its
/// stiffness. CriticalMm is the length L of the theory of critical distances,
/// (toughness / strength)^2 / pi: how small a notch it does not feel.
/// Yield is the stretch, a share of the length, at which it starts to give,
/// and Friction its own against itself; both are for clips (Snap) only.
/// Say in Source where the figures are from.
public sealed record Filament(string Name, double E, double InPlane, double Layers, double LastingShare,
    double LastingStiffness, double CriticalMm, string Source, double Nu = 0.35, double? Yield = null, double Friction = 0.4)
{
    /// Without a Yield, strength over stiffness: a real one is never less.
    public double GivesAt => Yield ?? InPlane / E;

    /// The most a clip's arm may stretch: 70% of where the plastic gives, and
    /// 60% of that when it is opened again and again (Bayer, "Snap-Fit Joints
    /// for Plastics", for plastics with a yield point). `across` is how much of
    /// the arm's length runs across the layers, 0 to 1 (the sine of its angle
    /// to them): all of it leaves Layers / InPlane of the limit.
    public double MaxStretch(bool reuse, double across)
    {
        var s = across * across;
        return 0.7 * GivesAt * (reuse ? 0.6 : 1) / (1 - s + s * Math.Max(1, InPlane / Layers));
    }
}

/// Starting figures, for a filament nobody has measured: round ones, near what
/// Source found or, where brands spread, below it. Brands differ by a factor
/// of two: take InPlane and Layers from the maker's data sheet, the tensile
/// strengths (X-Y and Z). Never the bending strength, up to twice that, which
/// only a solid bar reaches.
public static class Filaments
{
    public static readonly Filament Pla = new("PLA", 3000, 40, 20, 0.2, 0.5, 2.4,
        "Ahmed & Susmel 2017/2018 (E 3479, 42.9 MPa, L 2.4 mm); jmmp10010021 (matte PLA: upright bars bear 0.52 of flat ones); "
        + "Waseem 2020 (breaks in hours at 15 MPa); lasting figures are an estimate; yield: Prusament PLA data sheet (2.9%)", Yield: 0.029);
    /// Chalk-filled, about half as strong.
    public static readonly Filament MattePla = new("matte PLA", 1880, 21, 12, 0.2, 0.5, 2.4,
        "Polymaker PolyTerra data sheet V5 (E 1882, 20.9 MPa) and product page (12.2 MPa between layers); lasting figures and L are PLA's; "
        + "yield: Bambu PLA Matte data sheet, bending strength over stiffness (53 / 2360 MPa)", Yield: 0.022);
    public static readonly Filament Petg = new("PETG", 1700, 35, 15, 0.2, 0.5, 2.4,
        "Prusament PETG V0 data sheet (1.7 GPa, 39 MPa, 16.4 MPa between layers; yield 5.1%); lasting figures and L are PLA's, none published", Yield: 0.051);
    /// Tougher than PETG, and its layers hold better.
    public static readonly Filament Pctg = new("PCTG", 1700, 43, 24, 0.2, 0.5, 2.4,
        "Ultrafuse Z PCTG data sheet, printed bars (46 MPa, 24 MPa between layers); Extrudr PCTG data sheet (43 MPa, 1650 MPa in bending, yield 4.3%); "
        + "Fiberlogy (yield 4%); lasting figures and L are PLA's, none published", Yield: 0.04);
    /// For outdoors; its layers hold poorly.
    public static readonly Filament Asa = new("ASA", 1600, 38, 11, 0.2, 0.5, 2.4,
        "Prusament ASA data sheet (1.6 GPa, 42 MPa, 11 MPa between layers, yield 3.4%); Polymaker (38.6 MPa); lasting figures and L are PLA's, none published", Yield: 0.034);
    public static readonly Filament Abs = new("ABS", 2100, 30, 15, 0.2, 0.5, 2.4,
        "Manan & Zahid 2025 (2174 MPa, 29.6 MPa); between layers half of that, well below Polymaker's 29.7 and Bambu's 32 MPa, which only a hot, closed printer reaches; "
        + "yield: PolyLite ABS data sheet, bending strength over stiffness (56.2 / 2127 MPa); lasting figures and L are PLA's, none published", Yield: 0.026);
    public static readonly Filament PcBlend = new("PC Blend", 1900, 60, 21, 0.2, 0.5, 2.4,
        "Prusament PC Blend data sheet (1.9 GPa, 63 MPa, 21 MPa between layers, yield 5.8%); lasting figures and L are PLA's, none published", Yield: 0.058);

    public static readonly IReadOnlyList<Filament> All = [Pla, MattePla, Petg, Pctg, Asa, Abs, PcBlend];
}

/// A face that is held: a point on it, or in a hole for its wall, and the
/// directions it cannot move in.
public sealed record Hold((double X, double Y, double Z) At, string Axes = "xyz");

/// A load on a face; exactly one of Newtons (a total, spread evenly),
/// Pressure (MPa, into the face) and Torque (N mm about the face's centre).
public sealed record Push((double X, double Y, double Z) At, (double X, double Y, double Z)? Newtons = null,
    double? Pressure = null, (double X, double Y, double Z)? Torque = null)
{
    public bool HasOneLoad => new[] { Newtons is not null, Pressure is not null, Torque is not null }.Count(x => x) == 1;
}

/// What a printed body must bear, for the STRENGTH gate. Points are in
/// assembly coordinates, the body as it is drawn: a load on a joint moved
/// elsewhere is its own case, turned to match. Lasting is a load that stays
/// for weeks. It must bear MinFactor times the load before the plastic gives
/// and MinBuckling times before it bows, and move at most MaxMove (mm); Why
/// says where the load comes from. Filament, if it is not the model's.
/// AllowUnsettled lets a figure through that is within its limit but still
/// changes with the mesh; without it that is a problem.
public sealed record LoadCase(string Name, string Body, Hold[] Hold, Push[] Push, string Why, bool Lasting = false,
    double MinFactor = 2, double MinBuckling = 3, double? MaxMove = null, Filament? Filament = null, bool AllowUnsettled = false);

/// A clip: a straight arm on body Arm that bends aside, hooks over Catch and
/// springs back. fit.cs measures the arm (length, thickness, width) on the
/// built part and judges whether it breaks, goes in, holds, has room to
/// bend and is at rest once closed. Root and Tip are points on the arm, in assembly coordinates and
/// closed: where it leaves its body, and where the hook starts. Bends is the
/// way it moves aside, away from the hook. Hook is how far the hook stands
/// out (mm), Lead the slope it goes in with, in degrees from the arm: 25 to 35
/// is usual. Fit is the play between the arm and its catch. Reuse false for
/// one that is closed once and never opened. It must go in with MaxPush (N, a
/// finger's comfortable most), and keep MinGrip (mm) of its hook over the
/// catch with all the play on one side. Filament, if it is not the model's.
public sealed record Snap(string Name, string Arm, string Catch, (double X, double Y, double Z) Root,
    (double X, double Y, double Z) Tip, string Bends, double Hook, double Lead, string Why, string Fit = "slip",
    bool Reuse = true, double MaxPush = 40, double MinGrip = 0.4, Filament? Filament = null);

/// A KiCad board shown in place, with its parts' 3D models, in the assembly
/// renders and assembly.step. Display only: it is never fit-checked (KiCad's
/// component models are not reliable solids), so fits stay on keep-out
/// Reference bodies, which Replaces hides from the renders. build.cs exports
/// it with kicad-cli: the bare board (silkscreen and mask on) and its parts.
/// Origin is the KiCad page point (mm, y down) that becomes the board's zero;
/// X and Y are the assembly axes (+X, -Z, ...) its +x and its up (KiCad -y)
/// point along, so its F face looks along X x Y; At is where the origin
/// lands, on the B face. The .kicad_pcb (mech-relative) is a build input.
public sealed record Board(string Name, string Pcb, (double X, double Y) Origin, string X, string Y,
    (double X, double Y, double Z) At, string[]? Replaces = null, string Note = "")
{
    /// An axis name as a unit vector: "+X" -> (1, 0, 0).
    public static (int X, int Y, int Z) Axis(string a)
    {
        var s = a[0] == '-' ? -1 : 1;
        return a[1] switch { 'X' => (s, 0, 0), 'Y' => (0, s, 0), _ => (0, 0, s) };
    }

    /// The direction the F face looks along: X x Y.
    public (int X, int Y, int Z) Normal
    {
        get
        {
            var (a, b) = (Axis(X), Axis(Y));
            return (a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        }
    }
}

/// An extra assembly render for seeing inside: Hide leaves bodies (or
/// boards) out, Cut keeps the part of a body on one side of an axis plane
/// (Keep "+X" at 0: X >= 0, its cut faces capped), Move shifts a body (an
/// exploded lid). Rendered iso and iso-back as assembly-<name>-*.png.
public sealed record AssemblyView(string Name, string[]? Hide = null, (string Body, string Keep, double At)? Cut = null,
    (string Body, (double X, double Y, double Z) By)? Move = null, string Note = "");

/// A dimension measured off the built solid (probe.json) and the value it
/// must have. Probe names are the script's (`<body>.<feature>`), plus the
/// automatic `<body>.volume` and `<body>.bbox.x|y|z` (assembly coordinates).
public sealed record ExpectedDim(string Probe, double Nominal, double Tol, string Note = "")
{
    /// The probe must match a parameter: nominal and tolerance are the parameter's.
    public static ExpectedDim Of(Param p, string probe, double? tol = null) =>
        new(probe, p.Value, tol ?? p.Tol, p.Name);
}

/// A and B must not overlap and must keep at least MinGap between them (in
/// assembly coordinates). Fit names the fit the pair is drawn with, which
/// the FIT gate then judges on a tight, a usual and a loose printer.
public sealed record FitCheck(string A, string B, double MinGap, string Note = "", string? Fit = null);

/// Moving travels in a straight line from its assembly position offset by
/// From to its assembly position (an insertion path) and must stay MinGap
/// clear of every Against body all the way. Steps is the first sampling;
/// pac.py then refines between the samples until the whole path is proven
/// clear, or its step limit is reached (a close guide). AllowSampled says
/// that sampled positions alone are enough then.
public sealed record SweepCheck(string Moving, (double X, double Y, double Z) From, string[] Against,
    double MinGap, int Steps = 24, string Note = "", bool AllowSampled = true);

public enum JointKind { Slide, Turn }

/// Bodies that move together in use, from Min to Max: mm along Axis (Slide),
/// or degrees around the line through At along Axis, right-handed (Turn). 0
/// is the assembly position. They must stay MinGap clear of every Against
/// body over the whole travel. Joints are checked one at a time, everything
/// else in its assembly position. AllowSampled as in SweepCheck, but off:
/// a travel that could not be proven fails unless this says otherwise.
public sealed record Joint(string Name, JointKind Kind, string[] Moving, (double X, double Y, double Z) Axis,
    (double X, double Y, double Z) At, double Min, double Max, string[] Against, double MinGap, string Note = "",
    bool AllowSampled = false);

/// The largest part the printer takes, mm. A printed body fits when its
/// bounding box in print orientation fits as is or turned 90° about z.
public sealed record Envelope(double X, double Y, double Z);

/// One line of the measurement sheet (reproduce mode): what to measure, the
/// parameter it feeds, and where the callout marker goes on the render.
public sealed record Measurement(string Id, string What, string Param, string Body, (double X, double Y, double Z) At);

/// Where a parameter sits on a body, in assembly coordinates, for the
/// labelled views (`<body>-dims-*.png`) and the parameter sheet: a span
/// From..To is drawn as a dimension line and its length must equal the
/// value; with no To, a point (a radius, a chamfer) is drawn as a marker.
public sealed record Annotation(string Param, string Body, (double X, double Y, double Z) From,
    (double X, double Y, double Z)? To = null);

public sealed class Model
{
    public required string Name { get; init; }
    public Mode Mode { get; init; } = Mode.Design;
    public required Envelope Envelope { get; init; }
    public IReadOnlyList<Param> Params { get; init; } = [];
    public IReadOnlyList<Fit> Fits { get; init; } = PartModel.Fits.Defaults;
    public required IReadOnlyList<Body> Bodies { get; init; }
    public IReadOnlyList<ExpectedDim> Dims { get; init; } = [];
    public IReadOnlyList<FitCheck> Clearances { get; init; } = [];
    public IReadOnlyList<SweepCheck> Sweeps { get; init; } = [];
    public IReadOnlyList<Joint> Joints { get; init; } = [];
    public IReadOnlyList<Snap> Snaps { get; init; } = [];
    /// The printer the named fits are judged on.
    public PrinterError Printer { get; init; } = PrinterError.Fdm;
    public IReadOnlyList<ThinOk> ThinSpots { get; init; } = [];
    public PrintEstimate? Estimate { get; init; }
    public DirectionRules Directions { get; init; } = new();
    /// What the printed bodies are made of; needed with Loads and Snaps.
    public Filament? Filament { get; init; }
    public IReadOnlyList<LoadCase> Loads { get; init; } = [];
    public IReadOnlyList<Measurement> Measurements { get; init; } = [];
    public IReadOnlyList<Annotation> Annotations { get; init; } = [];
    /// Files outside tools/ and parts/ the model or a script reads (board
    /// files, imported STEPs), relative to mech/: one whose content changed
    /// since the build (sha256, build/inputs.json) makes it stale. The boards' .kicad_pcb files are added (AllInputs).
    public IReadOnlyList<string> Inputs { get; init; } = [];
    public IReadOnlyList<Board> Boards { get; init; } = [];
    public IReadOnlyList<AssemblyView> Views { get; init; } = [];

    /// Whether pac.py's fit stage has anything to measure.
    public bool HasFitChecks => Clearances.Count > 0 || Sweeps.Count > 0 || Joints.Count > 0 || Snaps.Count > 0;

    /// Inputs plus every board file.
    public IEnumerable<string> AllInputs => Inputs.Concat(Boards.Select(b => b.Pcb)).Distinct();
    /// STL tessellation: chord deviation (mm) and angle (rad).
    public double Tolerance { get; init; } = 0.01;
    public double AngularTolerance { get; init; } = 0.1;

    public static readonly string[] Ups = ["+Z", "-Z", "+X", "-X", "+Y", "-Y"];

    public Param P(string name) =>
        Params.FirstOrDefault(p => p.Name == name) ?? throw new KeyNotFoundException($"no parameter '{name}'");

    public double this[string name] => P(name).Value;

    public Fit F(string name) =>
        Fits.FirstOrDefault(f => f.Name == name) ?? throw new KeyNotFoundException($"no fit '{name}'");

    public Body B(string name) =>
        Bodies.FirstOrDefault(b => b.Name == name) ?? throw new KeyNotFoundException($"no body '{name}'");

    /// The label an annotated parameter carries in the views and on the
    /// sheet: its 1-based position in Params. Null when it has no annotation.
    public string? Label(string param)
    {
        if (!Annotations.Any(a => a.Param == param))
            return null;
        var i = Params.ToList().FindIndex(p => p.Name == param);
        return i < 0 ? null : (i + 1).ToString(CultureInfo.InvariantCulture);
    }

    /// The structural invariants: unique names, every reference resolves,
    /// sane values. build.cs refuses a model with any; the tests hold it empty.
    public IReadOnlyList<string> Validate()
    {
        var bad = new List<string>();
        void Dups(string what, IEnumerable<string> names)
        {
            foreach (var g in names.GroupBy(n => n).Where(g => g.Count() > 1))
                bad.Add($"{what} '{g.Key}' defined {g.Count()} times");
        }
        Dups("parameter", Params.Select(p => p.Name));
        Dups("fit", Fits.Select(f => f.Name));
        Dups("body", Bodies.Select(b => b.Name));
        Dups("expected dimension", Dims.Select(d => d.Probe));
        Dups("measurement", Measurements.Select(m => m.Id));
        Dups("annotation of", Annotations.Select(a => a.Param));

        if (Envelope.X <= 0 || Envelope.Y <= 0 || Envelope.Z <= 0)
            bad.Add($"envelope {Envelope} is not positive");
        if (Bodies.Count == 0)
            bad.Add("no bodies");
        if (!Bodies.Any(b => b.Kind == BodyKind.Part))
            bad.Add("no printed part among the bodies");
        if (Tolerance <= 0 || AngularTolerance <= 0)
            bad.Add("tessellation tolerances must be positive");
        foreach (var p in Params)
        {
            if (p.Tol < 0)
                bad.Add($"parameter '{p.Name}': negative tolerance");
            if (p.Critical && p.Tol <= 0)
                bad.Add($"parameter '{p.Name}' is critical but has no tolerance");
            if (!double.IsFinite(p.Value))
                bad.Add($"parameter '{p.Name}' is not a finite number");
        }
        foreach (var f in Fits.Where(f => f.Gap < 0))
            bad.Add($"fit '{f.Name}': negative gap");
        if (!(Printer.Loose <= Printer.Usual && Printer.Usual <= Printer.Tight))
            bad.Add("printer errors must be ordered loose <= usual <= tight (positive is extra plastic)");
        if (Estimate is { } est && !(est.ShellMm > 0 && est.DensityGcm3 > 0 && est.Infill is >= 0 and <= 1))
            bad.Add("print estimate: the shell and density must be positive, the infill 0 to 1");
        if (!(Directions.Bridge >= 0 && Directions.AlikeCm3 >= 0 && Directions.AlikeStrength is >= 0 and < 1))
            bad.Add("directions: the bridge and what counts as alike cannot be negative (a share is under 1)");
        foreach (var b in Bodies)
        {
            if (b.Bed is not null && b.Up != "+Z")
                bad.Add($"body '{b.Name}': Up and Bed both say how it is printed; keep one");
            if (b.Bed is not null && !b.Printed)
                bad.Add($"body '{b.Name}': Bed is for printed bodies");
            if (!Ups.Contains(b.Up))
                bad.Add($"body '{b.Name}': up '{b.Up}' is not one of {string.Join(" ", Ups)}");
            if (string.IsNullOrWhiteSpace(b.Script))
                bad.Add($"body '{b.Name}': no script");
            if (!IsFileName(b.Name))
                bad.Add($"body '{b.Name}': names are letters, digits, - and _ (they become file names)");
            if (b.Name == "assembly")
                bad.Add($"body '{b.Name}': reserved (the assembly renders and build/assembly.step)");
            if (b.Color is { } c && !IsColor(c))
                bad.Add($"body '{b.Name}': color '{c}' is not #rrggbb");
            if (b.MinWall is { } mw && !(mw > 0))
                bad.Add($"body '{b.Name}': the wall limit must be positive");
            if (b.MaxOverhang is { } mo && !(mo > 0))
                bad.Add($"body '{b.Name}': the overhang limit must be positive");
            if (!b.Printed && (b.MinWall ?? b.MaxOverhang) is not null)
                bad.Add($"body '{b.Name}': wall and overhang limits are for printed bodies");
        }
        var names = Bodies.Select(b => b.Name).ToHashSet();
        foreach (var t in ThinSpots)
        {
            if (!names.Contains(t.Body))
                bad.Add($"thin spot on {t.Body}: no body '{t.Body}'");
            if (string.IsNullOrWhiteSpace(t.Why))
                bad.Add($"thin spot on {t.Body}: no reason given");
            if (!(t.Lo.X < t.Hi.X && t.Lo.Y < t.Hi.Y && t.Lo.Z < t.Hi.Z))
                bad.Add($"thin spot on {t.Body}: the box is empty (Lo must be below Hi on every axis)");
        }
        Dups("load", Loads.Select(c => c.Name));
        if (Loads.Count > 0 && Estimate is null)
            bad.Add("loads need an Estimate: how thick the shell is and how much infill");
        foreach (var c in Loads)
        {
            void Bad(string what) => bad.Add($"load '{c.Name}': {what}");
            if (!IsFileName(c.Name))
                Bad("names are letters, digits, - and _ (they become file names)");
            if (Bodies.FirstOrDefault(b => b.Name == c.Body) is not { } body)
                Bad($"no body '{c.Body}'");
            else if (!body.Printed)
                Bad($"'{c.Body}' is not printed");
            if (string.IsNullOrWhiteSpace(c.Why))
                Bad("no reason given (where the load comes from)");
            if (c.Hold.Length == 0)
                Bad("nothing holds the part");
            if (c.Push.Length == 0)
                Bad("nothing pushes on the part");
            foreach (var h in c.Hold.Where(h => h.Axes.Length == 0 || h.Axes.Any(a => !"xyz".Contains(a))))
                Bad($"hold axes '{h.Axes}' are not made of x, y and z");
            if (c.Push.Any(p => !p.HasOneLoad))
                Bad("a push needs exactly one of Newtons, Pressure and Torque");
            if (c.Push.Any(p => p.Newtons is (0, 0, 0) || p.Pressure is 0 || p.Torque is (0, 0, 0)))
                Bad("a push of 0 loads nothing");
            if (!(c.MinFactor >= 1 && c.MinBuckling >= 1))
                Bad("MinFactor and MinBuckling must be at least 1: the part must bear the load itself");
            if (c.MaxMove is <= 0)
                Bad("MaxMove must be positive");
            if ((c.Filament ?? Filament) is not { } f)
                Bad("no filament (the model's Filament, or the load's own)");
            else if (!(f.E > 0 && f.InPlane > 0 && f.Layers > 0 && f.CriticalMm >= 0 && f.Nu is > 0 and < 0.5
                       && f.LastingShare is > 0 and <= 1 && f.LastingStiffness is > 0 and <= 1))
                Bad($"filament '{f.Name}': the strengths and stiffness must be positive, the lasting shares 0 to 1, Nu under 0.5");
        }
        Dups("snap", Snaps.Select(s => s.Name));
        foreach (var s in Snaps)
        {
            void Bad(string what) => bad.Add($"snap '{s.Name}': {what}");
            if (!IsFileName(s.Name))
                Bad("names are letters, digits, - and _ (they become file names)");
            foreach (var n in new[] { s.Arm, s.Catch }.Where(n => !names.Contains(n)))
                Bad($"no body '{n}'");
            if (s.Arm == s.Catch)
                Bad("the arm and its catch are the same body");
            if (Bodies.FirstOrDefault(b => b.Name == s.Arm) is { Printed: false })
                Bad($"'{s.Arm}' is not printed, so nothing is known of its plastic");
            if (string.IsNullOrWhiteSpace(s.Why))
                Bad("no reason given (what it holds, how often it is opened)");
            if (!(s.Hook > 0))
                Bad("the hook must stand out");
            if (!(s.Lead is > 0 and < 90))
                Bad("the lead is an angle from the arm, over 0 and under 90 degrees");
            if (!(s.MaxPush > 0 && s.MinGrip > 0))
                Bad("MaxPush and MinGrip must be positive");
            if (Fits.All(f => f.Name != s.Fit))
                Bad($"no fit '{s.Fit}'");
            var (x, y, z) = (s.Tip.X - s.Root.X, s.Tip.Y - s.Root.Y, s.Tip.Z - s.Root.Z);
            var length = Math.Sqrt(x * x + y * y + z * z);
            if (!(length > 0))
                Bad("Root and Tip are the same point");
            else if (!Ups.Contains(s.Bends))
                Bad($"bends '{s.Bends}' is not one of {string.Join(" ", Ups)}");
            else if (Board.Axis(s.Bends) is var b && Math.Abs(x * b.X + y * b.Y + z * b.Z) / length > 0.26)
                Bad($"the arm runs from Root to Tip, and must bend across that, not along it ({s.Bends})");
            if ((s.Filament ?? Filament) is not { } f)
                Bad("no filament (the model's Filament, or the snap's own)");
            else if (!(f.E > 0 && f.InPlane > 0 && f.Layers > 0 && f.Friction is >= 0 and < 1.5 && f.Yield is null or > 0 and < 0.2))
                Bad($"filament '{f.Name}': the strengths and stiffness must be positive, Yield a share of the length (0.029 is 2.9%), Friction 0 to 1.5");
        }
        Dups("board", Boards.Select(b => b.Name));
        foreach (var b in Boards)
        {
            if (!IsFileName(b.Name))
                bad.Add($"board '{b.Name}': names are letters, digits, - and _ (they become file names)");
            foreach (var n in new[] { b.Name, b.Name + "-parts" }.Where(names.Contains))
                bad.Add($"board '{b.Name}': its mesh {n}.stl clashes with body '{n}'");
            foreach (var other in Boards.Where(o => !ReferenceEquals(o, b) && o.Name == b.Name + "-parts"))
                bad.Add($"board '{b.Name}': its mesh {b.Name}-parts.stl clashes with board '{other.Name}'");
            if (!b.Pcb.EndsWith(".kicad_pcb", StringComparison.OrdinalIgnoreCase))
                bad.Add($"board '{b.Name}': {b.Pcb} is not a .kicad_pcb");
            if (!Ups.Contains(b.X) || !Ups.Contains(b.Y))
                bad.Add($"board '{b.Name}': X '{b.X}' and Y '{b.Y}' must each be one of {string.Join(" ", Ups)}");
            else if (b.X[1] == b.Y[1])
                bad.Add($"board '{b.Name}': X '{b.X}' and Y '{b.Y}' are not perpendicular");
            foreach (var r in b.Replaces ?? [])
                if (Bodies.FirstOrDefault(x => x.Name == r) is not { } rb)
                    bad.Add($"board '{b.Name}': replaces no body '{r}'");
                else if (rb.Kind != BodyKind.Reference)
                    bad.Add($"board '{b.Name}': replaces '{r}', which is printed (only reference bodies)");
        }
        var boards = Boards.Select(b => b.Name).ToHashSet();
        Dups("view", Views.Select(v => v.Name));
        foreach (var v in Views)
        {
            if (!IsFileName(v.Name))
                bad.Add($"view '{v.Name}': names are letters, digits, - and _ (they become file names)");
            if ((v.Hide ?? []).Length == 0 && v.Cut is null && v.Move is null)
                bad.Add($"view '{v.Name}': hides, cuts and moves nothing (the assembly renders already show that)");
            foreach (var h in (v.Hide ?? []).Where(h => !names.Contains(h) && !boards.Contains(h)))
                bad.Add($"view '{v.Name}': hides no body or board '{h}'");
            if (v.Cut is { } cut)
            {
                if (!names.Contains(cut.Body))
                    bad.Add($"view '{v.Name}': cuts no body '{cut.Body}'");
                if (!Ups.Contains(cut.Keep))
                    bad.Add($"view '{v.Name}': keep '{cut.Keep}' is not one of {string.Join(" ", Ups)}");
                if ((v.Hide ?? []).Contains(cut.Body))
                    bad.Add($"view '{v.Name}': cuts '{cut.Body}', which it also hides");
            }
            if (v.Move is { } mv)
            {
                if (!names.Contains(mv.Body))
                    bad.Add($"view '{v.Name}': moves no body '{mv.Body}'");
                if (mv.By == (0, 0, 0))
                    bad.Add($"view '{v.Name}': moves '{mv.Body}' by nothing");
                if ((v.Hide ?? []).Contains(mv.Body))
                    bad.Add($"view '{v.Name}': moves '{mv.Body}', which it also hides");
            }
        }
        foreach (var d in Dims)
        {
            if (d.Tol < 0)
                bad.Add($"expected dimension '{d.Probe}': negative tolerance");
            if (!names.Contains(d.Probe.Split('.')[0]))
                bad.Add($"expected dimension '{d.Probe}': probe names start with a body name");
        }
        foreach (var c in Clearances)
        {
            foreach (var n in new[] { c.A, c.B }.Where(n => !names.Contains(n)))
                bad.Add($"fit check {c.A}/{c.B}: no body '{n}'");
            if (c.A == c.B)
                bad.Add($"fit check {c.A}/{c.B}: a body against itself");
            if (c.MinGap < 0)
                bad.Add($"fit check {c.A}/{c.B}: negative gap");
            if (c.Fit is not { } fn)
                continue;
            var kinds = Bodies.Where(b => b.Name == c.A || b.Name == c.B).ToList();
            if (Fits.FirstOrDefault(f => f.Name == fn) is not { } fit)
                bad.Add($"fit check {c.A}/{c.B}: no fit '{fn}'");
            else if (kinds.Count > 0 && !kinds.Any(b => b.Printed))
                bad.Add($"fit check {c.A}/{c.B}: fit '{fn}' between two bodies that are not printed");
            else if (fit.Use == FitUse.Together && kinds.Any(b => !b.Printed))
                bad.Add($"fit check {c.A}/{c.B}: fit '{fn}' is for parts printed together, and one of these is not printed");
            else if (c.MinGap > fit.Gap + 1e-9)
                bad.Add($"fit check {c.A}/{c.B}: asks for more gap than its fit '{fn}' draws");
        }
        foreach (var s in Sweeps)
        {
            foreach (var n in s.Against.Prepend(s.Moving).Where(n => !names.Contains(n)))
                bad.Add($"sweep of {s.Moving}: no body '{n}'");
            if (s.Against.Length == 0)
                bad.Add($"sweep of {s.Moving}: nothing to sweep against");
            if (s.Steps < 2)
                bad.Add($"sweep of {s.Moving}: fewer than 2 steps");
            if (s.From == (0, 0, 0))
                bad.Add($"sweep of {s.Moving}: zero travel");
            if (s.MinGap < 0)
                bad.Add($"sweep of {s.Moving}: negative gap");
            if (s.Against.Contains(s.Moving))
                bad.Add($"sweep of {s.Moving}: a body against itself");
        }
        Dups("joint", Joints.Select(j => j.Name));
        foreach (var j in Joints)
        {
            foreach (var n in j.Moving.Concat(j.Against).Where(n => !names.Contains(n)).Distinct())
                bad.Add($"joint '{j.Name}': no body '{n}'");
            if (j.Moving.Length == 0)
                bad.Add($"joint '{j.Name}': nothing moves");
            if (j.Against.Length == 0)
                bad.Add($"joint '{j.Name}': nothing to move against");
            foreach (var n in j.Moving.Intersect(j.Against))
                bad.Add($"joint '{j.Name}': '{n}' both moves and stays");
            if (j.Axis == (0, 0, 0))
                bad.Add($"joint '{j.Name}': zero axis");
            if (!(j.Min < j.Max))
                bad.Add($"joint '{j.Name}': Min must be below Max");
            else if (!(j.Min <= 0 && j.Max >= 0))
                bad.Add($"joint '{j.Name}': the travel must include 0, the assembly position");
            if (j.MinGap < 0)
                bad.Add($"joint '{j.Name}': negative gap");
        }
        var pnames = Params.Select(p => p.Name).ToHashSet();
        foreach (var m in Measurements)
        {
            if (!pnames.Contains(m.Param))
                bad.Add($"measurement {m.Id}: no parameter '{m.Param}'");
            if (!names.Contains(m.Body))
                bad.Add($"measurement {m.Id}: no body '{m.Body}'");
        }
        foreach (var a in Annotations)
        {
            if (!names.Contains(a.Body))
                bad.Add($"annotation of {a.Param}: no body '{a.Body}'");
            if (Params.FirstOrDefault(p => p.Name == a.Param) is not { } p)
            {
                bad.Add($"annotation of {a.Param}: no parameter '{a.Param}'");
                continue;
            }
            if (a.To is not { } to || p.Unit != "mm")
                continue;
            var (dx, dy, dz) = (to.X - a.From.X, to.Y - a.From.Y, to.Z - a.From.Z);
            var len = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (Math.Abs(len - p.Value) > Math.Max(p.Tol, 0.01))
                bad.Add(string.Create(CultureInfo.InvariantCulture,
                    $"annotation of {a.Param}: the line is {len:0.###} mm long, the parameter is {p.Value:0.###} mm"));
        }
        if (Mode == Mode.Design && Measurements.Count > 0)
            bad.Add("measurements are a reproduce-mode sheet; this model is in design mode");
        return bad;
    }

    /// params.json: what the geometry scripts and pac.py read.
    public JsonObject ToJson()
    {
        static JsonArray V((double X, double Y, double Z) v) => new(v.X, v.Y, v.Z);
        var ps = new JsonObject();
        foreach (var p in Params)
            ps[p.Name] = new JsonObject
            {
                ["value"] = p.Value, ["unit"] = p.Unit, ["source"] = Lower(p.Source), ["tol"] = p.Tol,
                ["critical"] = p.Critical, ["ref"] = p.Ref, ["note"] = p.Note,
            };
        var fs = new JsonObject();
        foreach (var f in Fits)
            fs[f.Name] = f.Gap;
        return new JsonObject
        {
            ["name"] = Name,
            ["mode"] = Lower(Mode),
            ["units"] = "mm",
            ["envelope"] = new JsonArray(Envelope.X, Envelope.Y, Envelope.Z),
            ["tolerance"] = Tolerance,
            ["angular_tolerance"] = AngularTolerance,
            ["params"] = ps,
            ["fits"] = fs,
            ["bodies"] = new JsonArray([.. Bodies.Select(b =>
            {
                var o = new JsonObject { ["name"] = b.Name, ["script"] = b.Script, ["up"] = b.Up, ["kind"] = Lower(b.Kind) };
                if (b.Bed is { } on)
                    o["bed"] = V(on);
                return (JsonNode)o;
            })]),
            ["clearances"] = new JsonArray([.. Clearances.Select(c => (JsonNode)new JsonObject
            {
                ["a"] = c.A, ["b"] = c.B, ["min_gap"] = c.MinGap,
            })]),
            ["sweeps"] = new JsonArray([.. Sweeps.Select(s => (JsonNode)new JsonObject
            {
                ["moving"] = s.Moving, ["from"] = V(s.From),
                ["against"] = new JsonArray([.. s.Against.Select(a => (JsonNode)a)]),
                ["min_gap"] = s.MinGap, ["steps"] = s.Steps,
            })]),
            ["joints"] = new JsonArray([.. Joints.Select(j => (JsonNode)new JsonObject
            {
                ["name"] = j.Name, ["kind"] = Lower(j.Kind),
                ["moving"] = new JsonArray([.. j.Moving.Select(a => (JsonNode)a)]),
                ["axis"] = V(j.Axis), ["at"] = V(j.At), ["min"] = j.Min, ["max"] = j.Max,
                ["against"] = new JsonArray([.. j.Against.Select(a => (JsonNode)a)]),
                ["min_gap"] = j.MinGap,
            })]),
            ["boards"] = new JsonArray([.. Boards.Select(b => (JsonNode)new JsonObject
            {
                ["name"] = b.Name, ["pcb"] = b.Pcb, ["origin"] = new JsonArray(b.Origin.X, b.Origin.Y),
                ["x"] = b.X, ["y"] = b.Y, ["at"] = V(b.At),
            })]),
            ["views"] = new JsonArray([.. Views.Select(v => (JsonNode)new JsonObject
            {
                ["name"] = v.Name,
                ["cut"] = v.Cut is { } c ? new JsonObject { ["body"] = c.Body, ["keep"] = c.Keep, ["at"] = c.At } : null,
            })]),
        };
    }

    static bool IsFileName(string n) => n.Length > 0 && n.All(c => char.IsLetterOrDigit(c) || c is '-' or '_');

    static bool IsColor(string c) => c.Length == 7 && c[0] == '#' && c.Skip(1).All(char.IsAsciiHexDigit);

    public string ToJsonText() => ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    /// Write params.json, leaving the file (and its timestamp) alone when
    /// the content is unchanged, so staleness tracks real changes only.
    public bool Write(string path)
    {
        var text = ToJsonText();
        if (File.Exists(path) && File.ReadAllText(path) == text)
            return false;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, text);
        return true;
    }

    /// The measurement sheet as a Markdown table for docs/: id, what, the
    /// current value and where it came from. Unmeasured lines read "—".
    public string SheetMarkdown()
    {
        var w = new System.Text.StringBuilder();
        w.AppendLine("| Id | Measure | Parameter | Value | Tol | Critical | Source |");
        w.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var m in Measurements)
        {
            var p = P(m.Param);
            var known = p.Source is Source.Measured or Source.Datasheet;
            w.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"| {m.Id} | {m.What} | `{p.Name}` | {(known ? $"{p.Value:0.###} {p.Unit}" : "—")} | ±{p.Tol:0.###} | {(p.Critical ? "yes" : "")} | {Lower(p.Source)}{(p.Ref.Length > 0 ? $" ({p.Ref})" : "")} |"));
        }
        return w.ToString();
    }

    static string Lower<T>(T e) where T : Enum => e.ToString().ToLowerInvariant();
}
