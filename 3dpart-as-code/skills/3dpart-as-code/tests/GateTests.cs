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
             "sweeps": [{"moving": "box", "against": "board", "gap": 0.05, "overlap": 0, "at": 0.5}]}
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
        MeshOf(Box(0, 0, 0, 120, 10, 10)).Save(L.Stl("box"));
        var lines = new List<string>();
        var bad = Gates.Meshes(Model(), L, new Dictionary<string, double> { ["box.volume"] = 12000 }, lines);
        Assert.Contains("does not fit the 100 x 50 x 40 envelope", Assert.Single(bad));
        Assert.Contains("box: 12 triangles, 1 shell, 120 x 10 x 10 mm up +Z", Assert.Single(lines));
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
}
