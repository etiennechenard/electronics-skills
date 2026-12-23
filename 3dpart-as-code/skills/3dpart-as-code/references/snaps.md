# Snaps: clips that bend, hook and hold

A clip is a straight arm that bends aside, hooks over its catch and springs
back. Declare each one in `part.cs` and `fit.cs` judges it as built:
`SNAP PROBLEMS: 0`, printed before the fit line. Without `Snaps` in part.cs
nothing changes.

## Declare it

```csharp
Filament = Filaments.Petg,
Snaps =
[
    new("clip-back", Arm: "lid", Catch: "case",
        Root: (0, face, h), Tip: (0, face, h - V("clip.l")), Bends: "-Y",
        Hook: V("clip.hook"), Lead: V("clip.lead"),
        Why: "holds the lid, opened to change the battery", Fit: "slip"),
],
```

- **Root and Tip**: two points on the arm's flat face, on the hook's side, in
  the middle of its width: where the arm leaves the body, and where the hook
  starts. In assembly coordinates, computed from the parameters.
- **Bends**: the way the arm moves aside, away from its hook.
- **Hook**: how far the hook stands out. **Lead**: the slope it goes in by,
  in degrees from the arm. Both are measured on the part and must match.
- **Fit**: the named fit between the arm and what it hooks into.
- **Reuse**: true by default, opened again and again. `false` for a clip that
  is closed once: it may stretch 1.7 times as far.
- **MaxPush** (40 N, a firm thumb) and **MinGrip** (0.4 mm, how much of the
  hook must stay caught).
- **Name** becomes a file name: letters, digits, `-` and `_`.

One entry per clip, even when two are alike: each is measured.

## Draw it

`pac.clip(...)` returns the arm and the pocket that takes its hook, both sized
from part.cs. Fuse the first to the body that bends, cut the second from the
one that is caught:

```python
arm, pocket = pac.clip(root, tip, "-Y", width, (t_root, t_hook), hook, lead, rounding, gap, rest)
lid += arm
case -= pocket
```

A clip drawn any other way is judged the same, as long as its arm is a straight
bar of rectangular section; it may taper, and lean up to 15 degrees. A ribbed,
grooved or round one is refused.
A complete box with two clips and their coupons is in the suite,
`tests/clipbox/` (in a project, `mech/tools/tests/clipbox/`).

What makes one work:

- **Long and thin.** The stretch falls with the square of the length. A PETG
  arm printed standing wants 15 to 20 mm for a hook of about 1.2 mm.
- **Thinner towards the hook**, to about half: it bends 1.6 times as far.
- **Round the root** by at least half the arm's thickness, on the hook's side
  above all. Clips snap at a sharp corner there.
- **A hook larger than the play.** On the loose printer all the play may be on
  one side: with a slip fit that takes 0.6 mm of the hook.
- **At rest when closed.** Plastic kept bent goes slack in weeks.
- **Lead 25 to 35 degrees.** Steeper is harder to push; far steeper locks.
- **Lying down is stronger**, about twice in stretch. When it must stand,
  make it longer or change the plastic.

## Read the answer

```
snap clip-back, lid on case: OK
  measured: arm 18 mm long, 1.6 mm thick where it bends most, 1 at the hook, 8 wide; hook 1.2 mm, lead 30 deg
  stretch 0.7%, limit 0.9% (PETG, opened again and again, across the layers)
  grip: 0.6 mm of the hook left on a loose printer with all the play on one side, needs 0.4
  push to close: about 3 N, between 1 and 5, at most 40
  room to bend: nothing in the way
  at rest when closed: yes
```

| Problem | Do |
|---|---|
| `the arm breaks` | the line names a length that is enough, and the plastics that would do; or print the arm lying down |
| `under 5 times as long as thick` | such a stub does not bend like an arm: make it longer or thinner |
| `the hook can slip off` | a longer hook, or a closer fit |
| `nothing of ... is over the hook` | the pocket's edge is missing or too far away |
| `too hard to close`, `does not go in` | a thinner, narrower or longer arm, or a gentler lead |
| `no room to bend` | move what is behind the arm: the line says what and where |
| `closed, the arm presses into ...` | the pocket is too small, or the arm sits too close |
| `not a plain bar`, `must be straight` | see "Draw it": such an arm cannot be judged |
| `re-run fit.cs` | the fit report is about another arm, or a clip that is gone |
| `Root ... is not on`, `no root found`, `no hook of` | the points in part.cs do not describe the arm that was built |

Warnings do not fail the gate: a sharp root, play along the arm of over 1 mm,
and a hook whose blunt end would land on the rim.

`render.cs` draws each arm at rest in its body's colour and, in red, bent as
far as it must go (`<body>-snap-<name>-*.png`).

**Paths and joints.** The hook overlaps its catch on the way in, which is its
job. On the sweeps and joints between a clip's two bodies `fit.cs` leaves out
the hook alone, and says so; the arm, the rest of the lid, and the hook against
every other body still count.

**Directions.** `orient.cs` counts a clip like a load: a direction in which one
breaks is never recommended (`orientation.md`).

## Which plastic

What an arm opened again and again may stretch. "Lying" is along the layers,
"standing" across them.

| `Filaments.` | Lying | Standing |
|---|---|---|
| `Pla` | 1.2 % | 0.6 % |
| `MattePla` | 0.9 % | 0.5 % |
| `Petg` | 2.1 % | 0.9 % |
| `Pctg` | 1.7 % | 0.9 % |
| `Asa` | 1.4 % | 0.4 % |
| `Abs` | 1.1 % | 0.5 % |
| `PcBlend` | 2.4 % | 0.9 % |

They come from makers' data sheets: 70 % of the stretch at which the plastic
yields, 60 % of that again for a clip opened often, and less across the layers
by the ratio of the two tensile strengths. For matte PLA and ABS no sheet gives
that stretch, so it is their bending strength over their stiffness, which is
lower.

For your own spool, start from the nearest one and give its sheet's figures:

```csharp
Filament = Filaments.Petg with { Name = "my PETG", E = 1900, InPlane = 45, Layers = 20, Yield = 0.045, Source = "..." },
```

`E` and the two strengths are in MPa. `Yield` is the elongation at yield as a
share (0.045 is 4.5 %), not the elongation at break. With `Yield = null` the
gate uses strength over stiffness, which is strict, and says so. `Friction`,
of the plastic on itself, only counts in the push to close; its 0.4 is a guess
for every plastic. A clip in
another plastic than the model's takes its own: `new Snap(..., Filament:
Filaments.Pctg)`.

PLA goes slack fastest and softens in a warm car. PETG is the usual choice for
a clip that is used.

## How far to trust it

An estimate, never a test.

- The stretch reproduces the worked example of Bayer's "Snap-Fit Joints for
  Plastics". Printed bars of PLA, PETG and ABS, bent by their maker until they
  gave, reached 2 to 6 times the limits above. For matte PLA there is no such
  check: its limit comes from those same bars.
- The push came within half to twice what 16 printed clips took (Manan and
  Zahid 2025). It is a range for that reason.
- **How hard it is to open is not given.** The same formula promised those 16
  clips 1 to 5 times what they held. Print the coupon and pull.
- **Left out**: how many openings it lasts, heat, impact, arms that twist or
  curve, ring-shaped snaps, a catch that gives way too, and the bending once
  the two bodies are partly in: room to bend is checked where they are closed.

## Coupon

Declare the two in part.cs as `BodyKind.Coupon` bodies
(`step5-render-coupons.md`), cut them from the real ones, and print both the same way
up as their parts. Ten minutes answer what no formula does: how it feels, and
how hard it is to open.

```python
pac.coupon("clip-coupon", lid, lo=(...), hi=(...))
pac.coupon("catch-coupon", case, lo=(...), hi=(...))
```
