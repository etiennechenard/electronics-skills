using Fea;
using Mech;
using Xunit;
using static Part3dAsCode.Tests.TestMeshes;

namespace Part3dAsCode.Tests;

/// The verdicts on figures made up here, then the solver against textbook
/// answers. The second part needs PAC_FEA_PYTHON: an environment with
/// requirements-fea.txt.
public class StrengthTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "part3dascode-strength-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    const double E = 3000, Nu = 0.3, G = E / 2 / (1 + Nu);
    static readonly Material Plastic = new(E, Nu, 50);

    static Hold At(double x, double y, double z, string axes = "xyz") => new((x, y, z), axes);
    static Push Force(double x, double y, double z, double fx, double fy, double fz) => new((x, y, z), Newtons: (fx, fy, fz));
    static Push Press(double x, double y, double z, double mpa) => new((x, y, z), Pressure: mpa);

    static Case Of(string name, string solid, Hold[] hold, Push push) => new(name, solid + ".step", Plastic, hold, [push]);

    static Result Measured(double peak = 10, double rim = 10, double move = 0.1, double buckling = double.PositiveInfinity,
        bool peakSettled = true, bool rimSettled = true, bool moveSettled = true, bool bucklingSettled = true) =>
        new("x", new(peak, "(1, 2, 3)", peakSettled), new(rim, "(4, 5, 6)", rimSettled), new(move, "(7, 8, 9)", moveSettled),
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
        Is(Verdict.Holds, Measured(peak: 25, rim: 25, move: 0.5, buckling: 3));      // each limit exactly
        Is(Verdict.Weak, Measured(peak: 26), "stress factor 1.92 under 2 at (1, 2, 3)");
        Is(Verdict.Weak, Measured(rim: 26), "stress factor 1.92 under 2 at a hold's rim, (4, 5, 6)");
        Is(Verdict.Weak, Measured(move: 0.6), "moves 0.60 mm, over 0.5, at (7, 8, 9)");
        Is(Verdict.Weak, Measured(buckling: 2.5), "buckles at 2.50 times the load, under 3");
        Is(Verdict.Unsettled, Measured(peakSettled: false), "the stress at (1, 2, 3) has not settled");
        Is(Verdict.Unsettled, Measured(rimSettled: false), "hold's rim, (4, 5, 6), has not settled");
        Is(Verdict.Unsettled, Measured(moveSettled: false), "the movement at (7, 8, 9) has not settled");
        Is(Verdict.Unsettled, Measured(bucklingSettled: false), "the buckling factor has not settled");
        // a miss that settled is a miss, whatever the open figure would say
        Is(Verdict.Weak, Measured(buckling: 2.5, peakSettled: false), "buckles");
        Assert.Equal(5, Measured(peak: 5, rim: 10).Factor(Limits));
        Assert.Equal(10, Measured(peak: 5, rim: 10, rimSettled: false).Factor(Limits));
    }

    [Fact]
    public void ACase_isWrittenWithoutItsLimits_andNeedsOneKindOfPush()
    {
        var text = Limits.ToJson().ToJsonString();
        Assert.Contains("\"buckling_to\":30", text);
        Assert.DoesNotContain("strength", text);
        Assert.DoesNotContain("min_", text);
        foreach (var push in new Push[] { new((0, 0, 0)), new((0, 0, 0), Newtons: (1, 0, 0), Pressure: 1) })
            Assert.Throws<InvalidOperationException>(() => (Limits with { Push = [push] }).ToJson());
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
        Of("shaft", "shaft", [At(0, 1, 1)], new((60, 1, 1), Torque: (1000, 0, 0))) with { Read = [(30, 4.999, 0)] },
        Of("column", "column", [At(0, 5, 5)], Force(200, 5, 5, -100, 0, 0)),
        Of("pulled", "column", [At(0, 5, 5)], Force(200, 5, 5, 100, 0, 0)),
        Of("panel", "panel", [At(0, 25, 1, "x"), At(25, 0, 1, "y"), At(50, 25, 1, "z"), At(25, 50, 1, "z")], Press(50, 25, 1, 1)),
        Of("ell", "ell", [At(5, 5, 40)], Force(40, 5, 5, 0, 0, -10)),
    ];

    static readonly (Case Case, string Says)[] Refused =
    [
        (Of("loose", "bar", [At(0, 5, 5, "x")], Force(100, 5, 5, 0, 0, -10)), "free to slide or turn"),
        (Of("edge", "bar", [At(0, 0, 5)], Force(100, 5, 5, 0, 0, -10)), "on an edge between 2 faces"),
        (Of("astray", "bar", [At(0, 90, 5)], Force(100, 5, 5, 0, 0, -10)), "no face near it"),
        (Of("self", "bar", [At(0, 5, 5)], Force(0, 5, 5, 0, 0, -10)), "is on a held face"),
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
        Within3Percent(Math.Sqrt(3) * 1000 * 5 / j, results["shaft"].Read[0]);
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
        // no finite stress in a sharp inside corner, or at a rigid hold's rim
        Assert.Equal(Verdict.Unsettled, Judge("ell").Verdict);
        Assert.False(results["ell"].Peak.Settled);
        Assert.Matches(@"^\(10, [\d.]+, 10\)$", results["ell"].Peak.At);
        Assert.False(results["bar"].Rim.Settled);
        Assert.True(results["bar"].Peak.Settled);
        Assert.Equal(Verdict.Unsettled, Judge("bar").Verdict);

        foreach (var (c, says) in Refused)
            Assert.Contains(says, Assert.Throws<InvalidOperationException>(() => Solver.Run(python, solver, _dir, c.Name, [c])).Message);
    }
}
