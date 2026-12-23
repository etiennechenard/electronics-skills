# Step 3 — check: dimensions and meshes

`dotnet run mech/tools/check.cs` — refuses a stale build (`STALE
PROBLEMS`), then two gates.

## DIM

Every `ExpectedDim` against its probe: missing probes and values outside
nominal ± tol are problems. In reproduce mode the source rule joins in:
a critical parameter that is `Chosen`, or `Measured`/`Datasheet`/`Derived`
without a `Ref`, is a problem (`reproduce-mode.md`).

A DIM failure is fixed in part.cs or the script — never by widening the
tolerance until it passes. The tolerance says what the part tolerates;
the geometry must honour it.

## MESH

Every printed body's STL (print pose):

| Problem | Means | Usual cause |
|---|---|---|
| open edges | not watertight | an export of a non-solid (a face, a shell) |
| non-manifold edges | more than two faces on an edge | two solids touching along an edge, fused badly |
| edges wound opposite ways | inconsistent normals | a mirrored body not re-oriented |
| N shells | more than one body in one STL | a boolean left a floating sliver; a split that did not separate |
| degenerate triangles | zero area | a feature thinner than the tessellation |
| volume not positive | inside-out | the same as wound-opposite, everywhere |
| does not fit the envelope | too big for the printer, as is or turned 90° about z | split the body (part.cs), or change `Up` or `Bed` |
| wall N mm, needs >= M | thinner than the body's `MinWall` | thicken it, or declare it in `ThinSpots` (below) |
| wall check incomplete | rays that never left the solid | an open mesh: fix that first |
| overhang N mm2, limit M | the largest single overhang is over `MaxOverhang` | chamfer it, print it another way up (`orient.cs -- <body>`, `orientation.md`), or raise the limit knowingly |
| tessellation lost material | mesh volume ≠ solid volume by > 1 % | `Tolerance` too coarse for small features |

pac validates solids before export, so on a healthy pipeline these stay at
zero; the gate exists because the slicer only ever sees the STL.

## The report

Three lines per printed body:

```
lid: 18432 triangles, 1 shell, 120 x 80 x 25 mm up -Z, 61.2 cm3, overhang beyond 45 deg: 312 mm2, about 41 g (estimate)
lid: thinnest wall 1.6 mm at (12, -40, 23.5), limit 1.2
lid: largest overhang 180 mm2 at (0, 38, 20), limit 200
```

Positions are assembly coordinates, the ones the scripts and part.cs use.
The weight appears when part.cs has an `Estimate`: a solid shell plus
infill, no support.

### Walls

The thinnest place in the body, from points about 1 mm apart over every
face: straight through to the opposite face, and the largest ball that
fits inside at that point (which sees a groove's corner close under a
rounded edge, where no two faces are parallel). An edge or a chamfer is
not a wall. Under the body's `MinWall` it is a problem. Thicken it, or, if
it is meant, declare it in `ThinSpots` with the reason.

Limits of the check: a thin spot smaller than the 1 mm spacing can be
missed; the tip of a wedge sharper than about 30 degrees reads as thin; a
wall curved on both sides reads up to 0.02 mm thin, from the STL's facets
(`Tolerance` on each face). The gate allows for that, so a wall drawn
exactly at `MinWall` passes, and so does a flat one 0.02 mm under it.

### Overhangs

The total beyond 45 degrees, then the largest single one and where it is.
(One degree of slack: an exact 45 degree chamfer does not count.)
Over the body's `MaxOverhang` that largest one is a problem. Without a
limit it is only reported, since support is the slicer's decision. But read
it: a large overhang on a functional surface usually means `Up` (or `Bed`) should
change (and the note in part.cs says why it did not). Once read, set the
limit just above it, so a later edit that adds a worse one is caught.
Bridges and the tops of horizontal holes count.

Printability beyond that (a bridge's length) is judged on the renders and in
the review (`3dpart-review`). Strength has its own gate, for the loads part.cs
declares (`strength.md`), and so do clips, in `fit.cs` (`snaps.md`).
