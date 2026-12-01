using Pipeline;
using Xunit;

namespace Pipeline.Tests;

/// pipeline.cs: globs, include closures, WriteIfChanged, and the runner's
/// staleness on a scratch project whose "tools" are simulated (the Exec hook),
/// so no stage compiles anything. Shared by pcb-as-code and 3dpart-as-code
/// (canonical copy: electronics-skills/shared/PipelineTests.cs).
public class PipelineTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pipeline-" + Guid.NewGuid().ToString("N")[..8]);

    public PipelineTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string P(string rel) => Path.Combine(_root, rel);

    private void Put(string rel, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(P(rel))!);
        File.WriteAllText(P(rel), text);
    }

    private string Get(string rel) => File.ReadAllText(P(rel));

    [Theory]
    [InlineData("pcb/*.kicad_sch", "pcb/a.kicad_sch", true)]
    [InlineData("pcb/*.kicad_sch", "pcb/x/a.kicad_sch", false)]
    [InlineData("pcb/lib/**", "pcb/lib/x.pretty/y.kicad_mod", true)]
    [InlineData("pcb/lib/**", "pcb/library", false)]
    [InlineData("**/part.cs", "part.cs", true)]
    [InlineData("**/part.cs", "mech/tools/part.cs", true)]
    [InlineData("mech/build/r?.png", "mech/build/r1.png", true)]
    [InlineData("PCB/A.KICAD_SCH", "pcb/a.kicad_sch", true)]
    public void Glob_matchesWithinAndAcrossFolders(string glob, string path, bool match) =>
        Assert.Equal(match, Glob.Matches(glob, path));

    [Fact]
    public void Glob_expandsSortedAndSkipsDotAndBuildFolders()
    {
        Put("pcb/b.kicad_sch", "");
        Put("pcb/a.kicad_sch", "");
        Put("pcb/lib/s.pretty/f.kicad_mod", "");
        Put("pcb/lib/.cache/junk", "");
        Put("pcb/lib/obj/junk", "");
        Assert.Equal(["pcb/a.kicad_sch", "pcb/b.kicad_sch"], Glob.Expand(_root, "pcb/*.kicad_sch"));
        Assert.Equal(["pcb/lib/s.pretty/f.kicad_mod"], Glob.Expand(_root, "pcb/lib/**"));
        Assert.Equal(["pcb/a.kicad_sch"], Glob.Expand(_root, "pcb/a.kicad_sch"));
        Assert.Empty(Glob.Expand(_root, "pcb/none.kicad_sch"));
        Assert.Empty(Glob.Expand(_root, "nowhere/**"));
    }

    [Fact]
    public void Includes_followsIncludeLinesTransitivelyAndSurvivesCycles()
    {
        Put("t/a.cs", "#:sdk Microsoft.NET.Sdk\n#:include b.cs\n#:include ../shared/c.cs\nConsole.WriteLine();\n");
        Put("t/b.cs", "#:include a.cs\nnamespace B;\n");
        Put("shared/c.cs", "namespace C;\n");
        var got = Includes.Closure(P("t/a.cs")).Select(f => Path.GetRelativePath(_root, f).Replace('\\', '/')).ToList();
        Assert.Equal(["t/a.cs", "t/b.cs", "shared/c.cs"], got);
    }

    [Fact]
    public void WriteIfChanged_keepsTheFileWhenTheResultIsTheSame()
    {
        var f = P("out/x.txt");
        Assert.True(Files.WriteIfChanged(f, "one"));
        var t = DateTime.UtcNow.AddHours(-1);
        File.SetLastWriteTimeUtc(f, t);
        Assert.False(Files.WriteIfChanged(f, "one"));
        Assert.Equal(t, File.GetLastWriteTimeUtc(f));
        Assert.True(Files.WriteIfChanged(f, "two"));
        Assert.Equal("two", File.ReadAllText(f));
        Assert.Single(Directory.GetFiles(P("out")));
        Assert.Empty(Directory.GetDirectories(P("out"))); // no scratch folder left
    }

    [Fact]
    public void WriteIfChanged_comparesAfterTheNormalizer()
    {
        var f = P("out/y.txt");
        Directory.CreateDirectory(P("out"));
        File.WriteAllText(f, "HELLO");
        var t = DateTime.UtcNow.AddHours(-1);
        File.SetLastWriteTimeUtc(f, t);
        void Upper(string tmp) => File.WriteAllText(tmp, File.ReadAllText(tmp).ToUpperInvariant());
        Assert.False(Files.WriteIfChanged(f, "hello", Upper));
        Assert.Equal(t, File.GetLastWriteTimeUtc(f));
    }

    // A two-stage scratch project: "a" uppercases in.txt into mid.txt, "b"
    // copies mid.txt's length into out.txt. The tools exist (their include
    // closure is an input) but are simulated.
    private (Runner R, List<string> Ran, StringWriter Log) Project(Func<Stage, int>? fail = null)
    {
        Put("tools/a.cs", "#:include lib.cs\n");
        Put("tools/b.cs", "");
        Put("tools/lib.cs", "namespace L;\n");
        if (!File.Exists(P("in.txt")))
            Put("in.txt", "abc");
        var plan = new Plan(_root, ".stamps",
        [
            new("a", "tools/a.cs") { Inputs = ["in.txt"], Outputs = ["build/mid.txt"] },
            new("b", "tools/b.cs") { Inputs = ["build/mid.txt"], Outputs = ["out/*.txt"], Gate = @"PROBLEMS: 0\b" },
        ]);
        var ran = new List<string>();
        var log = new StringWriter();
        var r = new Runner(plan, log)
        {
            Exec = (s, tool, cwd) =>
            {
                ran.Add(s.Name);
                if (fail?.Invoke(s) is { } rc && rc != 0)
                    return (rc, "boom\nPROBLEMS: 1\n");
                if (s.Name == "a")
                    Put("build/mid.txt", Get("in.txt").ToUpperInvariant());
                else
                    Put("out/len.txt", Get("build/mid.txt").Length.ToString());
                return (0, "PROBLEMS: 0\n");
            },
        };
        return (r, ran, log);
    }

    [Fact]
    public void Runner_runsEverythingOnceThenNothing()
    {
        var (r, ran, _) = Project();
        Assert.All(r.Status(), s => Assert.NotNull(s.Reason));
        Assert.Equal(0, r.Make());
        Assert.Equal(["a", "b"], ran);
        Assert.Equal("3", Get("out/len.txt"));
        ran.Clear();
        Assert.Equal(0, r.Make());
        Assert.Empty(ran);
        Assert.All(r.Status(), s => Assert.Null(s.Reason));
    }

    [Fact]
    public void Runner_aStageThatWritesNoneOfItsOutputsWarnsAndStaysFresh()
    {
        Put("tools/a.cs", "");
        Put("in.txt", "abc");
        var plan = new Plan(_root, ".stamps",
            [new("a", "tools/a.cs") { Inputs = ["in.txt"], Outputs = ["build/none/*.txt"] }]);
        var ran = new List<string>();
        var log = new StringWriter();
        var r = new Runner(plan, log) { Exec = (s, tool, cwd) => { ran.Add(s.Name); return (0, ""); } };
        Assert.Equal(0, r.Make());
        Assert.Contains("wrote none of its Outputs (build/none/*.txt)", log.ToString());
        Assert.Null(r.Status()[0].Reason);
        ran.Clear();
        Assert.Equal(0, r.Make());
        Assert.Empty(ran);
    }

    [Fact]
    public void Runner_aChangedGateArgumentOrOutputMakesTheStageStale()
    {
        Put("tools/a.cs", "");
        Put("in.txt", "abc");
        Runner R(string gate, params string[] args) => new(new Plan(_root, ".stamps",
            [new("a", "tools/a.cs") { Inputs = ["in.txt"], Args = args, Gate = gate }]), new StringWriter())
            { Exec = (s, tool, cwd) => (0, "PROBLEMS: 0\n") };
        Assert.Equal(0, R(@"PROBLEMS: 0\b", "x").Make());
        Assert.Null(R(@"PROBLEMS: 0\b", "x").Status()[0].Reason);
        Assert.Equal("arguments, gate, outputs or folder changed", R(@"PROBLEMS: 0", "x").Status()[0].Reason);
        Assert.Equal("arguments, gate, outputs or folder changed", R(@"PROBLEMS: 0\b", "y").Status()[0].Reason);
        var withOutput = new Runner(new Plan(_root, ".stamps",
            [new("a", "tools/a.cs") { Inputs = ["in.txt"], Args = ["x"], Gate = @"PROBLEMS: 0\b", Outputs = ["build/*.txt"] }]), new StringWriter());
        Assert.Equal("arguments, gate, outputs or folder changed", withOutput.Status()[0].Reason);
        var withCwd = new Runner(new Plan(_root, ".stamps",
            [new("a", "tools/a.cs") { Inputs = ["in.txt"], Args = ["x"], Gate = @"PROBLEMS: 0\b", Cwd = "tools" }]), new StringWriter());
        Assert.Equal("arguments, gate, outputs or folder changed", withCwd.Status()[0].Reason);
    }

    [Fact]
    public void Runner_stopsWhereTheOutputsCameOutTheSame()
    {
        var (r, ran, _) = Project();
        r.Make();
        ran.Clear();
        Put("in.txt", "xyz"); // a re-runs; mid.txt changes; b re-runs
        Assert.Equal("in.txt changed", r.Reason(r.Status()[0].Stage));
        Assert.Equal("after a", r.Status()[1].Reason);
        r.Make();
        Assert.Equal(["a", "b"], ran);
        ran.Clear();
        Put("in.txt", "XYZ"); // a re-runs, but mid.txt is the same: b stays fresh
        r.Make();
        Assert.Equal(["a"], ran);
    }

    [Fact]
    public void Runner_seesToolIncludesAndHandEditedOutputs()
    {
        var (r, ran, _) = Project();
        r.Make();
        ran.Clear();
        Put("tools/lib.cs", "namespace L2;\n");
        Assert.Equal("tools/lib.cs changed", r.Status()[0].Reason);
        r.Make();
        ran.Clear();
        Put("out/len.txt", "99");
        Assert.Equal("output out/len.txt edited", r.Status()[1].Reason);
        File.Delete(P("out/len.txt"));
        Assert.Equal("output out/len.txt missing", r.Status()[1].Reason);
        r.Make();
        Assert.Equal(["b"], ran);
        Assert.Equal("3", Get("out/len.txt"));
    }

    [Fact]
    public void Runner_failedGateStopsTheRunAndLeavesTheStageStale()
    {
        Project();
        var plan = new Plan(_root, ".stamps",
        [
            new("a", "tools/a.cs") { Inputs = ["in.txt"], Outputs = ["build/mid.txt"], Gate = @"PROBLEMS: 0\b" },
        ]);
        var log = new StringWriter();
        var r = new Runner(plan, log) { Exec = (_, _, _) => { Put("build/mid.txt", "x"); return (0, "PROBLEMS: 2\n"); } };
        Assert.Equal(1, r.Make());
        Assert.Contains("FAILED: a: gate", log.ToString());
        Assert.Equal("never run", r.Status()[0].Reason);
        Assert.True(File.Exists(P(".stamps/a.log")));
    }

    [Fact]
    public void Runner_failingExitStopsBeforeLaterStages()
    {
        var (r, ran, log) = Project(fail: s => s.Name == "a" ? 3 : 0);
        Assert.Equal(1, r.Make());
        Assert.Equal(["a"], ran);
        Assert.Contains("FAILED: a: exit 3", log.ToString());
        Assert.Contains("  | boom", log.ToString());
    }

    [Fact]
    public void Runner_onlyAndForceSelectStages()
    {
        var (r, ran, _) = Project();
        r.Make(only: new HashSet<string> { "a" });
        Assert.Equal(["a"], ran);
        ran.Clear();
        r.Make();
        Assert.Equal(["b"], ran);
        ran.Clear();
        r.Make(force: new HashSet<string> { "all" });
        Assert.Equal(["a", "b"], ran);
    }

    [Fact]
    public void Runner_upstreamIsInferredFromOutputsAndInputs()
    {
        var (r, _, _) = Project();
        var b = r.Status()[1].Stage;
        Assert.Equal(["a"], r.Upstream(b).Select(s => s.Name));
        Assert.Empty(r.Upstream(r.Status()[0].Stage));
    }

    [Fact]
    public void Make_statusPrintsStaleStagesAndACount()
    {
        Project();
        var plan = new Plan(_root, ".stamps",
        [
            new("a", "tools/a.cs") { Inputs = ["in.txt"], Outputs = ["build/mid.txt"], Cost = Cost.Slow },
        ]);
        var o = new StringWriter();
        Assert.Equal(0, Make.Run(["--status"], plan, o));
        Assert.Contains("STALE: a (never run) [slow]", o.ToString());
        Assert.Contains("STALE STAGES: 1", o.ToString());
        o = new StringWriter();
        Assert.Equal(2, Make.Run(["--only", "nope"], plan, o));
        Assert.Contains("unknown stage(s): nope", o.ToString());
        Assert.Equal(2, Make.Run(["--bogus"], plan, new StringWriter()));
    }

    [Fact]
    public void Make_listAndDryRunRunNothingAndAMissingDownstreamIsSkipped()
    {
        Project();
        var plan = new Plan(_root, ".stamps",
        [
            new("a", "tools/a.cs") { Inputs = ["in.txt"], Outputs = ["build/mid.txt"], Gate = @"PROBLEMS: 0\b" },
            new("b", "tools/b.cs") { Args = ["--x"], Inputs = ["build/mid.txt"], Cost = Cost.Slow },
        ])
        { Downstream = ["mech/tools/make.cs"] };   // not there: skipped, never an error
        var o = new StringWriter();
        Assert.Equal(0, Make.Run(["--list"], plan, o));
        var list = o.ToString();
        Assert.Contains("a: dotnet run tools/a.cs", list);
        Assert.Contains("b: dotnet run tools/b.cs -- --x [slow]", list);
        Assert.Contains("  after: a", list);
        Assert.Contains("  inputs: in.txt, tools/a.cs, tools/lib.cs", list);
        Assert.Contains(@"  gate: /PROBLEMS: 0\b/", list);
        o = new StringWriter();
        Assert.Equal(0, Make.Run(["--dry-run"], plan, o));
        Assert.Contains("would run: a (never run)", o.ToString());
        Assert.Contains("would run: b (never run) [slow]", o.ToString());
        Assert.DoesNotContain("downstream:", o.ToString());
        Assert.False(File.Exists(P("build/mid.txt")));   // nothing ran
        o = new StringWriter();
        Assert.Equal(0, Make.Run(["--status"], plan, o));
        Assert.Contains("STALE STAGES: 2", o.ToString());
    }

    [Fact]
    public void Make_statusCountsADownstreamThatCannotReportAsStale()
    {
        Project();
        var plan = new Plan(_root, ".stamps", []) { Downstream = ["mech/tools/make.cs"] };
        // a downstream make.cs that does not compile: its --status prints no count
        Put("mech/tools/make.cs", "this is not C#\n");
        var o = new StringWriter();
        Assert.Equal(0, Make.Run(["--status"], plan, o));
        Assert.Contains("STALE: mech/tools/make.cs (its --status exited", o.ToString());
        Assert.Contains("STALE STAGES: 1", o.ToString());
    }

    [Fact]
    public void Make_statusSumsADownstreamCountAndRelaysItsRunningMake()
    {
        Project();
        var plan = new Plan(_root, ".stamps", []) { Downstream = ["mech/tools/make.cs"] };
        Put("mech/tools/make.cs", "System.Console.WriteLine(\"STALE: x (y changed)\");" + "\n"
            + "System.Console.WriteLine(\"NESTED STALE: 2\");" + "\n");
        var o = new StringWriter();
        Assert.Equal(0, Make.Run(["--status"], plan, o));
        Assert.Contains("STALE: x (y changed)", o.ToString());
        Assert.Contains("STALE STAGES: 2", o.ToString());
        Put("mech/tools/make.cs", "System.Console.WriteLine(\"MAKE RUNNING (pid 1)\");" + "\n"
            + "System.Console.WriteLine(\"  sim/make.cs: MAKE RUNNING (pid 2)\");" + "\n");   // relayed from its own downstream
        o = new StringWriter();
        Assert.Equal(0, Make.Run(["--status"], plan, o));
        Assert.Contains("  mech/tools/make.cs: MAKE RUNNING (pid 1)", o.ToString());
        Assert.Contains("  mech/tools/make.cs: sim/make.cs: MAKE RUNNING (pid 2)", o.ToString());
        Assert.Contains("STALE STAGES: 0", o.ToString());
    }

    [Fact]
    public void Make_aLiveLockMakesStatusReportARunningMake()
    {
        Project();
        var plan = new Plan(_root, ".stamps", [new("a", "tools/a.cs")]);
        // a pid that is alive and not ours: a child that waits on its stdin
        // (git hash-object --stdin, which needs no repository) until the test closes it
        var psi = new System.Diagnostics.ProcessStartInfo("git", "hash-object --stdin")
            { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
        System.Diagnostics.Process child;
        try { child = System.Diagnostics.Process.Start(psi)!; }
        catch (System.ComponentModel.Win32Exception) { return; }   // no git
        using (child)
        {
            Put(".stamps/make.lock", child.Id.ToString());
            var o0 = new StringWriter();
            Make.Run(["--status"], plan, o0);
            Assert.Contains($"MAKE RUNNING (pid {child.Id})", o0.ToString());
            child.StandardInput.Close();
            child.StandardOutput.ReadToEnd();
            child.WaitForExit();
        }
        var o = new StringWriter();
        o = new StringWriter();
        Make.Run(["--status"], plan, o); // the child is gone: the lock is stale
        Assert.Contains("STALE STAGES: 1", o.ToString());
    }

    [Fact]
    public void Stamp_damagedFileCountsAsNoStamp()
    {
        Put(".stamps/x.json", "{ not json");
        Assert.Null(Stamp.Load(P(".stamps/x.json")));
        Put(".stamps/y.json", "{ \"a\": 1, \"a\": 2 }");   // a key written twice
        Assert.Null(Stamp.Load(P(".stamps/y.json")));
        Assert.Null(Stamp.Load(P(".stamps/none.json")));
    }

    [Fact]
    public void Runner_rejectsDuplicateStageNames() =>
        Assert.Throws<ArgumentException>(() => new Runner(new Plan(_root, ".s", [new("a", "x.cs"), new("A", "y.cs")])));
}
