# Step 4 — fit: clearances, insertion paths, joints and clips

`dotnet run mech/tools/fit.cs` runs `pac.py fit` on the built STEPs and
gates `build/fit.json`.

## What is measured

- **Clearance** (`FitCheck`): the overlap volume of the two bodies, then
  their minimum surface distance. Overlap > 0.001 mm³ or a gap under
  `MinGap` is a problem.
- **Sweep** (`SweepCheck`): the moving body travels the straight path from
  `position + From` to its position, against each `Against` body. Positions
  are reported along the path (0 = start, 1 = home).
- **Joint** (`Joint`): the moving bodies slide or turn over `Min..Max`,
  each against each `Against` body. Positions are in mm or degrees.
- **Named fit** (`FitCheck(..., Fit: "slip")`): the fit's gap on a tight, a
  usual and a loose printer (`fits.md`).
- **Clip** (`Snap`): whether its arm breaks, goes in, holds and has room to
  bend, under its own line, `SNAP PROBLEMS: 0` (`snaps.md`). Sweeps and joints
  between a clip's two bodies are done without its hook, which bends aside.

The overlap comes first because `distance_to` measures surface to surface:
a body buried entirely inside another reads a positive distance.

## Proven, sampled, clash

A sweep starts with `Steps + 1` positions, a joint with 25 and its
assembly position. Between two of
them the gap cannot shrink by more than the body travels, so the tool
knows how close it could get in between, and adds positions where that is
not enough:

| Result | Means | Gate |
|---|---|---|
| `proven` | clear by MinGap at every position, not just the tried ones | passes |
| `sampled` | no tried position was too close, but some stretch between them stays unproven | a sweep passes, a joint fails |
| `clash` | a position overlaps or is under MinGap; the first one met is given | fails |

`sampled` is normal for a part guided closely all the way (a panel in a
groove, a pin in its hole along its axis): proving it would take thousands
of positions, and the tool stops after 400 more. `AllowSampled` sets which
way it goes: true by default on a sweep, false on a joint. For a joint
that slides on its guide, set it to true and say why in `Note`; or lower
`MinGap`, since the proof needs the real gap to be clearly above it.

Each joint moves alone, the others at rest: two that can collide with each
other at some combination of positions are not seen. Declare a keep-out
body for the swing of one, and check the other against it.

## Reference bodies

Mating parts that are not printed are `BodyKind.Reference` bodies, built by
a script like any other:

- **A board**: `pac.import_step("../pcb/build/controller.step")` from
  `kicad-cli pcb export step` (`pcb-bridge.md`), or a plain plate from its
  outline when only the edges matter.
- **A bought part**: its maker's STEP, or a simple solid from its datasheet
  drawing (`Datasheet` parameters).
- **A keep-out**: a box or cylinder for space that must stay free — a
  connector's mating plug, a finger, a cable bend radius, a part's swing.

Imported files go into part.cs's `Inputs`, so a changed board makes the
build stale; under make.cs, list them in the build stage's `Inputs` in
`mech/tools/stages.cs` too, or `--status` misses the change
(`pcb-bridge.md`).

## Choosing the gaps

`MinGap` is the fit you designed for, minus the geometry's own slack: the
example's pin has a 0.20 mm slip gap per side and checks ≥ 0.15. For a
part that must merely not collide (a board in a case), use the loose fit
or a few tenths. A sweep's gap may be smaller than the seated clearance
when the path is guided.

## Sweeps are paths, not magic

A sweep is a straight line. A part that tilts in, or goes in two moves,
takes two sweeps (one per segment: the second starts where the first
ends). A part that swings is a `Joint`. Cost grows with positions × bodies ×
solid complexity: a pair that stays far apart takes about 25 positions, a
closely guided one about 425 (10 to 15 s on a detailed part). Leave `Steps`
at 24: the tool adds positions where they matter.
