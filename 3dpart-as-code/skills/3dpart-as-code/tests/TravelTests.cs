using System.Text.Json;
using Checks;
using Mech;
using PartModel;
using Xunit;
using static Part3dAsCode.Tests.TestMeshes;

namespace Part3dAsCode.Tests;

/// pac.py's fit stage on motions, one Python run for all of them: solids
/// placed so that each verdict (proven, sampled, clash) is known. Needs
/// PAC_PYTHON, like the pipeline tests (FileBasedAppTests).
public class TravelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "part3dascode-travel-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    /// name -> build123d expression, assembly coordinates.
    static readonly (string Name, string Shape)[] Solids =
    [
        ("fin", "Box(0.5, 10, 10)"),
        ("tab", "Pos(-52.08, 0, 0) * Box(0.5, 10, 10)"),              // half way between two of 24 steps
        ("cube", "Box(1, 1, 1)"),
        ("block", "Pos(-50, 0, 0) * Box(60, 60, 60)"),
        ("lid", "Pos(20, 0, 0) * Box(40, 10, 1)"),
        ("near", "Rot(0, -44, 0) * Pos(39, 0, 0) * Box(1, 1, 1)"),   // in the lid's swing
        ("far", "Rot(0, -44, 0) * Pos(42, 0, 0) * Box(1, 1, 1)"),    // just past its end
        ("pin", "Cylinder(3, 20)"),
        ("bore", "Box(20, 20, 10) - Cylinder(3.02, 10)"),
        ("slider", "Pos(0, 0, 5) * Box(10, 10, 10)"),
        ("rail", "Pos(0, 0, -5) * Box(100, 10, 10)"),
    ];

    static Joint Turn(string name, string against, bool sampled = false) =>
        new(name, JointKind.Turn, ["lid"], (0, 1, 0), (0, 0, 0), -90, 0, [against], 0.2, AllowSampled: sampled);

    [Fact]
    public void Motions_areProvenSampledOrAClash()
    {
        if (Environment.GetEnvironmentVariable("PAC_PYTHON") is not { Length: > 0 } python)
            return;
        var pac = FindTool("pac.py");
        var m = new Model
        {
            Name = "motions",
            Envelope = new(200, 200, 200),
            Bodies = [.. Solids.Select(s => new Body(s.Name, "parts/x.py"))],
            Sweeps =
            [
                new("fin", (-100, 0, 0), ["tab"], 0.1),
                new("cube", (-100, 0, 0), ["block"], 0.1),
            ],
            Joints =
            [
                Turn("swing-near", "near"),
                Turn("swing-far", "far"),
                new("close-pin", JointKind.Slide, ["pin"], (0, 0, 2), (0, 0, 0), -4, 4, ["bore"], 0.015),
                new("on-rail", JointKind.Slide, ["slider"], (1, 0, 0), (0, 0, 0), -30, 30, ["rail"], 0, AllowSampled: true),
            ],
        };
        Assert.Empty(m.Validate());
        var l = new Layout(_dir);
        m.Write(l.Params);
        var script = Temp(_dir, "solids.py", "import sys\nfrom build123d import *\n"
            + string.Concat(Solids.Select(s => $"export_step({s.Shape}, sys.argv[1] + '/{s.Name}.step')\n")));
        var (rc, _, err) = Python.Run(python, [script, l.Build]);
        Assert.True(rc == 0, err);
        (rc, var stdout, err) = Python.Run(python, [pac, "fit", "--params", l.Params, "--out", l.Build]);
        Assert.True(rc == 0, err);

        using var doc = JsonDocument.Parse(File.ReadAllText(l.FitReport));
        JsonElement Sweep(string moving) => doc.RootElement.GetProperty("sweeps").EnumerateArray().Single(e => e.GetProperty("moving").GetString() == moving);
        JsonElement JointOf(string name) => doc.RootElement.GetProperty("joints").EnumerateArray().Single(e => e.GetProperty("joint").GetString() == name);
        static string Verdict(JsonElement e) => e.GetProperty("result").GetString()!;
        static double At(JsonElement e) => e.GetProperty("at").GetDouble();

        // the 24 even steps all clear the tab by more than the gap asked...
        Assert.All(Enumerable.Range(0, 25), i => Assert.True(Math.Abs(-100 + 100.0 * i / 24 + 52.08) - 0.5 > 1));
        // ...and the clash between two of them is found
        Assert.Equal("clash", Verdict(Sweep("fin")));
        Assert.InRange(At(Sweep("fin")), 0.473, 0.486);
        // a body buried in another reads a positive distance: still a clash
        Assert.Equal("clash", Verdict(Sweep("cube")));
        Assert.True(Sweep("cube").GetProperty("overlap").GetDouble() > 0.5);

        // clear at both ends, hit on the way; the same obstacle out of reach
        Assert.Equal("clash", Verdict(JointOf("swing-near")));
        Assert.InRange(At(JointOf("swing-near")), -48, -40);
        Assert.Equal("proven", Verdict(JointOf("swing-far")));

        // too close a guide to prove in the step limit, and plain contact
        foreach (var j in new[] { "close-pin", "on-rail" })
        {
            Assert.Equal("sampled", Verdict(JointOf(j)));
            Assert.InRange(JointOf(j).GetProperty("positions").GetInt32(), 26, 430);
        }
        Assert.Equal(0.02, JointOf("close-pin").GetProperty("gap").GetDouble(), 4);
        Assert.Equal(0, JointOf("on-rail").GetProperty("overlap").GetDouble());

        var bad = Gates.Fit(m, l);
        Assert.Equal(4, bad.Count);
        Assert.Contains(bad, p => p.StartsWith("sweep fin vs tab (at 0."));
        Assert.Contains(bad, p => p.StartsWith("sweep cube vs block (at 0.") && p.Contains("overlap"));
        Assert.Contains(bad, p => p.StartsWith("joint swing-near, lid vs near (at -4"));
        Assert.Contains(bad, p => p.StartsWith("joint close-pin, pin vs bore: only sampled"));
        Assert.Contains("joint swing-far, lid vs far: proven", stdout);
    }

    /// A Python tool in the plugin (templates/) or in a project (mech/tools/).
    internal static string FindTool(string name)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            foreach (var rel in new[] { Path.Combine("templates", name), name })
                if (File.Exists(Path.Combine(d.FullName, rel)))
                    return Path.Combine(d.FullName, rel);
        throw new FileNotFoundException($"no {name} above {AppContext.BaseDirectory}");
    }
}
