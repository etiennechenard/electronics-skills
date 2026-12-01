// Put copper on a board, then run KiCad's DRC (router.cs has the logic).
// The generator writes the placed, unrouted board to
// pcb/build/<board>.placed.kicad_pcb; this writes pcb/<board>.kicad_pcb, only
// when its content changes.
//
//   dotnet run pcb/tools/route.cs -- <board>            keep the copper of pcb/<board>.kicad_pcb
//                                                       when no pad moved, else FreeRouting
//   dotnet run pcb/tools/route.cs -- <board> --reroute  FreeRouting, up to 8 attempts until clean
//   dotnet run pcb/tools/route.cs -- <board> --from <file.kicad_pcb | git rev>
//                                                       copy another routing with the same pads
//   options: --passes <n> (FreeRouting passes, default 12), --seed <n>
//            (the first attempt's DSN shuffle), --once (one FreeRouting
//            attempt; it always routes, like --reroute)
//
// Keeping the copper turns a change that moves no pad (silk, a value, a
// zone, the title block) into a copy and a refill: seconds, not a routing
// run. FreeRouting's result depends on the DSN's order: each retry shuffles
// it with the next seed; if all 8 attempts fail, change --passes or nudge
// the placement near the failing net. Each attempt is stopped after 2 h
// (Router.FreeRoute's maxSeconds), so a stalled FreeRouting can cost 8 x 2 h:
// --once tries one.
//
// Exit code 0 when the board has no DRC error and nothing unrouted
// (warnings are placement fixes in the generator; export.cs refuses them).
// An attempt that is not clean never replaces pcb/<board>.kicad_pcb: it is
// left in pcb/build/<board>.rejected.kicad_pcb for a look in KiCad.

#:sdk Microsoft.NET.Sdk
#:property TargetFramework=net10.0
#:property NoWarn=CA2266
#:include sexpr.cs
#:include kicad.cs
#:include specctra.cs
#:include boardfile.cs
#:include dsn.cs
#:include router.cs

using System.Diagnostics;
using Kicad;
using PcbFile;
using Routing;

if (args.Length < 1 || args[0].StartsWith('-'))
{
    Console.Error.WriteLine("usage: route.cs <board> [--reroute | --from <file | git rev>] [--passes n] [--seed n] [--once]");
    return 2;
}
var name = args[0];
string? Opt(string o)
{
    int i = Array.IndexOf(args, o);
    if (i < 0)
        return null;
    if (i + 1 >= args.Length || args[i + 1].StartsWith("--"))
    {
        Console.Error.WriteLine($"{o} needs a value");
        Environment.Exit(2);
    }
    return args[i + 1];
}
var l = Layout.Of((string)AppContext.GetData("EntryPointFileDirectoryPath")!);
if (!File.Exists(l.Placed(name)))
{
    Console.Error.WriteLine($"{l.Placed(name)} missing: run the board's generator first");
    return 2;
}
if (!int.TryParse(Opt("--passes") ?? "12", out var passes) || !int.TryParse(Opt("--seed") ?? "0", out var seed))
{
    Console.Error.WriteLine("--passes and --seed take a whole number");
    return 2;
}

if (Opt("--from") is { } from)
    return Keep(from);
if (!args.Contains("--reroute") && !args.Contains("--once"))
{
    if (!File.Exists(l.Routed(name)))
        Console.WriteLine($"{name}: no routed board yet: routing");
    else if (Router.PadsDiffer(Board.Load(l.Placed(name)), Board.Load(l.Routed(name))) is { } why)
        Console.WriteLine($"{name}: {why}: routing");
    else
        return Keep(l.Routed(name));
}
int attempts = args.Contains("--once") ? 1 : 8;
for (int a = 0; a < attempts; a++)
{
    try
    {
        if (Done(Router.FreeRoute(l, name, passes, seed + a)) == 0)
            return 0;
        Console.WriteLine($"{name}: attempt {a + 1} not clean{(a + 1 < attempts ? ", retrying" : "")}");
    }
    catch (Exception e) when (e is TimeoutException || e.Message.StartsWith("FreeRouting produced no SES"))
    {
        // a timeout or no SES fails this attempt only; FreeRouting not
        // installed (FileNotFoundException) ends the run
        Console.WriteLine($"{name}: attempt {a + 1} failed: {e.Message.Split('\n')[0]}{(a + 1 < attempts ? ", retrying" : "")}");
    }
}
return 1;

// copy the routed copper of `src` (a board file or a git revision of
// pcb/<name>.kicad_pcb) onto the placed board
int Keep(string src)
{
    var path = src;
    if (!File.Exists(path))
    {
        Directory.CreateDirectory(l.Build);
        path = Path.Combine(l.Build, $"{name}-from.kicad_pcb");
        string text;
        try
        {
            text = Git(l.Pcb, "show", $"{src}:./{name}.kicad_pcb");   // relative to pcb/
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)   // git failed, or no git
        {
            Console.Error.WriteLine($"--from {src}: no such file, and no git revision holding pcb/{name}.kicad_pcb ({e.Message.Trim()})");
            return 1;
        }
        File.WriteAllText(path, text);
    }
    var board = Board.Load(l.Placed(name));
    var old = Board.Load(path);
    if (Router.PadsDiffer(board, old) is { } why)
    {
        Console.Error.WriteLine($"{name}: cannot keep the copper of {src}: {why}; route it (--reroute)");
        return 1;
    }
    int nt, nv;
    try
    {
        (nt, nv) = Router.CopyCopper(board, old);
    }
    catch (InvalidOperationException e)   // copper on a net the board no longer has
    {
        Console.Error.WriteLine($"{name}: cannot keep the copper of {src}: {e.Message}; route it (--reroute)");
        return 1;
    }
    Console.WriteLine($"{name}: copper kept from {src}: {nt} track segments, {nv} vias");
    return Done(board);
}

// the project's own additions to a routed board go here, before the save
// (GND stitching vias, teardrops): unlocked copper, so a reroute replaces
// it. They must be idempotent: on the keep path the board already carries
// the last run's additions (CopyCopper copied them), so add a via only
// where there is none.
int Done(Board board)
{
    static bool Clean(DrcReport r) => r.Unconnected == 0 && !r.Violations.Any(v => v.Severity == "error");
    var (written, rpt) = Router.Finish(l, name, board, Clean);
    var kinds = rpt.Violations.GroupBy(v => $"{v.Severity} {v.Type}").Select(g => $"{g.Key}: {g.Count()}").ToList();
    Console.WriteLine(Clean(rpt)
        ? $"{name}: {(written ? "wrote" : "unchanged")} {l.Routed(name)}"
        : $"{name}: not clean, {l.Routed(name)} {(File.Exists(l.Routed(name)) ? "left as it was" : "not written")} (this attempt: {l.Rejected(name)}): " +
          "fix the generator's placement, or route it again (--reroute)");
    Console.WriteLine($"  DRC {name}: {rpt.Unconnected} unconnected, " +
                      (kinds.Count > 0 ? "{" + string.Join(", ", kinds) + "}" : "no violations"));
    return Clean(rpt) ? 0 : 1;
}

static string Git(string dir, params string[] a)
{
    var psi = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    psi.ArgumentList.Add("-C");
    psi.ArgumentList.Add(dir);
    foreach (var x in a)
        psi.ArgumentList.Add(x);
    using var p = Process.Start(psi)!;
    var o = p.StandardOutput.ReadToEndAsync();
    var e = p.StandardError.ReadToEndAsync();
    p.WaitForExit();
    return p.ExitCode == 0 ? o.Result : throw new InvalidOperationException($"git {string.Join(" ", a)}: {e.Result}");
}
