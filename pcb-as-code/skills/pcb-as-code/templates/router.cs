// Putting copper on a placed board: keep the routed copper of a board with
// the same pads, or route with FreeRouting; then save, refill and DRC.
// route.cs is the entry tool; this file holds the logic so the tests can
// reach it.
//
// The board files of a project (pcb/ is `Layout.Pcb`):
//   pcb/build/<board>.placed.kicad_pcb  the generator's placed, unrouted board
//   pcb/<board>.kicad_pcb               the routed board (route.cs writes it,
//                                       only when its content changes)
//   pcb/build/<board>-drc.json          route.cs's DRC report
//
// Library file for #:include — types only, no top-level statements.

using System.Security.Cryptography;
using System.Text;
using Kicad;
using PcbFile;
using Sx;

namespace Routing;

/// Where a project's boards live.
public sealed record Layout(string Pcb)
{
    public string Build => Path.Combine(Pcb, "build");
    public string Routed(string name) => Path.Combine(Pcb, name + ".kicad_pcb");
    public string Placed(string name) => Path.Combine(Build, name + ".placed.kicad_pcb");
    public string DrcReport(string name) => Path.Combine(Build, name + "-drc.json");

    /// pcb/ of the tool at `toolsDir` (pcb/tools).
    public static Layout Of(string toolsDir) => new(Path.GetFullPath(Path.Combine(toolsDir, "..")));
}

public static class Router
{
    /// Null when both boards have the same copper pads (Board.PadSignature:
    /// ref.pad, net, position, angle, size, drill, layers), else the first
    /// differences: "+" pads only in `a`, "-" pads only in `b`.
    public static string? PadsDiffer(Board a, Board b)
    {
        var (x, y) = (a.PadSignature(), b.PadSignature());
        if (x.SequenceEqual(y))
            return null;
        var only = x.Except(y).Select(p => "+" + p).Concat(y.Except(x).Select(p => "-" + p)).ToList();
        return $"{only.Count} pad difference(s): {string.Join("; ", only.Take(3))}{(only.Count > 3 ? "; ..." : "")}";
    }

    /// Net names a board knows: its pads', pours' and copper's.
    public static HashSet<string> Nets(Board b) =>
        b.Footprints.SelectMany(fp => fp.Pads).Select(p => p.Net).OfType<string>()
            .Concat(b.Root.OfType<List<object>>().Where(e => e[0].Txt() is "zone" or "segment" or "via" or "arc")
                .Select(Board.NetOf))
            .Where(n => n != "").ToHashSet();

    /// Replace `onto`'s routed (unlocked) copper with `from`'s: tracks, arcs
    /// and vias, matched by net name. Locked copper (a generator's own
    /// wiring) stays. Copper on placeholder nets (unconnected-*) is dropped.
    /// Throws when `from` has copper on a net `onto` does not know. Check the
    /// pads first (PadsDiffer): copper only fits a board with the same pads.
    public static (int Tracks, int Vias) CopyCopper(Board onto, Board from)
    {
        onto.RoutedCopper(drop: true);
        var nets = Nets(onto);
        int nt = 0, nv = 0;
        foreach (var c in from.RoutedCopper())
        {
            var net = Board.NetOf(c);
            if (net.StartsWith("unconnected-"))
                continue;
            if (!nets.Contains(net))
                throw new InvalidOperationException($"net {net} of the routed copper is not on the board");
            onto.Add(c);
            if (c[0].Txt() == "via") nv++; else nt++;
        }
        return (nt, nv);
    }

    /// FreeRouting on the placed board: its routed copper dropped, locked
    /// tracks kept (sent as fixed wires), the DSN written without vias and
    /// pours, clearances bumped 15 % (FreeRouting is slightly optimistic vs
    /// KiCad's DRC) and shuffled by `seed` (FreeRouting's result depends on
    /// the order). Imports the SES wires and vias, minus the fixed tracks'
    /// copies and sub-10 um slivers. Returns the routed board, unsaved.
    public static Board FreeRoute(Layout l, string name, int passes, int seed, int maxSeconds = 2 * 3600)
    {
        Directory.CreateDirectory(l.Build);
        var placed = l.Placed(name);
        var dsn = Path.Combine(l.Build, name + ".dsn");
        var ses = Path.Combine(l.Build, name + ".ses");

        var board = Board.Load(placed);
        board.RoutedCopper(drop: true);
        var fixedTracks = board.Items("segment").Select(t => Key(Board.Xy(t, "start"), Board.Xy(t, "end"))).ToHashSet();

        var prep = Board.Load(placed);
        prep.RoutedCopper(drop: true);
        prep.Root.RemoveAll(e => e is List<object> x && (x[0].Txt() == "via" || x[0].Txt() == "zone" && !Board.IsRuleArea(x)));
        var (classes, holeClearance) = Specctra.DsnWriter.Project(Path.ChangeExtension(l.Routed(name), ".kicad_pro"));
        var txt = Specctra.Dsn.BumpClearances(Specctra.DsnWriter.Write(prep, classes, holeClearance, Path.GetFileName(dsn)));
        if (seed != 0)
            txt = Specctra.Dsn.Shuffle(txt, seed);
        File.WriteAllText(dsn, txt);

        Specctra.FreeRouting.Route(dsn, ses, passes, maxSeconds);
        foreach (var f in Directory.GetFiles(l.Build, name + "_op*.bin"))   // FreeRouting snapshots
            File.Delete(f);

        var (wires, vias) = Specctra.Ses.ReadRoutes(ses);
        var nets = Nets(board);
        int nt = 0, nv = 0;
        foreach (var w in wires)
        {
            if (!nets.Contains(w.Net))
                throw new InvalidOperationException("SES net not on board: " + w.Net);
            for (int i = 0; i + 1 < w.PointsNm.Length; i++)
            {
                var (a, b) = (w.PointsNm[i], w.PointsNm[i + 1]);
                if (Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) < 10_000 || fixedTracks.Contains(Key(a, b)))
                    continue;
                board.Add(Board.Segment(a, b, w.WidthNm, w.Layer, w.Net, Uid(name, "route", "track", nt++)));
            }
        }
        foreach (var v in vias)
        {
            if (!nets.Contains(v.Net))
                throw new InvalidOperationException("SES net not on board: " + v.Net);
            board.Add(Board.Via((v.XNm, v.YNm), v.SizeNm, v.DrillNm, v.Net, Uid(name, "route", "via", nv++)));
        }
        Console.WriteLine($"{name}: imported {nt} track segments, {nv} vias");
        return board;
    }

    /// Save the board and refill its zones in a scratch folder holding copies
    /// of the project's .kicad_pro and .kicad_dru (the fill reads their
    /// clearances; a `--save-board` in pcb/ would also rewrite the .kicad_pro
    /// the generator owns), replace pcb/<name>.kicad_pcb only when the bytes
    /// differ, then run KiCad's DRC into pcb/build/<name>-drc.json.
    public static (bool Written, DrcReport Report) Finish(Layout l, string name, Board board)
    {
        Directory.CreateDirectory(l.Build);
        var path = l.Routed(name);
        var dir = Path.Combine(l.Build, name + ".routing");
        if (Directory.Exists(dir))
            Directory.Delete(dir, recursive: true);
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var ext in new[] { ".kicad_pro", ".kicad_dru" })
                if (File.Exists(Path.ChangeExtension(path, ext)))
                    File.Copy(Path.ChangeExtension(path, ext), Path.Combine(dir, name + ext));
            var tmp = Path.Combine(dir, name + ".kicad_pcb");
            board.Save(tmp);
            Cli.Run("pcb", "drc", "--refill-zones", "--save-board", "--format", "json", "-o", Path.Combine(dir, "fill.json"), tmp);
            bool same = File.Exists(path) && File.ReadAllBytes(tmp).AsSpan().SequenceEqual(File.ReadAllBytes(path));
            if (!same)
                File.Copy(tmp, path, overwrite: true);
            return (!same, Cli.Drc(path, l.DrcReport(name)));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    /// A deterministic UUID (name-based, SHA-1, RFC 4122 version 5 layout) of
    /// the key's parts: the same routing gets the same uuids, so a re-import
    /// leaves no diff.
    public static string Uid(params object[] key)
    {
        var h = SHA1.HashData(Encoding.UTF8.GetBytes("pcb-as-code:" + string.Join(":", key)));
        h[6] = (byte)((h[6] & 0x0F) | 0x50);
        h[8] = (byte)((h[8] & 0x3F) | 0x80);
        var x = Convert.ToHexString(h, 0, 16).ToLowerInvariant();
        return $"{x[..8]}-{x[8..12]}-{x[12..16]}-{x[16..20]}-{x[20..32]}";
    }

    /// A track's end points, order-free.
    static ((long, long), (long, long)) Key((long X, long Y) a, (long X, long Y) b) =>
        a.X < b.X || a.X == b.X && a.Y <= b.Y ? (a, b) : (b, a);
}
