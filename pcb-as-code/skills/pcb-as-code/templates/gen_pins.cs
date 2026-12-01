// The firmware's pin header, from the design: every GPIO of the MCU, its net
// in design.cs and its name on the MCU's KiCad symbol.
//
//   dotnet run pcb/tools/gen_pins.cs
//
// Writes firmware/include/pins.h (only when it changes) and prints
// `PIN PROBLEMS: n`, exiting 1 when n > 0: a net on two GPIOs, two nets
// with one C name, a rule naming a net or GPIO that does not exist, an
// array with a gap. The header is committed, so `pio run` needs no .NET.
//
// The project's settings are below (project-owned after kickoff, like
// stages.cs): which board and part is the MCU, and how its nets become C
// names. firmware-as-code's references/pins.md explains each rule.

#:sdk Microsoft.NET.Sdk
#:property TargetFramework=net10.0
#:property NoWarn=CA2266
#:include sexpr.cs
#:include design.cs
#:include pipeline.cs
#:include firmware.cs

using Firmware;

// ------------------------------------------------------------------ //
// The project's MCU and rules. Edit these.
// ------------------------------------------------------------------ //
const string Board = "example";
const string Mcu = "U1";
var rules = new PinRules
{
    Strip = ["MCU_"],                       // MCU_LED -> PIN_LED
    Rename = new Dictionary<string, string>(),   // e.g. ["USB_DP"] = "USB_DP"
    Arrays = [],                            // e.g. ["DIO"]: DIO1..DIO8 -> PIN_DIO_LIST
    Extra = new Dictionary<string, string>(),    // e.g. ["HEART"] = "PC13" (on the module)
};
const string Out = "firmware/include/pins.h";
// ------------------------------------------------------------------ //

var tools = (string)AppContext.GetData("EntryPointFileDirectoryPath")!;
var pcbDir = Path.GetFullPath(Path.Combine(tools, ".."));
var root = Path.GetFullPath(Path.Combine(pcbDir, ".."));

PinMap map;
try
{
    map = PinMap.Of(pcbDir, Board, Mcu, rules);
}
catch (Exception e) when (e is InvalidOperationException or FileNotFoundException or KeyNotFoundException or ArgumentException)
{
    Console.Error.WriteLine(e.Message);
    Console.WriteLine("PIN PROBLEMS: 1");
    return 1;
}

foreach (var p in map.Problems)
    Console.WriteLine($"  PROBLEM: {p}");
if (map.Problems.Count == 0)
{
    var written = Header.Write(Path.Combine(root, Out), map);
    Console.WriteLine($"{Out}: {(written ? "wrote" : "unchanged")} ({map.Named.Count()} pins, " +
        $"{map.Arrays.Count} arrays, {map.Spare.Count()} spare)");
}
Console.WriteLine($"PIN PROBLEMS: {map.Problems.Count}");
return map.Problems.Count == 0 ? 0 : 1;
