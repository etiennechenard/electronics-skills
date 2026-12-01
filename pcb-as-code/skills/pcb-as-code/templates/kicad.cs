// kicad-cli runner plus the three machine-readable gates of the pipeline:
// ERC report, DRC report, and the netlist KiCad exports from a schematic.
//
// Library file for #:include — types only, no top-level statements.

using System.Diagnostics;
using System.Text.Json;
using Sx;

namespace Kicad;

public static class Cli
{
    /// kicad-cli path. The default is the known-good 10.0.7 install; set
    /// the KICAD_CLI environment variable (or assign Exe) to run against a
    /// newer KiCad — then re-run the test suite, whose live kicad-cli
    /// tests verify the new install (the CLI surface and JSON report
    /// formats used here have been stable).
    public static string Exe { get; set; } =
        Environment.GetEnvironmentVariable("KICAD_CLI") ?? @"C:\Program Files\KiCad\10.0\bin\kicad-cli.exe";

    /// Run kicad-cli, return stdout; throw with both streams on failure.
    public static string Run(params string[] args)
    {
        var (rc, stdout, stderr) = Capture(args);
        if (rc != 0)
            throw new InvalidOperationException(
                $"kicad-cli {string.Join(" ", args.Take(3))} failed:\n{stdout}{stderr}");
        return stdout;
    }

    /// Run kicad-cli without throwing; returns (exit code, stdout, stderr).
    public static (int Rc, string Stdout, string Stderr) Capture(params string[] args)
    {
        var psi = new ProcessStartInfo(Exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdoutTask = p.StandardOutput.ReadToEndAsync();
        var stderrTask = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        return (p.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    // The gates the pipeline needs. pcb drc checks the zone fills as saved
    // (no --refill-zones here): route.cs saves the board refilled. The board
    // file on disk is left alone.

    /// `kicad-cli pcb drc --severity-all --format json -o <rpt> <board>` —
    /// writes the JSON report and returns it parsed.
    public static DrcReport Drc(string kicadPcb, string reportPath)
    {
        Run("pcb", "drc", "--severity-all", "--format", "json", "-o", reportPath, kicadPcb);
        return DrcReport.Load(reportPath);
    }

    /// `kicad-cli sch erc --severity-all --format json -o <rpt> <schematic>`
    /// — every error AND every warning counts.
    public static ErcReport Erc(string kicadSch, string reportPath)
    {
        Run("sch", "erc", "--severity-all", "--format", "json", "-o", reportPath, kicadSch);
        return ErcReport.Load(reportPath);
    }

    /// `kicad-cli <kind> upgrade --force <path>`: resave a file KiCad's way
    /// (kind: sch, pcb, sym or fp — fp takes the .pretty folder).
    public static void Upgrade(string kind, string path) => Run(kind, "upgrade", "--force", path);

    /// Save generated KiCad text the way KiCad would (`Upgrade`), but only
    /// when the result differs from the file on disk: a regeneration that
    /// changes nothing leaves the file, its timestamp and git alone. Returns
    /// true when the file was rewritten. The upgrade runs on a copy under the
    /// same name in a scratch folder, next to a copy of the .kicad_pro
    /// beside it when there is one (pcb/<board>.kicad_pro; a placed board
    /// in build/ has none), so KiCad sees that project and its side files
    /// (.kicad_prl) stay out of the way. (pipeline.cs's Files.WriteIfChanged
    /// does the same for any file; this copy keeps kicad.cs free of includes.)
    public static bool SaveIfChanged(string kind, string path, string text)
    {
        path = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(path)!;
        var scratch = Path.Combine(dir, ".~new-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(scratch);
        try
        {
            var tmp = Path.Combine(scratch, Path.GetFileName(path));
            var pro = Path.ChangeExtension(path, ".kicad_pro");
            if (File.Exists(pro) && pro != path)
                File.Copy(pro, Path.Combine(scratch, Path.GetFileName(pro)));
            File.WriteAllText(tmp, text);
            Upgrade(kind, tmp);
            if (File.Exists(path) && File.ReadAllBytes(tmp).AsSpan().SequenceEqual(File.ReadAllBytes(path)))
                return false;
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        finally
        {
            try { Directory.Delete(scratch, recursive: true); } catch (IOException) { }
        }
    }

    /// `kicad-cli pcb render`: a 3D PNG of the board. Side Top looks at the
    /// F face, Bottom at the B face; Front/Back/Left/Right look along the
    /// board's plane (edge-on for a flat board) — a panel board standing in a
    /// case is still rendered Top (its exterior) and Bottom (its interior).
    public static void Render(string kicadPcb, string png, string side = "top", int width = 1600, int height = 1000,
        string quality = "basic")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(png))!);
        Run("pcb", "render", "--side", side, "--width", width.ToString(), "--height", height.ToString(),
            "--quality", quality, "--background", "opaque", "-o", png, kicadPcb);
    }

    /// `kicad-cli pcb export svg` of some layers, one page fitted to the board
    /// (B-side views mirrored so they read as seen from behind). SVG/PDF
    /// exports do not refill zones: export a board whose fills are saved.
    public static void ExportSvg(string kicadPcb, string svg, string layers, bool mirror = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(svg))!);
        string[] a = ["pcb", "export", "svg", "--layers", layers, "--exclude-drawing-sheet", "--page-size-mode", "2", "-o", svg];
        Run([.. a, .. mirror ? new[] { "--mirror" } : [], kicadPcb]);
    }

    /// `kicad-cli sch export netlist -o <out> <schematic>` — returns the
    /// parsed {(ref, pin) -> net} map (leading '/' stripped from hierarchical
    /// net names).
    public static Dictionary<(string Ref, string Pin), string> ExportNetlist(string kicadSch, string outPath)
    {
        Run("sch", "export", "netlist", "-o", outPath, kicadSch);
        return Netlist.Read(outPath);
    }
}

public sealed record DrcViolation(string Severity, string Type, string Description);

public sealed class DrcReport
{
    public required IReadOnlyList<DrcViolation> Violations { get; init; }
    public required int Unconnected { get; init; }

    public static DrcReport Load(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        var v = root.TryGetProperty("violations", out var vs)
            ? vs.EnumerateArray().Select(x => new DrcViolation(
                x.GetProperty("severity").GetString() ?? "",
                x.GetProperty("type").GetString() ?? "",
                x.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "")).ToList()
            : [];
        int unc = root.TryGetProperty("unconnected_items", out var ui) ? ui.GetArrayLength() : 0;
        return new DrcReport { Violations = v, Unconnected = unc };
    }

    /// A board is clean when nothing is unrouted and no violation remains
    /// (optionally tolerating starved-thermal warnings: a pad tied to a
    /// pour's thermal-relief spokes only — usually harmless when the pad
    /// also joins copper elsewhere).
    public bool Clean(bool allowStarvedThermal = false)
    {
        if (Unconnected > 0)
            return false;
        // a starved thermal the board's rules raised to an error is not tolerated
        return Violations.All(v => allowStarvedThermal && v.Type == "starved_thermal" && v.Severity != "error");
    }

    public override string ToString() =>
        $"{Unconnected} unconnected, {Violations.Count} violations: " +
        string.Join(", ", Violations.GroupBy(v => $"{v.Severity} {v.Type}").Select(g => $"{g.Key} x{g.Count()}"));
}

public sealed record ErcViolation(string Severity, string Type, string Description);

public sealed class ErcReport
{
    public required IReadOnlyList<ErcViolation> Violations { get; init; }

    public static ErcReport Load(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var v = doc.RootElement.GetProperty("sheets").EnumerateArray()
            .SelectMany(s => s.TryGetProperty("violations", out var vs) ? vs.EnumerateArray() : Enumerable.Empty<JsonElement>())
            .Select(x => new ErcViolation(
                x.GetProperty("severity").GetString() ?? "",
                x.GetProperty("type").GetString() ?? "",
                x.TryGetProperty("description", out var d) ? d.GetString() ?? "" : ""))
            .ToList();
        return new ErcReport { Violations = v };
    }

    /// ERC is clean only with zero errors AND zero warnings.
    public bool Clean() => Violations.Count == 0;

    public override string ToString() =>
        $"{Violations.Count} violations: " +
        string.Join(", ", Violations.GroupBy(v => $"{v.Severity} {v.Type}").Select(g => $"{g.Key} x{g.Count()}"));
}

/// Reader for the s-expression netlist `kicad-cli sch export netlist` writes.
public static class Netlist
{
    public static Dictionary<(string Ref, string Pin), string> Read(string path)
    {
        var tree = (List<object>)Sexpr.Parse(File.ReadAllText(path));
        var got = new Dictionary<(string, string), string>();
        foreach (var net in Sexpr.FindAll(Sexpr.Find(tree, "nets") ?? [], "net"))
        {
            var name = Sexpr.Find(net, "name")![1].Txt().TrimStart('/');
            foreach (var node in Sexpr.FindAll(net, "node"))
                got[(Sexpr.Find(node, "ref")![1].Txt(), Sexpr.Find(node, "pin")![1].Txt())] = name;
        }
        return got;
    }
}
