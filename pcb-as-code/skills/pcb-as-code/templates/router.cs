// Putting copper on a placed board: keep the routed copper of a board with
// the same pads, or route with FreeRouting; then save, refill and DRC.
// route.cs is the entry tool; this file holds the logic so the tests can
// reach it.
//
// The board files of a project (pcb/ is `Layout.Pcb`):
//   pcb/build/<board>.placed.kicad_pcb  the generator's placed, unrouted board
//   pcb/<board>.kicad_pcb               the routed board (route.cs writes it,
//                                       only when its content changes)
//   pcb/build/<board>-drc.json          route.cs's DRC report (the last attempt's)
//   pcb/build/<board>.rejected.kicad_pcb  an attempt DRC rejected (export
//                                       refuses while it is there)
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
    public string Rejected(string name) => Path.Combine(Build, name + ".rejected.kicad_pcb");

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
        var only = Minus(x, y).Select(p => "+" + p).Concat(Minus(y, x).Select(p => "-" + p)).ToList();
        return $"{only.Count} pad difference(s): {string.Join("; ", only.Take(3))}{(only.Count > 3 ? "; ..." : "")}";
    }

    // a multiset difference: a pad listed twice in one board and once in the other is named
    internal static IEnumerable<string> Minus(List<string> a, List<string> b)
    {
        var left = b.GroupBy(p => p).ToDictionary(g => g.Key, g => g.Count());
        foreach (var p in a)
            if (left.TryGetValue(p, out var n) && n > 0)
                left[p] = n - 1;
            else
                yield return p;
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
    /// tracks and vias kept (sent as fixed wiring), the DSN written without
    /// pours, clearances bumped 15 % (FreeRouting is slightly optimistic vs
    /// KiCad's DRC) and shuffled by `seed` (FreeRouting's result depends on
    /// the order). Imports the SES wires and vias, minus the fixed copper's
    /// echoes and sub-10 um slivers. Returns the routed board, unsaved.
    public static Board FreeRoute(Layout l, string name, int passes, int seed, int maxSeconds = 2 * 3600)
    {
        Directory.CreateDirectory(l.Build);
        var placed = l.Placed(name);
        var dsn = Path.Combine(l.Build, name + ".dsn");
        var ses = Path.Combine(l.Build, name + ".ses");

        var (classes, holeClearance) = Specctra.DsnWriter.Project(Path.ChangeExtension(l.Routed(name), ".kicad_pro"));
        var txt = Specctra.Dsn.BumpClearances(Specctra.DsnWriter.Write(ForDsn(Board.Load(placed)), classes, holeClearance, Path.GetFileName(dsn)));
        if (seed != 0)
            txt = Specctra.Dsn.Shuffle(txt, seed);
        File.WriteAllText(dsn, txt);

        try { Specctra.FreeRouting.Route(dsn, ses, passes, maxSeconds); }
        finally
        {
            foreach (var f in Directory.GetFiles(l.Build, name + "_op*.bin"))   // FreeRouting snapshots, a failed attempt's too
                File.Delete(f);
        }

        var board = Board.Load(placed);
        board.RoutedCopper(drop: true);
        var (wires, vias) = Specctra.Ses.ReadRoutes(ses);
        var (nt, nv) = Import(board, name, wires, vias);
        Console.WriteLine($"{name}: imported {nt} track segments, {nv} vias");
        return board;
    }

    /// The board FreeRouting sees: routed copper dropped (locked tracks and
    /// vias stay, written as fixed wiring), pours dropped (rule areas stay).
    public static Board ForDsn(Board placed)
    {
        placed.RoutedCopper(drop: true);
        placed.Root.RemoveAll(e => e is List<object> x && x[0].Txt() == "zone" && !Board.IsRuleArea(x));
        return placed;
    }

    /// Add the SES routes to `board` (its routed copper dropped): every
    /// wire's segments, minus sub-10 um slivers and echoes of its locked
    /// tracks; every via, minus echoes of its locked vias. Returns the counts.
    public static (int Tracks, int Vias) Import(Board board, string name, IReadOnlyList<Specctra.WireSeg> wires, IReadOnlyList<Specctra.ViaPt> vias)
    {
        // the DSN writes coordinates to six significant digits (dsn.cs), so
        // an echo comes back within 1 um of the locked copper, not on it
        var fixedTracks = board.Items("segment").Where(Board.Locked).Select(t => (A: Board.Xy(t, "start"), B: Board.Xy(t, "end"))).ToList();
        var fixedVias = board.Items("via").Where(Board.Locked).Select(v => Board.Xy(v, "at")).ToList();
        static bool Near((long X, long Y) p, (long X, long Y) q) => Math.Abs(p.X - q.X) <= 1000 && Math.Abs(p.Y - q.Y) <= 1000;
        bool Echo((long X, long Y) a, (long X, long Y) b) =>
            fixedTracks.Any(t => Near(a, t.A) && Near(b, t.B) || Near(a, t.B) && Near(b, t.A));
        var nets = Nets(board);
        int nt = 0, nv = 0;
        foreach (var w in wires)
        {
            if (!nets.Contains(w.Net))
                throw new InvalidOperationException("SES net not on board: " + w.Net);
            for (int i = 0; i + 1 < w.PointsNm.Length; i++)
            {
                var (a, b) = (w.PointsNm[i], w.PointsNm[i + 1]);
                if (Math.Sqrt((double)(a.X - b.X) * (a.X - b.X) + (double)(a.Y - b.Y) * (a.Y - b.Y)) < 10_000 || Echo(a, b))
                    continue;
                board.Add(Board.Segment(a, b, w.WidthNm, w.Layer, w.Net, Uid(name, "route", "track", nt++)));
            }
        }
        foreach (var v in vias)
        {
            if (!nets.Contains(v.Net))
                throw new InvalidOperationException("SES net not on board: " + v.Net);
            if (fixedVias.Any(f => Near(f, (v.XNm, v.YNm))))
                continue;   // a locked via, echoed
            board.Add(Board.Via((v.XNm, v.YNm), v.SizeNm, v.DrillNm, v.Net, Uid(name, "route", "via", nv++)));
        }
        return (nt, nv);
    }

    /// Save the board and refill its zones in a scratch folder holding copies
    /// of the project's .kicad_pro and .kicad_dru (the fill reads their
    /// clearances; a `--save-board` in pcb/ would also rewrite the .kicad_pro
    /// the generator owns), run KiCad's DRC on it into
    /// pcb/build/<name>-drc.json, then replace pcb/<name>.kicad_pcb when
    /// `accept` takes the report (null: always) and the bytes differ. A
    /// rejected board is left in pcb/build/<name>.rejected.kicad_pcb, so a
    /// failed reroute never overwrites the last good routing.
    public static (bool Written, DrcReport Report) Finish(Layout l, string name, Board board, Func<DrcReport, bool>? accept = null)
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
            var rpt = Cli.Drc(tmp, l.DrcReport(name));
            if (accept is not null && !accept(rpt))
            {
                File.Copy(tmp, l.Rejected(name), overwrite: true);
                return (false, rpt);
            }
            File.Delete(l.Rejected(name));   // an earlier attempt's, no longer the latest
            bool same = File.Exists(path) && File.ReadAllBytes(tmp).AsSpan().SequenceEqual(File.ReadAllBytes(path));
            if (!same)
                File.Copy(tmp, path, overwrite: true);
            return (!same, rpt);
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
}
