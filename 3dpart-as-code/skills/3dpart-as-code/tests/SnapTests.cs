using Directions;
using Mesh;
using PartModel;
using Snaps;
using Xunit;
using static Part3dAsCode.Tests.TestMeshes;

namespace Part3dAsCode.Tests;

/// The clip gate, on published figures and on small meshes: a plate with an
/// arm hanging from it (its flat face on x = 0, the hook towards +x, so it
/// bends to -x) and a wall with a pocket for the hook.
public class SnapTests
{
    const double Width = 8, Under = 20;     // the plate's underside is at z = 20

    static Stl Lid(double length = 15, double thick = 1.5, double? tip = null, double hook = 1, double lead = 30, double round = 0.8)
    {
        var (t1, end) = (tip ?? thick, -length - 0.3 - hook / Math.Tan(lead * Math.PI / 180));
        // a quarter circle at the root of a face at x, in 8 steps, down or up
        IEnumerable<(double, double)> Round(double x, int side, bool down)
        {
            var steps = Enumerable.Range(0, round > 0 ? 9 : 1).Select(i => i * Math.PI / 16);
            return (down ? steps : steps.Reverse()).Select(a => (x + side * round * (1 - Math.Sin(a)), Under - round * (1 - Math.Cos(a))));
        }
        (double, double)[] outline =
        [
            (-20, Under), .. Round(-thick, -1, true), (-t1, Under - length), (-t1, Under + end), (0, Under + end), (hook, Under - length - 0.3),
            (hook, Under - length), (0, Under - length), .. Round(0, 1, false), (10, Under), (10, Under + 2), (-20, Under + 2),
        ];
        return MeshOf(Extruded(Width, outline));
    }

    /// The wall, `gap` from the arm's face, its pocket `rest` above the hook.
    static Stl Case(double gap = 0.2, double length = 15, double rest = 0.2, double pocket = 4) => MeshOf(Extruded(Width,
        (gap, Under - length - pocket - 3), (8, Under - length - pocket - 3), (8, Under), (gap + 1.2, Under), (gap + 1.2, Under - 1.5), (gap, Under - 1.5), (gap, Under - length + rest),
        (4, Under - length + rest), (4, Under - length - pocket), (gap, Under - length - pocket)));

    static Model Model(Snap snap, Filament? filament = null, Fit? fit = null, params Body[] more) => new()
    {
        Name = "t",
        Envelope = new(100, 100, 100),
        Fits = [fit ?? Fits.Slip],
        Bodies = [new("lid", "parts/x.py"), new("case", "parts/x.py"), .. more],
        Filament = filament ?? Filaments.Petg,
        Snaps = [snap],
    };

    static Snap Clip(double length = 15, double hook = 1, double lead = 30, bool reuse = true, string bends = "-X") => new("clip", "lid", "case",
        (0, Width / 2, Under), (0, Width / 2, Under - length), bends, hook, lead, "holds the lid", Reuse: reuse);

    static readonly V3 Lying = new(0, 1, 0), Standing = new(0, 0, 1);

    static SnapReport Judge(Snap snap, Stl lid, Stl? wall = null, V3? up = null, Filament? filament = null, Fit? fit = null, Stl? post = null)
    {
        var m = Model(snap, filament, fit, post is null ? [] : [new Body("post", "parts/x.py")]);
        Assert.Empty(m.Validate());
        return SnapGate.Judge(m, snap, up ?? Lying, n => n switch { "lid" => lid, "case" => wall ?? Case(length: Under - snap.Tip.Z), _ => post! });
    }

    static IReadOnlyList<Slice> Arm(double length, double width, Func<double, double> thick, int n = 400) =>
        [.. Enumerable.Range(0, n + 1).Select(i => i * length / n).Select(x => new Slice(x, 0, thick(x), width / 2, width / 2))];

    // ---------------------------------------------------------- the figures

    /// Bayer, "Snap-Fit Joints for Plastics", calculation example I: 19 mm
    /// arm, 9.5 wide, halving in thickness, 2.4 mm hook, 1815 MPa, 30 degrees,
    /// friction 0.6; 3.28 mm at the root gives 2% stretch, 32.5 N, 58.5 N.
    [Fact]
    public void Beam_givesTheGuidesWorkedExample()
    {
        var bent = Bent.Of(Arm(19, 9.5, x => 3.28 * (1 - x / 38)), 2.4, 1815);
        Assert.InRange(bent.Stretch, 0.02 * 0.98, 0.02 * 1.02);
        Assert.InRange(bent.Newtons, 32.5 * 0.98, 32.5 * 1.02);
        Assert.InRange(bent.Push(30, 0.6), 58.5 * 0.98, 58.5 * 1.02);
        Assert.Equal(2.4, bent.Moved[^1], 9);
        // and, for an arm as thick all along, the textbook's 1.5 t y / L^2
        Assert.Equal(1.5 * 1.5 * 1 / 144, Bent.Of(Arm(12, 5, _ => 1.5), 1, 3000).Stretch, 6e-6);
        Assert.True(double.IsPositiveInfinity(bent.Push(70, 0.4)), "1 / tan 70 is under the friction: locked");
    }

    /// Manan and Zahid 2025 (IJAME 22), 16 ABS clips printed and pushed in: 7
    /// mm wide, thickness, arm 5 or 10 times that, lead, newtons. The paper
    /// does not give the hook, so 0.76 mm, what fits all 16 best, is used: this
    /// tests how the push follows the shape, not its level.
    [Theory]
    [InlineData(3, 15, 25, 24.59), InlineData(3, 30, 25, 3.67), InlineData(3.6, 18, 25, 31.02), InlineData(3.6, 36, 25, 5.73)]
    [InlineData(3, 15, 25, 24.55), InlineData(3, 30, 25, 3.30), InlineData(3.6, 18, 25, 31.33), InlineData(3.6, 36, 25, 4.78)]
    [InlineData(3, 15, 30, 20.13), InlineData(3, 30, 30, 3.25), InlineData(3.6, 18, 30, 24.62), InlineData(3.6, 36, 30, 3.25)]
    [InlineData(3, 15, 30, 32.18), InlineData(3, 30, 30, 3.41), InlineData(3.6, 18, 30, 24.39), InlineData(3.6, 36, 30, 3.23)]
    public void Push_isWithinItsRange_onSixteenPrintedClips(double thick, double length, double lead, double measured)
    {
        var push = Bent.Of(Arm(length, 7, _ => thick), 0.76, 2174).Push(lead, 0.4);
        Assert.InRange(measured, push / 2, push * 2);
    }

    /// Bars that Bambu Lab printed and bent until they gave: bending strength
    /// over stiffness is the least they were stretched. It must be at least
    /// twice what a clip opened again and again may stretch.
    [Theory]
    [InlineData("PLA", 76, 2750, 68, 2370)]     // not matte PLA: its Yield is taken from its bar
    [InlineData("PETG", 81, 1790, 64, 1580), InlineData("ABS", 68, 1880, 45, 1590)]
    public void Limit_isHalfOrLess_ofWhatMakersBarsBore(string filament, double lying, double lyingE, double standing, double standingE)
    {
        var f = Filaments.All.Single(f => f.Name == filament);
        Assert.InRange(lying / lyingE / f.MaxStretch(reuse: true, across: 0), 2, 6);
        Assert.InRange(standing / standingE / f.MaxStretch(reuse: true, across: 1), 2, 6);
    }

    [Fact]
    public void Filaments_areAllUsable_andALimitFallsWithTheLayers()
    {
        foreach (var f in Filaments.All)
        {
            Assert.Empty(Model(Clip(), f).Validate());
            Assert.True(f.Yield >= f.InPlane / f.E, $"{f.Name}: gives before its strength over its stiffness");
            Assert.True(f.Source.Contains("yield", StringComparison.OrdinalIgnoreCase), f.Name);
            Assert.Equal(f.MaxStretch(true, 0) * f.Layers / f.InPlane, f.MaxStretch(true, 1), 9);
            Assert.InRange(f.MaxStretch(true, 0.7), f.MaxStretch(true, 1), f.MaxStretch(true, 0));
            Assert.Equal(0.6 * f.MaxStretch(false, 0), f.MaxStretch(true, 0), 9);
        }
        Assert.Equal(0.0122, Filaments.Pla.MaxStretch(true, 0), 4);
    }

    // ------------------------------------------------------------- the arm

    [Theory]
    [InlineData(1.5, 1.5, 0.8, 30), InlineData(2.0, 1.0, 0.8, 30), InlineData(1.5, 1.5, 0, 45), InlineData(1.5, 1.2, 1.5, 25)]
    public void Arm_isMeasuredAsDrawn(double thick, double tip, double round, double lead)
    {
        var (arm, why) = ArmShape.Measure(Lid(15, thick, tip, 1.1, lead, round), Clip(hook: 1.1, lead: lead));
        Assert.True(arm is not null, why);
        Assert.InRange(arm.Length, 14.9, 15.05);
        Assert.Equal(tip, arm.Arm[^1].Thick, 1);
        Assert.Equal(Width, arm.Arm[^1].Wide, 6);
        Assert.Equal(1.1, arm.Hook, 2);
        Assert.InRange(arm.Lead, lead - 2, lead + 2);
        Assert.InRange(arm.Rounding!.Value, 0.9 * round - 0.05, 1.1 * round + 0.05);
    }

    /// Leaning, by up to the 15 degrees Validate allows, it is measured along itself.
    [Theory]
    [InlineData(10), InlineData(-14), InlineData(14)]
    public void Arm_thatLeans_isJudgedLikeAnUprightOne(double degrees)
    {
        var lean = degrees * Math.PI / 180;
        V3 Turn(V3 p) => new(p.X * Math.Cos(lean) + p.Z * Math.Sin(lean), p.Y, p.Z * Math.Cos(lean) - p.X * Math.Sin(lean));
        Stl Leaning(Stl s) => MeshOf([.. s.Tris.Select(t => new Tri(Turn(t.A), Turn(t.B), Turn(t.C)))]);
        (double, double, double) P(double z) => Turn(new(0, Width / 2, z)) is var p ? (p.X, p.Y, p.Z) : default;
        var clip = Clip() with { Root = P(Under), Tip = P(Under - 15) };
        var (upright, leaning) = (Judge(Clip(), Lid()), Judge(clip, Leaning(Lid()), Leaning(Case(length: 15))));
        Assert.Empty(leaning.Problems);
        Assert.Equal(upright.Lines, leaning.Lines);
    }

    [Fact]
    public void Arm_thatIsNotAPlainBar_orIsBroken_isRefused()
    {
        string Why(IEnumerable<Tri> tris, Snap? clip = null) => Assert.Single(Judge(clip ?? Clip(), MeshOf([.. tris])).Problems);
        // a rib 2 mm wide down the arm's back
        var arm = Cells(24, 16, 44, (x, y, z) => z >= 40 || (z >= 10 && x is >= 9 and < 12) || (z is >= 8 and < 10 && x is >= 9 and < 14)
            || (z >= 10 && x is >= 6 and < 9 && y is >= 6 and < 10), 0.5).Select(t => new Tri(t.A - new V3(6, 0, 0), t.B - new V3(6, 0, 0), t.C - new V3(6, 0, 0)));
        Assert.Contains("not a plain bar", Why(arm));
        // an arm with well rounded edges is one, wherever across its width Root is
        (double, double)[] section = [(-3, 1.5), (-2.56, .44), (-1.5, 0), (-.44, .44), (0, 1.5), (0, 6.5), (-.44, 7.56), (-1.5, 8), (-2.56, 7.56), (-3, 6.5)];
        var round = MeshOf([.. Extruded(30, section).Select(t => new Tri(Up(t.A), Up(t.B), Up(t.C)))]);
        static V3 Up(V3 p) => new(p.X, p.Z, 30 - p.Y);
        round.Tris.AddRange(Box(-20, -10, 20, 30, 30, 15));
        round.Tris.AddRange(Box(-1, 0.5, 4, 2, 7, 1));
        foreach (var y in new[] { 4.0, 5.5 })
            Assert.DoesNotContain("plain bar", string.Join(" ", ArmShape.Measure(round, Clip() with { Root = (0, y, Under), Tip = (0, y, 5) }).Why));
        Assert.Contains("under 1 mm apart", Why(Lid().Tris, Clip() with { Tip = (0, 4, 19.5) }));
        // broken past its middle, and before it
        foreach (var (from, to) in new[] { (7.0, 8.0), (15.0, 16.0) })
        {
            var broken = MeshOf([.. Box(-20, 0, 20, 30, 8, 2), .. Box(-1.5, 0, to, 1.5, 8, 20 - to), .. Box(-1.5, 0, 4, 1.5, 8, from - 4)]);
            Assert.Contains("must be straight and in one piece", Assert.Single(Judge(Clip(), broken).Problems));
        }
    }

    /// An arm cut out of a wall as thick as itself: only its width says where
    /// it starts.
    [Fact]
    public void Arm_cutFromAWall_startsWhereItWidens()
    {
        // a 30 x 1.5 x 30 wall, slots each side of an 8 mm arm, a 1 mm hook at its end
        var wall = Cells(60, 5, 60, (x, y, z) => y is 0 or 1 or 2
            ? !(z < 36 && (x is >= 20 and < 22 or >= 38 and < 40 || (z < 2 && x is >= 20 and < 40)))
            : z is >= 2 and < 4 && x is >= 22 and < 38, 0.5);
        var snap = new Snap("c", "lid", "case", (15, 1.5, 18), (15, 1.5, 2), "-Y", 1, 45, "why");
        var (arm, why) = ArmShape.Measure(MeshOf(wall), snap);
        Assert.True(arm is not null, why);
        Assert.Equal((16.0, 1.5, 8.0), (Math.Round(arm.Length, 1), Math.Round(arm.Arm[0].Thick, 2), Math.Round(arm.Arm[0].Wide, 2)));
        Assert.Equal(0, arm.Rounding);
        Assert.Equal(90, arm.Lead);     // a square hook
    }

    [Fact]
    public void Arm_thatIsNotWherePartCsSays_isRefusedByName()
    {
        string Why(Snap s, Stl? lid = null) => Assert.Single(Judge(s, lid ?? Lid()).Problems);
        Assert.Contains("Root (3, 4, 20) is not on lid", Why(Clip() with { Root = (3, 4, 20), Tip = (3, 4, 5) }));
        Assert.Contains("Tip (0, 4, 0) is not on lid", Why(Clip() with { Tip = (0, 4, 0) }));
        Assert.Contains("Root (0, 4, 14) is 6 mm from where the arm meets the rest of lid, at (0, 4, 20)", Why(Clip() with { Root = (0, 4, 14) }));
        Assert.Matches(@"mm from where the hook starts, at \(0, 4, (4\.9\d|5|5\.0\d)\)", Why(Clip() with { Tip = (0, 4, 8) }));
        // bends towards its hook: the hook is looked for on the other side
        Assert.Contains("no hook of 1 mm at Tip (0, 4, 5), on the side away from +X", Why(Clip(bends: "+X")));
        // a loose stick, held by nothing
        Assert.Contains("with nothing holding it", Why(Clip(), MeshOf(Box(-1.5, 0, 3, 1.5, 8, 18))));
    }

    [Fact]
    public void Hook_thatIsNotAsPartCsSays_isAProblem()
    {
        var r = Judge(Clip(hook: 1.4, lead: 45), Lid(hook: 1, lead: 30));
        Assert.Contains(r.Problems, p => p.Contains("the hook stands out 1 mm on the part, 1.4 in part.cs"));
        Assert.Contains(r.Problems, p => p.Contains("the hook's lead is 30 degrees on the part, 45 in part.cs"));
    }

    // ---------------------------------------------------------- the checks

    [Fact]
    public void Arm_lyingHolds_standingBreaks()
    {
        var lying = Judge(Clip(), Lid());
        Assert.Empty(lying.Problems);
        Assert.Contains(lying.Lines, x => x.Contains("limit 2.1% (PETG, opened again and again, along the layers)"));
        Assert.Contains("  room to bend: nothing in the way", lying.Lines);
        Assert.DoesNotContain(lying.Lines, x => x.Contains("warning"));

        var standing = Assert.Single(Judge(Clip(), Lid(), up: Standing).Problems);
        Assert.Contains("the arm breaks", standing);
        Assert.Contains("across the layers", standing);
        Assert.Contains("fine printed lying down", standing);
        // standing at a slant is in between
        Assert.Contains(Judge(Clip(), Lid(), up: new(0, 1, 1)).Lines, x => x.Contains("45 degrees to the layers"));
    }

    [Fact]
    public void ArmThatBreaks_saysWhatWouldNot()
    {
        var p = Assert.Single(Judge(Clip(12), Lid(12), filament: Filaments.Pla).Problems);
        Assert.Contains("limit 1.2% (PLA, opened again and again, along the layers)", p);
        Assert.Contains(" mm, now 12; fine in", p);
        Assert.Contains("fine in PETG", p);
        Assert.DoesNotContain("matte", p);
        // the length it names is long enough, and not by much
        var needs = double.Parse(System.Text.RegularExpressions.Regex.Match(p, @"long enough at ([\d.]+) mm").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Empty(Judge(Clip(needs), Lid(needs), filament: Filaments.Pla).Problems);
        Assert.NotEmpty(Judge(Clip(needs - 0.8), Lid(needs - 0.8), filament: Filaments.Pla).Problems);
        // closed once and for all, it may stretch more
        Assert.Empty(Judge(Clip(12, reuse: false), Lid(12), filament: Filaments.Pla).Problems);
    }

    [Fact]
    public void Filament_withoutAYield_isJudgedByStrengthOverStiffness_andSaysSo()
    {
        var pla = Filaments.Pla with { Yield = null };
        Assert.Equal(0.7 * 0.6 * 40 / 3000, pla.MaxStretch(true, 0), 9);
        Assert.Contains(Judge(Clip(), Lid(), filament: pla).Lines, x => x.Contains("no Yield for PLA in part.cs"));
    }

    [Fact]
    public void ShortArm_isRefused()
    {
        var p = Assert.Single(Judge(Clip(5), Lid(5, 1.6)).Problems);
        Assert.Contains("under 5 times as long as thick", p);
        Assert.Empty(SnapGate.Stretches(Model(Clip(5)), "lid", Lid(5, 1.6)));
    }

    [Fact]
    public void Hook_mustOutlastThePlay_andHaveACatchOverIt()
    {
        // slip leaves 0.3 a side on a loose printer: all of it on one side is 0.6
        Assert.Contains(Judge(Clip(), Lid()).Lines, x => x.Contains("grip: 0.4 mm"));
        var small = Assert.Single(Judge(Clip(hook: 0.6), Lid(hook: 0.6)).Problems);
        Assert.Contains("the hook can slip off: 0 mm", small);
        // the wall drawn farther than the fit says: what is there counts
        Assert.Contains(Judge(Clip(), Lid(), Case(gap: 0.5)).Problems, p => p.Contains("the hook can slip off: 0.1 mm"));
        // a wall with no pocket's roof
        Assert.Contains(Judge(Clip(), Lid(), Case(gap: 1.5)).Problems, p => p.Contains("nothing of case is over the hook"));
        Assert.Contains(Judge(Clip(), Lid(), Case(rest: 1.6)).Lines, x => x.Contains("1.6 mm between the hook and its catch"));
    }

    [Fact]
    public void Push_isLimited_andASteepLeadLocks()
    {
        var stiff = Clip(30, 2) with { MaxPush = 5 };
        Assert.Contains(Judge(stiff, Lid(30, 4, hook: 2)).Problems, p => p.Contains("too hard to close"));
        Assert.Contains(Judge(Clip(lead: 75), Lid(lead: 75)).Problems, p => p.Contains("it does not go in"));
    }

    [Fact]
    public void Wall_behindTheArm_leavesNoRoom()
    {
        // bends 1.1 mm at the hook; a tight printer takes 0.2 of the space
        Stl Post(double away) => MeshOf(Box(-1.5 - away - 2, 0, 0, 2, 8, 15));
        var near = Assert.Single(Judge(Clip(), Lid(), post: Post(1.1)).Problems);
        Assert.Contains("no room to bend: 0.9 mm to post", near);
        var clear = Judge(Clip(), Lid(), post: Post(1.8));
        Assert.Empty(clear.Problems);
        Assert.Contains(clear.Lines, x => x.Contains("room to bend: 1.6 mm to post"));
        Assert.NotEmpty(Judge(Clip(), Lid(), post: Post(0)).Problems);      // touching counts
        // the lid's own rib, hanging beside the arm
        var rib = Lid();
        rib.Tris.AddRange(Box(-4.5, 0, 0, 2, 8, 19.9));
        Assert.Contains(Judge(Clip(), rib).Problems, p => p.Contains("mm to lid itself"));
    }

    [Fact]
    public void Root_leftSharp_isAWarningOnly()
    {
        var r = Judge(Clip(), Lid(round: 0));
        Assert.Empty(r.Problems);
        Assert.Contains(r.Lines, x => x.Contains("warning: the root is rounded 0 mm"));
    }

    [Fact]
    public void Report_neverPromisesAHoldingForce()
    {
        var all = string.Join("\n", Judge(Clip(), Lid()).Lines.Append(SnapGate.Estimate));
        Assert.Contains("force to open a clip is left out", all);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(all, @"\bN\b"));     // the push to close
    }

    /// pac.py answers for the exact solids: an arm pressing on its catch, and
    /// an answer about other solids than these, or about none.
    [Fact]
    public void Check_wantsTheFitReportOfThisVeryArm_andItAtRest()
    {
        var root = Path.Combine(Path.GetTempPath(), "part3dascode-snap-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var l = new Mech.Layout(Path.Combine(root, "mech"));
            Directory.CreateDirectory(Path.GetDirectoryName(l.AsmStl("lid"))!);
            void Built(Stl lid) { lid.Save(l.AsmStl("lid")); Case().Save(l.AsmStl("case")); }
            void Report(string key, double overlap, string name = "clip") => File.WriteAllText(l.FitReport,
                FormattableString.Invariant($$"""{"snaps": [{"name": "{{name}}", "key": "{{key}}", "overlap": {{overlap}}}]}"""));
            Model Of(params Snap[] snaps) => new() { Name = "t", Envelope = new(100, 100, 100), Filament = Filaments.Petg, Snaps = snaps, Bodies = [new("lid", "parts/x.py", "+Y"), new("case", "parts/x.py")] };
            var m = Of(Clip());
            Built(Lid());
            Assert.Contains("re-run fit.cs", Assert.Single(SnapGate.Check(m, l)));
            string Key() => System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(SnapGate.Request(m, l)!))![0]!["key"]!.GetValue<string>();
            var key = Key();
            Report(key, 0);
            List<string> lines = [];
            Assert.Empty(SnapGate.Check(m, l, lines));
            Assert.Contains("  at rest when closed: yes", lines);
            Report(key, 0.4);
            Assert.Contains("closed, the arm presses into case by 0.4 mm3", Assert.Single(SnapGate.Check(m, l)));
            Report(key, 0, "other");
            Assert.Equal(2, SnapGate.Check(m, l).Count);     // this one missing, that one no longer declared
            Report(key, 0);
            Built(Lid(thick: 1.4));
            Assert.NotEqual(key, Key());
            Assert.Contains("re-run fit.cs", Assert.Single(SnapGate.Check(m, l)));
            Assert.Null(SnapGate.Request(Of(), l));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    // -------------------------------------------------- model and directions

    [Fact]
    public void Validate_checksSnaps()
    {
        void Bad(Snap s, string what) => Assert.Contains(Model(s).Validate(), p => p.StartsWith($"snap '{s.Name}': ") && p.Contains(what));
        Assert.Empty(Model(Clip()).Validate());
        Bad(Clip() with { Name = "lid clip" }, "file names");
        Bad(Clip() with { Catch = "box" }, "no body 'box'");
        Bad(Clip() with { Catch = "lid" }, "the same body");
        Bad(Clip() with { Why = "" }, "no reason");
        Bad(Clip() with { Hook = 0 }, "hook");
        Bad(Clip() with { Lead = 90 }, "lead");
        Bad(Clip() with { MinGrip = 0 }, "MinGrip");
        Bad(Clip() with { Fit = "tight" }, "no fit 'tight'");
        Bad(Clip() with { Tip = (0, 4, 20) }, "same point");
        Bad(Clip(bends: "-Z"), "bend across");
        Bad(Clip() with { Tip = (15 * Math.Tan(20 * Math.PI / 180), 4, 5) }, "bend across");      // leans too far
        Bad(Clip(bends: "left"), "not one of");
        Bad(Clip() with { Filament = Filaments.Pla with { Yield = 2.9 } }, "Yield a share");
        var twice = new Model { Name = "t", Envelope = new(9, 9, 9), Bodies = [new("lid", "x.py", Kind: BodyKind.Reference), new("case", "x.py")], Snaps = [Clip(), Clip()] };
        Assert.Contains(twice.Validate(), p => p.Contains("snap 'clip' defined 2 times"));
        Assert.Contains(twice.Validate(), p => p.Contains("'lid' is not printed"));
        Assert.Contains(twice.Validate(), p => p.Contains("no filament"));
        Assert.True(Model(Clip()).HasFitChecks);
    }

    [Fact]
    public void Clip_countsLikeALoad_whenDirectionsAreCompared()
    {
        var m = Model(Clip());
        var (name, stretch, limit) = Assert.Single(SnapGate.Stretches(m, "lid", Lid()));
        Bears? Of(Way w) => Bears.Clip(name, limit(w.Up) / stretch);
        Look standing = new(new("+Z", Standing)), lying = new(new("+Y", Lying)) { Cm3 = 3 };
        // no solver is asked when there are only clips
        var (looks, advice) = Strengths.Advise(new(), [], [standing, lying], (_, _) => throw new InvalidOperationException(), _ => throw new InvalidOperationException(), Of);
        Assert.Equal(Fea.Verdict.Weak, looks[0].Bears!.Verdict);
        Assert.Equal((Answer.Trade, "+Y"), (advice.Answer, advice.Best.Way.Name));
        Assert.Contains("bears clip clip, which +Z does not", advice.Gains);
        // the other way round, the standing one is never named, support or not
        Assert.Equal(Answer.Keep, Strengths.Advise(new(), [], [lying, standing], (_, _) => throw new InvalidOperationException(), _ => throw new InvalidOperationException(), Of).Advice.Answer);
    }
}
