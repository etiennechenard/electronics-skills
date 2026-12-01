// Checks the tools a hardware project needs before anything is scaffolded:
//
//   dotnet run doctor.cs -- --need pcb,fw,case,sim,visa
//
// Always .NET and git (alone, with no --need); per area: pcb (KiCad 10's
// kicad-cli, Java, FreeRouting), fw (PlatformIO, a host C/C++ compiler for
// the native tests), case (Python), sim (Micro-Cap 12), visa (a VISA
// library). One line per tool, with the fix for each one missing or below
// its hard minimum (a version other than the tested one passes, its line
// naming the tested one), then `DOCTOR PROBLEMS: n`; exits 1 when n > 0, 2
// on a usage error. It installs nothing.

#:sdk Microsoft.NET.Sdk
#:property TargetFramework=net10.0
#:include toolcheck.cs

using Doctor;

var needs = new List<string>();
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--need" && i + 1 < args.Length)
        needs.AddRange(args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    else
    {
        Console.Error.WriteLine($"usage: dotnet run doctor.cs -- --need {string.Join(",", Checks.Areas.Keys)}");
        return 2;
    }
}

List<Func<Result>> checks;
try
{
    checks = Checks.For(needs);
}
catch (ArgumentException e)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}

var results = checks.Select(c => c()).ToList();
foreach (var r in results)
    Console.WriteLine(r);
int problems = results.Count(r => !r.Ok);
Console.WriteLine($"DOCTOR PROBLEMS: {problems}");
return problems == 0 ? 0 : 1;
