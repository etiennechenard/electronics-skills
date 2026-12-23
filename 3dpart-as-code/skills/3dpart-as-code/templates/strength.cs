// The STRENGTH gate: every load part.cs declares is solved on its body's STEP
// (pac_fea.py, NGSolve, in its own environment, installed on first use) and
// held against its limits (build/strength.json): how many times the load the
// plastic bears, at how many times it bows, and how far it moves. What has
// not changed since it was solved is not solved again. Refuses a stale build.
//
//   dotnet run mech/tools/strength.cs [-- --mech <dir>]

#:sdk Microsoft.NET.Sdk
#:property TargetFramework=net10.0
#:property NoWarn=CA2266
#:include partmodel.cs
#:include part.cs
#:include mech.cs
#:include stl.cs
#:include checks.cs
#:include fea.cs

using Checks;
using Fea;
using Mech;
using Part;

var l = Layout.Here(args);
var m = PartDesign.Model;
var stale = Gates.Stale(m, l, Gates.BuildOutputs(m, l));
if (stale.Count > 0)
{
    Gates.Report("STALE", stale);
    Console.WriteLine("run build.cs first");
    return 1;
}
List<string> bad;
try
{
    bad = Strength.Solve(m, l, () => Python.EnsureFea(l), Console.WriteLine);
}
catch (Exception e) when (e is InvalidOperationException or FileNotFoundException or System.ComponentModel.Win32Exception)
{
    Gates.Report("STRENGTH", [$"no solver: {e.Message}"]);
    return 1;
}
if (m.Loads.Count == 0)
{
    Console.WriteLine($"{m.Name}: no loads declared, so its strength was not checked");
    return Gates.Report("STRENGTH", []);
}
var lines = new List<string>();
var judged = Strength.Check(m, l, lines);
foreach (var line in lines)
    Console.WriteLine(line);
Console.WriteLine(Strength.Estimate);
// one that could not be solved has already said why
var failed = Gates.Report("STRENGTH", bad.Count > 0 ? [.. bad, .. judged.Where(p => !p.Contains("not solved"))] : judged) > 0;
if (m.Loads.Where(c => lines.Contains($"{Strength.Heading(m, c)}: weak")).Select(c => c.Body).Distinct().ToList() is { Count: > 0 } weak)
    Console.WriteLine($"another way up may bear it: dotnet run mech/tools/orient.cs -- {string.Join(" ", weak)}");
return failed ? 1 : 0;
