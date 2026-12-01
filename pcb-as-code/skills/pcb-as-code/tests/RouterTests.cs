using PcbFile;
using Routing;
using Xunit;

namespace PcbAsCode.Tests;

/// router.cs: the keep-the-copper test, the copper copy, the deterministic
/// uuids, and (live, with KiCad) the write-only-on-change finish.
public class RouterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pcbascode-route-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    /// A 10 mm board in KiCad 10's format: J1's two pads on N1 joined by one
    /// routed track. DRC-clean.
    internal const string Routed = """
        (kicad_pcb
          (version 20260206)
          (generator "pcbnew")
          (generator_version "10.0")
          (general (thickness 1.6) (legacy_teardrops no))
          (paper "A4")
          (layers
            (0 "F.Cu" signal) (2 "B.Cu" signal)
            (13 "F.Paste" user) (15 "B.Paste" user)
            (5 "F.SilkS" user "F.Silkscreen") (7 "B.SilkS" user "B.Silkscreen")
            (1 "F.Mask" user) (3 "B.Mask" user)
            (25 "Edge.Cuts" user)
            (31 "F.CrtYd" user "F.Courtyard") (29 "B.CrtYd" user "B.Courtyard"))
          (footprint "T:Two" (layer "F.Cu") (uuid "00000000-0000-0000-0000-000000000102") (at 105 105)
            (property "Reference" "J1" (at 0 -2 0) (layer "F.SilkS") (hide yes) (uuid "00000000-0000-0000-0000-000000000103")
              (effects (font (size 1 1) (thickness 0.15))))
            (property "Value" "" (at 0 0 0) (layer "F.Fab") (uuid "00000000-0000-0000-0000-000000000107")
              (effects (font (size 1.27 1.27))))
            (property "Datasheet" "" (at 0 0 0) (layer "F.Fab") (hide yes) (uuid "00000000-0000-0000-0000-000000000108")
              (effects (font (size 1.27 1.27))))
            (property "Description" "" (at 0 0 0) (layer "F.Fab") (hide yes) (uuid "00000000-0000-0000-0000-000000000109")
              (effects (font (size 1.27 1.27))))
            (attr smd)
            (pad "1" smd rect (at -3 0) (size 1 1) (layers "F.Cu" "F.Paste" "F.Mask") (net "N1") (uuid "00000000-0000-0000-0000-000000000104"))
            (pad "2" smd rect (at 3 0) (size 1 1) (layers "F.Cu" "F.Paste" "F.Mask") (net "N1") (uuid "00000000-0000-0000-0000-000000000105")))
          (segment (start 102 105) (end 108 105) (width 0.25) (layer "F.Cu") (net "N1") (uuid "00000000-0000-0000-0000-000000000106"))
          (gr_rect (start 100 100) (end 110 110) (stroke (width 0.1) (type solid)) (fill no) (layer "Edge.Cuts")
            (uuid "00000000-0000-0000-0000-000000000101"))
          (embedded_fonts no)
        )
        """;

    /// Its project: the made-up T: library is not installed, so the library
    /// checks are off.
    internal const string Pro = """
        { "board": { "design_settings": { "rule_severities": {
            "lib_footprint_issues": "ignore", "lib_footprint_mismatch": "ignore" } } } }
        """;

    /// The same board placed, with no copper.
    internal static string Placed => Routed.Replace(
        """(segment (start 102 105) (end 108 105) (width 0.25) (layer "F.Cu") (net "N1") (uuid "00000000-0000-0000-0000-000000000106"))""", "");

    [Fact]
    public void PadsDiffer_nullForTheSamePads_namesAMovedPad()
    {
        Assert.Null(Router.PadsDiffer(TestBoards.Load(Placed), TestBoards.Load(Routed)));
        var moved = Router.PadsDiffer(TestBoards.Load(Placed.Replace("(at 105 105)", "(at 105 106)")), TestBoards.Load(Routed));
        Assert.NotNull(moved);
        Assert.Contains("+J1.1|N1", moved);
        var renamed = Router.PadsDiffer(TestBoards.Load(Placed.Replace("(net \"N1\") (uuid \"00000000-0000-0000-0000-000000000105\")",
            "(net \"N2\") (uuid \"00000000-0000-0000-0000-000000000105\")")), TestBoards.Load(Routed));
        Assert.Contains("+J1.2|N2", renamed);
    }

    [Fact]
    public void PadsDiffer_ignoresTheOrderPadLayersAreWrittenIn()
    {
        // kicad-cli upgrade writes F.Mask before F.Paste
        var upgraded = Routed.Replace("(layers \"F.Cu\" \"F.Paste\" \"F.Mask\")", "(layers \"F.Cu\" \"F.Mask\" \"F.Paste\")");
        Assert.NotEqual(Routed, upgraded);
        Assert.Null(Router.PadsDiffer(TestBoards.Load(Placed), TestBoards.Load(upgraded)));
    }

    [Fact]
    public void CopyCopper_copiesTheRoutedCopperAndKeepsTheLockedTracks()
    {
        // TestBoards.Pcb: two locked tracks (A), one routed track and a via (B)
        var from = TestBoards.Load();
        var onto = TestBoards.Load();
        onto.RoutedCopper(drop: true);
        Assert.Equal((1, 1), Router.CopyCopper(onto, from));
        Assert.Equal(2, onto.RoutedCopper().Count);
        Assert.Equal(2, onto.Items("segment").Count(Board.Locked));
    }

    [Fact]
    public void CopyCopper_dropsPlaceholderNetsAndRefusesAnUnknownNet()
    {
        var placeholder = TestBoards.Load(TestBoards.Pcb.Replace(
            "(width 0.25) (layer \"F.Cu\") (net \"B\")", "(width 0.25) (layer \"F.Cu\") (net \"unconnected-(J9-Pad1)\")"));
        Assert.Equal((0, 1), Router.CopyCopper(TestBoards.Load(), placeholder));
        var foreign = TestBoards.Load(TestBoards.Pcb.Replace(
            "(width 0.25) (layer \"F.Cu\") (net \"B\")", "(width 0.25) (layer \"F.Cu\") (net \"ZZ\")"));
        var e = Assert.Throws<InvalidOperationException>(() => Router.CopyCopper(TestBoards.Load(), foreign));
        Assert.Contains("ZZ", e.Message);
    }

    [Fact]
    public void Uid_isStableAndAVersion5Uuid()
    {
        Assert.Equal(Router.Uid("b", "route", "via", 3), Router.Uid("b", "route", "via", 3));
        Assert.NotEqual(Router.Uid("b", "route", "via", 3), Router.Uid("b", "route", "via", 4));
        Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-5[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$", Router.Uid("x"));
    }

    [Fact]
    public void Finish_writesTheBoardOnceThenLeavesItAlone()
    {
        if (!KicadTests.KiCadInstalled) return;
        var l = new Layout(Path.Combine(_dir, "pcb"));
        Directory.CreateDirectory(l.Pcb);
        File.WriteAllText(Path.ChangeExtension(l.Routed("demo"), ".kicad_pro"), Pro);
        var (written, rpt) = Router.Finish(l, "demo", TestBoards.Load(Routed));
        Assert.True(written);
        Assert.True(rpt.Clean(), rpt.ToString());
        var t = DateTime.UtcNow.AddHours(-1);
        File.SetLastWriteTimeUtc(l.Routed("demo"), t);
        (written, _) = Router.Finish(l, "demo", Board.Load(l.Routed("demo")));
        Assert.False(written);
        Assert.Equal(t, File.GetLastWriteTimeUtc(l.Routed("demo")));
        Assert.True(File.Exists(l.DrcReport("demo")));
        Assert.False(Directory.Exists(Path.Combine(l.Build, "demo.routing")));   // scratch folder gone
    }
}
