# Which way up to print

`dotnet run mech/tools/orient.cs [-- <body>...]` compares the six
straight directions and every flat face the part can lie on, and recommends
one. It tries no angle in between. It needs a good build. It advises
and never blocks: it is no stage of `make.cs`, and nothing changes until
`part.cs` says so.

Run it when a body is new, when its shape changed, or when `check.cs` or
`strength.cs` prints the line that names it.

## Read the answer

```
bracket: 4 directions, now +Z
  up  supports  on fits  holes     bears     height
  +Z  none      no       upright   2.2 x     30 mm   <- now
  +X  none      bridge   sideways  over 4 x  40 mm
  -X  none      bridge   sideways  over 4 x  40 mm
  +Y  none      bridge   sideways  2.7 x (not settled)  30 mm
  dropped, tips over: -Z, -Y
  a trade: +X, bears at least 1.8 times more, but bracket.hole.d prints sideways and has a slip fit (part.cs: Up: "+X")
  everything is borne today, so +Z is fine to keep
```

| Answer | Means | Do |
|---|---|---|
| `keep it` | no other direction is better on any point | nothing |
| `nothing beats ..., but it does not bear ...` | today's direction is `WEAK` and no other is known to bear the load | change the part (`strength.md`) |
| `no other direction can be recommended` | today's was dropped, and so was every other | change the part: it needs a flat face to stand on |
| `clearly better` | better on at least one point, worse on none | change `part.cs` as it says, rebuild |
| `a trade` | better on one point, worse on another | the user's choice: show both sides and the picture |

The points, in the order they count. Each one decides only when those before
it are about equal; when all are, the lower direction comes first, then the
one with the wider base:

1. **Loads borne, and clips.** A direction in which a declared load is `weak`,
   or a clip breaks (`snaps.md`), is never recommended.
2. **Fits and critical holes.** Supports on a surface that mates with another
   body, then round holes and pins that print on their side, then bridges on
   such a surface. Only surfaces in
   a `Clearances` entry with a `Fit`, and holes with such a fit or a
   `Critical` size (every hole of that size), count.
3. **Supports**: the volume to be held up, in cm3. It ranks directions; the
   slicer prints far less filament than that.
4. **Strength to spare**, up to twice what the load asks for.
5. **Steadiness**, for a part over three times as tall as its base is wide.

A direction is dropped when the part is too big for the printer that way, has
no flat face on the bed, tips over, or stands over 20 times as tall as its
base is wide.

`mech/build/orient/<body>.png` shows today's direction beside the recommended
one, supports in red. Look at it before you change anything.

## Set it in part.cs

- `Up: "+X"` for one of the six straight directions.
- `Bed: (x, y, z)` for a sloped face: a point on the flat face that lies on
  the printer, in assembly coordinates and computed from the parameters. Leave
  `Up` out. The build refuses a point that is on no flat face, on an edge, or
  on a face the part cannot lie on. orient.cs prints a point well inside the face as
  numbers; write it as a formula, or the next dimension change moves the face
  away from it.

Print a coupon the same way up as its part, or it tests nothing.

## Bridges

A gap closed on two facing sides prints without support up to
`Directions.Bridge`, 5 mm. Wider ones sag. Slicers bridge up to 10 mm on their
default settings, so when a gap between 5 and 10 mm matters the report says to
lower the slicer's limit. The rules are `Directions = new(Bridge: 5, AlikeCm3:
0.2, AlikeStrength: 0.1)` on the model: the last two are how close two
directions must be to count as equal.

## Strength

With `Loads` on the body, each direction is solved like `strength.cs` does,
and the same limits apply (`strength.md`: an estimate, not a test). A solve
takes from seconds to a minute or two, so only what can change the answer is
solved: today's direction first. When that one has less than twice what the
load asks for, or has not settled, the straight ones follow, and the best two
sloped ones. Whatever is recommended has been solved. `?` marks one left out. What was solved is kept
in `mech/.stamps/strength/`.

`over 4 x` is a floor: past twice the asked factor the solver stops refining.
`(not settled)` means the figure still changed with the mesh; it never makes a
direction better.

A clip counts like a load, `bears` being what its arm may stretch over what it
does. That needs no solver, and a direction in which one breaks is not solved.

Without a load or a clip, or without the solver, the comparison leaves strength
out and says so.
