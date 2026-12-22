using Checks;
using Mech;
using PartModel;
using Xunit;
using static Part3dAsCode.Tests.TestMeshes;

namespace Part3dAsCode.Tests;

public class GateTests : IDisposable
{
    // mech/ inside a scratch root of its own, so a test that writes the
    // project's pcb/ beside it (../pcb) stays inside the scratch root
    private readonly string _root = Path.Combine(Path.GetTempPath(), "part3dascode-gate-" + Guid.NewGuid().ToString("N")[..8]);
    private string _dir => Path.Combine(_root, "mech");
    private Layout L => new(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void Dims_passWithinTolerance_failOutside_andWhenNeverProbed()
    {
        var m = Model();
        Assert.Empty(Gates.Dims(m, new Dictionary<string, double> { ["box.bbox.x"] = 10.04 }));
        var bad = Gates.Dims(m, new Dictionary<string, double> { ["box.bbox.x"] = 10.2 });
        Assert.Contains("10.2 mm, expected 10 +/- 0.05 (+0.2)", Assert.Single(bad));
        Assert.Contains("never probed", Assert.Single(Gates.Dims(m, new Dictionary<string, double>())));
    }

    [Fact]
    public void Sources_onlyBindInReproduceMode()
    {
        Param[] ps =
        [
            new("guess", 3, Tol: 0.1, Critical: true),
            new("noref", 4, Source: Source.Measured, Tol: 0.1, Critical: true),
            new("ok", 5, Source: Source.Measured, Tol: 0.1, Critical: true, Ref: "D2"),
            new("formula", 6, Source: Source.Derived, Tol: 0.1, Critical: true),
            new("free", 7),
        ];
        Assert.Empty(Gates.Sources(Model(ps: ps)));
        var bad = string.Join("\n", Gates.Sources(Model(Mode.Reproduce, ps)));
        Assert.Contains("guess: critical but chosen", bad);
        Assert.Contains("noref: measured without a Ref", bad);
        Assert.Contains("formula: derived without a Ref", bad);
        Assert.DoesNotContain("ok:", bad);
        Assert.DoesNotContain("free", bad);
    }

    [Fact]
    public void Probes_mergeScripts_andRefuseADuplicate()
    {
        Temp(L.Build, "probe-a.json", """{"probes": {"box.bbox.x": 10}}""");
        Temp(L.Build, "probe-b.json", """{"probes": {"lid.t": 2}}""");
        Assert.Equal(2, Probes.Load(L).Count);
        Temp(L.Build, "probe-c.json", """{"probes": {"lid.t": 2.1}}""");
        Assert.Throws<InvalidDataException>(() => Probes.Load(L));
    }

    [Fact]
    public void Fit_judgesOverlapGapAndMissingResults()
    {
        var m = Model();
        Assert.Contains("fit.json missing", Assert.Single(Gates.Fit(m, L)));
        Temp(L.Build, "fit.json", """
            {"clearances": [{"a": "box", "b": "board", "gap": 0.25, "overlap": 0}],
             "sweeps": [{"moving": "box", "against": "board", "gap": 0.05, "overlap": 0, "at": 0.5, "result": "clash"}]}
            """);
        Assert.Contains("gap 0.05 mm, needs >= 0.1", Assert.Single(Gates.Fit(m, L)));
        Temp(L.Build, "fit.json", """
            {"clearances": [{"a": "box", "b": "board", "gap": 0, "overlap": 3.5}], "sweeps": []}
            """);
        var bad = Gates.Fit(m, L);
        Assert.Contains(bad, p => p.Contains("overlap 3.5 mm3"));
        Assert.Contains(bad, p => p.Contains("not in the fit report"));
    }

    [Fact]
    public void Meshes_checkEnvelopeAndVolumeAgainstTheSolid()
    {
        Directory.CreateDirectory(L.Build);
        SaveBox(Box(0, 0, 0, 120, 10, 10));
        var lines = new List<string>();
        var bad = Gates.Meshes(Model(), L, new Dictionary<string, double> { ["box.volume"] = 12000 }, lines);
        Assert.Contains("does not fit the 100 x 50 x 40 envelope", Assert.Single(bad));
        Assert.Contains("box: 12 triangles, 1 shell, 120 x 10 x 10 mm up +Z", lines[0]);
        Assert.StartsWith("box: thinnest wall 10 mm at (", lines[1]);
        Assert.EndsWith("), no limit", lines[1]);
        Assert.Equal("box: no overhang, no limit", lines[2]);
        Assert.Equal(3, lines.Count);
        bad = Gates.Meshes(Model(), L, new Dictionary<string, double> { ["box.volume"] = 15000 }, []);
        Assert.Contains(bad, p => p.Contains("tessellation lost material"));
    }

    [Fact]
    public void Stale_judgesInputsByContentAndOutputsByTheBuildsStart()
    {
        var m = Model();
        Temp(L.Tools, "part.cs", "// model");
        Temp(L.Tools, "check.cs", "#:sdk Microsoft.NET.Sdk\n");
        Temp(L.Tools, "raster.cs", "// renderer");
        Temp(L.Parts, "box.py", "# geometry");
        m.Write(L.Params);
        var out1 = Temp(L.Build, "box.step", "x");
        Assert.Contains("no record of a good build", Assert.Single(Gates.Stale(m, L, [out1])));
        var started = DateTime.UtcNow.AddMinutes(-1);
        new BuildRecord(started, BuildRecord.Hash(L, L.Inputs(m.AllInputs))).Save(L);
        Assert.Empty(Gates.Stale(m, L, [out1]));
        // a touch (a git checkout) is not a change; an edit is
        var box = Path.Combine(L.Parts, "box.py");
        File.SetLastWriteTimeUtc(box, DateTime.UtcNow.AddHours(1));
        Assert.Empty(Gates.Stale(m, L, [out1]));
        File.WriteAllText(box, "# geometry, edited");
        Assert.Equal("parts/box.py changed since the build", Assert.Single(Gates.Stale(m, L, [out1])));
        // a deleted input is stale too, though the glob no longer finds it
        File.Delete(box);
        Assert.Contains("parts/box.py is gone since the build", Gates.Stale(m, L, [out1]));
        File.WriteAllText(box, "# geometry");
        // an input added since the build
        Temp(L.Parts, "extra.py", "# new");
        Assert.Contains("parts/extra.py is new since the build", Gates.Stale(m, L, [out1]));
        File.Delete(Path.Combine(L.Parts, "extra.py"));
        // entry tools and reader-only libraries are not inputs
        File.WriteAllText(Path.Combine(L.Tools, "check.cs"), "#:sdk Microsoft.NET.Sdk\n// edited\n");
        File.WriteAllText(Path.Combine(L.Tools, "raster.cs"), "// renderer, edited");
        Assert.Empty(Gates.Stale(m, L, [out1]));
        // a recorded input still on disk but no longer one (a library turned entry tool, a dropped #:include)
        var good = BuildRecord.Hash(L, L.Inputs(m.AllInputs));
        new BuildRecord(started, new Dictionary<string, string>(good) { ["tools/check.cs"] = "x" }).Save(L);
        Assert.Equal("tools/check.cs is no longer an input", Assert.Single(Gates.Stale(m, L, [out1])));
        new BuildRecord(started, good).Save(L);
        // an output written before the build started (an old fit report or render) is stale
        File.SetLastWriteTimeUtc(out1, started.AddMinutes(-5));
        Assert.Contains("is older than the build", Assert.Single(Gates.Stale(m, L, [out1])));
        File.SetLastWriteTimeUtc(out1, DateTime.UtcNow);
        Assert.Contains("missing", Assert.Single(Gates.Stale(m, L, [out1, Path.Combine(L.Build, "nope.stl")])));
        Assert.Contains("params.json differs", Assert.Single(Gates.Stale(Model(ps: [new("w", 9, Tol: 0.1)]), L, [out1])));
        var withInput = new Model
        {
            Name = m.Name, Envelope = m.Envelope, Params = m.Params, Bodies = m.Bodies, Dims = m.Dims,
            Clearances = m.Clearances, Sweeps = m.Sweeps, Inputs = ["../pcb/board.kicad_pcb"],
        };
        withInput.Write(L.Params);
        Assert.Contains("input ..", Assert.Single(Gates.Stale(withInput, L, [out1])));
        // a listed input recorded at the build, then deleted: reported once
        var board = Path.GetFullPath(Path.Combine(L.Root, "../pcb/board.kicad_pcb"));
        Directory.CreateDirectory(Path.GetDirectoryName(board)!);
        File.WriteAllText(board, "(kicad_pcb)");
        new BuildRecord(started, BuildRecord.Hash(L, L.Inputs(withInput.AllInputs))).Save(L);
        Assert.Empty(Gates.Stale(withInput, L, [out1]));
        File.Delete(board);
        Assert.Contains("input ..", Assert.Single(Gates.Stale(withInput, L, [out1])));
    }

    [Fact]
    public void Inputs_followIncludesOutOfMech()
    {
        Temp(L.Tools, "part.cs", "#:include ../../pcb/tools/case.cs\n// model");
        Temp(L.Tools, "build.cs", "#:sdk Microsoft.NET.Sdk\n#:include part.cs\n#:include stl.cs\n#:include pipeline.cs\n#:include stages.cs\n#:include ../../pcb/tools/board.cs\n");
        Temp(L.Tools, "stages.cs", "// make.cs's stage list");
        Temp(L.Tools, "stl.cs", "// reader only");
        Temp(L.Tools, "pipeline.cs", "// make.cs's runner");
        Temp(L.Tools, "export.cs", "#:sdk Microsoft.NET.Sdk\n#:include zip.cs\n");
        Temp(L.Tools, "zip.cs", "// a helper only export.cs includes");
        var pcbTools = Path.Combine(_root, "pcb", "tools");
        Temp(pcbTools, "case.cs", "namespace Case;");
        Temp(pcbTools, "board.cs", "namespace Board;");
        var names = L.Inputs().Select(Path.GetFileName).ToList();
        Assert.Contains("part.cs", names);
        Assert.Contains("case.cs", names);    // included by part.cs
        Assert.Contains("board.cs", names);   // included by an entry tool
        Assert.DoesNotContain("build.cs", names);
        Assert.DoesNotContain("stl.cs", names);
        Assert.DoesNotContain("pipeline.cs", names);
        Assert.DoesNotContain("zip.cs", names);   // build.cs does not include it
        Assert.DoesNotContain("stages.cs", names);
    }

    [Fact]
    public void Layout_findsTheProbeFileOfAScript()
    {
        Assert.Equal(Path.Combine(_dir, "build", "probe-box.json"), L.Probe("parts/box.py"));
        Assert.Equal(Path.Combine(_dir, "build", "asm", "box.stl"), L.AsmStl("box"));
        Assert.Equal(_dir, Layout.Here(["--mech", _dir]).Root);
    }

    /// The box body's print and assembly meshes.
    void SaveBox(List<Mesh.Tri> tris)
    {
        Directory.CreateDirectory(Path.Combine(L.Build, "asm"));
        MeshOf(tris).Save(L.Stl("box"));
        MeshOf(tris).Save(L.AsmStl("box"));
    }

    Model Limited(double? wall = null, double? overhang = null, params ThinOk[] thin) => new()
    {
        Name = "t", Envelope = new(100, 50, 60), Bodies = [new("box", "parts/box.py", MinWall: wall, MaxOverhang: overhang)],
        ThinSpots = thin, Estimate = new(1.0, 0.2, 1.25),
    };

    List<string> Judge(Model m, List<string>? lines = null) => Gates.Meshes(m, L, new Dictionary<string, double>(), lines ?? []);

    [Fact]
    public void Walls_failUnderTheLimit_unlessTheSpotIsDeclared()
    {
        // a 20 mm cube with a 1 mm rib, 5 mm high, along one top edge
        SaveBox(Prism(20, (1, 20), (1, 25), (0, 25), (0, 0), (20, 0), (20, 20)));
        Assert.Empty(Judge(Limited()));
        Assert.Empty(Judge(Limited(wall: 1.0)));   // drawn at the limit
        Assert.StartsWith("box: wall 1 mm at (0.5, ", Assert.Single(Judge(Limited(wall: 1.2))));
        var rib = new ThinOk("box", (0, 0, 20), (1, 20, 25), "a sealing rib");
        Assert.Empty(Judge(Limited(1.2, null, rib)));
        // a box elsewhere excuses nothing
        Assert.Single(Judge(Limited(1.2, null, rib with { Lo = (0, 0, 0), Hi = (20, 20, 19) })));
    }

    [Fact]
    public void Walls_atTheLimit_passWithBothFacesFaceted()
    {
        // drawn 1.2 and curved on both sides, a wall reads up to the
        // tessellation tolerance (0.01) thinner on each
        SaveBox(Box(0, 0, 0, 20, 20, 1.18));
        Assert.Empty(Judge(Limited(wall: 1.2)));
        SaveBox(Box(0, 0, 0, 20, 20, 1.17));
        Assert.StartsWith("box: wall 1.17 mm at (", Assert.Single(Judge(Limited(wall: 1.2))));
    }

    [Theory]
    [InlineData("+Z", 120)]   // the shelf's underside
    [InlineData("-X", 400)]   // on the shelf's end, the post's side hangs over the bed
    [InlineData("+X", 0)]
    [InlineData("+Y", 0)]
    [InlineData("-Y", 0)]
    [InlineData("-Z", 0)]
    public void Overhang_isMeasuredInTheBodysPrintDirection(string up, double area)
    {
        SaveBox(Prism(20, (10, 20), (16, 20), (16, 23), (0, 23), (0, 0), (10, 0)));
        var m = new Model
        {
            Name = "t", Envelope = new(100, 50, 60), Bodies = [new("box", "parts/box.py", up, MaxOverhang: 1)],
        };
        var bad = Judge(m);
        if (area == 0)
            Assert.Empty(bad);
        else
            Assert.StartsWith($"box: overhang {area} mm2 at (", Assert.Single(bad));
    }

    [Fact]
    public void Walls_allInDeclaredSpots_saySo()
    {
        SaveBox(Box(0, 0, 0, 20, 20, 1));
        var lines = new List<string>();
        Assert.Empty(Judge(Limited(1.2, null, new ThinOk("box", (0, 0, 0), (20, 20, 1), "a shim")), lines));
        Assert.Equal("box: walls all in declared thin spots, limit 1.2", lines[1]);
    }

    [Fact]
    public void Walls_thatCouldNotBeMeasured_neverPass()
    {
        SaveBox(Box(0, 0, 0, 20, 20, 20));
        File.Delete(L.AsmStl("box"));
        Assert.Contains("not checked, no assembly STL", Assert.Single(Judge(Limited(wall: 1.2))));
        Assert.Empty(Judge(Limited()));
        var open = Box(0, 0, 0, 20, 20, 20);
        open.RemoveRange(2, 2);
        MeshOf(open).Save(L.AsmStl("box"));
        Assert.Contains("wall check incomplete, 4", Assert.Single(Judge(Limited(wall: 1.2))));
    }

    [Fact]
    public void Overhang_failsOverTheBodysLimit_andTheWeightIsReported()
    {
        SaveBox(Prism(20, (10, 20), (16, 20), (16, 23), (0, 23), (0, 0), (10, 0)));   // 120 mm2 of shelf
        Assert.Empty(Judge(Limited(overhang: 120)));
        Assert.StartsWith("box: overhang 120 mm2 at (", Assert.Single(Judge(Limited(overhang: 119))));
        SaveBox(Box(0, 0, 0, 20, 20, 20));
        var lines = new List<string>();
        Assert.Empty(Judge(Limited(), lines));
        Assert.Contains("about 4.4 g (estimate)", lines[0]);
    }

    static Model Fitted(double gap, FitUse use, bool bothPrinted, string? named = "f") => new()
    {
        Name = "t", Envelope = new(100, 100, 100), Fits = [new("f", gap, Use: use)],
        Bodies = [new("a", "s.py"), new("b", "s.py", Kind: bothPrinted ? BodyKind.Part : BodyKind.Reference)],
        Clearances = [new("a", "b", 0, Fit: named)],
    };

    [Theory]
    // drawn gap, use, both printed -> problem, warning, the report
    [InlineData(0.20, FitUse.Slide, true, false, false, "both printed: tight 0.00, usual 0.10, loose 0.30: OK")]
    [InlineData(0.10, FitUse.Slide, true, true, false, "both printed: tight -0.10, usual 0.00, loose 0.20: PROBLEM")]
    [InlineData(0.10, FitUse.Slide, false, false, false, "one printed: tight 0.00, usual 0.05, loose 0.15: OK")]
    [InlineData(0.15, FitUse.Slide, true, false, true, "tight -0.05, usual 0.05, loose 0.25: WARNING")]
    [InlineData(0.10, FitUse.Snug, true, false, true, "tight -0.10, usual 0.00, loose 0.20: WARNING")]
    [InlineData(0.15, FitUse.Snug, false, false, false, "tight 0.05, usual 0.10, loose 0.20: OK")]
    [InlineData(0.05, FitUse.Snug, true, true, false, "tight -0.15, usual -0.05, loose 0.15: PROBLEM")]
    [InlineData(0.30, FitUse.Snug, true, false, true, "tight 0.10, usual 0.20, loose 0.40: WARNING")]
    [InlineData(0.30, FitUse.Together, true, true, false, "drawn 0.30, printed together: PROBLEM")]
    [InlineData(0.40, FitUse.Together, true, false, false, "drawn 0.40, printed together: OK")]
    [InlineData(0.01, FitUse.Other, true, false, false, "tight -0.19, usual -0.09, loose 0.11: not judged")]
    public void PrintedFits_judgeTheDrawnGapOnThreePrinters(double gap, FitUse use, bool both, bool fails, bool warns, string report)
    {
        var lines = new List<string>();
        Assert.Equal(fails ? 1 : 0, Gates.PrintedFits(Fitted(gap, use, both), lines).Count);
        Assert.StartsWith("fit f, a in b: drawn", lines[0]);
        Assert.EndsWith(report, lines[0]);
        Assert.Equal(warns, lines.Any(l => l.StartsWith("  warning:")));
    }

    [Fact]
    public void PrintedFits_joinTheFitGate_onlyWhenNamed_andUseTheProjectsPrinter()
    {
        Temp(L.Build, "fit.json", """{"clearances": [{"a": "a", "b": "b", "gap": 0.1, "overlap": 0}], "sweeps": [], "joints": []}""");
        Assert.Contains("must slide", Assert.Single(Gates.Fit(Fitted(0.10, FitUse.Slide, true), L)));
        Assert.Empty(Gates.Fit(Fitted(0.10, FitUse.Slide, true, named: null), L));
        var m = Fitted(0.10, FitUse.Slide, true);
        var better = new Model
        {
            Name = m.Name, Envelope = m.Envelope, Fits = m.Fits, Bodies = m.Bodies, Clearances = m.Clearances,
            Printer = new(0.02, 0.01, 0),
        };
        Assert.Empty(Gates.Fit(better, L));
    }

    [Fact]
    public void Motions_needAVerdict_andSampledOnlyPassesWhenAccepted()
    {
        Model With(bool sweep, bool joint) => new()
        {
            Name = "t", Envelope = new(100, 100, 100), Bodies = [new("a", "s.py"), new("b", "s.py")],
            Sweeps = [new("a", (0, 0, 10), ["b"], 0.1, AllowSampled: sweep)],
            Joints = [new("hinge", JointKind.Turn, ["a"], (0, 0, 1), (0, 0, 0), 0, 90, ["b"], 0.1, AllowSampled: joint)],
        };
        void Results(string sweep, string joint, double gap = 0.2) => Temp(L.Build, "fit.json", FormattableString.Invariant($$"""
            {"clearances": [],
             "sweeps": [{"moving": "a", "against": "b", "gap": 0.2, "overlap": 0, "at": 0.5{{sweep}}}],
             "joints": [{"joint": "hinge", "moving": "a", "against": "b", "gap": {{gap}}, "overlap": 0, "at": 45{{joint}}}]}
            """));
        const string proven = ", \"result\": \"proven\"", sampled = ", \"result\": \"sampled\"";
        Results(proven, proven);
        Assert.Empty(Gates.Fit(With(false, false), L));
        Results(sampled, sampled);
        Assert.Empty(Gates.Fit(With(true, true), L));
        Assert.Contains("joint hinge, a vs b: only sampled", Assert.Single(Gates.Fit(With(true, false), L)));
        Assert.Contains("sweep a vs b: only sampled", Assert.Single(Gates.Fit(With(false, true), L)));
        Results("", proven);
        Assert.Contains("no verdict", Assert.Single(Gates.Fit(With(true, true), L)));
        Results(proven, ", \"result\": \"clash\"", gap: 0.05);
        Assert.Equal("joint hinge, a vs b (at 45 deg): gap 0.05 mm, needs >= 0.1", Assert.Single(Gates.Fit(With(true, true), L)));
        Temp(L.Build, "fit.json", """{"clearances": [], "sweeps": []}""");   // a report from before joints
        Assert.Contains(Gates.Fit(With(true, true), L), p => p.Contains("joint hinge, a vs b: not in the fit report"));
    }
}
