using Directions;
using Fea;
using Mech;
using Mesh;
using PartModel;
using Xunit;
using static Part3dAsCode.Tests.TestMeshes;

namespace Part3dAsCode.Tests;

public class DirectionTests
{
    static readonly (double X, double Y, double Z) Up = (0, 0, 1);

    /// The flat faces of a mesh whose normal is one of `ways`, each plane once.
    static List<Flat> Flats(List<Tri> tris, params (double X, double Y, double Z)[] ways) =>
    [
        .. from w in ways
           let n = new V3(w.X, w.Y, w.Z).Unit
           from g in tris.Where(t => t.Normal.Dot(n) > 1 - 1e-9).GroupBy(t => Math.Round(t.A.Dot(n), 6))
           let area = g.Sum(t => t.Area)
           let at = g.Aggregate(new V3(0, 0, 0), (s, t) => s + (t.A + t.B + t.C) * (t.Area / 3 / area))
           select new Flat((at.X, at.Y, at.Z), (n.X, n.Y, n.Z), area),
    ];

    static readonly (double X, double Y, double Z)[] Six = [(1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1)];

    static Model With(Body b, params FitCheck[] fits) => new()
    {
        Name = "t", Envelope = new(100, 100, 100), Bodies = [b, new("other", "s.py")],
        Fits = [new("slip", 0.2)], Clearances = fits,
    };

    static Study Of(List<Tri> tris, List<Flat> flats, List<Round>? rounds = null, string up = "+Z", List<Tri>? other = null) =>
        new(With(new("a", "s.py", up), other is null ? [] : [new("a", "other", 0.1, Fit: "slip")]), new("a", "s.py", up), MeshOf(tris),
            new(Up, flats, rounds ?? []), _ => MeshOf(other!));

    static Look See(Study s, string way) => s.See(s.Ways().Single(w => w.Name == way));

    [Fact]
    public void AFourFootTable_needsWhatStandsUnderItsTop()
    {
        // a 30 x 30 top, 2 thick, on four 4 x 4 feet 10 high
        var table = Cells(15, 15, 6, (x, y, z) => z == 5 || (x < 2 || x > 12) && (y < 2 || y > 12), 2);
        var s = Of(table, Flats(table, Six));
        var standing = See(s, "+Z");
        Assert.Equal((900 - 4 * 16) * 10 / 1000.0, standing.Cm3, 2);
        Assert.Equal((12, 30, 900), (Math.Round(standing.Height, 6), Math.Round(standing.Narrow, 6), Math.Round(standing.Base, 6)));
        Assert.Equal(0, See(s, "-Z").Cm3);
        var a = Compare.Advise(standing, [.. s.Ways().Select(s.See)], new());
        Assert.Equal((Answer.Better, "-Z"), (a.Answer, a.Best.Way.Name));
        Assert.Equal(["no support, against 8.36 cm3"], a.Gains);
    }

    [Fact]
    public void ATShape_isBestUpsideDown()
    {
        var t = Cells(9, 10, 8, (x, _, z) => z >= 6 || x is >= 3 and < 6, 5);
        var s = Of(t, Flats(t, Six));
        var a = Compare.Advise(See(s, "+Z"), [.. s.Ways().Select(s.See)], new());
        Assert.Equal((Answer.Better, "-Z", 0.0), (a.Answer, a.Best.Way.Name, a.Best.Cm3));
        Assert.Equal(2 * 15 * 50 * 30 / 1000.0, a.Now.Cm3, 2);
    }

    [Fact]
    public void EveryGapThatSagsIsNamed()
    {
        // two tunnels, 7 and 9 wide
        var block = Cells(31, 20, 15, (x, _, z) => z >= 10 || !(x is >= 5 and < 12 || x is >= 17 and < 26));
        Assert.Equal([9.0, 7.0], See(Of(block, Flats(block, Six)), "+Z").Sags.Select(s => Math.Round(s.Width, 1)));
    }

    [Theory]
    [InlineData(4, 0, null)]        // bridged
    [InlineData(7, 7, 7.0)]         // supported, though a slicer would bridge it
    [InlineData(12, 12, null)]      // supported by any slicer
    public void AGap_isBridgedUpToTheLimit(double wide, double held, double? sags)
    {
        // a tunnel through a block, `wide` across and 10 high
        var block = Cells((int)wide + 10, 20, 15, (x, _, z) => z >= 10 || x < 5 || x >= wide + 5);
        var look = See(Of(block, Flats(block, Six)), "+Z");
        Assert.Equal(held * 20 * 10 / 1000, look.Cm3, 2);
        Assert.Equal(sags, look.Sags is [var s] ? Math.Round(s.Width, 1) : null);
    }

    [Theory]
    [InlineData(6, false)]
    [InlineData(9, true)]
    public void AHoleOnItsSide_needsSupportWhenItsTopIsTooWide(double d, bool supported)
    {
        var block = Bored(20, d / 2, 20);
        var s = Of(block, Flats(block, Six), [new((0, 10, 0), (0, 1, 0), d / 2, 20, 360, true, null)]);
        Assert.Equal(supported, See(s, "+Z").Cm3 > 0.01);
        Assert.Equal(0, See(s, "+Y").Cm3);
        Assert.Equal("sideways", See(s, "+Z").Rounds.Single().How);
        Assert.Equal("upright", See(s, "+Y").Rounds.Single().How);
    }

    [Fact]
    public void OnlyARoundWithAFitOrACriticalSizeCounts()
    {
        var block = Bored(20, 3, 20);
        var pin = Tube(2.8, 1, 30, 96).Select(t => new Tri(Lie(t.A), Lie(t.B), Lie(t.C))).ToList();
        static V3 Lie(V3 p) => new(p.X, 25 - p.Z, p.Y);
        List<Round> hole = [new((0, 10, 0), (0, 1, 0), 3, 20, 360, true, "a.hole")];
        var plain = Of(block, Flats(block, Six), hole);
        Assert.Equal(0, See(plain, "+Z").OnSide);
        var fitted = Of(block, Flats(block, Six), hole, other: pin);
        var now = See(fitted, "+Z");
        Assert.Equal((1, "slip"), (now.OnSide, now.Rounds.Single().Fit));
        Assert.NotEmpty(now.Bridged);
        var a = Compare.Advise(now, [.. fitted.Ways().Select(fitted.See)], new());
        Assert.Equal(Answer.Better, a.Answer);
        Assert.Equal(["a.hole prints upright and has a slip fit"], a.Gains);
        Assert.Equal(Answer.Keep, Compare.Advise(See(plain, "+Z"), [.. plain.Ways().Select(plain.See)], new()).Answer);
    }

    [Fact]
    public void WhatCannotStandIsDropped()
    {
        var rod = Tube(5, 2, 20, 48);
        var s = Of(rod, Flats(rod, (0, 0, 1), (0, 0, -1)));
        Assert.Null(See(s, "+Z").Dropped);
        Assert.Equal("no flat face on the bed", See(s, "+X").Dropped);
        // no flat face at all, like a ball: nothing to recommend
        var ball = Of(rod, []);
        var a = Compare.Advise(See(ball, "+Z"), [.. ball.Ways().Select(ball.See)], new());
        Assert.Equal((Answer.Keep, "no flat face on the bed"), (a.Answer, a.Now.Dropped));

        var leaning = Prism(20, (0, 0), (10, 0), (40, 30), (30, 30));
        var l = Of(leaning, Flats(leaning, [.. Six, (-1, 0, 1), (1, 0, -1)]));
        Assert.Equal("tips over", See(l, "+Z").Dropped);
        Assert.Contains(l.Ways(), w => w.Bed is not null && l.See(w) is { Dropped: null, Cm3: 0 });

        var tall = Box(0, 0, 0, 3, 40, 90);
        Assert.Equal("over 20 times as tall as its base is wide", See(Of(tall, Flats(tall, Six)), "+Z").Dropped);
        var big = Box(0, 0, 0, 30, 30, 120);
        Assert.Equal("too big for the printer", See(Of(big, Flats(big, Six)), "+Z").Dropped);
    }

    // --- strength ------------------------------------------------------------

    static readonly LoadCase Load = new("push", "a", [], [], "x");
    static readonly Model Loaded = new()
    {
        Name = "t", Envelope = new(100, 100, 100), Bodies = [new("a", "s.py")],
        Estimate = new(1.2, 0.2, 1.27), Filament = Filaments.Petg, Loads = [Load],
    };

    static Look L(string name, V3 up, double cm3 = 0) => new(new Way(name, up)) { Height = 10, Narrow = 10, Base = 100, Cm3 = cm3 };

    /// Advise with a solver that finds `spare` (times what is asked) in each direction.
    static (List<Look> Looks, Advice Advice, List<string> Solved) Run(IReadOnlyList<Look> looks, Func<V3, double?> spare, bool settled = true)
    {
        List<string> solved = [];
        var (all, advice) = Strengths.Advise(new(), [Load], looks, (w, c) => Strength.Of(Loaded, c, (w.Up.X, w.Up.Y, w.Up.Z)), cases =>
        [
            .. cases.Select(c =>
            {
                var up = c.Print!.Up;
                solved.Add(FormattableString.Invariant($"{up.X:0.#},{up.Y:0.#},{up.Z:0.#}"));
                return spare(new(up.X, up.Y, up.Z)) is { } s ? new Result(c.Name, new(c.Material.Strength / c.MinFactor / s, "", settled),
                    new(0, "", true), new(double.PositiveInfinity, "", true), [], 1) : null;
            }),
        ]);
        return (all, advice, solved);
    }

    static readonly Look Z = L("+Z", new(0, 0, 1)), X = L("+X", new(1, 0, 0), 5), MinusX = L("-X", new(-1, 0, 0), 5), Y = L("+Y", new(0, 1, 0), 9);

    [Fact]
    public void Strength_isOnlySolvedWhereItCanChangeTheAnswer()
    {
        var r = Run([Z, X, MinusX, Y], _ => 3);
        Assert.Equal(["0,0,1"], r.Solved);
        Assert.Equal(Answer.Keep, r.Advice.Answer);

        // too little to spare: the others are solved too, opposites once
        r = Run([Z, X, MinusX, Y], up => up.Z > 0.5 ? 1.1 : 1.9);
        Assert.Equal(["0,0,1", "1,0,0", "0,1,0"], r.Solved);
        Assert.Equal((Answer.Trade, "+X"), (r.Advice.Answer, r.Advice.Best.Way.Name));
        Assert.Equal(["bears 1.7 times more"], r.Advice.Gains);
        Assert.Equal(["5 cm3 more support"], r.Advice.Losses);
        Assert.Equal(r.Looks[1].Bears, r.Looks[2].Bears);
    }

    [Fact]
    public void ADirectionThatBreaksALoad_isNeverRecommended()
    {
        // today's needs support; the free one breaks the load
        var now = Z with { Cm3 = 20 };
        var r = Run([now, X, Y], up => up.X > 0.5 ? 0.5 : 3);
        Assert.Equal((Answer.Better, "+Y"), (r.Advice.Answer, r.Advice.Best.Way.Name));
        Assert.Equal(Verdict.Weak, r.Looks[1].Bears!.Verdict);
        // nor one that could not be solved
        r = Run([now, X, Y], up => up.X > 0.5 ? null : 3);
        Assert.Equal("+Y", r.Advice.Best.Way.Name);
        r = Run([now, X, Y], up => up.Z > 0.5 ? 3 : 0.5);
        Assert.Equal(Answer.Keep, r.Advice.Answer);
    }

    [Fact]
    public void AWeakDirectionToday_losesToOneThatBearsTheLoad()
    {
        var r = Run([Z, X], up => up.Z > 0.5 ? 0.6 : 1.5);
        Assert.Equal((Answer.Trade, "+X"), (r.Advice.Answer, r.Advice.Best.Way.Name));
        Assert.Contains("bears push, which +Z does not", r.Advice.Gains);
    }

    [Fact]
    public void AnUnsettledFigure_provesNothing()
    {
        var r = Run([Z, X with { Cm3 = 0 }], up => up.Z > 0.5 ? 1.2 : 1.9, settled: false);
        Assert.Equal(Answer.Keep, r.Advice.Answer);
    }

    [Fact]
    public void AnUnsettledFigure_isNoReasonToLeaveAWeakDirection()
    {
        // two loads: which figures settle is told per direction and load
        (Look, Advice) Two(Func<V3, string, (double Spare, bool Settled)> found)
        {
            var (looks, advice) = Strengths.Advise(new(), [Load, Load with { Name = "pull" }], [Z, X with { Cm3 = 0 }],
                (w, c) => Strength.Of(Loaded, c, (w.Up.X, w.Up.Y, w.Up.Z)), cases =>
                [.. cases.Select(c =>
                {
                    var (spare, settled) = found(new(c.Print!.Up.X, c.Print.Up.Y, c.Print.Up.Z), c.Name);
                    return new Result(c.Name, new(c.Material.Strength / c.MinFactor / spare, "", settled), new(0, "", true), new(double.PositiveInfinity, "", true), [], 1);
                })]);
            return (looks[1], advice);
        }
        var (_, a) = Two((up, _) => up.Z > 0.5 ? (0.5, true) : (1.5, false));
        Assert.Equal(Answer.Keep, a.Answer);

        // the load that has not settled speaks for the direction, not the one with less to spare
        (var x, a) = Two((up, load) => up.Z > 0.5 ? (1.1, true) : load == "pull" ? (1.8, false) : (1.7, true));
        Assert.Equal(("pull", false, Verdict.Unsettled), (x.Bears!.Load, x.Bears.Settled, x.Bears.Verdict));
        Assert.Equal(Answer.Keep, a.Answer);
    }

    [Fact]
    public void KeepingADirectionThatFails_isSaidAsWhatItIs()
    {
        var block = Box(0, 0, 0, 10, 10, 10);
        var s = Of(block, Flats(block, Six));
        string Said(Func<V3, double?> spare)
        {
            var r = Run([.. s.Ways().Select(s.See)], spare);
            Assert.Equal(Answer.Keep, r.Advice.Answer);
            return string.Join("\n", Report.Lines(s, r.Looks, r.Advice, Loaded));
        }
        Assert.Contains("keep it: nothing beats +Z", Said(_ => 3));
        Assert.Contains("over 4 x", Said(_ => 5));
        var weak = Said(_ => 0.5);
        Assert.Contains("it does not bear push, and no other direction is known to", weak);
        Assert.DoesNotContain("keep it", weak);
        Assert.Contains("its own strength could not be solved", Said(_ => null));
        var ball = Of(block, []);
        var none = ball.Ways().Select(ball.See).ToList();
        Assert.Contains("no other direction can be recommended", string.Join("\n", Report.Lines(ball, none, Compare.Advise(none[0], none, new()), Loaded)));
    }

    [Fact]
    public void ManySlopedFaces_costAtMostTwoSolvesAndTheRecommendedOne()
    {
        var sloped = Enumerable.Range(1, 6).Select(i => L($"s{i}", new V3(Math.Sin(i * 0.2), 0, Math.Cos(i * 0.2)), 10 - i)).ToList();
        var r = Run([Z with { Cm3 = 30 }, .. sloped], _ => 1.2);
        Assert.Equal(3, r.Solved.Count);
        Assert.Equal("s6", r.Advice.Best.Way.Name);
        Assert.NotNull(r.Advice.Best.Bears);
    }
}
