// Fabrication and review outputs for every board in design.cs, gated.
//
//   dotnet run pcb/tools/export.cs [-- <board>...]
//
// Refused, with nothing written, unless:
//   - KiCad's DRC, run here on each board into pcb/build/<board>-export-drc.json
//     (its own file: <board>-drc.json is route.cs's), finds no error, nothing
//     unrouted and no warning but starved thermals (a silk or text warning is
//     a placement fix in the generator);
//   - verify.cs (when the project has one) and fabcheck.cs (when pcb/fab.json
//     exists) pass;
//   - no fab file of a revision marked Ordered in design.cs changes (the
//     manifest committed at HEAD and the one in place are both checked);
//   - each routed board has the pads of the generator's placed board
//     (pcb/build/<board>.placed.kicad_pcb, when it exists), and its last
//     route was not rejected (no pcb/build/<board>.rejected.kicad_pcb): a
//     route that failed leaves the old routing in place, and it is not
//     exported.
//
// Every output is replaced only when its content changes (date lines
// ignored), so an export of unchanged boards leaves no diff:
//   pcb/gerbers/<board>/   Gerbers, Excellon drill + map, <board>-pos.csv (SMD,
//                          mm, drill-file origin), <board>-bom.csv, <board>.zip
//                          for the fab, manifest.json (Fab.FabManifest)
//   pcb/renders/<board>_F.svg, _B.svg   top and bottom views (B mirrored)
//   pcb/schematics/<board>.pdf          when pcb/<board>.kicad_sch exists
//
// Paths come from this file's location (pcb/tools); run it from anywhere.

#:sdk Microsoft.NET.Sdk
#:property TargetFramework=net10.0
#:property NoWarn=CA2266
#:include sexpr.cs
#:include design.cs
#:include kicad.cs
#:include boardfile.cs
#:include fab.cs

using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Design;
using Fab;
using Kicad;
using Sx;

var tools = (string)AppContext.GetData("EntryPointFileDirectoryPath")!;
var pcbDir = Path.GetFullPath(Path.Combine(tools, ".."));
var root = Path.GetFullPath(Path.Combine(pcbDir, ".."));
var build = Path.Combine(pcbDir, "build");
var scratch = Path.Combine(build, "export");
var boards = args.Length > 0 ? args : [.. DesignModel.Boards.Keys];
if (boards.FirstOrDefault(b => !DesignModel.Boards.ContainsKey(b)) is { } unknown)
{
    Console.Error.WriteLine($"no board {unknown} in design.cs");
    return 2;
}
string Pcb(string b) => Path.Combine(pcbDir, b + ".kicad_pcb");

// ---------------------------------------------------------------- gates
Directory.CreateDirectory(build);
foreach (var b in boards)
{
    var placed = Path.Combine(build, b + ".placed.kicad_pcb");
    if (!File.Exists(Pcb(b)))
    {
        Console.Error.WriteLine($"{b}: no pcb/{b}.kicad_pcb: generate and route it (route.cs {b}), then export");
        return 1;
    }
    if (File.Exists(placed) && !PcbFile.Board.Load(placed).PadSignature().SequenceEqual(PcbFile.Board.Load(Pcb(b)).PadSignature()))
    {
        Console.Error.WriteLine($"{b}: pcb/{b}.kicad_pcb does not have the pads of {placed}: route it (route.cs {b}), then export");
        return 1;
    }
    if (File.Exists(Path.Combine(build, b + ".rejected.kicad_pcb")))
    {
        Console.Error.WriteLine($"{b}: the last route was rejected (pcb/build/{b}.rejected.kicad_pcb): fix it, route again (route.cs {b}), then export");
        return 1;
    }
}
int dirty = 0;
foreach (var b in boards)
{
    var rpt = Cli.Drc(Pcb(b), Path.Combine(build, b + "-export-drc.json"));
    bool clean = rpt.Clean(allowStarvedThermal: true);
    Console.WriteLine($"{b,-12} DRC: {rpt}{(clean ? "" : "  NOT CLEAN")}");
    if (!clean) dirty++;
}
if (dirty > 0)
{
    Console.Error.WriteLine("DRC not clean: fix the generator or reroute (route.cs), then export");
    return 1;
}
if (File.Exists(Path.Combine(tools, "verify.cs")) && Child("pcb/tools/verify.cs") != 0)
{
    Console.Error.WriteLine("verify.cs reports problems: run it and fix them first");
    return 1;
}
var fabJson = Path.Combine(pcbDir, "fab.json");
if (File.Exists(fabJson) && Child("pcb/tools/fabcheck.cs", ["pcb/fab.json", .. boards.Select(b => $"pcb/{b}.kicad_pcb")]) != 0)
{
    Console.Error.WriteLine("fabcheck.cs reports FAB PROBLEMS: run it and fix them first");
    return 1;
}

// -------------------------------------------------------------- outputs
if (Directory.Exists(scratch))
    Directory.Delete(scratch, recursive: true);
// every board's fab folder is exported and judged before any is moved
// into place: one refused board leaves all of them as they were
var place = boards.Select(Gerbers).ToList();
if (place.Any(p => p is null))
    return 1;
foreach (var p in place)
    p!();
foreach (var b in boards)
{
    Renders(b);
    Schematic(b);
}
Directory.Delete(scratch, recursive: true);
Console.WriteLine("EXPORT OK");
return 0;

// The upload zip holds exactly the fab files beside it, entry for entry
// (names and sizes): a zip replaced by hand is written again.
static bool ZipMatches(string zip, string dir, IEnumerable<string> files)
{
    try
    {
        using var z = ZipFile.OpenRead(zip);
        var want = files.Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
        return z.Entries.Count == want.Count
            && z.Entries.All(e => want.Contains(e.FullName) && e.Length == new FileInfo(Path.Combine(dir, e.FullName)).Length);
    }
    catch (InvalidDataException) { return false; }
}

// The fab folder, exported into pcb/build/export/<board>/ and judged by its
// manifest: refused (null) when it changes an ordered revision's fab files;
// else the action that leaves the folder in place alone when its fab files
// match, or swaps it in whole.
Action? Gerbers(string name)
{
    var dst = Path.Combine(pcbDir, "gerbers", name);
    var dir = Path.Combine(scratch, name);
    Directory.CreateDirectory(dir);
    var o = dir + Path.DirectorySeparatorChar;
    Cli.Run("pcb", "export", "gerbers", "--layers", Layers(Pcb(name)), "--subtract-soldermask", "--no-netlist", "-o", o, Pcb(name));
    Cli.Run("pcb", "export", "drill", "--format", "excellon", "--excellon-separate-th",
        "--generate-map", "--map-format", "pdf", "-o", o, Pcb(name));
    Cli.Run("pcb", "export", "pos", "--format", "csv", "--units", "mm", "--side", "both",
        "--smd-only", "--use-drill-file-origin", "-o", Path.Combine(dir, name + "-pos.csv"), Pcb(name));
    File.WriteAllText(Path.Combine(dir, name + "-bom.csv"), Bom(name), new UTF8Encoding(false));
    var files = Directory.GetFiles(dir).Order(StringComparer.Ordinal).ToList();
    using (var z = ZipFile.Open(Path.Combine(dir, name + ".zip"), ZipArchiveMode.Create))
        foreach (var f in files)
            z.CreateEntryFromFile(f, Path.GetFileName(f), CompressionLevel.Optimal);

    var rev = DesignModel.Boards[name].Revision;
    var manifest = FabManifest.Of(dir, name, rev.Rev, rev.Date, rev.Ordered);
    var current = Path.Combine(dst, "manifest.json");
    var (refuse, message) = FabExport.Judge(manifest, AtHead($"pcb/gerbers/{name}/manifest.json"),
        File.Exists(current) ? File.ReadAllText(current) : null);
    if (message is not null)
        (refuse ? Console.Error : Console.Out).WriteLine((refuse ? "REFUSED: " : "warning: ") + message);
    if (refuse)
        return null;
    var json = manifest.ToJson();
    // line ends dropped: a checkout with core.autocrlf writes the committed
    // manifest with CRLF, and that is the same manifest
    var old = File.Exists(current) ? File.ReadAllText(current) : null;
    // a fab file deleted or edited by hand is written again, though the manifest is the same
    bool complete = files.All(f => File.Exists(Path.Combine(dst, Path.GetFileName(f)))) && File.Exists(Path.Combine(dst, name + ".zip"))
        && manifest.Files.All(f => FabManifest.ContentHash(Path.Combine(dst, f.Key)) == f.Value)
        && ZipMatches(Path.Combine(dst, name + ".zip"), dst, files);
    if (complete && old is not null && old.Replace("\r\n", "\n") == json.Replace("\r\n", "\n"))
        return () => Console.WriteLine($"{name,-12} gerbers: unchanged (rev {rev.Rev})");
    // the same fab files under a changed record (Ordered set): only the
    // manifest is rewritten, the files keep their bytes and dates
    if (complete && FabManifest.Parse(old) is { } was && was.Files.Count == manifest.Files.Count
        && was.Files.All(f => manifest.Files.TryGetValue(f.Key, out var h) && h == f.Value))
        return () =>
        {
            File.WriteAllText(current, json);
            Console.WriteLine($"{name,-12} gerbers: unchanged, manifest updated (rev {rev.Rev}{(rev.Ordered ? ", ordered" : "")})");
        };
    return () =>
    {
        File.WriteAllText(Path.Combine(dir, "manifest.json"), json);
        if (Directory.Exists(dst))
            Directory.Delete(dst, recursive: true);
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        Directory.Move(dir, dst);
        Console.WriteLine($"{name,-12} gerbers: {files.Count} fab files written, with the zip and manifest (rev {rev.Rev})");
    };
}

// The board's layer table: every copper layer (inner ones included), masks,
// silk, paste and the outline.
static string Layers(string pcb)
{
    var table = Sexpr.Find((List<object>)Sexpr.Parse(File.ReadAllText(pcb)), "layers");
    var copper = table?.OfType<List<object>>().Select(l => l[1].Txt()).Where(n => n.EndsWith(".Cu")).ToList() ?? [];
    if (copper.Count == 0)
        copper = ["F.Cu", "B.Cu"];
    return string.Join(",", copper.Concat(["F.Mask", "B.Mask", "F.SilkS", "B.SilkS", "F.Paste", "B.Paste", "Edge.Cuts"]));
}

// One line per (value, footprint, MPN, DNP) group, refs in natural order;
// the board's ExtraBom rows (parts with no symbol) after.
static string Bom(string name)
{
    var board = DesignModel.Boards[name];
    var groups = new Dictionary<(string, string, string, string), List<string>>();
    foreach (var c in board.Parts())
    {
        if (c.Ref.StartsWith('#') || !c.InBom || !c.OnBoard)
            continue;
        var key = (c.Value, c.Fp ?? "", c.Fields?.GetValueOrDefault("MPN") ?? "", c.Dnp ? "DNP" : "");
        (groups.TryGetValue(key, out var l) ? l : groups[key] = []).Add(c.Ref);
    }
    var sb = new StringBuilder();
    void Row(params string[] f) => sb.Append(string.Join(",", f.Select(Csv)) + "\r\n");
    Row("Refs", "Qty", "Value", "Footprint", "MPN", "DNP");
    foreach (var (key, refs) in groups.OrderBy(kv => kv.Value.Min(Natural.Comparer)!, Natural.Comparer))
    {
        refs.Sort(Natural.Comparer);
        Row(string.Join(" ", refs), refs.Count.ToString(), key.Item1, key.Item2, key.Item3, key.Item4);
    }
    foreach (var row in board.ExtraBom ?? [])
        Row(row);
    return sb.ToString();
}

static string Csv(string s) =>
    s.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

void Renders(string name)
{
    int written = 0;
    foreach (var (side, layers, mirror) in new[]
             {
                 ("F", "F.Cu,F.Mask,F.SilkS,Edge.Cuts", false),
                 ("B", "B.Cu,B.Mask,B.SilkS,Edge.Cuts", true),
             })
    {
        var svg = Path.Combine(scratch, $"{name}_{side}.svg");
        Cli.ExportSvg(Pcb(name), svg, layers, mirror);
        if (FabExport.Publish(svg, Path.Combine(pcbDir, "renders", $"{name}_{side}.svg")))
            written++;
    }
    Console.WriteLine($"{name,-12} renders: {written} written");
}

void Schematic(string name)
{
    var sch = Path.Combine(pcbDir, name + ".kicad_sch");
    if (!File.Exists(sch))
        return;
    var pdf = Path.Combine(scratch, name + ".pdf");
    Cli.Run("sch", "export", "pdf", "-o", pdf, sch);
    bool w = FabExport.Publish(pdf, Path.Combine(pcbDir, "schematics", name + ".pdf"));
    Console.WriteLine($"{name,-12} schematic pdf: {(w ? "written" : "unchanged")}");
}

// a gate tool, run from the project root (its arguments are root-relative)
int Child(string tool, string[]? toolArgs = null)
{
    var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = root, UseShellExecute = false };
    psi.ArgumentList.Add("run");
    psi.ArgumentList.Add(tool);
    if (toolArgs is { Length: > 0 })
    {
        psi.ArgumentList.Add("--");
        foreach (var a in toolArgs)
            psi.ArgumentList.Add(a);
    }
    using var p = Process.Start(psi)!;
    p.WaitForExit();
    return p.ExitCode;
}

// a file as committed at HEAD (repo-relative to the project root), or null
string? AtHead(string path)
{
    var psi = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var a in new[] { "show", "HEAD:./" + path })
        psi.ArgumentList.Add(a);
    try
    {
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        _ = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        return p.ExitCode == 0 ? o.Result : null;
    }
    catch (System.ComponentModel.Win32Exception) { return null; }   // no git
}

/// Refs in natural order: R2 before R10.
static class Natural
{
    public static readonly Comparer<string> Comparer = Comparer<string>.Create(Compare);

    static int Compare(string a, string b)
    {
        var (x, y) = (Regex.Split(a, @"(\d+)"), Regex.Split(b, @"(\d+)"));
        for (int i = 0; i < Math.Min(x.Length, y.Length); i++)
        {
            int c = i % 2 == 1 ? long.Parse(x[i]).CompareTo(long.Parse(y[i])) : string.CompareOrdinal(x[i], y[i]);
            if (c != 0)
                return c;
        }
        return x.Length.CompareTo(y.Length);
    }
}
