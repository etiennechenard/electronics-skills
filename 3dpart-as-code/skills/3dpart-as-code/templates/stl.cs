// STL meshes: read (binary or ASCII), write (binary), and the mesh gate a
// slicer depends on — closed, consistently oriented, outward, one shell, no
// degenerate triangles — plus the envelope fit, the overhangs, the thinnest
// wall and a filament estimate.
//
// Library file for #:include — types only, no top-level statements.

using System.Globalization;
using System.Text;

namespace Mesh;

public readonly record struct V3(double X, double Y, double Z)
{
    public static V3 operator +(V3 a, V3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static V3 operator -(V3 a, V3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static V3 operator *(V3 a, double k) => new(a.X * k, a.Y * k, a.Z * k);
    public double Dot(V3 b) => X * b.X + Y * b.Y + Z * b.Z;
    public V3 Cross(V3 b) => new(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
    public double Length => Math.Sqrt(Dot(this));
    public V3 Unit => Length > 0 ? this * (1 / Length) : this;
}

public readonly record struct Tri(V3 A, V3 B, V3 C)
{
    /// Normal from the winding (counter-clockwise seen from outside), not
    /// the stored one: slicers trust the winding.
    public V3 Normal => (B - A).Cross(C - A).Unit;
    public double Area => (B - A).Cross(C - A).Length / 2;
}

public readonly record struct Box3(V3 Min, V3 Max)
{
    public V3 Size => Max - Min;
}

public sealed class Stl
{
    public List<Tri> Tris { get; } = [];

    /// A copy shifted by `by` (an exploded view's lifted lid).
    public Stl Moved(V3 by)
    {
        var s = new Stl();
        s.Tris.AddRange(Tris.Select(t => new Tri(t.A + by, t.B + by, t.C + by)));
        return s;
    }

    public static Stl Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var stl = new Stl();
        // binary: 80-byte header, uint32 count, 50 bytes per triangle. An
        // ASCII file can start with "solid" too, so the size decides.
        if (bytes.Length >= 84 && 84 + 50L * BitConverter.ToUInt32(bytes, 80) == bytes.Length)
        {
            var n = BitConverter.ToUInt32(bytes, 80);
            for (var i = 0; i < n; i++)
            {
                var o = 84 + i * 50 + 12;
                V3 R(int k) => new(BitConverter.ToSingle(bytes, o + k), BitConverter.ToSingle(bytes, o + k + 4),
                    BitConverter.ToSingle(bytes, o + k + 8));
                stl.Tris.Add(new(R(0), R(12), R(24)));
            }
            return stl;
        }
        var text = Encoding.ASCII.GetString(bytes);
        if (!text.TrimStart().StartsWith("solid", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{path}: neither a binary nor an ASCII STL");
        var vs = new List<V3>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("vertex", StringComparison.OrdinalIgnoreCase))
                continue;
            var f = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            vs.Add(new(double.Parse(f[1], CultureInfo.InvariantCulture), double.Parse(f[2], CultureInfo.InvariantCulture),
                double.Parse(f[3], CultureInfo.InvariantCulture)));
        }
        if (vs.Count % 3 != 0)
            throw new InvalidDataException($"{path}: {vs.Count} vertices is not a whole number of triangles");
        for (var i = 0; i < vs.Count; i += 3)
            stl.Tris.Add(new(vs[i], vs[i + 1], vs[i + 2]));
        return stl;
    }

    public void Save(string path)
    {
        using var w = new BinaryWriter(File.Create(path));
        w.Write(new byte[80]);
        w.Write((uint)Tris.Count);
        foreach (var t in Tris)
        {
            var n = t.Normal;
            foreach (var v in new[] { n, t.A, t.B, t.C })
            {
                w.Write((float)v.X);
                w.Write((float)v.Y);
                w.Write((float)v.Z);
            }
            w.Write((ushort)0);
        }
    }

    public Box3 Bounds()
    {
        if (Tris.Count == 0)
            return new(new(0, 0, 0), new(0, 0, 0));
        double x0 = double.MaxValue, y0 = double.MaxValue, z0 = double.MaxValue;
        double x1 = double.MinValue, y1 = double.MinValue, z1 = double.MinValue;
        foreach (var t in Tris)
            foreach (var v in new[] { t.A, t.B, t.C })
            {
                x0 = Math.Min(x0, v.X); y0 = Math.Min(y0, v.Y); z0 = Math.Min(z0, v.Z);
                x1 = Math.Max(x1, v.X); y1 = Math.Max(y1, v.Y); z1 = Math.Max(z1, v.Z);
            }
        return new(new(x0, y0, z0), new(x1, y1, z1));
    }

    /// Signed volume (divergence theorem): positive when the winding faces out.
    public double Volume() => Tris.Sum(t => t.A.Dot(t.B.Cross(t.C))) / 6;
}

public sealed record MeshReport(
    int Triangles, int OpenEdges, int NonManifoldEdges, int MisorientedEdges, int Shells, int Degenerate,
    double Volume, double Area, Box3 Bounds, double OverhangArea)
{
    /// The mesh's own problems. The limits a body sets (wall, overhang) are
    /// judged in checks.cs.
    public IReadOnlyList<string> Problems()
    {
        var p = new List<string>();
        if (Triangles == 0) p.Add("empty mesh");
        if (OpenEdges > 0) p.Add($"{OpenEdges} open edges (not watertight)");
        if (NonManifoldEdges > 0) p.Add($"{NonManifoldEdges} non-manifold edges (more than 2 faces)");
        if (MisorientedEdges > 0) p.Add($"{MisorientedEdges} edges between faces wound opposite ways");
        if (Shells != 1 && Triangles > 0) p.Add($"{Shells} shells (one printed body is one shell)");
        if (Degenerate > 0) p.Add($"{Degenerate} degenerate (zero-area) triangles");
        if (Volume <= 0 && Triangles > 0) p.Add($"volume {Volume:0.###} mm3 is not positive (faces point inwards)");
        return p;
    }
}

public static class MeshCheck
{
    /// Vertices closer than this (mm) are one vertex. STL stores 32-bit
    /// floats, so shared vertices match exactly; the grid only absorbs noise.
    public const double Weld = 1e-4;

    /// Every triangle's corners as welded vertex numbers, and how many there are.
    static (List<(int A, int B, int C)> Tris, int Count) Welded(Stl s)
    {
        var ids = new Dictionary<(long, long, long), int>();
        int Id(V3 v)
        {
            var k = ((long)Math.Round(v.X / Weld), (long)Math.Round(v.Y / Weld), (long)Math.Round(v.Z / Weld));
            if (!ids.TryGetValue(k, out var i))
                ids[k] = i = ids.Count;
            return i;
        }
        return (s.Tris.Select(t => (Id(t.A), Id(t.B), Id(t.C))).ToList(), ids.Count);
    }

    /// `s` is in print orientation (+Z up).
    public static MeshReport Analyze(Stl s, double overhangDeg = 45)
    {
        var (tris, vertices) = Welded(s);
        var degenerate = 0;
        // per undirected edge: how many faces use it, and how many in each direction
        var edges = new Dictionary<(int, int), (int Fwd, int Back)>();
        var uf = new int[vertices];
        for (var i = 0; i < uf.Length; i++) uf[i] = i;
        int Root(int i) { while (uf[i] != i) i = uf[i] = uf[uf[i]]; return i; }
        for (var n = 0; n < tris.Count; n++)
        {
            var (a, b, c) = tris[n];
            if (a == b || b == c || a == c || s.Tris[n].Area < 1e-12)
            {
                degenerate++;
                continue;
            }
            foreach (var (u, v) in new[] { (a, b), (b, c), (c, a) })
            {
                var key = u < v ? (u, v) : (v, u);
                var e = edges.GetValueOrDefault(key);
                edges[key] = u < v ? (e.Fwd + 1, e.Back) : (e.Fwd, e.Back + 1);
                uf[Root(u)] = Root(v);
            }
        }
        int open = 0, nonManifold = 0, misoriented = 0;
        foreach (var (f, bk) in edges.Values)
        {
            var uses = f + bk;
            if (uses == 1) open++;
            else if (uses > 2) nonManifold++;
            else if (f != 1) misoriented++;
        }
        var used = tris.Where((t, n) => !(t.A == t.B || t.B == t.C || t.A == t.C || s.Tris[n].Area < 1e-12))
            .Select(t => Root(t.A)).Distinct().Count();

        return new(s.Tris.Count, open, nonManifold, misoriented, used, degenerate, s.Volume(),
            s.Tris.Sum(t => t.Area), s.Bounds(), Overhanging(s, new(0, 0, 1), overhangDeg).Sum(i => s.Tris[i].Area));
    }

    /// The triangles that face down more than `deg` from the vertical,
    /// except those lying on the bed. One degree of slack keeps an exact
    /// 45 degree chamfer from counting by rounding.
    internal static IEnumerable<int> Overhanging(Stl s, V3 up, double deg)
    {
        if (s.Tris.Count == 0)
            return [];
        var sin = Math.Sin((deg + 1) * Math.PI / 180);
        var bed = s.Tris.Min(t => Math.Min(t.A.Dot(up), Math.Min(t.B.Dot(up), t.C.Dot(up)))) + 0.01;
        return Enumerable.Range(0, s.Tris.Count).Where(i =>
        {
            var t = s.Tris[i];
            return -t.Normal.Dot(up) > sin && Math.Max(t.A.Dot(up), Math.Max(t.B.Dot(up), t.C.Dot(up))) > bed;
        });
    }

    /// The largest single overhang: overhanging triangles that share an edge
    /// are one. At is a point on it, in the mesh's own coordinates; `up` is
    /// the axis that points up on the printer. Null when nothing overhangs.
    public static (double Area, V3 At)? LargestOverhang(Stl s, V3 up, double deg = 45)
    {
        var (tris, _) = Welded(s);
        var over = Overhanging(s, up, deg).ToList();
        var group = over.ToDictionary(i => i, i => i);
        int Root(int i) { while (group[i] != i) i = group[i] = group[group[i]]; return i; }
        var byEdge = new Dictionary<(int, int), int>();
        foreach (var i in over)
        {
            var (a, b, c) = tris[i];
            foreach (var (u, v) in new[] { (a, b), (b, c), (c, a) })
            {
                var key = u < v ? (u, v) : (v, u);
                if (byEdge.TryGetValue(key, out var j))
                    group[Root(i)] = Root(j);
                else
                    byEdge[key] = i;
            }
        }
        var best = over.GroupBy(Root).Select(g => (Area: g.Sum(i => s.Tris[i].Area), Tris: g.ToList()))
            .OrderByDescending(g => g.Area).FirstOrDefault();
        if (best.Tris is null || best.Area <= 0)
            return null;
        static V3 Middle(Tri t) => (t.A + t.B + t.C) * (1.0 / 3);
        var mean = best.Tris.Aggregate(new V3(0, 0, 0), (m, i) => m + Middle(s.Tris[i]) * (s.Tris[i].Area / best.Area));
        // the mean of a ring is its empty middle: take the nearest point on it
        return (best.Area, best.Tris.Select(i => Middle(s.Tris[i])).MinBy(p => (p - mean).Length));
    }

    /// Plastic for a printed body, grams: a skin of shellMm over the whole
    /// surface, the rest filled to `infill`. An estimate; the slicer knows.
    public static double Grams(MeshReport r, double shellMm, double infill, double densityGcm3)
    {
        var shell = Math.Min(r.Area * shellMm, r.Volume);
        return (shell + infill * (r.Volume - shell)) * densityGcm3 / 1000;
    }

    /// Fits the printer as is, or turned 90° about z.
    public static bool FitsEnvelope(Box3 b, double ex, double ey, double ez)
    {
        var (x, y, z) = (b.Size.X, b.Size.Y, b.Size.Z);
        return z <= ez && ((x <= ex && y <= ey) || (y <= ex && x <= ey));
    }
}

/// Thinnest: the smallest wall found, mm (null: nothing that faces anything),
/// At: a point inside it, midway through, near the middle of the
/// places that thin. ThinArea: roughly how much surface, mm2, is on
/// a wall under the limit. Lost: rays that never left the solid, so walls
/// that were not measured (the mesh is not closed).
public sealed record WallReport(double? Thinnest, V3 At, double ThinArea, int Samples, int Lost);

/// The wall thickness of a closed mesh, from points about 1 mm apart over
/// every face, two ways:
/// - a ray straight into the material, to the face where it leaves. It is a
///   wall when the two faces are within 30 degrees of parallel, so an edge
///   or a chamfer is not one;
/// - the largest ball that fits inside, touching the point. Where it is held
///   by something straight across (within 20 degrees), that is a wall too: a
///   groove's corner close under a rounded edge has no parallel face.
/// Not seen: a thin spot smaller than the spacing. Read as thin: the tip of
/// a wedge sharper than about 30 degrees.
public static class WallCheck
{
    /// Walls this close to the thinnest, mm, are as thin.
    const double Same = 0.01;

    static readonly double Parallel30 = Math.Cos(30 * Math.PI / 180), Across20 = Math.Cos(20 * Math.PI / 180);

    /// One triangle's findings.
    sealed class Face
    {
        public double T = double.MaxValue, Thin;
        public int Samples, Lost;
        public readonly List<(double T, V3 At)> Thinnest = [];

        public void Add(double t, V3 middle)
        {
            T = Math.Min(T, t);
            if (t <= T + Same)
                Thinnest.Add((t, middle));
        }
    }

    public static WallReport Measure(Stl s, double limit = 0, IReadOnlyList<Box3>? skip = null, double spacing = 1.0)
    {
        var tree = new RayTree(s.Tris);
        var faces = new Face[s.Tris.Count];
        var samples = new List<(V3 P, double T)>[s.Tris.Count];   // T: how far the ray went, whatever it hit
        Parallel.For(0, s.Tris.Count, n =>
        {
            var face = faces[n] = new Face();
            var kept = samples[n] = [];
            var into = s.Tris[n].Normal * -1;
            foreach (var p in Points(s.Tris[n], spacing))
            {
                if (skip is not null && skip.Any(b => Inside(b, p)))
                    continue;
                face.Samples++;
                if (tree.Exit(p, into) is not { } hit)
                {
                    face.Lost++;
                    continue;
                }
                var wall = s.Tris[hit.Tri].Normal.Dot(into) >= Parallel30;
                if (wall)
                    face.Add(hit.T, p + into * (hit.T / 2));
                kept.Add((p, wall ? hit.T : -hit.T));
            }
        });

        // the balls only matter where they find less than the rays did, or
        // less than the limit: nothing larger is looked for
        var most = Math.Max(faces.Length > 0 ? faces.Min(f => f.T) : 0, limit);
        Parallel.For(0, s.Tris.Count, n =>
        {
            var into = s.Tris[n].Normal * -1;
            foreach (var (p, t) in samples[n])
            {
                var across = Across(tree, s, p, into, Math.Min(Math.Abs(t), most / Across20));
                // measured across the edge of a declared spot: that spot's
                if (across is { } o && skip is not null && skip.Any(b => Inside(b, o.At)))
                    across = null;
                if (across is { } a)
                    faces[n].Add(a.T, a.At);
                if (Math.Min(across?.T ?? double.MaxValue, t > 0 ? t : double.MaxValue) < limit)
                    faces[n].Thin += s.Tris[n].Area / faces[n].Samples;
            }
        });

        var thinnest = faces.Length > 0 ? faces.Min(f => f.T) : double.MaxValue;
        if (thinnest == double.MaxValue)
            return new(null, new(0, 0, 0), 0, faces.Sum(f => f.Samples), faces.Sum(f => f.Lost));
        var spots = faces.SelectMany(f => f.Thinnest).Where(x => x.T <= thinnest + Same).Select(x => x.At).ToList();
        var mean = spots.Aggregate(new V3(0, 0, 0), (m, p) => m + p) * (1.0 / spots.Count);
        return new(thinnest, spots.MinBy(p => (p - mean).Length),
            faces.Sum(f => f.Thin), faces.Sum(f => f.Samples), faces.Sum(f => f.Lost));
    }

    /// The largest ball inside the solid that touches it at p, starting from
    /// one `most` across and shrunk until nothing is inside it. When what
    /// stopped it is straight across from p: how far, and the middle.
    static (double T, V3 At)? Across(RayTree tree, Stl s, V3 p, V3 into, double most)
    {
        V3? held = null;
        var r = most / 2;
        for (var i = 0; i < 30; i++)
        {
            var c = p + into * r;
            if (tree.Nearest(c, r - 1e-4) is not { } q)
                break;
            var d = q - p;
            held = q;
            r = d.Dot(d) / (2 * d.Dot(into));   // q is inside the ball, so ahead of p: never 0
        }
        if (held is not { } h || (h - p).Unit.Dot(into) < Across20)
            return null;
        // p is only a sample: from what held the ball, step to the nearest
        // point of p's side
        var (t, end) = ((h - p).Length, p);
        var dir = into * -1;
        for (var i = 0; i < 8 && tree.Exit(h, dir) is { } hit; i++)
        {
            if (hit.T < t)
                (t, end) = (hit.T, h + dir * hit.T);
            var next = s.Tris[hit.Tri].Normal;
            if (next.Dot(dir) > 1 - 1e-12)
                break;
            dir = next;
        }
        return (t, (h + end) * 0.5);
    }

    static bool Inside(Box3 b, V3 p)
    {
        const double e = 1e-3;   // a face drawn on the box's side is in it
        return p.X >= b.Min.X - e && p.Y >= b.Min.Y - e && p.Z >= b.Min.Z - e
            && p.X <= b.Max.X + e && p.Y <= b.Max.Y + e && p.Z <= b.Max.Z + e;
    }

    /// Points about `spacing` apart over a triangle, in rows along its
    /// longest side: a long sliver (a cylinder's facet) gets one row.
    internal static List<V3> Points(Tri t, double spacing)
    {
        var (a, b, c) = (t.A, t.B, t.C);
        if ((c - b).Length > Math.Max((b - a).Length, (a - c).Length))
            (a, b, c) = (b, c, a);
        else if ((a - c).Length > (b - a).Length)
            (a, b, c) = (c, a, b);
        var length = (b - a).Length;
        var height = length > 0 ? 2 * t.Area / length : 0;
        var points = new List<V3>();
        if (height < 1e-3)
            return points;   // a sliver thinner than the STL's rounding: its normal means nothing
        var rows = (int)Math.Ceiling(height / spacing);
        for (var i = 0; i < rows; i++)
        {
            var v = (i + 0.5) / rows;
            V3 from = a + (c - a) * v, to = b + (c - b) * v;
            var cols = Math.Max(1, (int)Math.Ceiling((to - from).Length / spacing));
            for (var j = 0; j < cols; j++)
                points.Add(from + (to - from) * ((j + 0.5) / cols));
        }
        return points;
    }
}

/// A bounding-box tree over triangles: where a ray from inside a solid
/// leaves it, and the surface's nearest point.
sealed class RayTree
{
    readonly record struct Node(Box3 Box, int Left, int Right, int First, int Count);

    readonly List<Tri> _tris;
    readonly int[] _order;
    readonly List<Node> _nodes = [];

    public RayTree(List<Tri> tris)
    {
        _tris = tris;
        _order = [.. Enumerable.Range(0, tris.Count)];
        if (tris.Count > 0)
            Build(0, tris.Count);
    }

    int Build(int first, int count)
    {
        double x0 = double.MaxValue, y0 = double.MaxValue, z0 = double.MaxValue;
        double x1 = double.MinValue, y1 = double.MinValue, z1 = double.MinValue;
        for (var i = first; i < first + count; i++)
        {
            var t = _tris[_order[i]];
            x0 = Math.Min(x0, Math.Min(t.A.X, Math.Min(t.B.X, t.C.X))); x1 = Math.Max(x1, Math.Max(t.A.X, Math.Max(t.B.X, t.C.X)));
            y0 = Math.Min(y0, Math.Min(t.A.Y, Math.Min(t.B.Y, t.C.Y))); y1 = Math.Max(y1, Math.Max(t.A.Y, Math.Max(t.B.Y, t.C.Y)));
            z0 = Math.Min(z0, Math.Min(t.A.Z, Math.Min(t.B.Z, t.C.Z))); z1 = Math.Max(z1, Math.Max(t.A.Z, Math.Max(t.B.Z, t.C.Z)));
        }
        // a hair of room, so a ray lying in a flat box's plane still enters it
        const double e = 1e-6;
        var box = new Box3(new(x0 - e, y0 - e, z0 - e), new(x1 + e, y1 + e, z1 + e));
        var me = _nodes.Count;
        _nodes.Add(new(box, -1, -1, first, count));
        if (count <= 4)
            return me;
        var size = box.Size;
        Func<Tri, double> key = size.X >= size.Y && size.X >= size.Z ? t => t.A.X + t.B.X + t.C.X
            : size.Y >= size.Z ? t => t.A.Y + t.B.Y + t.C.Y : t => t.A.Z + t.B.Z + t.C.Z;
        Array.Sort(_order, first, count, Comparer<int>.Create((i, j) =>
            key(_tris[i]).CompareTo(key(_tris[j])) is var c and not 0 ? c : i.CompareTo(j)));
        var left = Build(first, count / 2);
        var right = Build(first + count / 2, count - count / 2);
        _nodes[me] = new(box, left, right, 0, 0);
        return me;
    }

    /// The nearest face the ray leaves the solid through, and how far it is;
    /// null when there is none closer than `within`.
    public (double T, int Tri)? Exit(V3 from, V3 dir, double within = double.MaxValue)
    {
        if (_nodes.Count == 0)
            return null;
        var best = within;
        var tri = -1;
        Span<int> stack = stackalloc int[128];
        var top = 0;
        stack[top++] = 0;
        while (top > 0)
        {
            var n = _nodes[stack[--top]];
            if (!Enters(n.Box, from, dir, best))
                continue;
            if (n.Left >= 0)
            {
                stack[top++] = n.Left;
                stack[top++] = n.Right;
                continue;
            }
            for (var i = n.First; i < n.First + n.Count; i++)
                if (Hit(_tris[_order[i]], from, dir) is { } t && t < best)
                    (best, tri) = (t, _order[i]);
        }
        return tri < 0 ? null : (best, tri);
    }

    /// The surface's nearest point to p, when closer than `within`.
    public V3? Nearest(V3 p, double within)
    {
        if (_nodes.Count == 0 || within <= 0)
            return null;
        var best = within * within;
        V3? found = null;
        Span<int> stack = stackalloc int[128];
        var top = 0;
        stack[top++] = 0;
        while (top > 0)
        {
            var n = _nodes[stack[--top]];
            if (Away(n.Box, p) >= best)
                continue;
            if (n.Left >= 0)
            {
                // the nearer half on top, so the farther one is often skipped
                double l = Away(_nodes[n.Left].Box, p), g = Away(_nodes[n.Right].Box, p);
                var (near, far) = l <= g ? (n.Left, n.Right) : (n.Right, n.Left);
                if (Math.Max(l, g) < best)
                    stack[top++] = far;
                if (Math.Min(l, g) < best)
                    stack[top++] = near;
                continue;
            }
            for (var i = n.First; i < n.First + n.Count; i++)
            {
                var q = Closest(_tris[_order[i]], p);
                var e = q - p;
                if (e.Dot(e) < best)
                    (best, found) = (e.Dot(e), q);
            }
        }
        return found;

        static double Off(double v, double lo, double hi) => v < lo ? lo - v : v > hi ? v - hi : 0;

        static double Away(in Box3 b, V3 p)
        {
            double x = Off(p.X, b.Min.X, b.Max.X), y = Off(p.Y, b.Min.Y, b.Max.Y), z = Off(p.Z, b.Min.Z, b.Max.Z);
            return x * x + y * y + z * z;
        }
    }

    /// The triangle's nearest point to p: over its face, else on an edge.
    static V3 Closest(Tri t, V3 p)
    {
        V3 u = t.B - t.A, v = t.C - t.A, w = p - t.A;
        double uu = u.Dot(u), uv = u.Dot(v), vv = v.Dot(v), wu = w.Dot(u), wv = w.Dot(v);
        var det = uu * vv - uv * uv;
        if (det > 1e-18)
        {
            double a = (vv * wu - uv * wv) / det, b = (uu * wv - uv * wu) / det;
            if (a >= 0 && b >= 0 && a + b <= 1)
                return t.A + u * a + v * b;
        }
        V3 x = On(t.A, t.B), y = On(t.B, t.C), z = On(t.C, t.A);
        double dx = (x - p).Length, dy = (y - p).Length, dz = (z - p).Length;
        return dx <= dy && dx <= dz ? x : dy <= dz ? y : z;

        V3 On(V3 a, V3 b)
        {
            var d = b - a;
            var l = d.Dot(d);
            return l > 0 ? a + d * Math.Clamp((p - a).Dot(d) / l, 0, 1) : a;
        }
    }

    static bool Enters(Box3 b, V3 o, V3 d, double max)
    {
        double t0 = 0, t1 = max;
        return Slab(b.Min.X, b.Max.X, o.X, d.X, ref t0, ref t1) && Slab(b.Min.Y, b.Max.Y, o.Y, d.Y, ref t0, ref t1)
            && Slab(b.Min.Z, b.Max.Z, o.Z, d.Z, ref t0, ref t1);
    }

    static bool Slab(double lo, double hi, double o, double d, ref double t0, ref double t1)
    {
        if (Math.Abs(d) < 1e-15)
            return o >= lo && o <= hi;
        double a = (lo - o) / d, b = (hi - o) / d;
        t0 = Math.Max(t0, Math.Min(a, b));
        t1 = Math.Min(t1, Math.Max(a, b));
        return t0 <= t1;
    }

    /// Distance along the ray to a face it leaves through (Moller-Trumbore),
    /// edges included, so a ray between two triangles hits one of them.
    static double? Hit(Tri t, V3 o, V3 d)
    {
        const double e = 1e-7;
        V3 u = t.B - t.A, v = t.C - t.A, p = d.Cross(v);
        var det = u.Dot(p);
        if (det >= 0 || -det < 1e-12 * u.Length * v.Length)
            return null;   // entering, or along the face
        var s = o - t.A;
        var a = s.Dot(p) / det;
        if (a < -e || a > 1 + e)
            return null;
        var q = s.Cross(u);
        var b = d.Dot(q) / det;
        if (b < -e || a + b > 1 + e)
            return null;
        var dist = v.Dot(q) / det;
        return dist > 1e-6 ? dist : null;
    }
}
