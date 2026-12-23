using Mesh;
using PartEdit;
using PartModel;
using Xunit;

namespace Part3dAsCode.Tests;

/// Synthetic meshes and models for the tests.
public static class TestMeshes
{
    /// Two triangles of the quad a-b-c-d, counter-clockwise seen from outside.
    static IEnumerable<Tri> Quad(V3 a, V3 b, V3 c, V3 d) => [new(a, b, c), new(a, c, d)];

    /// An axis-aligned box, wound outwards.
    public static List<Tri> Box(double x0, double y0, double z0, double sx, double sy, double sz)
    {
        V3 P(int i, int j, int k) => new(x0 + i * sx, y0 + j * sy, z0 + k * sz);
        return
        [
            .. Quad(P(0, 0, 0), P(0, 1, 0), P(1, 1, 0), P(1, 0, 0)),   // bottom
            .. Quad(P(0, 0, 1), P(1, 0, 1), P(1, 1, 1), P(0, 1, 1)),   // top
            .. Quad(P(0, 0, 0), P(1, 0, 0), P(1, 0, 1), P(0, 0, 1)),   // front
            .. Quad(P(0, 1, 0), P(0, 1, 1), P(1, 1, 1), P(1, 1, 0)),   // back
            .. Quad(P(0, 0, 0), P(0, 0, 1), P(0, 1, 1), P(0, 1, 0)),   // left
            .. Quad(P(1, 0, 0), P(1, 1, 0), P(1, 1, 1), P(1, 0, 1)),   // right
        ];
    }

    /// The outline (x, z), counter-clockwise seen from the front (-y),
    /// extruded along y from 0 to depth. Its first point must see every other.
    public static List<Tri> Prism(double depth, params (double X, double Z)[] outline)
    {
        V3 P(int i, double y) => new(outline[i % outline.Length].X, y, outline[i % outline.Length].Z);
        var tris = new List<Tri>();
        for (var i = 1; i + 1 < outline.Length; i++)
            tris.AddRange([new(P(0, 0), P(i, 0), P(i + 1, 0)), new(P(0, depth), P(i + 1, depth), P(i, depth))]);
        for (var i = 0; i < outline.Length; i++)
            tris.AddRange(Quad(P(i, 0), P(i, depth), P(i + 1, depth), P(i + 1, 0)));
        return tris;
    }

    /// The same for any outline without holes, cut into triangles by its ears.
    public static List<Tri> Extruded(double depth, params (double X, double Z)[] outline)
    {
        static double Turn((double X, double Z) a, (double X, double Z) b, (double X, double Z) c) => (b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X);
        var tris = new List<Tri>();
        var left = outline.ToList();
        while (left.Count > 2)
        {
            var n = left.Count;
            var i = Enumerable.Range(0, n).First(i =>
            {
                var (a, b, c) = (left[(i + n - 1) % n], left[i], left[(i + 1) % n]);
                return Turn(a, b, c) > 1e-12 && !left.Any(p => p != a && p != b && p != c && Turn(a, b, p) >= 0 && Turn(b, c, p) >= 0 && Turn(c, a, p) >= 0);
            });
            V3 P(int k, double y) => new(left[(k + n) % n].X, y, left[(k + n) % n].Z);
            tris.AddRange([new(P(i - 1, 0), P(i, 0), P(i + 1, 0)), new(P(i - 1, depth), P(i + 1, depth), P(i, depth))]);
            left.RemoveAt(i);
        }
        for (var i = 0; i < outline.Length; i++)
        {
            var (a, b) = (outline[i], outline[(i + 1) % outline.Length]);
            tris.AddRange(Quad(new(a.X, 0, a.Z), new(a.X, depth, a.Z), new(b.X, depth, b.Z), new(b.X, 0, b.Z)));
        }
        return tris;
    }

    /// An upright tube, `n` facets round.
    public static List<Tri> Tube(double outerR, double innerR, double h, int n)
    {
        V3 P(double r, int i, double z) => new(r * Math.Cos(2 * Math.PI * i / n), r * Math.Sin(2 * Math.PI * i / n), z);
        var tris = new List<Tri>();
        for (var i = 0; i < n; i++)
            tris.AddRange(
            [
                .. Quad(P(outerR, i, 0), P(outerR, i + 1, 0), P(outerR, i + 1, h), P(outerR, i, h)),
                .. Quad(P(innerR, i, 0), P(innerR, i, h), P(innerR, i + 1, h), P(innerR, i + 1, 0)),
                .. Quad(P(innerR, i, h), P(outerR, i, h), P(outerR, i + 1, h), P(innerR, i + 1, h)),
                .. Quad(P(innerR, i, 0), P(innerR, i + 1, 0), P(outerR, i + 1, 0), P(outerR, i, 0)),
            ]);
        return tris;
    }

    /// The surface of the filled unit cells of a grid, each `size` mm wide.
    public static List<Tri> Cells(int nx, int ny, int nz, Func<int, int, int, bool> filled, double size = 1)
    {
        bool Is(int x, int y, int z) => x >= 0 && y >= 0 && z >= 0 && x < nx && y < ny && z < nz && filled(x, y, z);
        var tris = new List<Tri>();
        for (var x = 0; x < nx; x++)
            for (var y = 0; y < ny; y++)
                for (var z = 0; z < nz; z++)
                    if (Is(x, y, z))
                    {
                        var sides = Box(x * size, y * size, z * size, size, size, size);
                        (int X, int Y, int Z)[] next = [(0, 0, -1), (0, 0, 1), (0, -1, 0), (0, 1, 0), (-1, 0, 0), (1, 0, 0)];
                        for (var i = 0; i < 6; i++)
                            if (!Is(x + next[i].X, y + next[i].Y, z + next[i].Z))
                                tris.AddRange(sides.Skip(2 * i).Take(2));
                    }
        return tris;
    }

    /// A square block, centred on the y axis, with a round hole through it
    /// along y from 0 to depth. `n` facets round, a multiple of 8.
    public static List<Tri> Bored(double side, double r, double depth, int n = 96)
    {
        V3 In(int i, double y) => new(r * Math.Cos(2 * Math.PI * i / n), y, r * Math.Sin(2 * Math.PI * i / n));
        V3 Out(int i, double y)
        {
            var (c, s) = (Math.Cos(2 * Math.PI * i / n), Math.Sin(2 * Math.PI * i / n));
            var k = side / 2 / Math.Max(Math.Abs(c), Math.Abs(s));
            return new(c * k, y, s * k);
        }
        var tris = new List<Tri>();
        for (var i = 0; i < n; i++)
            tris.AddRange(
            [
                .. Quad(In(i, 0), Out(i, 0), Out(i + 1, 0), In(i + 1, 0)),
                .. Quad(In(i, depth), In(i + 1, depth), Out(i + 1, depth), Out(i, depth)),
                .. Quad(Out(i, 0), Out(i, depth), Out(i + 1, depth), Out(i + 1, 0)),
                .. Quad(In(i, 0), In(i + 1, 0), In(i + 1, depth), In(i, depth)),
            ]);
        return tris;
    }

    /// The worked example's part.cs text: tests/example/part.cs in a
    /// project (where the project's own part.cs has replaced the template),
    /// else templates/part.cs in the plugin.
    public static string ExamplePartText()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            foreach (var rel in new[] { Path.Combine("example", "part.cs"), Path.Combine("templates", "part.cs") })
                if (File.Exists(Path.Combine(d.FullName, rel)))
                    return File.ReadAllText(Path.Combine(d.FullName, rel));
        throw new FileNotFoundException($"no example part.cs above {AppContext.BaseDirectory}");
    }

    /// True when the compiled `Part.PartDesign.Model` is the worked example
    /// (the plugin's layout); in a project it is the project's own model.
    public static bool CompiledModelIsTheExample { get; } = ModelMatches(ExamplePartText());

    static bool ModelMatches(string text)
    {
        var m = Part.PartDesign.Model;
        return m.Params.Select(p => p.Name).Concat(m.Fits.Select(f => f.Name))
            .All(n => Literals.Locate(text, n).Kind != LocateKind.Missing);
    }

    public static Stl MeshOf(IEnumerable<Tri> tris)
    {
        var s = new Stl();
        s.Tris.AddRange(tris);
        return s;
    }

    public static Tri Flip(Tri t) => new(t.A, t.C, t.B);

    public static string Temp(string dir, string name, string text)
    {
        Directory.CreateDirectory(dir);
        var p = Path.Combine(dir, name);
        File.WriteAllText(p, text);
        return p;
    }

    /// A minimal valid model: one box part, one reference.
    public static Model Model(Mode mode = Mode.Design, IReadOnlyList<Param>? ps = null, IReadOnlyList<Measurement>? ms = null) => new()
    {
        Name = "t",
        Mode = mode,
        Envelope = new(100, 50, 40),
        Params = ps ?? [new("w", 10, Tol: 0.1)],
        Bodies = [new("box", "parts/box.py"), new("board", "parts/box.py", Kind: BodyKind.Reference)],
        Dims = [new("box.bbox.x", 10, 0.05)],
        Clearances = [new("box", "board", 0.2)],
        Sweeps = [new("box", (0, 0, 10), ["board"], 0.1)],
        Measurements = ms ?? [],
    };
}

/// A Fact that needs the compiled model to be the worked example.
public sealed class ExampleFactAttribute : FactAttribute
{
    public ExampleFactAttribute()
    {
        if (!TestMeshes.CompiledModelIsTheExample)
            Skip = "the project's own part.cs replaced the worked example";
    }
}
