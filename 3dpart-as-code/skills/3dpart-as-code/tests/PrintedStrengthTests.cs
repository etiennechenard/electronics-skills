using System.Globalization;
using Fea;
using Mech;
using Xunit;
using Xunit.Abstractions;
using static Part3dAsCode.Tests.TestMeshes;

namespace Part3dAsCode.Tests;

/// The printed-part model against published break tests. Needs PAC_FEA_PYTHON.
public class PrintedStrengthTests(ITestOutputHelper log) : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "part3dascode-printed-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    static string N(double v) => v.ToString("0.#########", CultureInfo.InvariantCulture);

    /// Half of a bar notched in the plane x = 0, 4 mm thick: `length` long and
    /// `top` high, the notch cut down to `root` with radius r, its flank
    /// rising at `slope` degrees.
    static string Notch(double length, double top, double r, double slope, double root)
    {
        var (s, c) = Math.SinCos(slope * Math.PI / 180);
        var (ms, mc) = Math.SinCos(slope * Math.PI / 360);
        var (tx, tz) = (r * s, root + r - r * c);
        var outer = tx + (slope >= 90 ? 0 : (top - tz) * c / s);
        return $"notched({N(length)}, {N(top)}, {N(outer)}, ({N(tx)}, {N(tz)}), ({N(r * ms)}, {N(root + r - r * mc)}), {N(root)})";
    }

    /// Solid PLA, 42.9 MPa, 4 mm thick (Ahmed & Susmel 2017, tables 2 to 5):
    /// each notch's nominal shape and the loads it broke at, N. Printed at 0,
    /// 30 and 45 degrees to the pull; every one of them is here.
    static readonly (string Name, bool Bent, double R, double Slope, double[] Broke)[] Notched =
    [
        ("pulled, U r0.5", false, 0.5, 90, [3234, 3212, 3218, 2861, 2815, 2824, 2777, 2861, 2713]),
        ("pulled, U r1", false, 1, 90, [3355, 3311, 3327, 3274, 3262, 3260, 3206, 3182, 3174]),
        ("pulled, U r3", false, 3, 90, [3330, 3307, 3294, 2986, 2706, 3099, 3179, 3230, 3163]),
        ("pulled, V135 r0.5", false, 0.5, 22.5, [3302, 3329, 3325, 3057, 3108, 3068, 2858, 3015, 2960]),
        ("pulled, V135 r3", false, 3, 22.5, [3195, 3297, 3216, 3142, 3195, 3069, 2826, 2872, 2997]),
        ("bent, V30 r0.05", true, 0.05, 75, [1009, 1049, 1063, 810, 847, 879, 884, 862]),
        ("bent, U r1", true, 1, 90, [1096, 1050, 1054, 813, 865, 803, 895, 926, 850]),
        ("bent, V135 r1", true, 1, 22.5, [919, 939, 924, 696, 690, 693, 649, 636, 641]),
        ("bent, V135 r3", true, 3, 22.5, [887, 902, 907, 773, 692, 701, 753, 744, 734]),
    ];

    /// Bars of matte PLA, 80 x 10 x 4, on a 64 mm span, two walls (jmmp10010021, table 3):
    /// bending strength in MPa at 10, 30, 50, 70 and 90% infill.
    static readonly (string Way, (double, double, double) Up, double[] Cubic, double[] Triangle)[] Bars =
    [
        ("on edge", (0, 1, 0), [22.60, 25.06, 28.12, 28.10, 30.71], [19.33, 21.96, 25.36, 25.92, 27.21]),
        ("flat", (0, 0, 1), [17.02, 20.41, 23.41, 26.59, 30.73], [14.43, 17.23, 18.87, 20.61, 21.98]),
        ("upright", (1, 0, 0), [10.01, 10.83, 11.12, 13.20, 12.87], [12.41, 12.17, 14.34, 16.66, 15.52]),
    ];
    static readonly double[] Infills = [0.1, 0.3, 0.5, 0.7, 0.9];

    /// Fed with tensile strengths the model must not promise more than the
    /// bars bore, nor so little that it is of no use. A few of them each time,
    /// all with PAC_FEA_ALL=1 (about 8 minutes).
    [Fact]
    public void PublishedBreakTests_bearAtLeastWhatTheModelPromises()
    {
        if (Environment.GetEnvironmentVariable("PAC_FEA_PYTHON") is not { Length: > 0 } python)
            return;
        var all = Environment.GetEnvironmentVariable("PAC_FEA_ALL") == "1";
        var solver = TravelTests.FindTool("pac_fea.py");

        var pla = new Material(3479, 0.35, 42.9, ReadAt: 1.2);
        var matte = new Material(1880, 0.35, 23.2, 12.2, 1.2);          // PolyTerra, the maker's tensile strengths
        // MinFactor only puts the limit near the stress, so that it has to settle
        List<(Case Case, string Solid, double PerNewton, double[] Broke)> runs = [];
        foreach (var n in Notched.Where(n => all || n.Name is "pulled, U r0.5" or "pulled, V135 r0.5" or "bent, U r1"))
            // a quarter of each pulled bar with half the pull on its end; half of each bent one, on its nose, with half the load at the support
            runs.Add((new(n.Name, $"{n.Name}.step", pla,
                n.Bent ? [new((0, 2, 5), "x"), new((1, 2, -0.3))] : [new((0, 2, 5), "x"), new((20, 0, 5), "y"), new((20, 2, 0), "z")],
                [n.Bent ? new((25, 2, 5), Newtons: (0, 0, -50)) : new((40, 2, 5), Newtons: (50, 0, 0))], MinFactor: n.Bent ? 6 : 20),
                n.Bent ? Notch(25, 25, n.R, n.Slope, 15) + "+Box((0,0,-.3),(2,4,1))" : Notch(40, 12.5, n.R, n.Slope, 7.5), 100, n.Broke));
        foreach (var b in Bars)
            foreach (var (p, i) in Infills.Select((p, i) => (p, i)).Where(x => all || x.p == (b.Way == "flat" ? 0.1 : 0.5)))
                // whole bars, a cut would get a wall; 10 N in the middle is 6 MPa by the paper's 3FL/2bh2
                runs.Add((new($"{b.Way} {p:0%}", "bar.step", matte, [new((0, 5, 4.3))],
                    [new((-32, 5, -0.3), Newtons: (0, 0, 5)), new((32, 5, -0.3), Newtons: (0, 0, 5))], new(b.Up, 0.9, 0.4, p), MinFactor: 3),
                    "Box((-35,0,0),(35,10,4))+Box((-.5,0,3),(.5,10,4.3))+Box((-32.5,0,-.3),(-31.5,10,1))+Box((31.5,0,-.3),(32.5,10,1))",
                    6, [b.Cubic[i], b.Triangle[i]]));

        var script = Temp(_dir, "solids.py", "import sys\nfrom netgen.occ import *\n"
            + "def notched(length, top, outer, tangent, middle, root):\n    p = lambda q: (q[0], 0, q[1])\n"
            + "    line = [p(q) for q in [(0, root), (0, 0), (length, 0), (length, top), (outer, top), tangent]]\n"
            + "    edges = [Segment(a, b) for a, b in zip(line, line[1:])] + [ArcOfCircle(p(tangent), p(middle), p((0, root)))]\n"
            + "    return Prism(Face(Wire(edges)), Vec(0, 4, 0))\n"
            + string.Concat(runs.DistinctBy(r => r.Case.Step).Select(r => $"({r.Solid}).WriteStep(sys.argv[1] + '/{r.Case.Step}')\n")));
        Python.Check(Python.Run(python, [script, _dir]), "the test solids");

        var results = Solver.Run(python, solver, _dir, "published", [.. runs.Select(r => r.Case)]);
        List<string> wrong = [];
        foreach (var (run, r) in runs.Zip(results))
        {
            var promised = run.PerNewton * r.Factor(run.Case);
            var share = promised / run.Broke.Average();
            var line = $"{r.Name,-18} promised {promised,6:0.0}, broke at {run.Broke.Min():0.0}..{run.Broke.Max():0.0}: {share:0.00} of the mean, "
                + $"{promised / run.Broke.Min():0.00} of the weakest ({r.Seconds:0} s, at {r.Peak.At}{(r.Peak.Settled ? "" : ", NOT SETTLED")})";
            log.WriteLine(line);
            if (!r.Peak.Settled || share is < 0.6 or > 0.9 || promised > 1.05 * run.Broke.Min())
                wrong.Add(line);
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }
}
