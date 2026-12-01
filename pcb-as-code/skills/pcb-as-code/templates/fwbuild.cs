// The firmware build, as a gate with a size budget:
//
//   dotnet run pcb/tools/fwbuild.cs [-- [--dir firmware] [--env <env>] [--flash 90] [--ram 80]]
//
// Runs `pio run` (all environments, or -e <env>) in the firmware folder and
// reads its RAM and Flash lines. Prints the usage and
// `FIRMWARE BUILD PROBLEMS: n`: a failed build, a missing size line, or
// flash or RAM use over its budget (in percent of the chip's).

#:sdk Microsoft.NET.Sdk
#:property TargetFramework=net10.0
#:property NoWarn=CA2266
#:include pio.cs

using System.Globalization;
using Firmware;

var tools = (string)AppContext.GetData("EntryPointFileDirectoryPath")!;
var root = Path.GetFullPath(Path.Combine(tools, "..", ".."));
var rest = args.ToList();
string? Opt(string name)
{
    int i = rest.IndexOf(name);
    if (i < 0 || i + 1 >= rest.Count) return null;
    var v = rest[i + 1];
    rest.RemoveRange(i, 2);
    return v;
}
var fw = Path.GetFullPath(Path.Combine(root, Opt("--dir") ?? "firmware"));
var env = Opt("--env");
double flashMax = double.Parse(Opt("--flash") ?? "90", CultureInfo.InvariantCulture);
double ramMax = double.Parse(Opt("--ram") ?? "80", CultureInfo.InvariantCulture);
if (rest.Count > 0 || !Directory.Exists(fw))
{
    Console.Error.WriteLine(rest.Count > 0 ? $"unknown argument {rest[0]}" : $"no firmware folder {fw}");
    return 2;
}
if (Pio.Find() is not { } pio)
{
    Console.Error.WriteLine("pio not found: install PlatformIO Core (pip install platformio), or set PLATFORMIO_EXE");
    return 2;
}

var (code, output) = Pio.Run(pio, env is null ? ["run"] : ["run", "-e", env], fw);
var problems = new List<string>();
if (code != 0)
    problems.Add($"pio run failed (exit {code})");
var (ram, flash) = Pio.ParseSize(output);
foreach (var (u, max, what) in new[] { (flash, flashMax, "Flash"), (ram, ramMax, "RAM") })
{
    if (u is null)
    {
        if (code == 0) problems.Add($"no {what} line in pio's output");
        continue;
    }
    Console.WriteLine(FormattableString.Invariant($"{u}, budget {max:0} %"));
    if (u.Percent > max)
        problems.Add(FormattableString.Invariant($"{what} at {u.Percent:0.0} % is over its {max:0} % budget"));
}
foreach (var p in problems)
    Console.WriteLine($"  PROBLEM: {p}");
Console.WriteLine($"FIRMWARE BUILD PROBLEMS: {problems.Count}");
return problems.Count == 0 ? 0 : 1;
