using System.Diagnostics;
using ClosedXML.Excel;
using Mech;
using ParamSheet;
using Part;
using Xunit;

namespace Part3dAsCode.Tests;

/// The templates are consumed two ways: compiled here as plain .cs files,
/// and #:include'd by .NET 10 file-based apps (dotnet run tool.cs) in the
/// project tools. This proves the second path, and runs the worked example
/// through the whole pipeline in a scratch mech/ layout, then breaks it (a
/// dimension, a wall, a fit, a load, a stale build) and expects each gate to
/// say so.
///
/// The pipeline tests need a Python with build123d: PAC_PYTHON names its
/// interpreter (a venv made from mech/requirements.txt). Without it they
/// return early, reporting as passed — like pcb-as-code's live kicad-cli
/// tests when KiCad is absent. Without PAC_FEA_PYTHON (a venv made from
/// requirements-fea.txt) the example runs with no load.
public class FileBasedAppTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "part3dascode-app-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task Smoke_dotnetRunInclusionPathWorks()
    {
        if (!DotnetOnPath())
            return;
        var (rc, stdout, stderr) = await Run(Tool("smoke.cs"));
        Assert.True(rc == 0, $"smoke.cs exited {rc}\nstdout: {stdout}\nstderr: {stderr}");
        Assert.Contains("smoke ok", stdout);
    }

    [Fact]
    public async Task Make_runsTheTemplateChainOnceThenNothing()
    {
        if (!DotnetOnPath() || Pac() is null)
            return;
        var mech = Scaffold();
        var make = Path.Combine(mech, "tools", "make.cs");
        var (rc, o, e) = await Run(make);
        Assert.True(rc == 0, $"make: {o}{e}");
        foreach (var s in new[] { "build", "check", "fit", "strength", "render", "export" })
            Assert.Contains($"ok: {s}", o);
        // the stages' outputs do not make each other stale
        (rc, o, e) = await Run(make, "--status");
        Assert.True(rc == 0, $"make --status: {o}{e}");
        Assert.Contains("STALE STAGES: 0", o);
        (_, o, _) = await Run(make);
        Assert.Contains("MAKE OK: 0 stage(s) run", o);
        File.AppendAllText(Path.Combine(mech, "parts", "bracket.py"), "\n# edited\n");
        (_, o, _) = await Run(make, "--status");
        Assert.Contains("STALE: build (mech/parts/bracket.py changed) [slow]", o);
        Assert.Contains("STALE: export (after build)", o);
    }

    [Fact]
    public async Task Example_goesThroughEveryGate_andEachBreakIsCaught()
    {
        if (!DotnetOnPath() || Pac() is null)
            return;
        var mech = Scaffold();

        var (rc, o, e) = await Tool(mech, "build");
        Assert.True(rc == 0, $"build: {o}{e}");
        Assert.Contains("parts/bracket.py: 3 bodies", o);
        Assert.Contains("view cutaway: bracket cut, +X of 0 kept", o);
        Assert.Contains("BUILD PROBLEMS: 0", o);

        (rc, o, e) = await Tool(mech, "check");
        Assert.True(rc == 0, $"check: {o}{e}");
        Assert.Contains("DIM PROBLEMS: 0", o);
        Assert.Contains("bracket: thinnest wall 4 mm at (", o);
        Assert.Contains("MESH PROBLEMS: 0", o);

        (rc, o, e) = await Tool(mech, "fit");
        Assert.True(rc == 0, $"fit: {o}{e}");
        Assert.Contains("clearance pin/bracket: gap 0.200 mm", o);
        Assert.Contains("sweep pin vs bracket: proven", o);
        Assert.Contains("joint pin-turn, pin vs bracket: proven", o);
        Assert.Contains("fit slip, pin in bracket: drawn 0.20, both printed: tight 0.00, usual 0.10, loose 0.30: OK", o);
        Assert.Contains("FIT PROBLEMS: 0", o);

        (rc, o, e) = await Tool(mech, "strength");
        Assert.True(rc == 0, $"strength: {o}{e}");
        Assert.Contains("STRENGTH PROBLEMS: 0", o);
        if (PacFea() is not null)
        {
            Assert.Contains("load shelf on bracket, PETG: holds", o);
            Assert.Equal(2, o.Split("  held: 42.73 mm2").Length - 1);   // the two screw holes
            Assert.Contains("  pushed: 160 mm2, (-20, 30, 0) to (20, 30, 4)", o);
            Assert.Contains("An estimate, not a test", o);
        }
        else
            Assert.Contains("no loads declared", o);

        (rc, o, e) = await Tool(mech, "render");
        Assert.True(rc == 0, $"render: {o}{e}");
        Assert.Equal(PacFea() is not null, File.Exists(Path.Combine(mech, "build", "renders", "bracket-load-shelf-iso.png")));
        Assert.True(File.Exists(Path.Combine(mech, "build", "renders", "assembly-iso.png")));
        foreach (var v in new[] { "iso", "isoback" })
            Assert.True(File.Exists(Path.Combine(mech, "build", "renders", $"assembly-cutaway-{v}.png")), v);
        // the hide and move views render too (the pin lifted out / hidden)
        foreach (var v in new[] { "exploded", "open" })
            foreach (var f in new[] { "iso", "isoback" })
                Assert.True(File.Exists(Path.Combine(mech, "build", "renders", $"assembly-{v}-{f}.png")), $"{v}-{f}");
        // the cut keeps the bracket's +X half: about half its volume
        var half = new Layout(mech).ViewStl("cutaway", "bracket");
        var whole = Mesh.Stl.Load(new Layout(mech).AsmStl("bracket")).Volume();
        Assert.InRange(Mesh.Stl.Load(half).Volume() / whole, 0.4, 0.6);

        (rc, o, e) = await Tool(mech, "export");
        Assert.True(rc == 0, $"export: {o}{e}");
        foreach (var f in new[] { "bracket.stl", "pin.stl", "hole-coupon.stl", "bracket.step", "assembly.step", "manifest.json" })
            Assert.True(File.Exists(Path.Combine(mech, "out", f)), f);

        // a rebuild of the same sources exports nothing new: the STEP files
        // differ only by their timestamp and entity order, and out/ (the
        // manifest's date included) is left as it was
        var outBefore = Directory.GetFiles(Path.Combine(mech, "out"), "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).Select(f => (f, Convert.ToHexString(File.ReadAllBytes(f)).GetHashCode())).ToList();
        (rc, o, e) = await Tool(mech, "build");
        Assert.True(rc == 0, $"build: {o}{e}");
        foreach (var s in new[] { "fit", "strength", "render", "export" })
        {
            (rc, o, e) = await Tool(mech, s);
            Assert.True(rc == 0, $"{s}: {o}{e}");
            Assert.DoesNotContain("solving", o);   // the same solid under the same load is known
        }
        Assert.Contains("unchanged in out", o);
        Assert.Equal(outBefore, Directory.GetFiles(Path.Combine(mech, "out"), "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).Select(f => (f, Convert.ToHexString(File.ReadAllBytes(f)).GetHashCode())).ToList());

        // a touch is not a change (a git checkout that keeps the bytes)...
        File.SetLastWriteTimeUtc(Path.Combine(mech, "parts", "bracket.py"), DateTime.UtcNow);
        (rc, o, _) = await Tool(mech, "check");
        Assert.DoesNotContain("STALE PROBLEMS", o);
        // ...an edit is: the geometry script changed after the build
        File.AppendAllText(Path.Combine(mech, "parts", "bracket.py"), "\n# edited after the build\n");
        (rc, o, _) = await Tool(mech, "export");
        Assert.Equal(1, rc);
        Assert.Contains("EXPORT REFUSED", o);
        (rc, o, _) = await Tool(mech, "check");
        Assert.Equal(1, rc);
        Assert.Contains("STALE PROBLEMS", o);

        // a dimension the geometry does not honour, a wall under its limit,
        // a fit too tight to hold and a load too heavy
        var part = Path.Combine(mech, "tools", "part.cs");
        var src = File.ReadAllText(part);
        src = src.Replace("ExpectedDim.Of(P(ps, \"base.t\"), \"bracket.base.t\", 0.01)",
                          "new(\"bracket.base.t\", 4.5, 0.01)")
                 .Replace("Clearances = [new(\"pin\", \"bracket\", slip.Gap * 0.75, \"radial slip gap\", Fit: \"slip\")]",
                          "Clearances = [new(\"pin\", \"bracket\", 0.3, \"radial slip gap\")]")
                 .Replace("MinWall: 1.2", "MinWall: 4.2")
                 .Replace("Newtons: (0, 0, -5)", "Newtons: (0, 0, -50)");
        File.WriteAllText(part, src);
        (rc, o, e) = await Tool(mech, "build");
        Assert.True(rc == 0, $"build: {o}{e}");
        (rc, o, _) = await Tool(mech, "check");
        Assert.Equal(1, rc);
        Assert.Contains("bracket.base.t: 4 mm, expected 4.5", o);
        Assert.Contains("DIM PROBLEMS: 1", o);
        Assert.Contains("bracket: wall 4 mm at (", o);
        Assert.Contains("MESH PROBLEMS: 1", o);
        (rc, o, _) = await Tool(mech, "fit");
        Assert.Equal(1, rc);
        Assert.Contains("clearance pin/bracket: gap 0.2 mm, needs >= 0.3", o);
        Assert.Contains("FIT PROBLEMS: 1", o);
        if (PacFea() is not null)
        {
            (rc, o, _) = await RunWith(Path.Combine(mech, "tools", "strength.cs"), new() { ["PAC_FEA_PYTHON"] = Path.Combine(mech, "none") });
            Assert.Equal(1, rc);
            Assert.Contains("no solver: PAC_FEA_PYTHON points at", o);
            Assert.Contains("STRENGTH PROBLEMS: 1", o);
            (rc, o, _) = await Tool(mech, "strength");
            Assert.Equal(1, rc);
            Assert.Contains("load shelf on bracket, PETG: weak", o);
            Assert.Contains("shelf: stress factor 0.4", o);
        }
        (rc, _, _) = await Tool(mech, "render");
        Assert.Equal(0, rc);
        (rc, o, _) = await Tool(mech, "export");
        Assert.Equal(1, rc);
        Assert.Contains("EXPORT REFUSED", o);
        if (PacFea() is not null)
            Assert.Contains("STRENGTH shelf: stress factor 0.4", o);
    }

    /// The second example: a box whose lid closes with two clips.
    [Fact]
    public async Task Clipbox_closesWithItsClips_andEachBreakIsCaught()
    {
        if (!DotnetOnPath() || Pac() is null)
            return;
        var mech = Scaffold();
        var fixture = Path.GetDirectoryName(FindUp("clipbox", "part.cs"))!;
        var part = Path.Combine(mech, "tools", "part.cs");
        File.Copy(Path.Combine(fixture, "part.cs"), part, overwrite: true);
        File.Copy(Path.Combine(fixture, "clipbox.py"), Path.Combine(mech, "parts", "clipbox.py"));
        File.Delete(Path.Combine(mech, "parts", "bracket.py"));
        var src = File.ReadAllText(part);
        void Edit(params (string Was, string Now)[] edits)
        {
            var s = src;
            foreach (var (was, now) in edits)
            {
                Assert.Contains(was, s);
                s = s.Replace(was, now);
            }
            File.WriteAllText(part, s);
        }

        var (rc, o, e) = await Tool(mech, "build");
        Assert.True(rc == 0, $"build: {o}{e}");

        // no fit report yet: nothing to vouch for the clips
        (rc, o, _) = await Tool(mech, "sheet");
        Assert.Equal(1, rc);

        (rc, o, e) = await Tool(mech, "fit");
        Assert.True(rc == 0, $"fit: {o}{e}");
        Assert.Contains("lid vs case: moved without the hook of clip-back, which bends aside", o);
        Assert.Contains("snap clip-back, lid on case: OK", o);
        Assert.Matches(@"arm 18 mm long, 1\.\d+ mm thick where it bends most, 1 at the hook, 8 wide; hook 1\.2 mm, lead 30 deg", o);
        Assert.Contains("(PETG, opened again and again, across the layers)", o);
        Assert.Contains("  at rest when closed: yes", o);
        Assert.Contains("force to open a clip is left out", o);
        Assert.Contains("SNAP PROBLEMS: 0", o);
        Assert.Contains("FIT PROBLEMS: 0", o);

        foreach (var step in new[] { "check", "strength", "render", "export" })
        {
            (rc, o, e) = await Tool(mech, step);
            Assert.True(rc == 0, $"{step}: {o}{e}");
        }
        Assert.True(File.Exists(Path.Combine(mech, "build", "renders", "lid-snap-clip-back-right.png")));

        // PLA breaks with the arms standing, and orient.cs says which way does not
        Edit(("Filaments.Petg", "Filaments.Pla"));
        (rc, o, e) = await Tool(mech, "build");
        Assert.True(rc == 0, $"build: {o}{e}");
        (rc, o, _) = await Tool(mech, "fit");
        Assert.Equal(1, rc);
        Assert.Contains("clip-back: the arm breaks", o);
        Assert.Contains("fine printed lying down", o);
        Assert.Contains("SNAP PROBLEMS: 2", o);
        Assert.Contains("FIT PROBLEMS: 0", o);
        (rc, o, e) = await Tool(mech, "render");
        Assert.True(rc == 0, $"render: {o}{e}");
        (rc, o, _) = await Tool(mech, "export");
        Assert.Equal(1, rc);
        Assert.Contains("SNAP snap clip-back: the arm breaks", o);
        (rc, o, e) = await Run(Path.Combine(mech, "tools", "orient.cs"), "lid", "--mech", mech);
        Assert.True(rc == 0, $"orient: {o}{e}");
        Assert.Matches(@"a trade: \+Y, bears clip clip-\w+, which -Z does not", o);

        // the lid 0.5 mm off to one side: one arm presses on its wall when
        // closed. A step in the way of the path is still found: only the
        // hooks are left out of it.
        Edit();
        var geometry = Path.Combine(mech, "parts", "clipbox.py");
        var py = File.ReadAllText(geometry);
        File.WriteAllText(geometry, py.Replace("pac.body(\"lid\", lid)", "pac.body(\"lid\", Pos(0, 0.5, 0) * lid)"));
        (rc, o, e) = await Tool(mech, "build");
        Assert.True(rc == 0, $"build: {o}{e}");
        (rc, o, _) = await Tool(mech, "fit");
        Assert.Equal(1, rc);
        Assert.Contains("snap clip-back: closed, the arm presses into case", o);
        Assert.Contains("sweep lid vs case", o);
        Assert.DoesNotContain("FIT PROBLEMS: 0", o);
        // and a fit report from before the last build is not believed
        File.WriteAllText(geometry, py);
        (rc, o, e) = await Tool(mech, "build");
        Assert.True(rc == 0, $"build: {o}{e}");
        (rc, o, _) = await Tool(mech, "export");
        Assert.Equal(1, rc);
        Assert.Contains("EXPORT REFUSED", o);
    }

    /// A 20 x 10 mm board centred on (100, 100) on the KiCad page, no parts.
    private const string FixtureBoard = """
        (kicad_pcb (version 20240108) (generator "pac-test")
          (general (thickness 1.6))
          (paper "A4")
          (layers (0 "F.Cu" signal) (31 "B.Cu" signal) (44 "Edge.Cuts" user))
          (setup (pad_to_mask_clearance 0))
          (net 0 "")
          (gr_rect (start 90 95) (end 110 105) (stroke (width 0.1) (type default)) (fill none) (layer "Edge.Cuts"))
        )
        """;

    [Fact]
    public async Task Board_isExportedPlacedAndRendered_andItsFileIsAnInput()
    {
        if (!DotnetOnPath() || Pac() is null || KiCad.Find() is null)
            return;
        var mech = Scaffold();
        File.WriteAllText(Path.Combine(mech, "demo.kicad_pcb"), FixtureBoard);
        var part = Path.Combine(mech, "tools", "part.cs");
        // standing on edge behind the bracket: its +x along -X, its up along
        // +Z, so its F face looks along +Y; its centre at (0, -20, 30)
        File.WriteAllText(part, File.ReadAllText(part).Replace("Views =",
            "Boards = [new(\"demo\", \"demo.kicad_pcb\", (100, 100), \"-X\", \"+Z\", (0, -20, 30))],\n            Views ="));

        var (rc, o, e) = await Tool(mech, "build");
        Assert.True(rc == 0, $"build: {o}{e}");
        Assert.Contains("board demo: exported from demo.kicad_pcb", o);
        Assert.Contains("1 boards", o);
        var l = new Layout(mech);
        Assert.False(File.Exists(l.BoardStl("demo", "parts")));   // no 3D models: no parts mesh
        var mesh = Mesh.Stl.Load(l.BoardStl("demo", "board"));
        var all = mesh.Tris.SelectMany(t => new[] { t.A, t.B, t.C }).ToList();
        Assert.Equal(-10, all.Min(p => p.X), 1);
        Assert.Equal(10, all.Max(p => p.X), 1);
        Assert.Equal(-20, all.Min(p => p.Y), 1);
        Assert.InRange(all.Max(p => p.Y), -18.6, -18.3);   // the board's thickness, as KiCad's stackup gives it
        Assert.Equal(25, all.Min(p => p.Z), 1);
        Assert.Equal(35, all.Max(p => p.Z), 1);

        (rc, o, e) = await Tool(mech, "render");
        Assert.True(rc == 0, $"render: {o}{e}");

        // an edited board makes the build stale (a touch alone does not)
        File.SetLastWriteTimeUtc(Path.Combine(mech, "demo.kicad_pcb"), DateTime.UtcNow);
        (rc, o, _) = await Tool(mech, "check");
        Assert.DoesNotContain("STALE PROBLEMS", o);
        File.AppendAllText(Path.Combine(mech, "demo.kicad_pcb"), "\n");
        (rc, o, _) = await Tool(mech, "check");
        Assert.Equal(1, rc);
        Assert.Contains("demo.kicad_pcb changed since the build", o);
    }

    [Fact]
    public async Task Build_reportsAScriptError()
    {
        if (!DotnetOnPath() || Pac() is null)
            return;
        var mech = Scaffold();
        File.AppendAllText(Path.Combine(mech, "parts", "bracket.py"), "\nraise ValueError('broken on purpose')\n");
        var (rc, o, _) = await Tool(mech, "build");
        Assert.Equal(1, rc);
        Assert.Contains("broken on purpose", o);
        Assert.Contains("parts/bracket.py: failed", o);
    }

    [Fact]
    public async Task SheetPull_writesTheEditsIntoPartCs()
    {
        if (!DotnetOnPath() || !TestMeshes.CompiledModelIsTheExample)
            return;
        var mech = Scaffold();
        var part = Path.Combine(mech, "tools", "part.cs");
        var before = File.ReadAllText(part);
        var layout = new Layout(mech);
        var written = Sheet.Write(PartDesign.Model, before, layout, []);
        Assert.Empty(written.Problems);
        EditSheet(layout.Sheet, ("Parameters", "bracket.w", 42.0), ("Fits", "slip", 0.25));

        var (rc, o, e) = await Run(Path.Combine(mech, "tools", "sheet.cs"), "pull", "--mech", mech);
        Assert.True(rc == 0, $"sheet pull: {o}{e}");
        Assert.Contains("bracket.w: 40.0 -> 42.0", o);
        Assert.Contains("slip: 0.2 -> 0.25", o);
        Assert.Contains("PULL PROBLEMS: 0", o);
        Assert.Contains("rebuild: build, check, fit, strength, render, sheet", o);

        var after = File.ReadAllText(part);
        var changed = before.Split('\n').Zip(after.Split('\n')).Where(z => z.First != z.Second).Select(z => z.Second.Trim()).ToList();
        Assert.Equal(2, changed.Count);
        Assert.Contains(changed, c => c.StartsWith("new(\"bracket.w\", 42.0,"));
        Assert.Contains(changed, c => c.StartsWith("new(\"slip\", 0.25,"));

        (rc, o, e) = await Run(Path.Combine(mech, "tools", "sheet.cs"), "pull", "--mech", mech);
        Assert.True(rc == 0, $"second pull: {o}{e}");
        Assert.Contains("nothing to pull", o);
        Assert.Contains("PULL PROBLEMS: 0", o);
    }

    [Fact]
    public async Task SheetPull_refusesALockedEditAndWritesNothing()
    {
        if (!DotnetOnPath() || !TestMeshes.CompiledModelIsTheExample)
            return;
        var mech = Scaffold();
        var part = Path.Combine(mech, "tools", "part.cs");
        var before = File.ReadAllText(part);
        var layout = new Layout(mech);
        Assert.Empty(Sheet.Write(PartDesign.Model, before, layout, []).Problems);
        EditSheet(layout.Sheet, ("Parameters", "bracket.w", 42.0), ("Parameters", "hole.d", 7.0));

        var (rc, o, _) = await Run(Path.Combine(mech, "tools", "sheet.cs"), "pull", "--mech", mech);
        Assert.Equal(1, rc);
        Assert.Contains("hole.d: locked (derived: pin.d + 2 x slip)", o);
        Assert.Contains("PULL PROBLEMS: 1", o);
        Assert.Equal(before, File.ReadAllText(part));

        File.Delete(layout.Sheet);
        (rc, o, _) = await Run(Path.Combine(mech, "tools", "sheet.cs"), "pull", "--mech", mech);
        Assert.Equal(1, rc);
        Assert.Contains("no params.xlsx (run sheet.cs)", o);
    }

    [Fact]
    public async Task Export_printsSheetProblemsAsAscii()
    {
        if (!DotnetOnPath() || !TestMeshes.CompiledModelIsTheExample)
            return;
        var mech = Scaffold();
        var layout = new Layout(mech);
        Assert.Empty(Sheet.Write(PartDesign.Model, File.ReadAllText(Path.Combine(mech, "tools", "part.cs")), layout, []).Problems);
        EditSheet(layout.Sheet, ("Parameters", "hole.d", 7.0));

        var (rc, o, _) = await Tool(mech, "export");
        Assert.Equal(1, rc);
        Assert.Contains("pin.d + 2 x slip", o);
        Assert.All(o, c => Assert.True(c < 128, $"non-ASCII character U+{(int)c:X4} in the export output"));
    }

    [Fact]
    public async Task Sheet_editPullRebuildLoop_andExportRefusesUnpulledEdits()
    {
        if (!DotnetOnPath() || Pac() is null)
            return;
        var mech = Scaffold();
        var layout = new Layout(mech);
        foreach (var step in new[] { "build", "check", "fit", "strength", "render" })
        {
            var (rc0, o0, e0) = await Tool(mech, step);
            Assert.True(rc0 == 0, $"{step}: {o0}{e0}");
        }

        var (rc, o, e) = await Tool(mech, "sheet");
        Assert.True(rc == 0, $"sheet: {o}{e}");
        Assert.Contains("SHEET PROBLEMS: 0", o);
        Assert.True(File.Exists(layout.Sheet));

        EditSheet(layout.Sheet, ("Parameters", "bracket.w", 42.0));
        (rc, o, _) = await Tool(mech, "sheet");
        Assert.Equal(1, rc);
        Assert.Contains("bracket.w: sheet value 42.0 not pulled", o);
        Assert.Contains("pull them first", o);

        (rc, o, _) = await Tool(mech, "export");
        Assert.Equal(1, rc);
        Assert.Contains("SHEET bracket.w: sheet value 42.0 not pulled", o);
        Assert.Contains("EXPORT REFUSED", o);

        (rc, o, e) = await Run(Path.Combine(mech, "tools", "sheet.cs"), "pull", "--mech", mech);
        Assert.True(rc == 0, $"pull: {o}{e}");
        Assert.Contains("bracket.w: 40.0 -> 42.0", o);

        foreach (var step in new[] { "build", "check", "fit", "strength", "render" })
        {
            var (rc1, o1, e1) = await Tool(mech, step);
            Assert.True(rc1 == 0, $"{step} after pull: {o1}{e1}");
        }
        Assert.Equal(42, Checks.Probes.Load(layout)["bracket.bbox.x"], 6);

        (rc, o, e) = await Tool(mech, "sheet");
        Assert.True(rc == 0, $"sheet after pull: {o}{e}");
        (rc, o, e) = await Tool(mech, "export");
        Assert.True(rc == 0, $"export after pull: {o}{e}");
    }

    /// Change cells of a generated sheet the way a user would in Excel.
    private static void EditSheet(string path, params (string Sheet, string Name, double Value)[] edits)
    {
        using var wb = new XLWorkbook(path);
        foreach (var (sheet, name, value) in edits)
        {
            var nameCol = sheet == "Parameters" ? 2 : 1;   // Parameters leads with the # column
            wb.Worksheet(sheet).RowsUsed().Skip(1).First(r => r.Cell(nameCol).GetString() == name).Cell(nameCol + 1).Value = value;
        }
        wb.Save();
    }

    [Fact]
    public async Task Orient_printsOnASlopedFace_andComparesDirections()
    {
        if (!DotnetOnPath() || Pac() is null)
            return;
        var mech = Scaffold();
        var part = Path.Combine(mech, "tools", "part.cs");
        // a plate leaning by 30 degrees, printed on its underside
        const string bed = "(58.5, 0, 17.402)";
        var src = File.ReadAllText(part);
        var pin = "new(\"pin\", \"parts/bracket.py\", \"+Z\"),";
        Assert.Contains(pin, src);
        src = src.Replace(pin, $"{pin}\n                new(\"plate\", \"parts/bracket.py\", Bed: {bed}),");
        File.WriteAllText(part, src);
        var geometry = Path.Combine(mech, "parts", "bracket.py");
        File.WriteAllText(geometry, File.ReadAllText(geometry).Replace("pac.finish()", "pac.body(\"plate\", Pos(60, 0, 20) * Rot(0, 30, 0) * Box(20, 10, 6))\npac.finish()"));

        var (rc, o, e) = await Tool(mech, "orient");
        Assert.Equal(1, rc);
        Assert.Contains("run build.cs first", o);

        (rc, o, e) = await Tool(mech, "build");
        Assert.True(rc == 0, $"build: {o}{e}");
        var stl = Mesh.Stl.Load(new Layout(mech).Stl("plate"));
        var size = stl.Bounds().Size;
        Assert.Equal((20, 10, 6), (Math.Round(size.X, 2), Math.Round(size.Y, 2), Math.Round(size.Z, 2)));
        Assert.Equal(200, stl.Tris.Where(t => t.A.Z < 0.01 && t.B.Z < 0.01 && t.C.Z < 0.01).Sum(t => t.Area), 1);

        (rc, o, e) = await Run(Path.Combine(mech, "tools", "orient.cs"), "bracket", "plate", "--mech", mech);
        Assert.True(rc == 0, $"orient: {o}{e}");
        Assert.Contains("bracket: 4 directions, now +Z", o);
        Assert.Contains("keep it: nothing beats +Z", o);
        Assert.Contains($"plate: 6 directions, now {bed.Replace("17.402", "17.4")}", o);
        Assert.Contains($"keep it: nothing beats {bed.Replace("17.402", "17.4")}", o);
        Assert.DoesNotContain("pin: ", o);
        Assert.Equal(PacFea() is not null, o.Contains("over 4 x"));
        Assert.True(File.Exists(Path.Combine(mech, "build", "orient", "plate.png")));

        (rc, o, e) = await Run(Path.Combine(mech, "tools", "orient.cs"), "nope", "--mech", mech);
        Assert.Equal(1, rc);
        Assert.Contains("no part nope; the parts are bracket, pin, plate", o);

        // off the face; on its lower edge; on the bracket's base top, with the upright beyond it
        foreach (var (body, at, why) in new[] { ("plate", "(58.5, 0, 12)", "no flat face there"), ("plate", "(58.5, 5, 17.402)", "on the edge between two faces"),
            ("bracket", "(15, 10, 4)", "the part cannot lie on it") })
        {
            File.WriteAllText(part, body == "plate" ? src.Replace(bed, at) : src.Replace("new(\"bracket\", \"parts/bracket.py\", \"+Z\", Note", $"new(\"bracket\", \"parts/bracket.py\", Bed: {at}, Note"));
            (rc, o, e) = await Tool(mech, "build");
            Assert.NotEqual(0, rc);
            Assert.Contains($"body '{body}': the bed face at {at}: {why}", o + e);
        }
    }

    /// The bracket under twice its load: standing on its side it bears more,
    /// but its pin hole prints sideways. Minutes of solving, so on request.
    [Fact]
    public async Task Orient_callsTheLoadedBracketATrade()
    {
        if (!DotnetOnPath() || Pac() is null || PacFea() is null || Environment.GetEnvironmentVariable("PAC_FEA_ALL") != "1")
            return;
        var mech = Scaffold();
        var part = Path.Combine(mech, "tools", "part.cs");
        var src = File.ReadAllText(part);
        Assert.Contains("Newtons: (0, 0, -5)", src);
        File.WriteAllText(part, src.Replace("Newtons: (0, 0, -5)", "Newtons: (0, 0, -10)"));
        var (rc, o, e) = await Tool(mech, "build");
        Assert.True(rc == 0, $"build: {o}{e}");
        (rc, o, e) = await Run(Path.Combine(mech, "tools", "orient.cs"), "bracket", "--mech", mech);
        Assert.True(rc == 0, $"orient: {o}{e}");
        Assert.Contains("a trade: +X, bears at least", o);
        Assert.Contains("bracket.hole.d prints sideways and has a slip fit", o);
    }

    [Fact]
    public void CopyTools_survivesTheProjectLayoutWhereTemplatesAreTools()
    {
        // kickoff's project layout: the suite lives in mech/tools/tests/
        // beside the tools, so the test's template folder IS mech/tools —
        // the copy must not copy a file onto itself (File.Copy throws)
        var tools = Directory.CreateDirectory(Path.Combine(_dir, "tools")).FullName;
        var f = Path.Combine(tools, "smoke.cs");
        File.WriteAllText(f, "// smoke\n");
        CopyTools(tools, tools);
        Assert.Equal("// smoke\n", File.ReadAllText(f));
    }

    /// The template tools into mech/tools. In a project's layout the
    /// templates ARE mech/tools (kickoff copies the suite beside them),
    /// where a copy is a self-copy — File.Copy throws on it, so skip it.
    private static void CopyTools(string templates, string tools)
    {
        foreach (var f in Directory.GetFiles(templates, "*.cs").Concat(Directory.GetFiles(templates, "pac*.py")))
        {
            var dst = Path.Combine(tools, Path.GetFileName(f));
            if (string.Equals(dst, f, OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                continue;
            File.Copy(f, dst);
        }
    }

    /// A scratch mech/ holding the tools and the worked example, whichever
    /// layout the suite runs in: the plugin's (templates/part.cs and
    /// templates/parts/bracket.py are the example) or a project's (the tools
    /// in mech/tools/, the example kept in mech/tools/tests/example/, since
    /// the project's own part.cs has replaced it).
    private string Scaffold()
    {
        var mech = Path.Combine(_dir, "mech");
        var tools = Directory.CreateDirectory(Path.Combine(mech, "tools")).FullName;
        var parts = Directory.CreateDirectory(Path.Combine(mech, "parts")).FullName;
        var templates = Path.GetDirectoryName(Tool("smoke.cs"))!;
        CopyTools(templates, tools);
        var fixture = FindUp("example", "part.cs");
        var (model, geometry) = fixture is not null
            ? (fixture, Path.Combine(Path.GetDirectoryName(fixture)!, "bracket.py"))
            : (Path.Combine(templates, "part.cs"), Path.Combine(templates, "parts", "bracket.py"));
        File.Copy(model, Path.Combine(tools, "part.cs"), overwrite: true);
        File.Copy(geometry, Path.Combine(parts, "bracket.py"));
        foreach (var name in new[] { "requirements.txt", "requirements-fea.txt" })
        {
            var req = Path.Combine(templates, name);
            File.Copy(File.Exists(req) ? req : Path.Combine(templates, "..", name), Path.Combine(mech, name));
        }
        // without a solver to use, the example's load goes: solving it would
        // install one, a download no test should start
        if (PacFea() is null)
        {
            var part = Path.Combine(tools, "part.cs");
            var src = File.ReadAllText(part);
            var none = System.Text.RegularExpressions.Regex.Replace(src, @"\bLoads =\s*\[.*?\n\s*\],", "Loads = [],", System.Text.RegularExpressions.RegexOptions.Singleline);
            Assert.NotEqual(src, none);
            File.WriteAllText(part, none);
        }
        return mech;
    }

    private static string? PacFea() => Environment.GetEnvironmentVariable("PAC_FEA_PYTHON") is { Length: > 0 } py ? py : null;

    private static string? Pac()
    {
        var py = Environment.GetEnvironmentVariable("PAC_PYTHON");
        if (string.IsNullOrEmpty(py))
            return null;
        // set but unusable is a mistake, not a skip: the live tests would pass without running
        if (!Path.IsPathRooted(py))
            throw new InvalidOperationException($"PAC_PYTHON={py} is not an absolute path (the tests run from their output folder): give the full path, or unset it to skip the live tests");
        if (!File.Exists(py))
            throw new InvalidOperationException($"PAC_PYTHON={py} does not exist (no venv yet?): create it, or unset PAC_PYTHON to skip the live tests");
        return py;
    }

    private static Task<(int Rc, string Stdout, string Stderr)> Tool(string mech, string name) =>
        Run(Path.Combine(mech, "tools", name + ".cs"));

    /// The tool next to the templates: templates/ in the plugin, the
    /// tests' parent folder in a project (mech/tools/tests/).
    private static string Tool(string file)
    {
        var path = FindUp("templates", file) ?? FindUp("", file);
        Assert.True(path is not null, $"{file} not found above {AppContext.BaseDirectory}");
        return path!;
    }

    private static Task<(int Rc, string Stdout, string Stderr)> Run(string tool, params string[] args) => RunWith(tool, [], args);

    private static async Task<(int Rc, string Stdout, string Stderr)> RunWith(string tool, Dictionary<string, string> env, params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var (k, v) in env)
            psi.Environment[k] = v;
        psi.ArgumentList.Add("run");
        psi.ArgumentList.Add(tool);
        if (args.Length > 0)
            psi.ArgumentList.Add("--");
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdoutTask = p.StandardOutput.ReadToEndAsync();
        var stderrTask = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        return (p.ExitCode, await stdoutTask, await stderrTask);
    }

    /// Walk up from the test assembly until <paramref name="dir"/>/<paramref name="file"/> exists.
    private static string? FindUp(string dir, string file)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null)
        {
            var cand = Path.Combine(d.FullName, dir, file);
            if (File.Exists(cand))
                return cand;
            d = d.Parent;
        }
        return null;
    }

    private static bool DotnetOnPath()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("dotnet", "--version")
            { UseShellExecute = false, RedirectStandardOutput = true });
            return p is not null;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
}
