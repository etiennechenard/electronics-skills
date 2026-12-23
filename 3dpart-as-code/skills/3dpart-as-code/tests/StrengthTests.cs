using Fea;
using Mech;
using PartModel;
using Xunit;
using static Part3dAsCode.Tests.TestMeshes;

namespace Part3dAsCode.Tests;

/// The verdicts on figures made up here, then the solver against textbook
/// answers. Those need PAC_FEA_PYTHON, an environment with
/// requirements-fea.txt; the stand-in solvers run on PAC_PYTHON too.
public class StrengthTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "part3dascode-strength-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    static string? AnyPython => new[] { "PAC_FEA_PYTHON", "PAC_PYTHON" }.Select(Environment.GetEnvironmentVariable).FirstOrDefault(p => !string.IsNullOrEmpty(p));

    const double E = 3000, Nu = 0.3, G = E / 2 / (1 + Nu);
    static readonly Material Plastic = new(E, Nu, 50);

    static Hold At(double x, double y, double z, string axes = "xyz") => new((x, y, z), axes);
    static Push Force(double x, double y, double z, double fx, double fy, double fz) => new((x, y, z), Newtons: (fx, fy, fz));
    static Push Press(double x, double y, double z, double mpa) => new((x, y, z), Pressure: mpa);

    static Case Of(string name, string solid, Hold[] hold, Push push) => new(name, solid + ".step", Plastic, hold, [push]);

    static Result Measured(double peak = 10, double move = 0.1, double buckling = double.PositiveInfinity,
        bool peakSettled = true, bool moveSettled = true, bool bucklingSettled = true) =>
        new("x", new(peak, "(1, 2, 3)", peakSettled), new(move, "(7, 8, 9)", moveSettled),
            new(buckling, "", bucklingSettled), [], 0);

    static readonly Case Limits = Of("x", "x", [], Force(0, 0, 0, 1, 0, 0)) with { MaxMove = 0.5 };

    [Fact]
    public void AVerdict_holdsOnlyWhenEveryFigureSettledWithinItsLimit()
    {
        void Is(Verdict verdict, Result r, params string[] why)
        {
            var (v, reasons) = r.Judge(Limits);
            Assert.Equal(verdict, v);
            Assert.Equal(why.Length, reasons.Count);
            Assert.All(why.Zip(reasons), p => Assert.Contains(p.First, p.Second));
        }
        Is(Verdict.Holds, Measured());
        Is(Verdict.Holds, Measured(peak: 25, move: 0.5));      // the limits exactly
        Is(Verdict.Holds, Measured(buckling: 3));
        Is(Verdict.Weak, Measured(peak: 26), "stress factor 1.92 under 2 at (1, 2, 3)");
        Is(Verdict.Weak, Measured(move: 0.6), "moves 0.60 mm, over 0.5, at (7, 8, 9)");
        Is(Verdict.Weak, Measured(buckling: 2.5), "buckles at 2.50 times the load, under 3");
        Is(Verdict.Unsettled, Measured(peakSettled: false), "the stress at (1, 2, 3) has not settled");
        Is(Verdict.Unsettled, Measured(moveSettled: false), "the movement at (7, 8, 9) has not settled");
        Is(Verdict.Unsettled, Measured(bucklingSettled: false), "the buckling factor has not settled");
        // finer meshes only move more
        Is(Verdict.Weak, Measured(move: 0.6, moveSettled: false), "moves 0.60 mm or more, over 0.5");
        // a miss that settled is a miss, whatever the open figure would say
        Is(Verdict.Weak, Measured(buckling: 2.5, peakSettled: false), "buckles");
        // a stubby part gives way by stress and bowing at once: x2.5 and x4 make x2.11, x2.2 and x4 only x1.9
        Assert.Equal(2.109, Measured(peak: 20, buckling: 4).Together(Limits), 3);
        Is(Verdict.Holds, Measured(peak: 20, buckling: 4));
        Is(Verdict.Weak, Measured(peak: 50 / 2.2, buckling: 4), "stress and bowing together: gives way at 1.90 times");
    }

    [Fact]
    public void ACase_isWritten_andNeedsOneKindOfPush()
    {
        var text = Limits.ToJson().ToJsonString();
        Assert.Contains("\"buckling_to\":30", text);
        Assert.DoesNotContain("strength", text);
        Assert.DoesNotContain("min_", text);
        foreach (var push in new Push[] { new((0, 0, 0)), new((0, 0, 0), Newtons: (1, 0, 0), Pressure: 1) })
            Assert.Throws<InvalidOperationException>(() => (Limits with { Push = [push] }).ToJson());
    }

    [Fact]
    public void APrintedCase_carriesTheFilament_andWhatItsInfillIsWorth()
    {
        var now = Material.Of(Filaments.Pla);
        var weeks = Material.Of(Filaments.Pla, lasting: true);
        Assert.Equal((3000, 40, 20, 1.2), (now.E, now.Strength, now.Layers!.Value, now.ReadAt));
        Assert.Equal((1500, 8, 4, 1.2), (weeks.E, Math.Round(weeks.Strength, 6), Math.Round(weeks.Layers!.Value, 6), weeks.ReadAt));

        var text = (Limits with { Material = now, MaxMove = 1, Print = new((0, 0, 1), 1.2, 0.8, 0.15) }).ToJson().ToJsonString();
        Assert.Contains("\"weak\":2", text);
        Assert.Contains("\"limits\":{\"peak\":[10,40],\"buckling\":[1.5,10],\"move\":[0.5,2]}", text);
        Assert.Contains("\"print\":{\"up\":[0,0,1],\"wall\":1.2,\"skin\":0.8,\"core\":0.0135,\"strut\":0.27", text);
        // bowing further off than the solver has to settle cannot turn a verdict by more than a mesh may
        Assert.InRange(Measured(peak: 25, buckling: 10).Together(Limits), 0.95 * 2, 2);
        // a direction, whatever its length
        Assert.Contains("\"up\":[0,0,1]", (Limits with { Print = new((0, 0, 2), 1, 1, 1) }).ToJson().ToJsonString());
        Assert.Throws<InvalidOperationException>(() => (Limits with { Print = new((0, 0, 0), 1, 1, 1) }).ToJson());
        // solid all through is not a lattice, and no infill at all is not nothing: the solver needs something there
        Assert.Equal((1, 1), (new Printed((0, 0, 1), 1, 1, 1).Core, new Printed((0, 0, 1), 1, 1, 1).Strut));
        Assert.Equal(0.001, new Printed((0, 0, 1), 1, 1, 0).Core);
    }

    /// Stands in for pac_fea.py: fails the way the case's STEP name says until
    /// --fine is high enough, then reports that as the seconds.
    const string Fake = """
        import json, os, signal, sys
        a = dict(zip(sys.argv[1::2], sys.argv[2::2]))
        fine, case = int(a["--fine"]), json.load(open(a["--cases"]))["cases"][0]
        how, enough = case["step"].split("-")
        if fine < int(enough):
            if how == "nomesh":
                os._exit(3)
            if how == "hang":
                print("Timeout (0:02:00)!", file=sys.stderr, flush=True)
                os._exit(1)
            if how == "crash":
                os._exit(-1073740940) if os.name == "nt" else os.kill(os.getpid(), signal.SIGABRT)
            raise ValueError("a mistake at " + str(fine))
        figure = {"peak": 1, "move": 1, "buckling": None, "settled": {"peak": True, "move": True, "buckling": True}}
        json.dump({"cases": [{"name": case["name"], "seconds": fine, **figure}]}, open(a["--out"], "w"))
        """;

    [Fact]
    public void AMesherThatFails_isTriedFiner_butAnErrorIsNot()
    {
        if (AnyPython is not { } python)
            return;
        var fake = Temp(_dir, "fake.py", Fake);
        List<Result> Solve(params string[] steps) => Solver.Run(python, fake, _dir, "fake", [.. steps.Select(s => Limits with { Name = s, Step = s })]);

        var results = Solve("nomesh-2", "hang-4", "crash-2", "fine-1");
        Assert.Equal(["nomesh-2", "hang-4", "crash-2", "fine-1"], results.Select(r => r.Name));
        Assert.Equal([2.0, 4, 2, 1], results.Select(r => r.Seconds));
        Assert.Contains("cannot be meshed", Assert.Throws<InvalidOperationException>(() => Solve("nomesh-9")).Message);
        Assert.Contains("ValueError: a mistake at 1", Assert.Throws<InvalidOperationException>(() => Solve("error-9")).Message);
    }

    /// A solver whose answer is in the case's name.
    const string Answers = """
        import json, sys
        case = json.load(open(sys.argv[2]))["cases"][0]
        name = case["name"]
        if name == "broken":
            sys.exit("pac_fea: no face near it")
        if name == "garbled":
            open(sys.argv[4], "w").write("{")
            sys.exit()
        face = {"area": 12.5, "lo": [0, 0, 0], "hi": [1, 2, 3.25]}
        json.dump({"cases": [{"name": name, "peak": 99 if name == "weak" else 1, "peak_at": [1, 2, 3], "move": 0.1, "move_at": [4, 5, 6],
            "buckling": None, "seconds": 1, "held": [face], "pushed": [face],
            "settled": {"peak": name != "open", "move": True, "buckling": True}}]}, open(sys.argv[4], "w"))
        """;

    [Fact]
    public void TheGate_solvesWhatItDoesNotKnow_andTrustsOnlyAReportOfThisBuild()
    {
        if (AnyPython is not { } python)
            return;
        var l = new Layout(_dir);
        void Built(string solid)
        {
            if (Directory.Exists(l.Build))
                Directory.Delete(l.Build, recursive: true);
            Directory.CreateDirectory(l.Build);
            File.WriteAllText(l.Step("a"), $"ISO-10303-21;\nDATA;\n#1={solid};\nENDSEC;\n");
        }
        Directory.CreateDirectory(l.Tools);
        File.WriteAllText(l.PacFea, Answers);
        Built("BOX(1)");
        LoadCase Load(string name) => new(name, "a", [At(0, 0, 0)], [Press(1, 0, 0, 1)], "why");
        Model Printed(string up, double infill, params LoadCase[] loads) => new()
        {
            Name = "t", Envelope = new(100, 100, 100), Estimate = new(1, infill, 1.2), Filament = Filaments.Pla,
            Bodies = [new("a", "s.py", up)], Loads = loads,
        };
        Model With(params LoadCase[] loads) => Printed("+Z", 0.2, loads);
        List<string> Solve(Model m) => Strength.Solve(m, l, () => python, _ => { });
        List<string> Known(Model m) => Strength.Solve(m, l, () => throw new InvalidOperationException("solved again"), _ => { });

        var good = With(Load("good"));
        Assert.Contains("good: not solved for this build", Assert.Single(Strength.Check(good, l)));
        Assert.Empty(Solve(good));
        List<string> lines = [];
        Assert.Empty(Strength.Check(good, l, lines));
        Assert.Equal("load good on a, PLA: holds", lines[0]);
        Assert.Contains("  held: 12.5 mm2, (0, 0, 0) to (1, 2, 3.25)", lines);
        // a build empties build/; the same solid is not solved again
        Built("BOX(1)");
        Assert.Single(Strength.Check(good, l));
        Assert.Empty(Known(good));
        Assert.Empty(Strength.Check(good, l));
        // another load, layer direction, infill, solver or solid is
        foreach (var other in new[]
        {
            With(Load("good") with { Push = [Press(1, 0, 0, 2)] }), With(Load("good") with { Lasting = true }),
            Printed("+X", 0.2, Load("good")), Printed("+Z", 0.3, Load("good")),
        })
        {
            Assert.Contains("not solved", Assert.Single(Strength.Check(other, l)));
            Assert.Throws<InvalidOperationException>(() => Known(other));
        }
        File.AppendAllText(l.PacFea, "\n# edited\n");
        Assert.Contains("not solved", Assert.Single(Strength.Check(good, l)));
        Assert.Empty(Solve(good));
        Built("BOX(2)");
        Assert.Throws<InvalidOperationException>(() => Known(good));

        // one that cannot be solved takes nothing from the others
        Assert.Single(Solve(With(Load("garbled"))));
        var all = With(Load("broken"), Load("weak"), Load("open"), Load("good"));
        Assert.Contains("no face near it", Assert.Single(Solve(all)));
        var bad = Strength.Check(all, l);
        Assert.Equal(3, bad.Count);
        Assert.Contains("broken: not solved", bad[0]);
        Assert.Contains("weak: stress factor", bad[1]);
        Assert.Contains("open: the stress at (1, 2, 3) has not settled", bad[2]);
        // an open figure can be let through, a miss cannot
        var let = With(Load("weak") with { AllowUnsettled = true }, Load("open") with { AllowUnsettled = true });
        lines.Clear();
        Assert.Contains("weak: stress factor", Assert.Single(Strength.Check(let, l, lines)));
        Assert.Contains("load open on a, PLA: holds, not settled (allowed)", lines);
        Assert.Contains(lines, x => x.StartsWith("  warning: the stress"));
        Assert.Contains(lines, x => x.StartsWith("  bears 40.00 x the load, needs 2, not settled; most stress"));
    }

    [Fact]
    public void AFigureSettles_whenMeshesAgree_orAllStayBesideItsLimits()
    {
        if (Environment.GetEnvironmentVariable("PAC_FEA_PYTHON") is not { Length: > 0 } python)
            return;
        var script = Temp(_dir, "close.py", "import sys\nsys.path.insert(0, sys.argv[1])\nfrom pac_fea import beside, close\nn = float('inf')\n"
            + "print(close(2.0, n, .05), close(n, 2.0, .05), close(n, n, .05), close(2.0, 2.05, .05), close(2.0, 2.3, .05))\n"
            + "print(beside([1, 2], (3, 6)), beside([7, n], (3, 6)), beside([2, 7], (3, 6)), beside([3, 6], (3, 6)))\n");
        var said = Python.Check(Python.Run(python, [script, Path.GetDirectoryName(TravelTests.FindTool("pac_fea.py"))!]), "close");
        Assert.Equal(["False False True True False", "True True False False"], said.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
    }

    /// name -> netgen.occ expression.
    static readonly (string Name, string Shape)[] Solids =
    [
        ("bar", "Box((0,0,0),(100,10,10))"),
        ("hole", "Box((0,0,0),(150,50,2))-Cylinder((0,0,-1),Z,r=10,h=4)"),                          // a quarter of a 300 x 100 plate
        ("ring", "(Cylinder((0,0,0),Z,r=20,h=5)-Cylinder((0,0,-1),Z,r=10,h=7))*Box((0,0,-1),(30,30,7))"),
        ("shaft", "Cylinder((0,0,0),X,r=5,h=60)"),
        ("column", "Box((0,0,0),(200,10,10))"),
        ("panel", "Box((0,0,0),(50,50,2))"),                                                       // a quarter of a 100 x 100 panel
        ("ell", "Box((0,0,0),(40,10,10))+Box((0,0,0),(10,10,40))"),                                // sharp inside corner
    ];

    static readonly Case[] Cases =
    [
        Of("bar", "bar", [At(0, 5, 5)], Force(100, 5, 5, 0, 0, -10)) with { Read = [(50, 5, 9.999)] },
        Of("hole", "hole", [At(0, 30, 1, "x"), At(80, 0, 1, "y"), At(80, 30, 0, "z")], Press(150, 20, 1, -1)),
        Of("ring", "ring", [At(0, 15, 2, "x"), At(15, 0, 2, "y"), At(10.6, 10.6, 0, "z")], Press(7.0710678, 7.0710678, 2, 1)),
        Of("shaft", "shaft", [At(0, 1, 1)], new((60, 1, 1), Torque: (1000, 0, 0))) with { Read = [(30, 4, 0)] },
        Of("column", "column", [At(0, 5, 5)], Force(200, 5, 5, -100, 0, 0)),
        Of("pulled", "column", [At(0, 5, 5)], Force(200, 5, 5, 100, 0, 0)),
        Of("panel", "panel", [At(0, 25, 1, "x"), At(25, 0, 1, "y"), At(50, 25, 1, "z"), At(25, 50, 1, "z")], Press(50, 25, 1, 1)),
        Of("ell", "ell", [At(5, 5, 40)], Force(40, 5, 5, 0, 0, -10)),
    ];

    /// On its bottom face, z = 0, and free to slide on it but for two sides.
    static Hold[] Resting => [At(0, 5, 5, "x"), At(50, 0, 5, "y"), At(50, 5, 0, "z")];

    static readonly (Case Case, string Says)[] Refused =
    [
        (Of("loose", "bar", [At(0, 5, 5, "x")], Force(100, 5, 5, 0, 0, -10)), "free to slide or turn"),
        (Of("edge", "bar", [At(0, 0, 5)], Force(100, 5, 5, 0, 0, -10)), "on an edge between 2 faces"),
        (Of("astray", "bar", [At(0, 90, 5)], Force(100, 5, 5, 0, 0, -10)), "no face near it"),
        (Of("self", "bar", [At(0, 5, 5)], Force(0, 5, 5, 0, 0, -10)), "is on a held face"),
        (Of("pressed", "bar", Resting, Press(50, 5, 0, 1)), "is on a held face"),
        (Of("tipped", "bar", Resting, new((50, 5, 0), Torque: (100, 0, 0))), "is on a held face"),
        (Of("nowhere", "bar", [At(0, 5, 5)], Force(100, 5, 5, 0, 0, -10)) with { Read = [(50, 5, 5), (50, 50, 5)] }, "(50, 50, 5) is not in the part"),
    ];

    [Fact]
    public void TheSolver_matchesTheTextbooks_andSaysWhatItCannotSettle()
    {
        if (Environment.GetEnvironmentVariable("PAC_FEA_PYTHON") is not { Length: > 0 } python)
            return;
        var solver = TravelTests.FindTool("pac_fea.py");
        var script = Temp(_dir, "solids.py", "import sys\nfrom netgen.occ import *\n"
            + string.Concat(Solids.Select(s => $"({s.Shape}).WriteStep(sys.argv[1] + '/{s.Name}.step')\n")));
        Python.Check(Python.Run(python, [script, _dir]), "the test solids");

        var results = Solver.Run(python, solver, _dir, "textbook", Cases).ToDictionary(r => r.Name);
        (Verdict Verdict, string Why) Judge(string name)
        {
            var (v, why) = results[name].Judge(Cases.Single(c => c.Name == name));
            return (v, string.Join("; ", why));
        }
        static void Within3Percent(double theory, double got) => Assert.InRange(got / theory, 0.97, 1.03);

        // cantilever: bending plus shear deflection, and the stress half way
        const double I = 1e4 / 12;
        Within3Percent(10 * 1e6 / (3 * E * I) + 10 * 100 / (5.0 / 6 * G * 100), results["bar"].Move.Value);
        Within3Percent(3, results["bar"].Read[0]);
        // a hole a fifth of the plate's width, pulled (Heywood)
        Within3Percent((2 + Math.Pow(0.8, 3)) / 0.8, results["hole"].Peak.Value);
        // a thick ring under inner pressure (Lame)
        const double hoop = 500.0 / 300;
        Within3Percent(Math.Sqrt(hoop * hoop + hoop + 1), results["ring"].Peak.Value);
        Within3Percent(10 / E * (hoop + Nu), results["ring"].Move.Value);
        // a round shaft, twisted
        var j = Math.PI * Math.Pow(5, 4) / 2;
        Within3Percent(Math.Sqrt(3) * 1000 * 4 / j, results["shaft"].Read[0]);
        Within3Percent(1000 * 60 / (G * j) * 5, results["shaft"].Move.Value);
        // buckling: a column fixed at its foot (Euler), a panel held flat on its four sides (Bryan)
        Within3Percent(Math.PI * Math.PI * E * I / (4 * 200 * 200) / 100, results["column"].Buckling.Value);
        Within3Percent(4 * Math.PI * Math.PI * E / (12 * (1 - Nu * Nu)) * 0.02 * 0.02, results["panel"].Buckling.Value);

        Assert.Equal((Verdict.Holds, ""), Judge("hole"));
        // a column's stress is nowhere near its strength when it bows...
        Assert.True(Plastic.Strength / results["column"].Peak.Value > 30);
        Assert.Equal(Verdict.Weak, Judge("column").Verdict);
        Assert.Contains("buckles at 1.5", Judge("column").Why);
        // ...and the same load pulling cannot buckle it
        Assert.Equal(double.PositiveInfinity, results["pulled"].Buckling.Value);
        Assert.True(results["pulled"].Buckling.Settled);
        // no finite stress in a sharp inside corner or at a rigid hold's rim, until it is read a little way in
        Assert.Equal(Verdict.Unsettled, Judge("ell").Verdict);
        Assert.False(results["ell"].Peak.Settled);
        Assert.Matches(@"^\(10, [\d.]+, 10\)$", results["ell"].Peak.At);
        Assert.False(results["bar"].Peak.Settled);
        Assert.Equal(Verdict.Unsettled, Judge("bar").Verdict);

        foreach (var (c, says) in Refused)
            Assert.Contains(says, Assert.Throws<InvalidOperationException>(() => Solver.Run(python, solver, _dir, c.Name, [c])).Message);

        // not knowing when it bows is not the same as never
        var lost = Temp(_dir, "lost.py", $"import sys\nsys.path.insert(0, r'{Path.GetDirectoryName(solver)}')\nimport pac_fea\n"
            + "def lost(*a, **k):\n    raise pac_fea.ArpackNoConvergence('', [], [])\npac_fea.eigsh = lost\n"
            + "try:\n    pac_fea.main()\nexcept pac_fea.FeaError as e:\n    sys.exit(f'pac_fea: {e}')\n");
        Assert.Contains("did not converge", Assert.Throws<InvalidOperationException>(
            () => Solver.Run(python, lost, _dir, "lost", [Cases.Single(c => c.Name == "pulled")])).Message);
    }
}
