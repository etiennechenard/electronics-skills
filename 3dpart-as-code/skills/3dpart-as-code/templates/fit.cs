// The FIT gate: pac.py measures every declared clearance, insertion sweep
// and joint on the built STEPs (build/fit.json); each must show no overlap
// and at least its gap. Each clearance that names its fit is also judged on
// a tight, a usual and a loose printer, and each clip on whether it breaks,
// goes in, holds and has room to bend (SNAP PROBLEMS, printed first and only
// when part.cs has Snaps). Refuses to judge a stale build.
//
//   dotnet run mech/tools/fit.cs [-- --mech <dir>]

#:sdk Microsoft.NET.Sdk
#:property TargetFramework=net10.0
#:property NoWarn=CA2266
#:property Optimize=true
#:include partmodel.cs
#:include part.cs
#:include mech.cs
#:include stl.cs
#:include checks.cs
#:include snap.cs

using Checks;
using Mech;
using Part;
using Snaps;

var l = Layout.Here(args);
var m = PartDesign.Model;
var stale = Gates.Stale(m, l, Gates.BuildOutputs(m, l));
if (stale.Count > 0)
{
    Gates.Report("STALE", stale);
    Console.WriteLine("run build.cs first");
    return 1;
}
if (!m.HasFitChecks)
{
    // an empty report all the same: make.cs's fit stage declares it as
    // its output, and a missing one would keep the stage stale
    Directory.CreateDirectory(l.Build);
    File.WriteAllText(l.FitReport, "{\"clearances\": [], \"sweeps\": [], \"joints\": []}\n");
    Console.WriteLine($"{m.Name}: no clearances, sweeps or joints declared");
    return Gates.Report("FIT", []);
}
var request = SnapGate.Request(m, l);
try
{
    var r = Python.Fit(l, Python.Find(l), request);
    Console.Write(r.Stdout);
    if (r.Rc != 0)
    {
        Console.Write(r.Stderr);
        return Gates.Report("FIT", [$"pac.py fit failed (exit {r.Rc})"]) > 0 ? 1 : 0;
    }
}
catch (Exception e) when (e is InvalidOperationException or FileNotFoundException or System.ComponentModel.Win32Exception)
{
    Console.WriteLine(e.Message);
    return Gates.Report("FIT", ["no Python environment"]) > 0 ? 1 : 0;
}
var printed = new List<string>();
Gates.PrintedFits(m, printed);
foreach (var line in printed)
    Console.WriteLine(line);
var clips = 0;
if (m.Snaps.Count > 0)
{
    var found = new List<string>();
    var bad = SnapGate.Check(m, l, found);
    foreach (var line in found)
        Console.WriteLine(line);
    Console.WriteLine(SnapGate.Estimate);
    clips = Gates.Report("SNAP", bad);
}
// make.cs reads the exit code before the FIT line, so a clip fails this stage too
return Gates.Report("FIT", Gates.Fit(m, l)) + clips > 0 ? 1 : 0;
