using Mech;
using Xunit;

namespace Part3dAsCode.Tests;

/// out/ is written only when a deliverable's content changes: a STEP file is
/// compared without OpenCASCADE's timestamp, entity numbering and colour
/// order (Deliverables.StepCanonical), any other file byte for byte.
public class DeliverablesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "part3dascode-out-" + Guid.NewGuid().ToString("N")[..8]);

    public DeliverablesTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    // a box face and two coloured solids, as OCC writes them: `stamp` in the
    // header, entities numbered from `n`, and the colours attached to the
    // solids `first` and `second` (equivalent instances) in that order
    static string Step(string stamp, int n, string first, string second, string red = "1.,0.,0.") => $"""
        ISO-10303-21;
        HEADER;
        FILE_DESCRIPTION(('Open CASCADE Model'),'2;1');
        FILE_NAME('Open CASCADE Shape Model','{stamp}',('Author'),(
            'Open CASCADE'),'Open CASCADE STEP processor 8.0','build123d',
          'Unknown');
        FILE_SCHEMA(('AUTOMOTIVE_DESIGN {"{"} 1 0 10303 214 1 1 1 1 {"}"}'));
        ENDSEC;
        DATA;
        #{n} = CARTESIAN_POINT('',(0.,0.,0.));
        #{n + 1} = CARTESIAN_POINT('',(10.,0.,0.));
        #{n + 2} = MANIFOLD_SOLID_BREP('',#{n});
        #{n + 3} = MANIFOLD_SOLID_BREP('',#{n + 1});
        #{n + 4} = STYLED_ITEM('color',(#{n + 6}),#{n + (first == "a" ? 2 : 3)});
        #{n + 5} = STYLED_ITEM('color',(#{n + 7}),
            #{n + (second == "a" ? 2 : 3)});
        #{n + 6} = PRESENTATION_STYLE_ASSIGNMENT((#{n + 8}));
        #{n + 7} = PRESENTATION_STYLE_ASSIGNMENT((#{n + 9}));
        #{n + 8} = COLOUR_RGB('',{red});
        #{n + 9} = COLOUR_RGB('',0.,0.,1.);
        ENDSEC;
        END-ISO-10303-21;

        """;

    [Fact]
    public void StepCanonical_ignoresTheClockTheNumberingAndTheColourOrder()
    {
        var a = Deliverables.StepCanonical(Step("2026-11-30T20:35:01", 10, "a", "b"));
        Assert.Equal(a, Deliverables.StepCanonical(Step("2026-12-01T11:32:58", 10, "a", "b")));
        Assert.Equal(a, Deliverables.StepCanonical(Step("2026-12-01T11:32:58", 500, "a", "b").Replace("\n", "\r\n")));
        Assert.Equal(a, Deliverables.StepCanonical(Step("2026-12-01T11:32:58", 10, "b", "a")));
    }

    [Fact]
    public void StepCanonical_seesAGeometryOrAColourChange()
    {
        var a = Deliverables.StepCanonical(Step("2026-11-30T20:35:01", 10, "a", "b"));
        Assert.NotEqual(a, Deliverables.StepCanonical(Step("2026-11-30T20:35:01", 10, "a", "b").Replace("(10.,0.,0.)", "(10.5,0.,0.)")));
        Assert.NotEqual(a, Deliverables.StepCanonical(Step("2026-11-30T20:35:01", 10, "a", "b", red: "0.,1.,0.")));
    }

    [Fact]
    public void Publish_leavesTheSameContentAloneAndReplacesAChange()
    {
        var step = Path.Combine(_dir, "part.step");
        var fresh = Path.Combine(_dir, "fresh.step");
        File.WriteAllText(step, Step("2026-11-30T20:35:01", 10, "a", "b"));
        File.WriteAllText(fresh, Step("2026-12-01T11:32:58", 40, "b", "a"));
        var before = File.ReadAllBytes(step);
        Assert.False(Deliverables.Publish(fresh, step));
        Assert.Equal(before, File.ReadAllBytes(step));

        File.WriteAllText(fresh, Step("2026-12-01T11:32:58", 40, "b", "a").Replace("(10.,0.,0.)", "(12.,0.,0.)"));
        Assert.True(Deliverables.Publish(fresh, step));
        Assert.Equal(File.ReadAllBytes(fresh), File.ReadAllBytes(step));

        // any other file: byte for byte, and a missing one is written
        var stl = Path.Combine(_dir, "sub", "part.stl");
        var freshStl = Path.Combine(_dir, "fresh.stl");
        File.WriteAllBytes(freshStl, [1, 2, 3]);
        Assert.True(Deliverables.Publish(freshStl, stl));
        Assert.False(Deliverables.Publish(freshStl, stl));
        File.WriteAllBytes(freshStl, [1, 2, 4]);
        Assert.True(Deliverables.Publish(freshStl, stl));
    }
}
