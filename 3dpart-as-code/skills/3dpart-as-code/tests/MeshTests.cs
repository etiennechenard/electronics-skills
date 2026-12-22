using System.Globalization;
using System.Text;
using Mesh;
using Xunit;
using static Part3dAsCode.Tests.TestMeshes;

namespace Part3dAsCode.Tests;

public class MeshTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "part3dascode-mesh-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void ClosedBox_isClean()
    {
        var r = MeshCheck.Analyze(MeshOf(Box(0, 0, 0, 10, 20, 30)));
        Assert.Empty(r.Problems());
        Assert.Equal(12, r.Triangles);
        Assert.Equal(1, r.Shells);
        Assert.Equal(6000, r.Volume, 6);
        Assert.Equal(2 * (200 + 300 + 600), r.Area, 6);
        Assert.Equal(new V3(10, 20, 30), r.Bounds.Size);
    }

    [Fact]
    public void OpenBox_reportsOpenEdges()
    {
        var tris = Box(0, 0, 0, 10, 10, 10);
        tris.RemoveRange(2, 2);   // the top
        var r = MeshCheck.Analyze(MeshOf(tris));
        Assert.Equal(4, r.OpenEdges);
        Assert.Contains(r.Problems(), p => p.Contains("open edges"));
    }

    [Fact]
    public void Moved_shiftsEveryVertex()
    {
        var s = MeshOf([new Tri(new(0, 0, 0), new(1, 0, 0), new(0, 1, 0))]);
        var m = s.Moved(new V3(5, 0, 10));
        Assert.Equal(new V3(5, 0, 10), m.Tris[0].A);
        Assert.Equal(new V3(6, 0, 10), m.Tris[0].B);
        Assert.Equal(new V3(5, 1, 10), m.Tris[0].C);
    }

    [Fact]
    public void TwoBoxes_areTwoShells()
    {
        var r = MeshCheck.Analyze(MeshOf([.. Box(0, 0, 0, 5, 5, 5), .. Box(10, 0, 0, 5, 5, 5)]));
        Assert.Equal(2, r.Shells);
        Assert.Contains(r.Problems(), p => p.Contains("2 shells"));
    }

    [Fact]
    public void OneFlippedFace_isMisoriented_allFlipped_isInsideOut()
    {
        var tris = Box(0, 0, 0, 10, 10, 10);
        tris[0] = Flip(tris[0]);
        Assert.Contains(MeshCheck.Analyze(MeshOf(tris)).Problems(), p => p.Contains("wound opposite"));
        var inside = MeshCheck.Analyze(MeshOf(Box(0, 0, 0, 10, 10, 10).Select(Flip)));
        Assert.Equal(0, inside.MisorientedEdges);
        Assert.Contains(inside.Problems(), p => p.Contains("not positive"));
    }

    [Fact]
    public void Degenerate_andNonManifold_areReported()
    {
        var tris = Box(0, 0, 0, 10, 10, 10);
        tris.Add(new(new(0, 0, 0), new(5, 0, 0), new(10, 0, 0)));   // zero area
        Assert.Contains(MeshCheck.Analyze(MeshOf(tris)).Problems(), p => p.Contains("degenerate"));
        // a fin sharing the box's bottom-front edge: three faces on one edge
        var fin = Box(0, 0, 0, 10, 10, 10);
        fin.Add(new(new(0, 0, 0), new(10, 0, 0), new(5, -5, 0)));
        Assert.True(MeshCheck.Analyze(MeshOf(fin)).NonManifoldEdges > 0);
    }

    [Fact]
    public void BinaryAndAscii_loadTheSameMesh()
    {
        var box = MeshOf(Box(1, 2, 3, 4, 5, 6));
        var bin = Path.Combine(_dir, "b.stl");
        Directory.CreateDirectory(_dir);
        box.Save(bin);
        var w = new StringBuilder("solid t\n");
        foreach (var t in box.Tris)
        {
            w.Append("facet normal 0 0 0\nouter loop\n");
            foreach (var v in new[] { t.A, t.B, t.C })
                w.Append(string.Create(CultureInfo.InvariantCulture, $"vertex {v.X} {v.Y} {v.Z}\n"));
            w.Append("endloop\nendfacet\n");
        }
        w.Append("endsolid t\n");
        var ascii = Temp(_dir, "a.stl", w.ToString());
        var a = Stl.Load(ascii);
        var b = Stl.Load(bin);
        Assert.Equal(12, a.Tris.Count);
        Assert.Equal(a.Tris, b.Tris);
        Assert.Equal(120, b.Volume(), 4);
        Assert.Throws<InvalidDataException>(() => Stl.Load(Temp(_dir, "x.stl", "not a mesh")));
    }

    [Fact]
    public void Envelope_fitsAsIsOrTurned()
    {
        var b = MeshOf(Box(0, 0, 0, 200, 100, 30)).Bounds();
        Assert.True(MeshCheck.FitsEnvelope(b, 220, 120, 50));
        Assert.True(MeshCheck.FitsEnvelope(b, 120, 220, 50));    // turned 90°
        Assert.False(MeshCheck.FitsEnvelope(b, 190, 190, 50));
        Assert.False(MeshCheck.FitsEnvelope(b, 220, 220, 20));   // too tall
    }

    [Fact]
    public void Overhang_countsDownwardFacesAboveTheBed()
    {
        // a box on the bed (its bottom is not overhang) plus a raised slab
        // overhanging it
        var r = MeshCheck.Analyze(MeshOf([.. Box(0, 0, 0, 10, 10, 10), .. Box(-5, 0, 10, 20, 10, 2)]));
        Assert.Equal(200, r.OverhangArea, 6);   // the slab's whole underside (the box's top is hidden, not removed)
        Assert.Equal(0, MeshCheck.Analyze(MeshOf(Box(0, 0, 5, 10, 10, 10))).OverhangArea);
    }

    /// A 30 x 20 x 20 box, hollow, its +x wall `t` thick and the others 3 mm.
    static List<Tri> Hollow(double t) =>
        [.. Box(0, 0, 0, 30, 20, 20), .. Box(3, 3, 3, 27 - t, 14, 14).Select(Flip)];

    [Fact]
    public void Wall_findsTheThinnestAndWhereItIs()
    {
        var w = WallCheck.Measure(MeshOf(Hollow(1.0)), limit: 1.2);
        Assert.Equal(1.0, w.Thinnest!.Value, 6);
        Assert.Equal(29.5, w.At.X, 6);
        Assert.InRange(w.At.Y, 9, 11);   // the middle of the wall, not a corner of it
        Assert.InRange(w.At.Z, 9, 11);
        Assert.Equal(0, w.Lost);
        Assert.InRange(w.ThinArea, 2 * 14 * 14 - 40, 2 * 14 * 14 + 40);   // both faces of the 14 x 14 wall
        w = WallCheck.Measure(MeshOf(Hollow(1.5)), limit: 1.2);
        Assert.Equal(1.5, w.Thinnest!.Value, 6);
        Assert.Equal(0, w.ThinArea);
    }

    [Fact]
    public void Wall_isNotAnEdgeOrAChamfer()
    {
        // a 20 x 20 block with a 3 mm chamfer on every long edge
        var block = MeshOf(Prism(40, (3, 0), (17, 0), (20, 3), (20, 17), (17, 20), (3, 20), (0, 17), (0, 3)));
        Assert.Empty(MeshCheck.Analyze(block).Problems());
        Assert.Equal(20, WallCheck.Measure(block).Thinnest!.Value, 6);
        // a 45 degree wedge: no two faces near parallel but its ends
        Assert.Equal(40, WallCheck.Measure(MeshOf(Prism(40, (0, 0), (20, 0), (0, 20)))).Thinnest!.Value, 6);
    }

    [Fact]
    public void Wall_seesACornerCloseUnderASlope()
    {
        // a square tunnel through a block; its corner is 1.41 mm under a 45
        // degree chamfer, though every pair of parallel faces is 4 mm apart
        var tunnel = Prism(40, (4, 4), (16, 4), (16, 16), (4, 16)).Select(Flip);
        var w = WallCheck.Measure(MeshOf([.. Prism(40, (0, 0), (20, 0), (20, 14), (14, 20), (0, 20)), .. tunnel]), limit: 2);
        Assert.Equal(Math.Sqrt(2), w.Thinnest!.Value, 4);
        Assert.Equal(16.5, w.At.X, 2);
        Assert.Equal(16.5, w.At.Z, 2);
        Assert.True(w.ThinArea > 0);
        // without the chamfer the corner is 4 mm from both sides, like the walls
        w = WallCheck.Measure(MeshOf([.. Prism(40, (0, 0), (20, 0), (20, 20), (0, 20)), .. tunnel]), limit: 2);
        Assert.Equal(4, w.Thinnest!.Value, 6);
        Assert.Equal(0, w.ThinArea);
    }

    [Fact]
    public void Wall_ofARod_isItsDiameter()
    {
        var rod = Prism(30, [.. Enumerable.Range(0, 63).Select(i => (3 * Math.Cos(2 * Math.PI * i / 63), 3 * Math.Sin(2 * Math.PI * i / 63)))]);
        Assert.InRange(WallCheck.Measure(MeshOf(rod)).Thinnest!.Value, 5.98, 6.001);
    }

    [Fact]
    public void Wall_ofACurvedTube_readsItsThickness()
    {
        // 0.1 rad facets, as pac.py writes them
        var w = WallCheck.Measure(MeshOf(Tube(12, 10, 15, 63)));
        Assert.InRange(w.Thinnest!.Value, 1.98, 2.001);
        Assert.Equal(0, w.Lost);
    }

    [Fact]
    public void Wall_ofAnOpenMesh_countsTheRaysThatNeverLeave()
    {
        var tris = Box(0, 0, 0, 10, 10, 10);
        tris.RemoveRange(2, 2);   // the top
        Assert.InRange(WallCheck.Measure(MeshOf(tris)).Lost, 100, 130);   // from the bottom, about one per mm2
    }

    /// A post 10 wide and 23 high with a shelf `reach` out to +x at its top, 20 deep.
    static List<Tri> Shelf(double reach) => Prism(20, (10, 20), (10 + reach, 20), (10 + reach, 23), (0, 23), (0, 0), (10, 0));

    [Fact]
    public void Overhang_isTheLargestSinglePatch_withItsPlace()
    {
        var post = MeshOf([.. Shelf(6), .. Box(0, 0, 40, 5, 5, 5)]);   // a second, smaller one floating above
        Assert.Equal(6 * 20 + 25, MeshCheck.Analyze(post).OverhangArea, 6);
        var o = MeshCheck.LargestOverhang(post, new(0, 0, 1))!.Value;
        Assert.Equal(120, o.Area, 6);
        Assert.Equal(20, o.At.Z, 6);
        Assert.InRange(o.At.X, 10, 16);
        // printed upside down the shelf lies on the bed
        Assert.Null(MeshCheck.LargestOverhang(MeshOf(Shelf(6)), new(0, 0, -1)));
    }

    [Fact]
    public void Overhang_letsAnExact45DegreeChamferPass()
    {
        var at45 = MeshOf(Prism(20, (3, 0), (10, 0), (10, 10), (0, 10), (0, 3)));
        Assert.Null(MeshCheck.LargestOverhang(at45, new(0, 0, 1)));
        Assert.Equal(0, MeshCheck.Analyze(at45).OverhangArea);
        var at50 = MeshOf(Prism(20, (3 * Math.Tan(50 * Math.PI / 180), 0), (10, 0), (10, 10), (0, 10), (0, 3)));
        Assert.True(MeshCheck.LargestOverhang(at50, new(0, 0, 1))!.Value.Area > 60);
    }

    [Fact]
    public void Grams_isTheShellPlusTheFilledRest()
    {
        // a 20 mm cube: 2400 mm2 x 1 mm of shell, 20 % of the other 5600 mm3
        var r = MeshCheck.Analyze(MeshOf(Box(0, 0, 0, 20, 20, 20)));
        Assert.Equal((2400 + 0.2 * 5600) * 1.25 / 1000, MeshCheck.Grams(r, 1.0, 0.2, 1.25), 9);
        // a shell thicker than the part is the part
        Assert.Equal(8 * 1.25, MeshCheck.Grams(r, 5, 0.2, 1.25), 9);
    }
}
