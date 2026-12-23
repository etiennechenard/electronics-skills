// A second worked example: a box whose lid closes with two clips, and a
// coupon of one clip and of its catch. The tests build it end to end; copy
// from it what a project's own clips need (references/snaps.md).
//
// Library file for #:include — types only, no top-level statements.

using PartModel;

namespace Part;

public static class PartDesign
{
    public static readonly Model Model = Build();

    static Model Build()
    {
        // Assembly coordinates: the case stands on z = 0, x and y centred,
        // the lid lies on its rim with one clip down each long wall.
        Param[] ps =
        [
            new("box.w", 60.0, Tol: 0.2),
            new("box.d", 40.0, Tol: 0.2),
            new("box.h", 25.0, Tol: 0.2),
            new("wall", 2.6, Tol: 0.1, Note: "takes the hook and leaves 1.2 mm behind it"),
            new("lid.t", 2.0, Tol: 0.1),
            new("clip.l", 18.0, Note: "from the lid to the hook"),
            new("clip.w", 8.0),
            new("clip.t", 1.6, Note: "the arm at its root"),
            new("clip.tip", 1.0, Note: "the arm at its hook"),
            new("clip.hook", 1.2, Note: "how far the hook stands out"),
            new("clip.lead", 30.0, Unit: "deg", Note: "the hook's slope, from the arm"),
            new("clip.r", 0.8, Note: "rounding at the root: half the thickness"),
            new("clip.rest", 0.2, Note: "the hook sits this far under its catch"),
            new("coupon.margin", 2.0, Note: "material kept around the clip in its coupons"),
        ];
        double V(string name) => ps.First(p => p.Name == name).Value;
        var slip = Fits.Slip;
        double h = V("box.h"), face = V("box.d") / 2 - V("wall") - slip.Gap;

        Snap Clip(string name, int side) => new(name, Arm: "lid", Catch: "case",
            Root: (0, side * face, h), Tip: (0, side * face, h - V("clip.l")), Bends: side > 0 ? "-Y" : "+Y",
            Hook: V("clip.hook"), Lead: V("clip.lead"), Why: "holds the lid, opened to change the battery", Fit: "slip");

        return new Model
        {
            Name = "clipbox",
            Envelope = new(220, 220, 250),
            Params = ps,
            Bodies =
            [
                new("case", "parts/clipbox.py", MinWall: 1.2),
                new("lid", "parts/clipbox.py", "-Z", Note: "its face on the bed, the clips standing", MinWall: 1.0),
                new("clip-coupon", "parts/clipbox.py", "-Z", BodyKind.Coupon, "one clip, printed the way the lid is"),
                new("catch-coupon", "parts/clipbox.py", Kind: BodyKind.Coupon, Note: "what it hooks into"),
            ],
            Dims =
            [
                new("case.bbox.x", V("box.w"), 0.01),
                new("case.bbox.z", h, 0.01),
                new("lid.bbox.y", V("box.d"), 0.01),
            ],
            // the lid comes down from above and lands on the rim: contact, so only sampled
            Sweeps = [new("lid", (0, 0, 30), ["case"], 0, Note: "pressed on from above", AllowSampled: true)],
            Snaps = [Clip("clip-back", 1), Clip("clip-front", -1)],
            Filament = Filaments.Petg,
            Estimate = new(ShellMm: 1.2, Infill: 0.2, DensityGcm3: 1.27),
            Views = [new("cutaway", Cut: ("case", "-X", 0)), new("open", Move: ("lid", (0, 0, 30)))],
        };
    }
}
