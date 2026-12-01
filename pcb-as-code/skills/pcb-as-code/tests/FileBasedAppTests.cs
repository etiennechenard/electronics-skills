using System.Text.RegularExpressions;
using System.Diagnostics;
using Xunit;

namespace PcbAsCode.Tests;

/// The templates are consumed two ways: compiled here as plain .cs files,
/// and #:include'd by .NET 10 file-based apps (dotnet run tool.cs) in the
/// project tools. This proves the second path works, in both layouts: the
/// plugin's (templates/ next to tests/) and a project's (the templates flat
/// in pcb/tools/, the suite in pcb/tools/tests/).
public class FileBasedAppTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pcbascode-app-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (!Directory.Exists(_dir))
            return;
        foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories))
            File.SetAttributes(f, FileAttributes.Normal);   // git's objects are read-only
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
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
    public async Task Fabcheck_reportsTheBoardsProblemsAndFails()
    {
        if (!DotnetOnPath())
            return;
        var fab = TestBoards.Temp(_dir, "fab.json", TestBoards.FabJson(DateOnly.FromDateTime(DateTime.Today)));
        TestBoards.Temp(_dir, "t.kicad_pro", TestBoards.Pro);
        var pcb = TestBoards.Temp(_dir, "t.kicad_pcb", TestBoards.Pcb);
        var (rc, stdout, stderr) = await Run(Tool("fabcheck.cs"), fab, pcb);
        Assert.True(rc == 1, $"fabcheck.cs exited {rc}\nstdout: {stdout}\nstderr: {stderr}");
        Assert.Contains("t: 2 errors, 2 silkscreen warnings", stdout);
        Assert.Contains("FAB PROBLEMS: 2", stdout);
    }

    [Fact]
    public async Task Fabcheck_passesACleanFileAndRefusesAMissingOne()
    {
        if (!DotnetOnPath())
            return;
        var fab = TestBoards.Temp(_dir, "fab.json", TestBoards.FabJson(DateOnly.FromDateTime(DateTime.Today)));
        var (rc, stdout, stderr) = await Run(Tool("fabcheck.cs"), fab);
        Assert.True(rc == 0, $"fabcheck.cs exited {rc}\nstdout: {stdout}\nstderr: {stderr}");
        Assert.Contains("FAB PROBLEMS: 0", stdout);
        (rc, _, stderr) = await Run(Tool("fabcheck.cs"), fab, Path.Combine(_dir, "nope.kicad_pcb"));
        Assert.Equal(2, rc);
        Assert.Contains("no such file", stderr);
        var broken = TestBoards.Temp(_dir, "broken.json", "{ \"fab\": ");
        (rc, stdout, _) = await Run(Tool("fabcheck.cs"), broken);
        Assert.Equal(1, rc);
        Assert.Contains("not valid JSON", stdout);
        Assert.Contains("FAB PROBLEMS: 1", stdout);
        // a board cut off mid-file is an error, not a pass
        TestBoards.Temp(_dir, "cut.kicad_pro", TestBoards.Pro);
        var cut = TestBoards.Temp(_dir, "cut.kicad_pcb", TestBoards.Pcb[..(TestBoards.Pcb.Length / 2)]);
        (rc, stdout, _) = await Run(Tool("fabcheck.cs"), fab, cut);
        Assert.Equal(1, rc);
        Assert.Contains("cannot be read", stdout);
        // --max-age: a bad value is a usage error, a check older than it fails
        (rc, _, _) = await Run(Tool("fabcheck.cs"), fab, "--max-age", "soon");
        Assert.Equal(2, rc);
        var old = TestBoards.Temp(_dir, "old.json", TestBoards.FabJson(DateOnly.FromDateTime(DateTime.Today).AddDays(-10)));
        (rc, stdout, _) = await Run(Tool("fabcheck.cs"), old, "--max-age", "5");
        Assert.Equal(1, rc);
        Assert.Contains("10 days ago", stdout);
    }

    [Fact]
    public async Task Make_runsAStaleStageOnceAndReportsStatus()
    {
        if (!DotnetOnPath())
            return;
        var tools = Path.Combine(_dir, "pcb", "tools");
        Directory.CreateDirectory(tools);
        File.Copy(Tool("make.cs"), Path.Combine(tools, "make.cs"));
        File.Copy(Tool("pipeline.cs"), Path.Combine(tools, "pipeline.cs"));
        File.WriteAllText(Path.Combine(tools, "stages.cs"), """
            namespace Pipeline;
            public static class Stages
            {
                public static Plan Plan(string tools) => new(Path.GetFullPath(Path.Combine(tools, "..", "..")), "pcb/.stamps",
                    [new("hello", "pcb/tools/hello.cs") { Inputs = ["in.txt"], Outputs = ["out.txt"], Gate = @"HELLO PROBLEMS: 0\b" }]);
            }
            """);
        File.WriteAllText(Path.Combine(tools, "hello.cs"), """
            File.WriteAllText("out.txt", File.ReadAllText("in.txt").ToUpperInvariant());
            Console.WriteLine("HELLO PROBLEMS: 0");
            """);
        File.WriteAllText(Path.Combine(_dir, "in.txt"), "hi");
        var make = Path.Combine(tools, "make.cs");

        var (rc, stdout, stderr) = await Run(make, "--status");
        Assert.True(rc == 0, $"make.cs --status exited {rc}\nstdout: {stdout}\nstderr: {stderr}");
        Assert.Contains("STALE: hello (never run)", stdout);
        Assert.Contains("STALE STAGES: 1", stdout);

        (rc, stdout, stderr) = await Run(make);
        Assert.True(rc == 0, $"make.cs exited {rc}\nstdout: {stdout}\nstderr: {stderr}");
        Assert.Contains("ok: hello", stdout);
        Assert.Contains("HELLO PROBLEMS: 0", stdout);
        Assert.Equal("HI", File.ReadAllText(Path.Combine(_dir, "out.txt")));

        (rc, stdout, _) = await Run(make, "--status");
        Assert.Contains("STALE STAGES: 0", stdout);
        File.WriteAllText(Path.Combine(_dir, "in.txt"), "ho");
        (rc, stdout, _) = await Run(make, "--status");
        Assert.Contains("STALE: hello (in.txt changed)", stdout);
    }

    [Fact]
    public async Task FwBuild_refusesABadBudgetOrArgument()
    {
        if (!DotnetOnPath() || FindUp("templates", "fwbuild.cs") is null)
            return;
        var tools = Path.Combine(_dir, "pcb", "tools");
        Directory.CreateDirectory(tools);
        foreach (var f in new[] { "pio.cs", "fwbuild.cs" })
            File.Copy(Tool(f), Path.Combine(tools, f));
        var fwbuild = Path.Combine(tools, "fwbuild.cs");
        var (rc, _, stderr) = await Run(fwbuild, "--flash", "NaN");   // would disable the budget
        Assert.Equal(2, rc);
        Assert.Contains("percentage", stderr);
        (rc, _, stderr) = await Run(fwbuild, "--ram", "120");
        Assert.Equal(2, rc);
        (rc, _, stderr) = await Run(fwbuild, "--bogus");
        Assert.Equal(2, rc);
        Assert.Contains("unknown argument --bogus", stderr);
    }

    [Fact]
    public async Task RouteAndExport_keepTheCopperWriteOnlyOnChangeAndGuardAnOrderedRevision()
    {
        if (!DotnetOnPath() || !KicadTests.KiCadInstalled)
            return;
        // the template's example board and revision: in a project, design.cs is the project's
        if (FindUp("templates", "route.cs") is null)
            return;
        var pcb = Path.Combine(_dir, "pcb");
        var tools = Path.Combine(pcb, "tools");
        Directory.CreateDirectory(Path.Combine(pcb, "build"));
        Directory.CreateDirectory(tools);
        foreach (var f in new[] { "sexpr.cs", "design.cs", "kicad.cs", "specctra.cs", "boardfile.cs", "dsn.cs", "fab.cs",
                                  "router.cs", "route.cs", "export.cs" })
            File.Copy(Tool(f), Path.Combine(tools, f));
        var routed = Path.Combine(pcb, "example.kicad_pcb");
        var placed = Path.Combine(pcb, "build", "example.placed.kicad_pcb");
        File.WriteAllText(routed, RouterTests.Routed);
        File.WriteAllText(Path.ChangeExtension(routed, ".kicad_pro"), RouterTests.Pro);
        File.WriteAllText(placed, RouterTests.Placed);
        var route = Path.Combine(tools, "route.cs");
        var export = Path.Combine(tools, "export.cs");

        // same pads: the copper is kept, the board written once, then left alone
        var (rc, stdout, stderr) = await Run(route, "example");
        Assert.True(rc == 0, $"route.cs exited {rc}\nstdout: {stdout}\nstderr: {stderr}");
        Assert.Contains("copper kept from", stdout);
        (rc, _, stderr) = await Run(route, "example", "--passes");   // a flag with no value
        Assert.Equal(2, rc);
        Assert.Contains("--passes needs a value", stderr);
        (rc, _, stderr) = await Run(route, "example", "--passes", "abc");
        Assert.Equal(2, rc);
        Assert.Contains("whole number", stderr);
        (rc, stdout, _) = await Run(route, "example");
        Assert.Equal(0, rc);
        Assert.Contains("unchanged", stdout);

        // export: gates pass (no verify.cs, no fab.json), outputs written once
        File.WriteAllText(Path.Combine(pcb, "example.kicad_sch"), KicadTests.MinimalSchematic);
        (rc, stdout, stderr) = await Run(export);
        Assert.True(rc == 0, $"export.cs exited {rc}\nstdout: {stdout}\nstderr: {stderr}");
        Assert.Contains("schematic pdf: written", stdout);
        Assert.True(File.Exists(Path.Combine(pcb, "schematics", "example.pdf")));
        Assert.Contains("EXPORT OK", stdout);
        Assert.True(File.Exists(Path.Combine(pcb, "gerbers", "example", "manifest.json")));
        Assert.True(File.Exists(Path.Combine(pcb, "gerbers", "example", "example-bom.csv")));
        Assert.True(File.Exists(Path.Combine(pcb, "renders", "example_B.svg")));
        (rc, stdout, _) = await Run(export);
        Assert.Equal(0, rc);
        Assert.Contains("gerbers: unchanged", stdout);
        Assert.Contains("renders: 0 written", stdout);
        Assert.Contains("schematic pdf: unchanged", stdout);
        // a manifest checked out with CRLF line ends is the same manifest
        var mf = Path.Combine(pcb, "gerbers", "example", "manifest.json");
        File.WriteAllText(mf, File.ReadAllText(mf).Replace("\r\n", "\n").Replace("\n", "\r\n"));
        (rc, stdout, _) = await Run(export);
        Assert.Equal(0, rc);
        Assert.Contains("gerbers: unchanged (rev", stdout);
        // a fab file deleted by hand is written again
        var zip = Path.Combine(pcb, "gerbers", "example", "example.zip");
        var map = Directory.GetFiles(Path.Combine(pcb, "gerbers", "example"), "*.pdf").First();   // the drill map, not in the manifest
        File.Delete(zip);
        File.Delete(map);
        (rc, _, _) = await Run(export);
        Assert.Equal(0, rc);
        Assert.True(File.Exists(zip));
        Assert.True(File.Exists(map));
        var bom = Path.Combine(pcb, "gerbers", "example", "example-bom.csv");
        var bomText = File.ReadAllText(bom);
        File.AppendAllText(bom, "hand,edit" + Environment.NewLine);
        (rc, _, _) = await Run(export);
        Assert.Equal(0, rc);
        Assert.Equal(bomText, File.ReadAllText(bom));
        File.Delete(zip);   // a zip replaced by hand, with other entries
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            z.CreateEntry("other.txt");
        (rc, _, _) = await Run(export);
        Assert.Equal(0, rc);
        using (var z = System.IO.Compression.ZipFile.OpenRead(zip))
            Assert.DoesNotContain(z.Entries, e => e.FullName == "other.txt");
        // a placed board whose pads moved since the route: the old routing is not exported
        File.WriteAllText(placed, RouterTests.Placed.Replace("(at 105 105)", "(at 105 106)"));
        (rc, _, stderr) = await Run(export);
        Assert.Equal(1, rc);
        Assert.Contains("does not have the pads", stderr);
        File.WriteAllText(placed, RouterTests.Placed);
        // the last route was rejected (same pads, a DRC error): the old routing is not exported either
        var rejected = Path.Combine(pcb, "build", "example.rejected.kicad_pcb");
        File.WriteAllText(rejected, RouterTests.Routed);
        (rc, _, stderr) = await Run(export);
        Assert.Equal(1, rc);
        Assert.Contains("last route was rejected", stderr);
        (rc, stdout, stderr) = await Run(route, "example");   // an accepted route clears it
        Assert.True(rc == 0, $"route.cs exited {rc}\nstdout: {stdout}\nstderr: {stderr}");
        Assert.False(File.Exists(rejected));

        // a gate that fails refuses the export: nothing written
        var manifest = Path.Combine(pcb, "gerbers", "example", "manifest.json");
        var stamp = File.GetLastWriteTimeUtc(manifest);
        var verify = Path.Combine(tools, "verify.cs");
        File.WriteAllText(verify, "#:sdk Microsoft.NET.Sdk\nConsole.WriteLine(\"TOTAL PROBLEMS: 1\");\nreturn 1;\n");
        (rc, _, stderr) = await Run(export);
        Assert.Equal(1, rc);
        Assert.Contains("verify.cs reports problems", stderr);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(manifest));
        File.Delete(verify);

        // --from a git revision: the copper of the committed board
        if (Git(_dir, "init", "-q") == 0)
        {
            Git(_dir, "add", "pcb/example.kicad_pcb");
            Git(_dir, "-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "-q", "-m", "board");
            (rc, stdout, stderr) = await Run(route, "example", "--from", "HEAD");
            Assert.True(rc == 0, $"route.cs --from HEAD exited {rc}\nstdout: {stdout}\nstderr: {stderr}");
            Assert.Contains("copper kept from HEAD", stdout);
        }
        (rc, _, stderr) = await Run(route, "example", "--from", "pcb/typo.kicad_pcb");
        Assert.Equal(1, rc);
        Assert.Contains("no such file", stderr);

        // rev A ordered, then its copper changes: refused, nothing replaced
        var design = Path.Combine(tools, "design.cs");
        File.WriteAllText(design, File.ReadAllText(design).Replace("new Revision(\"A\", \"2026-01-01\")",
            "new Revision(\"A\", \"2026-01-01\", Ordered: true)"));
        var gerber = Directory.GetFiles(Path.Combine(pcb, "gerbers", "example"), "*F_Cu*").Single();
        var dated = File.GetLastWriteTimeUtc(gerber);
        (rc, stdout, _) = await Run(export);
        Assert.Equal(0, rc);   // same fab files: an ordered revision exports unchanged
        Assert.Contains("manifest updated", stdout);
        Assert.Equal(dated, File.GetLastWriteTimeUtc(gerber));
        Assert.Contains("\"ordered\": true", File.ReadAllText(Path.Combine(pcb, "gerbers", "example", "manifest.json")));
        var before = File.ReadAllText(gerber);
        File.WriteAllText(routed, File.ReadAllText(routed).Replace("(width 0.25)", "(width 0.3)"));
        (rc, stdout, stderr) = await Run(export);
        Assert.Equal(1, rc);
        Assert.Contains("REFUSED: example rev A was ordered", stderr);
        Assert.Equal(before, File.ReadAllText(gerber));

        // a moved pad: --from refuses to copy copper that no longer fits
        File.WriteAllText(placed, RouterTests.Placed.Replace("(at 105 105)", "(at 105 106)"));
        (rc, _, stderr) = await Run(route, "example", "--from", routed);
        Assert.Equal(1, rc);
        Assert.Contains("cannot keep the copper", stderr);
    }

    [Fact]
    public async Task GenPinsAndFwtest_writeTheHeaderOnceAndGateOnTheTestSummary()
    {
        if (!DotnetOnPath())
            return;
        if ((FindUp("templates", "gen_pins.cs") ?? FindUp("", "gen_pins.cs")) is null)
            return;   // a project with no firmware deletes the entry tools
        var pcb = Path.Combine(_dir, "pcb");
        var tools = Path.Combine(pcb, "tools");
        Directory.CreateDirectory(Path.Combine(pcb, "lib"));
        Directory.CreateDirectory(tools);
        foreach (var f in new[] { "sexpr.cs", "pipeline.cs", "firmware.cs", "pio.cs", "gen_pins.cs", "fwtest.cs" })
            File.Copy(Tool(f), Path.Combine(tools, f));
        File.WriteAllText(Path.Combine(pcb, "lib", "proj.kicad_sym"), FirmwareTests.Lib);
        File.WriteAllText(Path.Combine(pcb, "sym-lib-table"),
            "(sym_lib_table (version 7)\n  (lib (name \"proj\")(type \"KiCad\")(uri \"${KIPRJMOD}/lib/proj.kicad_sym\")(options \"\")(descr \"\")))\n");
        // its own design and rules, so the test runs the same in a project
        // whose design.cs and gen_pins.cs are the project's
        File.WriteAllText(Path.Combine(tools, "design.cs"), """
            namespace Design;
            public sealed record Comp(string Ref, string Lib, string Value, string? Fp, IReadOnlyDictionary<string, string> Nets);
            public sealed record Board(string Title, Func<IReadOnlyList<Comp>> Parts);
            public static class DesignModel
            {
                public static readonly IReadOnlyDictionary<string, Board> Boards = new Dictionary<string, Board>
                {
                    ["fw"] = new("fw", () => [new Comp("U1", "proj:MCU", "MCU", null,
                        new Dictionary<string, string> { ["1"] = "MCU_LED", ["5"] = "GND" })]),
                };
            }
            """);
        var genPins = Path.Combine(tools, "gen_pins.cs");
        var settings = File.ReadAllText(genPins);
        settings = Regex.Replace(settings, "const string Board = \"[^\"]*\";", "const string Board = \"fw\";");
        settings = Regex.Replace(settings, "const string Mcu = \"[^\"]*\";", "const string Mcu = \"U1\";");
        settings = Regex.Replace(settings, @"var rules = new PinRules\s*\{.*?\n\};", "var rules = new PinRules { Strip = [\"MCU_\"] };", RegexOptions.Singleline);
        File.WriteAllText(genPins, settings);
        var header = Path.Combine(_dir, "firmware", "include", "pins.h");

        var (rc, stdout, stderr) = await Run(genPins);
        Assert.True(rc == 0, $"gen_pins.cs exited {rc}\nstdout: {stdout}\nstderr: {stderr}");
        Assert.Contains("PIN PROBLEMS: 0", stdout);
        Assert.Contains("#define PIN_LED PA0", File.ReadAllText(header));
        (rc, stdout, _) = await Run(genPins);
        Assert.Equal(0, rc);
        Assert.Contains("unchanged", stdout);

        // a rule naming a net that does not exist is a problem, and no header is written
        var good = File.ReadAllText(header);
        File.WriteAllText(genPins, File.ReadAllText(genPins).Replace("Strip = [\"MCU_\"] }", "Strip = [\"MCU_\"], Arrays = [\"DIO\"] }"));
        (rc, stdout, _) = await Run(genPins);
        Assert.Equal(1, rc);
        Assert.Equal(good, File.ReadAllText(header));
        Assert.Contains("array DIO: no net", stdout);
        Assert.Contains("PIN PROBLEMS: 1", stdout);

        // fwtest runs the project's own test command and reads its summary
        var fwtest = Path.Combine(tools, "fwtest.cs");
        var script = Path.Combine(_dir, "firmware", OperatingSystem.IsWindows() ? "t.bat" : "t.sh");
        void Script(string line) => File.WriteAllText(script, OperatingSystem.IsWindows()
            ? $"@echo off\r\necho {line}\r\n" : $"#!/bin/sh\necho \"{line}\"\n");
        Script("core: 12 checks, 0 failures");
        string[] cmd = OperatingSystem.IsWindows() ? [script] : ["sh", script];
        (rc, stdout, stderr) = await Run(fwtest, cmd);
        Assert.True(rc == 0, $"fwtest.cs exited {rc}\nstdout: {stdout}\nstderr: {stderr}");
        Assert.Contains("FIRMWARE TEST PROBLEMS: 0", stdout);
        Script("core: 12 checks, 2 failures");
        (rc, stdout, _) = await Run(fwtest, cmd);
        Assert.Equal(1, rc);
        Assert.Contains("FIRMWARE TEST PROBLEMS: 2", stdout);
        Script("core: 0 checks, 0 failures");
        (rc, stdout, _) = await Run(fwtest, cmd);
        Assert.Equal(1, rc);
        Assert.Contains("FIRMWARE TEST PROBLEMS: 1", stdout);
        Script("built, nothing run");
        (rc, stdout, _) = await Run(fwtest, cmd);
        Assert.Equal(1, rc);
        Assert.Contains("no test summary found", stdout);
        // the command's own arguments reach it, an option-looking one included
        Script(OperatingSystem.IsWindows() ? "core: %1 checks, 0 failures" : "core: $1 checks, 0 failures");
        (rc, stdout, stderr) = await Run(fwtest, [.. cmd, "7", "--dir", "nope"]);
        Assert.True(rc == 0, $"fwtest.cs exited {rc}\nstdout: {stdout}\nstderr: {stderr}");
        Assert.Contains("firmware tests: 7 in 1 summary", stdout);
        // an unknown option before the command is refused
        (rc, _, _) = await Run(fwtest, ["--bogus"]);
        Assert.Equal(2, rc);
    }

    /// The tool next to the templates: templates/ in the plugin, the
    /// tests' parent folder in a project.
    private static string Tool(string file)
    {
        var path = FindUp("templates", file) ?? FindUp("", file);
        Assert.True(path is not null, $"{file} not found above {AppContext.BaseDirectory}");
        return path!;
    }

    private static async Task<(int Rc, string Stdout, string Stderr)> Run(string tool, params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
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

    /// git in `dir`; -1 when git is not installed.
    private static int Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi)!;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception) { return -1; }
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
