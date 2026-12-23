// Which way up to print: every direction each part can sit in, compared by
// loads borne, support on mating surfaces, holes on their side, the amount of
// support and the strength to spare, with a recommendation in words and a
// picture (build/orient/<body>.png: today's direction beside the recommended
// one, supports in red). It advises and never blocks; the direction is set in
// part.cs (Up, or Bed for a sloped face). Run it on request: it is no stage of
// make.cs. Refuses a stale build.
//
//   dotnet run mech/tools/orient.cs [-- <body>...] [--mech <dir>]

#:sdk Microsoft.NET.Sdk
#:property TargetFramework=net10.0
#:property NoWarn=CA2266
#:property Optimize=true
#:include partmodel.cs
#:include part.cs
#:include mech.cs
#:include stl.cs
#:include checks.cs
#:include fea.cs
#:include snap.cs
#:include direction.cs
#:include raster.cs

using Checks;
using Directions;
using Fea;
using Mech;
using Mesh;
using Part;
using PartModel;
using Raster;
using Snaps;

var l = Layout.Here(args);
var m = PartDesign.Model;
var stale = Gates.Stale(m, l, Gates.BuildOutputs(m, l));
if (stale.Count > 0)
{
    Gates.Report("STALE", stale);
    Console.WriteLine("run build.cs first");
    return 1;
}
var asked = args.Where((a, i) => a != "--mech" && (i == 0 || args[i - 1] != "--mech")).ToList();
var parts = m.Bodies.Where(b => b.Kind == BodyKind.Part).ToList();
if (asked.Where(a => parts.All(b => b.Name != a)).ToList() is { Count: > 0 } unknown)
{
    Console.WriteLine($"no part {string.Join(", ", unknown)}; the parts are {string.Join(", ", parts.Select(b => b.Name))}");
    return 1;
}
foreach (var b in parts.Where(b => asked.Count == 0 || asked.Contains(b.Name)))
{
    var study = Study.Load(m, l, b);
    var looks = study.Ways().Select(study.See).ToList();
    var loads = m.Loads.Where(c => c.Body == b.Name).ToList();
    var clips = m.Snaps.Any(s => s.Arm == b.Name) ? SnapGate.Stretches(m, b.Name, Mesh.Stl.Load(l.AsmStl(b.Name))) : [];
    Bears? Clips(Way w) => clips.Select(c => Bears.Clip(c.Name, c.Limit(w.Up) / c.Stretch)).MinBy(x => x.Spare);
    Advice? advice = null;
    if (loads.Count + clips.Count > 0)
        try
        {
            (looks, advice) = Strengths.Advise(m.Directions, loads, looks, (w, c) => Strength.Of(m, c, (w.Up.X, w.Up.Y, w.Up.Z)),
                Strengths.Kept(l, () => Python.EnsureFea(l), Console.WriteLine), Clips);
        }
        catch (Exception e) when (e is InvalidOperationException or FileNotFoundException or System.ComponentModel.Win32Exception)
        {
            Console.WriteLine($"{b.Name}: strength not compared, no solver: {e.Message}");
        }
    advice ??= Compare.Advise(looks[0], looks, m.Directions);
    foreach (var line in Report.Lines(study, looks, advice, m))
        Console.WriteLine(line);
    if (loads.Count == 0)
        Console.WriteLine(clips.Count > 0 ? "  no load on it in part.cs, so \"bears\" is about its clips only" : "  no load on it in part.cs, so compared without its strength");

    var s = new Scene();
    var right = Scene.Camera(View.Iso).Right;
    var at = new V3(0, 0, 0);
    foreach (var look in new[] { advice.Now, advice.Best }.Distinct())
    {
        var (part, supports) = study.Standing(look);
        var all = part.Tris.SelectMany(t => new[] { t.A, t.B, t.C }).Select(p => p.Dot(right)).ToList();
        at -= right * all.Min();
        s.Add(part.Moved(at), Rgb.Palette[0]).Add(supports.Moved(at), Rgb.Marker);
        at += right * (all.Max() + 0.15 * (all.Max() - all.Min()));
    }
    var png = Path.Combine(l.Build, "orient", b.Name + ".png");
    s.Render(View.Iso, 1200, 700, $"{b.Name} now {study.Now.Name}" + (advice.Answer == Answer.Keep ? "" : $", right {advice.Best.Way.Name}")).SavePng(png);
    Console.WriteLine($"  picture: {Path.GetRelativePath(l.Root, png)}");
}
if (m.Bodies.Any(b => b.Kind == BodyKind.Coupon))
    Console.WriteLine("print a coupon the same way up as its part, or it tests nothing");
return 0;
