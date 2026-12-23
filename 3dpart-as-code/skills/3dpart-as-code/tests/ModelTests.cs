using System.Text.Json.Nodes;
using Part;
using PartModel;
using Xunit;
using static Part3dAsCode.Tests.TestMeshes;

namespace Part3dAsCode.Tests;

/// The model's invariants. The first test runs over the project's own
/// part.cs, so it keeps testing the real model once the example is
/// replaced; add the project's own invariants beside it as the model grows.
public class ModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "part3dascode-model-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void ProjectModel_isValid()
    {
        var m = PartDesign.Model;
        Assert.Empty(m.Validate());
        Assert.Empty(Checks.Gates.Sources(m));
        // every critical parameter is held by an expected dimension: a
        // critical number nobody probes is a promise nobody checks
        foreach (var p in m.Params.Where(p => p.Critical))
            Assert.Contains(m.Dims, d => d.Note == p.Name || Math.Abs(d.Nominal - p.Value) < 1e-9);
    }

    [Fact]
    public void ExampleModel_derivesTheHoleFromThePinAndTheFit()
    {
        var m = PartDesign.Model;
        Assert.Equal(m["pin.d"] + 2 * m.F("slip").Gap, m["hole.d"], 9);
        Assert.Equal(Source.Derived, m.P("hole.d").Source);
    }

    [Fact]
    public void Validate_checksAnnotations()
    {
        var m = new Model
        {
            Name = "t",
            Envelope = new(100, 50, 40),
            Params = [new("w", 10), new("r", 2)],
            Bodies = [new("box", "parts/box.py")],
            Annotations =
            [
                new("w", "box", (0, 0, 0), (9, 0, 0)),
                new("w", "box", (0, 0, 0), (10, 0, 0)),
                new("r", "nope", (1, 1, 1)),
                new("ghost", "box", (0, 0, 0)),
            ],
        };
        var bad = string.Join("\n", m.Validate());
        Assert.Contains("annotation of 'w' defined 2 times", bad);
        Assert.Contains("annotation of w: the line is 9 mm long, the parameter is 10 mm", bad);
        Assert.Contains("annotation of r: no body 'nope'", bad);
        Assert.Contains("annotation of ghost: no parameter 'ghost'", bad);
        Assert.Equal("1", m.Label("w"));
        Assert.Equal("2", m.Label("r"));
        Assert.Null(new Model { Name = "t", Envelope = new(1, 1, 1), Params = [new("w", 1)], Bodies = [] }.Label("w"));
    }

    [Fact]
    public void Validate_catchesBrokenReferencesAndValues()
    {
        var m = new Model
        {
            Name = "bad",
            Envelope = new(0, 10, 10),
            Params = [new("a", 1), new("a", 2), new("c", 1, Critical: true)],
            Bodies = [new("p", "parts/p.py", "up"), new("p", ""), new("r f", "parts/p.py", Kind: BodyKind.Reference),
                      new("assembly", "parts/p.py")],
            Dims = [new("ghost.d", 1, -1)],
            Clearances = [new("p", "nope", 0.1), new("p", "p", -1)],
            Sweeps = [new("p", (0, 0, 0), [], 0.1, Steps: 1), new("p", (0, 0, 25), ["p"], -0.05)],
            Measurements = [new("D1", "x", "zz", "nope", (0, 0, 0))],
        };
        var bad = string.Join("\n", m.Validate());
        foreach (var expected in new[]
        {
            "parameter 'a' defined 2 times", "body 'p' defined 2 times", "envelope", "'c' is critical but has no tolerance",
            "up 'up'", "no script", "'r f': names", "'ghost.d': negative tolerance", "probe names start with a body name",
            "no body 'nope'", "a body against itself", "negative gap", "nothing to sweep against", "fewer than 2 steps",
            "zero travel", "reserved", "measurement D1: no parameter 'zz'", "reproduce-mode sheet",
        })
            Assert.Contains(expected, bad);
        // the sweep checks fail their own way, not just through the clearances
        Assert.Contains(bad.Split('\n'), l => l.StartsWith("sweep of p: a body against itself"));
        Assert.Contains(bad.Split('\n'), l => l.StartsWith("sweep of p: negative gap"));
    }

    [Fact]
    public void Validate_checksFitsLimitsAndJoints()
    {
        var m = new Model
        {
            Name = "t",
            Envelope = new(100, 100, 100),
            Printer = new(0.05, 0.10, -0.05),
            Estimate = new(1, 1.5, 1.2),
            Bodies = [new("a", "s.py", MinWall: 0), new("b", "s.py", MaxOverhang: -1),
                      new("r", "s.py", Kind: BodyKind.Reference, MinWall: 1), new("r2", "s.py", Kind: BodyKind.Reference)],
            Clearances = [new("a", "b", 0.1, Fit: "nope"), new("r", "r2", 0.1, Fit: "slip"), new("a", "r", 0.1, Fit: "together"),
                          new("b", "r", 0.3, Fit: "slip"), new("r2", "r", 5)],
            ThinSpots = [new("ghost", (0, 0, 0), (1, 1, 1), "x"), new("a", (0, 0, 0), (1, 0, 1), " ")],
            Joints =
            [
                new("j", JointKind.Slide, ["a", "zz"], (0, 0, 0), (0, 0, 0), 5, 5, ["a"], -1),
                new("j", JointKind.Turn, [], (0, 0, 1), (0, 0, 0), 10, 20, [], 0.1),
            ],
        };
        var bad = m.Validate();
        foreach (var expected in new[]
        {
            "loose <= usual <= tight", "print estimate", "'a': the wall limit must be positive", "'b': the overhang limit must be positive",
            "'r': wall and overhang limits are for printed bodies", "a/b: no fit 'nope'", "r/r2: fit 'slip' between two bodies that are not printed",
            "a/r: fit 'together' is for parts printed together", "b/r: asks for more gap than its fit 'slip' draws",
            "thin spot on ghost: no body", "thin spot on a: no reason", "thin spot on a: the box is empty",
            "joint 'j' defined 2 times", "joint 'j': no body 'zz'", "'a' both moves and stays", "zero axis", "Min must be below Max",
            "nothing moves", "nothing to move against", "must include 0", "joint 'j': negative gap",
        })
            Assert.Contains(bad, p => p.Contains(expected));
        Assert.Equal(21, bad.Count);   // and nothing else: r2/r names no fit
    }

    [Fact]
    public void AnInstallThatWasStopped_isNotReady()
    {
        var venv = Path.Combine(Path.GetTempPath(), "part3dascode-venv-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            foreach (var python in new[] { Path.Combine(venv, "Scripts", "python.exe"), Path.Combine(venv, "bin", "python") })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(python)!);
                File.WriteAllText(python, "");
            }
            Assert.True(Mech.Python.Ready(venv));
            File.WriteAllText(Path.Combine(venv, Mech.Python.Unfinished), "");
            Assert.False(Mech.Python.Ready(venv));
        }
        finally { Directory.Delete(venv, recursive: true); }
    }

    [Fact]
    public void Validate_checksLoads()
    {
        Hold[] hold = [new((0, 0, 0))];
        Push[] push = [new((1, 0, 0), Pressure: 1)];
        static Model Of(PrintEstimate? estimate, Filament? filament, params LoadCase[] loads) => new()
        {
            Name = "t",
            Envelope = new(100, 100, 100),
            Estimate = estimate,
            Filament = filament,
            Bodies = [new("a", "s.py"), new("r", "s.py", Kind: BodyKind.Reference)],
            Loads = loads,
        };
        Assert.Empty(Of(new(1, 0.2, 1.2), Filaments.Pla, new LoadCase("good", "a", hold, push, "why")).Validate());
        var bad = Of(null, null,
            new("one", "zz", [new((0, 0, 0), "xq")], [new((1, 0, 0))], " ", MinFactor: 0.5, MaxMove: 0),
            new("one", "r", [], [], "why", Filament: Filaments.Pla with { Layers = 0 }),
            new("b/c", "a", hold, [new((1, 0, 0), Newtons: (0, 0, 0))], "why", Filament: Filaments.Pla)).Validate();
        foreach (var expected in new[]
        {
            "load 'one' defined 2 times", "loads need an Estimate", "no body 'zz'", "'r' is not printed", "no reason given", "hold axes 'xq'",
            "exactly one of Newtons", "must be at least 1", "MaxMove must be positive", "no filament", "nothing holds the part",
            "nothing pushes on the part", "filament 'PLA': the strengths", "load 'b/c': names", "a push of 0 loads nothing",
        })
            Assert.Contains(bad, p => p.Contains(expected));
        Assert.Equal(15, bad.Count);
    }

    [Fact]
    public void DefaultFits_passTheirOwnRules()
    {
        // each default, between two printed parts, holds on a usual printer
        foreach (var f in Fits.Defaults)
            Assert.Empty(Checks.Gates.PrintedFits(new Model
            {
                Name = "t", Envelope = new(1, 1, 1), Bodies = [new("a", "s.py"), new("b", "s.py")],
                Clearances = [new("a", "b", 0, Fit: f.Name)],
            }));
    }

    [Fact]
    public void NoPrintedPart_isInvalid()
    {
        var m = new Model { Name = "r", Envelope = new(1, 1, 1), Bodies = [new("ref", "s.py", Kind: BodyKind.Reference)] };
        Assert.Contains(m.Validate(), p => p.Contains("no printed part"));
    }

    [Fact]
    public void Bed_isCheckedAndOnlyWrittenWhenSet()
    {
        Model With(Body b, DirectionRules? r = null) => new() { Name = "t", Envelope = new(100, 100, 100), Bodies = [b], Directions = r ?? new() };
        var on = With(new("a", "s.py", Bed: (1, 2.5, 3)));
        Assert.Empty(on.Validate());
        Assert.Equal("on its face at (1, 2.5, 3)", on.Bodies[0].Pose);
        Assert.Equal("[1,2.5,3]", on.ToJson()["bodies"]![0]!["bed"]!.ToJsonString());
        var off = With(new("a", "s.py", "-X"));
        Assert.Equal("up -X", off.Bodies[0].Pose);
        Assert.Null(off.ToJson()["bodies"]![0]!["bed"]);
        Assert.Contains(With(new("a", "s.py", "-X", Bed: (1, 2, 3))).Validate(), p => p.Contains("Up and Bed both say how it is printed"));
        Assert.Contains(With(new("a", "s.py", Kind: BodyKind.Reference, Bed: (1, 2, 3))).Validate(), p => p.Contains("Bed is for printed bodies"));
        Assert.Contains(With(new("a", "s.py"), new(Bridge: -1)).Validate(), p => p.StartsWith("directions:"));
        Assert.Contains(With(new("a", "s.py"), new(AlikeStrength: 1)).Validate(), p => p.StartsWith("directions:"));
    }

    [Fact]
    public void Json_carriesWhatTheScriptsRead()
    {
        var j = Model().ToJson();
        Assert.Equal(10, (double)j["params"]!["w"]!["value"]!);
        Assert.Equal("chosen", (string)j["params"]!["w"]!["source"]!);
        Assert.Equal(0.2, (double)j["fits"]!["slip"]!);
        Assert.Equal("reference", (string)j["bodies"]![1]!["kind"]!);
        Assert.Equal(10, (double)j["sweeps"]![0]!["from"]![2]!);
        Assert.Equal(3, j["envelope"]!.AsArray().Count);
        Assert.Empty(j["joints"]!.AsArray());
        Assert.Equal(j.ToJsonString(), JsonNode.Parse(Model().ToJsonText())!.ToJsonString());
    }

    [Fact]
    public void Write_leavesAnUnchangedFileAlone()
    {
        var path = Path.Combine(_dir, "build", "params.json");
        Assert.True(Model().Write(path));
        var t = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, t);
        Assert.False(Model().Write(path));
        Assert.Equal(t, File.GetLastWriteTimeUtc(path));
        Assert.True(Model(ps: [new("w", 11, Tol: 0.1)]).Write(path));
    }

    [Fact]
    public void Lookups_nameWhatIsMissing()
    {
        var m = Model();
        Assert.Equal(10, m["w"]);
        Assert.Equal("board", m.B("board").Name);
        Assert.Contains("'nope'", Assert.Throws<KeyNotFoundException>(() => m.P("nope")).Message);
        Assert.Throws<KeyNotFoundException>(() => m.F("tight"));
    }

    [Fact]
    public void Sheet_listsEachMeasurementWithItsState()
    {
        var m = Model(Mode.Reproduce,
            [new("w", 10.02, Source: Source.Measured, Tol: 0.05, Critical: true, Ref: "D1"), new("h", 5, Tol: 0.1)],
            [new("D1", "overall width", "w", "box", (5, 0, 0)), new("D2", "height", "h", "box", (0, 0, 5))]);
        Assert.Empty(m.Validate());
        var md = m.SheetMarkdown();
        Assert.Contains("| D1 | overall width | `w` | 10.02 mm | ±0.05 | yes | measured (D1) |", md);
        Assert.Contains("| D2 | height | `h` | — |", md);
    }
}
