// The firmware's host tests, as a gate:
//
//   dotnet run pcb/tools/fwtest.cs [-- [--dir firmware] [--env native] [<command> <args>...]]
//
// Runs `pio test -e native` in the firmware folder, or, given one, the
// project's own test command there (a script such as
// test/native/build_native.bat; a .bat or .cmd runs through cmd /c). Reads
// the test summaries (PlatformIO, Unity, or "n checks, m failures" lines)
// and prints `FIRMWARE TEST PROBLEMS: n`: the failures, plus one for a
// non-zero exit with no failure counted, plus one when no summary was
// printed at all (a test run that tested nothing is not a pass).

#:sdk Microsoft.NET.Sdk
#:property TargetFramework=net10.0
#:property NoWarn=CA2266
#:include pio.cs

using Firmware;

var tools = (string)AppContext.GetData("EntryPointFileDirectoryPath")!;
var root = Path.GetFullPath(Path.Combine(tools, "..", ".."));
var rest = args.ToList();
string Opt(string name, string def)
{
    int i = rest.IndexOf(name);
    if (i < 0 || i + 1 >= rest.Count) return def;
    var v = rest[i + 1];
    rest.RemoveRange(i, 2);
    return v;
}
var fw = Path.GetFullPath(Path.Combine(root, Opt("--dir", "firmware")));
var env = Opt("--env", "native");
if (!Directory.Exists(fw))
{
    Console.Error.WriteLine($"no firmware folder {fw}");
    return 2;
}

string exe;
List<string> argv;
if (rest.Count > 0)
{
    var cmd = Path.IsPathRooted(rest[0]) || !File.Exists(Path.Combine(fw, rest[0])) ? rest[0] : Path.Combine(fw, rest[0]);
    if (OperatingSystem.IsWindows() && (cmd.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) || cmd.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)))
        (exe, argv) = ("cmd.exe", ["/c", cmd, .. rest.Skip(1)]);
    else
        (exe, argv) = (cmd, [.. rest.Skip(1)]);
}
else
{
    if (Pio.Find() is not { } pio)
    {
        Console.Error.WriteLine("pio not found: install PlatformIO Core (pip install platformio), or set PLATFORMIO_EXE");
        return 2;
    }
    (exe, argv) = (pio, ["test", "-e", env]);
}

var (code, output) = Pio.Run(exe, argv, fw);
var r = TestOutput.Parse(output);
int problems = r.Failures
    + (code != 0 && r.Failures == 0 ? 1 : 0)
    + (r.Summaries == 0 ? 1 : 0);
Console.WriteLine($"firmware tests: {r.Tests} in {r.Summaries} summar{(r.Summaries == 1 ? "y" : "ies")}, {r.Failures} failed, exit {code}"
    + (r.Summaries == 0 ? " (no test summary found)" : ""));
Console.WriteLine($"FIRMWARE TEST PROBLEMS: {problems}");
return problems == 0 ? 0 : 1;
