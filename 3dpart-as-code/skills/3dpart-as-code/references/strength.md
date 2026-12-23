# Strength: loads, and what the solver says

`dotnet run mech/tools/strength.cs` solves every load `part.cs` declares on
the body's STEP (finite elements, NGSolve) and judges it:
`STRENGTH PROBLEMS: 0`. It is part of the pipeline, after fit. A model with
no loads passes at once, with a line saying that nothing was checked.

The first load a project solves makes `mech/.venv-fea` from
`mech/requirements-fea.txt`, a download of about 380 MB. It is apart from
`mech/.venv`: the two kernels must not meet. `PAC_FEA_PYTHON` (a full path)
points at one that already exists.

## Declare what the part bears

```csharp
Estimate = new(ShellMm: 1.2, Infill: 0.2, DensityGcm3: 1.27),
Filament = Filaments.Petg,
Loads =
[
    new("shelf", "bracket",
        [new((-sx, ut / 2, sz)), new((sx, ut / 2, sz))],       // held in the two screw holes
        [new((0, d, t / 2), Newtons: (0, 0, -5))],             // pushed on the front edge
        "a light push down on the front edge", MaxMove: 1),
],
```

- **Points choose faces.** `Hold` and `Push` name a face by a point on it, in
  assembly coordinates, computed from the parameters. For a hole, a point on
  its axis takes the hole's wall. A point on an edge is refused.
- **Hold**: the face does not move. `new(at, "z")` holds it in z alone, for a
  face that rests on something and may slide. Holding is perfectly rigid; if
  the wall or screw gives, so does the part, more than the solver says.
- **Push**: exactly one of `Newtons` (the total, spread over the face),
  `Pressure` (MPa, into the face) and `Torque` (N mm). 1 kg hanging is 10 N;
  a finger is 10 to 40 N.
- **Lasting: true** for a load that stays for weeks. Plastic creeps: the part
  then counts for a fifth of its strength and half its stiffness (the
  `Filament`'s `LastingShare` and `LastingStiffness`).
- **Limits**: `MinFactor` (2) is how many times the load the plastic must
  bear, `MinBuckling` (3) how many times before it bows sideways, `MaxMove`
  (mm) how far it may move, unlimited when unset. Take a larger factor where a
  break would cost more than a reprint.
- **Why** says where the load comes from. A load nobody can explain is a
  guess: ask the user.
- **Estimate and Filament count here.** The slicer must print at least that
  shell and infill. The layers lie across the body's `Up`, or along its `Bed` face. `Filaments` has
  PLA, matte PLA, PETG, PCTG, ASA, ABS and a PC blend with cautious figures;
  brands differ by a factor of two, so for a part that matters declare a
  `Filament` from the maker's data sheet: tensile strengths (X-Y and Z), never
  the bending strength.
- **A part that moves** (a `Joint`) is solved where it is drawn. A position
  that matters is a load of its own, with its force turned to match.

One load per way of failing: the heaviest thing it holds, the pull when
someone grabs it, the push when a plug goes in.

## Read the answer

```
load shelf on bracket, PETG: holds
  held: 42.73 mm2, (-13.71, -0.01, 18.3) to (-10.29, 4.01, 21.7)
  held: 42.73 mm2, (10.29, -0.01, 18.3) to (13.71, 4.01, 21.7)
  pushed: 160 mm2, (-20, 30, 0) to (20, 30, 4)
  bears 4.68 x the load, needs 2; most stress at (12.15, 4, 17.11)
  bows at over 30 x the load, needs 3
  moves about 0.38 mm, at most 1, at (0, 30, 0)
```

**Check the faces first.** The likeliest mistake is a point that chose the
wrong one, and no gate can see it. `render.cs` also draws each load
(`<body>-load-<name>-*.png`).

| Verdict | Means | Do |
|---|---|---|
| `holds` | every figure settled within its limit | nothing |
| `weak` | a limit is missed | thicken or fillet where the stress is; add a rib; turn the part so the layers are not pulled apart (`orient.cs -- <body>` compares the directions, `orientation.md`); more shell (infill adds little); share the load over a larger face |
| `unsettled` | the figure is still changing with the mesh | usually a sharp inside corner in the load's path: give it a fillet, which the part needs anyway |

`unsettled` fails the gate like `weak`. It means that the stress or the bowing
still changed by over 5 % from one mesh to the next, or the movement by over
10 %, and is not clear of its limit either.

A large thin part with small fillets can also run out of mesh: the smallest
fillets take most of it. Leave out the ones that carry nothing, or make the
part so much stronger that every mesh agrees it is far from its limit.

`AllowUnsettled: true` on a load lets through a figure that is within its
limit but has not settled: the load then reads `holds, not settled (allowed)`,
with a `warning:` line per open figure. Say why in `Why`; a figure past its
limit still fails.

A case that cannot be set up is a problem too: a point near no face, holds
that leave the part free to slide or turn, a push on a held face, a solid
that cannot be meshed, a part so small that all of it is within 1.2 mm of a
hold or a sharp inside corner. `no solver: ...` means that `mech/.venv-fea`
could not be made, or that `PAC_FEA_PYTHON` names no file.

What was solved is kept in `mech/.stamps/strength/`, so only a changed solid,
load, print setting or solver is solved again. A load takes from a few
seconds to a minute or two.

## How far to trust it

It is an estimate, never a certificate. Do not use it for anything a person's
safety depends on.

- Against 24 kinds of published PLA bars (notched, 10 to 90 % infill) it
  promised 62 to 88 % of the average load at which they broke. A bar bore 1.1
  to 1.6 times what it promised.
- Never compared with a test: any plastic but PLA, loads that last, bowing of parts with
  infill. The lasting shares are an estimate.
- The stress is read 1.2 mm away from holds and sharp inside corners, since
  plastic does not feel a smaller notch.
- **A clip** is not a load: `fit.cs` judges it (`snaps.md`).
- **Left out**: impact and dropping, heat (PLA softens around 55 °C), vibration
  and repeated loads, what a screw head or an insert does to the plastic, glue,
  friction, parts pushing on each other, the part's own weight.

For those, use a larger `MinFactor`, or print one and load it.
