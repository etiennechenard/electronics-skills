// The firmware's host tests, as a gate:
//
//   dotnet run pcb/tools/fwtest.cs [-- [--dir firmware] [--env native] [<command> <args>...]]
//
// Runs `pio test -e native` in the firmware folder, or, given one, the
// project's own test command there (a script such as
// test/native/build_native.bat; a .bat or .cmd runs through cmd /c). Reads
// the test summaries (PlatformIO, Unity, or "n checks, m failures" lines)
// and prints `FIRMWARE TEST PROBLEMS: n`: the failures, plus one for a
// non-zero exit with no failure counted, plus one when the summaries count
// no test, or none was printed (a test run that tested nothing is not a
// pass).

#:sdk Microsoft.NET.Sdk
#:property TargetFramework=net10.0
#:property NoWarn=CA2266
#:include pio.cs

using Firmware;

var tools = (string)AppContext.GetData("EntryPointFileDirectoryPath")!;
var root = Path.GetFullPath(Path.Combine(tools, "..", ".."));
var rest = args.ToList();
// options come before the command; everything after it is the command's own
string dir = "firmware", env = "native";
int k = 0;
for (; k + 1 < rest.Count && rest[k] is "--dir" or "--env"; k += 2)
    if (rest[k] == "--dir") dir = rest[k + 1]; else env = rest[k + 1];
rest = rest.Skip(k).ToList();
var fw = Path.GetFullPath(Path.Combine(root, dir));
if (!Directory.Exists(fw))
{
    Console.Error.WriteLine($"no firmware folder {fw}");
    return 2;
}

string exe;
List<string> argv;
if (rest.Count > 0 && rest[0].StartsWith("--"))
{
    Console.Error.WriteLine($"unknown argument {rest[0]}");
    return 2;
}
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
        Console.Error.WriteLine(Pio.Missing);
        return 2;
    }
    (exe, argv) = (pio, ["test", "-e", env]);
}

var (code, output) = Pio.Run(exe, argv, fw);
var r = TestOutput.Parse(output);
int problems = r.Failures
    + (code != 0 && r.Failures == 0 ? 1 : 0)
    + (r.Tests == 0 ? 1 : 0);
Console.WriteLine($"firmware tests: {r.Tests} in {r.Summaries} summar{(r.Summaries == 1 ? "y" : "ies")}, {r.Failures} failed, exit {code}"
    + (r.Summaries == 0 ? " (no test summary found)" : r.Tests == 0 ? " (the summaries count no test)" : ""));
Console.WriteLine($"FIRMWARE TEST PROBLEMS: {problems}");
return problems == 0 ? 0 : 1;
