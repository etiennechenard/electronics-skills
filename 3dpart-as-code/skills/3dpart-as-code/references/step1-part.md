# Step 1 — part.cs: every number, once

`mech/tools/part.cs` builds one `Model` (`Part.PartDesign.Model`). The
geometry scripts read it as `build/params.json`; the gates read it
directly. Copy the example's shape and replace its content.

In a board project, first fill `docs/mech.md`'s `TBD` board answers
from the routed boards, and write `pcb/tools/case.cs` when the boards'
step has not (`pcb-bridge.md`: what it holds, and the csproj and entry
tool lines that include it).

Once `dotnet run mech/tools/build.cs` passes on the project's own
`part.cs` and scripts (BUILD PROBLEMS: 0, step 2), delete the example:
`mech/parts/bracket.py` and `mech/out/` (the example's exports, which
the project's export writes anew; the kickoff kept them so the pipeline stayed green until now). The copy in
`mech/tools/tests/example/` stays: it is the pipeline tests' fixture.

## Parameters

```csharp
new Param("hole.d", pinD.Value + 2 * slip.Gap, Source: Source.Derived, Tol: 0.05,
          Critical: true, Ref: "pin.d + 2 x slip", Note: "the pin's hole")
```

- **Names** are dotted, body or feature first (`lid.wall.t`, `slot.w`). The
  scripts index by them (`P["slot.w"]`).
- **Unit** is mm unless stated (`"deg"` for angles).
- **Source:** `Chosen` (a design decision), `Derived` (computed from other
  parameters — compute it in C#, never in the script, and put the formula
  in `Ref`), `Measured` (calipers; `Ref` = the measurement id), `Datasheet`
  (a maker drawing or STEP; `Ref` = the document and page).
- **Tol** is what the printed part may deviate before it stops working.
  **Critical** marks the numbers the part's function hangs on — a critical
  parameter needs a tolerance, and an `ExpectedDim` that probes it (the
  model test checks this).
- **Editable from the parameter sheet** (`sheet.cs`, step 5) means one literal per declaration:
  `new("x", 4.0, ...)`, never an expression or a shared variable. Names stay
  unique across parameters *and* fits. A derived number is computed in C#
  and is locked on the sheet (with its `Ref` as the reason).
- Derive in C#: a hole from its pin and fit, a wall from its screw boss, a
  lid from the box. A number typed twice is a number that drifts.

## Fits

Four named fits, gap per side: `snug` 0.15, `slip` 0.20, `loose` 0.35,
`together` 0.40 mm. They are chosen to work on an untuned FDM printer;
`fits.md` says how to choose one, and why there is no press fit. Declare
them in `part.cs` as `Fits = [...]` with one literal gap per
`new("slip", 0.20, "note", FitUse.Slide)` (the example does) so they can
be tuned from the parameter sheet. Every mating pair uses a named fit,
never a bare gap. Add project fits by name (`new Fit("groove", 0.20,
"...", FitUse.Slide)`): the `Use` is what lets the FIT gate judge it.

## Bodies

```csharp
new Body("lid", "parts/case.py", Up: "-Z", Note: "printed upside down: the top face on the bed")
```

- One script may produce several bodies; each body is one file name
  (letters, digits, `-`, `_`).
- **Up** is the part axis that points up on the printer. Choose it for the
  strength direction (layers are weakest in tension across them), the
  surfaces that matter (the bed face is flat and smooth), and the
  overhangs. Write the reason in `Note`. Once it builds,
  `dotnet run mech/tools/orient.cs -- <body>` compares the directions and
  recommends one (`orientation.md`).
- **Bed**, instead of `Up`, prints the body on a sloped face: a point on the
  flat face that lies on the printer, in assembly coordinates, computed from
  the parameters.
- **Kind**: `Part` (printed), `Coupon` (a printed test slice, step 5),
  `Reference` (a mating board, a bought part, a keep-out volume — fit-checked,
  never printed).
- **MinWall** (mm) and **MaxOverhang** (mm², the largest single one): this
  body's limits, gated by check.cs (step 3). Unset, they are only
  reported. Set MinWall from the start (1.2 is three lines of a 0.4 mm
  nozzle); set MaxOverhang after reading the first report. A wall thin on
  purpose goes in the model's `ThinSpots`: `new("lid", lo, hi, "why")`,
  `lo` and `hi` being the (x, y, z) corners, in assembly coordinates, of a
  box around both faces of that wall.
- **Color** (`"#c0c0c8"`): the body's colour in the renders; unset, the
  palette picks one. Give bought parts a recognisable colour (a switch
  silver, a battery black).

## Boards (pcb-as-code projects)

```csharp
Boards =
[
    new("ctl-pcb", "../pcb/controller.kicad_pcb", Origin: (150, 100), X: "+X", Y: "+Y", At: (0, 0, ctlZ),
        Replaces: ["controller", "controller-parts"]),
]
```

A board shown in place, with its parts' 3D models, in every assembly
render and in `assembly.step` (`pcb-bridge.md`). Display only: fits stay on
keep-out `Reference` bodies, which `Replaces` hides from the renders.
- **Origin**: the KiCad page point (mm) that becomes the board's zero, its
  design centre (pcb-as-code's page offset; read the constant, never retype it).
- **X, Y**: the assembly axes the board's +x and its up (KiCad −y) point
  along. Its F face looks along X × Y: a flat board with parts up is
  `"+X", "+Y"`; a front panel seen from the front with F outside is
  `"-X", "+Z"` (F along +Y).
- **At**: where Origin lands, on the board's B face.
- The `.kicad_pcb` is a build input: an edited board makes the build stale.

## Assembly views

```csharp
Views =
[
    new("open", Hide: ["lid"]),
    new("cutaway", Cut: ("lid", "+X", 0)),            // the lid's X >= 0 half, cut faces capped
    new("exploded", Move: ("lid", (0, 0, 120))),
]
```

Extra assembly renders for seeing inside a closed part (`assembly-<view>-
iso.png`, `-isoback.png`): hide bodies or boards, cut one body at an axis
plane, move one body. Declare them from the start for any enclosure: the
reviewers read them too.

## Expected dimensions

`ExpectedDim.Of(param, "<body>.<feature>", tol)` binds a probe to its
parameter. Every critical parameter gets one; so do the overall sizes
(`<body>.bbox.x|y|z`, automatic) and every mating feature. The tolerance
here is the geometry's (0.01 mm for exact CAD): the print tolerance lives
in the parameter and the fits.

## Clearances, sweeps and joints

- `new FitCheck("pin", "bracket", minGap)` — in assembly position, no
  overlap and at least minGap between the two. Add `Fit: "slip"` when the
  pair uses a named fit: the gate then also judges it on a tight, a usual
  and a loose printer (`fits.md`).
- `new SweepCheck("board", (0, 120, 0), ["case-left", "case-right"], minGap)`
  — the body travels from its position offset by `From` to its assembly
  position, staying minGap clear of every `Against` body. One per insertion
  path from the interrogation.
- `new Joint("hinge", JointKind.Turn, ["lid"], axis, at, 0, 110, ["box"], minGap)`
  — a part that moves in use: the bodies turn (degrees, right-hand about
  `axis` through `at`) or slide (mm along `axis`) over the whole range, 0
  being the assembly position. One per hinge, slider, knob or latch.

- `new Snap("clip-back", "lid", "case", root, tip, "-Y", hook, lead, why)`
  — a clip: a straight arm on one body that hooks into another. One per clip
  (`snaps.md`).

## Loads

`Loads = [...]`: what holds a body, what pushes on it, how hard and for how
long, with the `Filament` it is printed in. One per way it could fail, from
the interrogation's loads. `strength.md` has the form, the limits and how far
the answer can be trusted. A part that bears nothing needs none.

## Annotations

`Annotations = [...]` says where each parameter sits on a body, in assembly
coordinates computed from the parameters themselves: `new("bracket.w",
"bracket", (-w / 2, -3, h + 3), (w / 2, -3, h + 3))` is a dimension line
(its length must equal the value — `Validate` refuses one that does not),
`new("fillet.r", "bracket", (x, y, z))` a labelled point. Set lines a few mm
off the faces, and give parallel dimensions different offsets so they do
not stack. render.cs draws them as `<body>-dims-*.png`, numbered by the
parameter's position in `Params`; the parameter sheet shows that number in
its `#` column beside the views. Annotate every number the user may want to
tune; a parameter with none shows no `#`.

## Envelope and the rest

- `Envelope = new(x, y, z)` — the user's printer.
- `Inputs = ["../pcb/controller.kicad_pcb"]` — files outside tools/ and
  parts/ the model or a script reads; a change to one's content makes the
  build stale (for make.cs too once the file is in the build stage's
  `Inputs` in `mech/tools/stages.cs`).
  The `Boards` the model declares are added to the build's own record
  without listing them; make.cs still needs every board file in the build
  stage's `Inputs` in `mech/tools/stages.cs` (`pcb-bridge.md`).
- `Estimate = new(ShellMm: 1.2, Infill: 0.2, DensityGcm3: 1.27)` — the
  print settings check.cs estimates each body's filament with. Optional
  unless there are `Loads`: the strength gate then takes ShellMm and Infill as
  the least the slicer will print.
- `Printer` — the printer errors the fits are judged with (`fits.md`).
- `Tolerance` / `AngularTolerance` — STL chord error (default 0.01 mm) and
  angle (0.1 rad). Coarser for very large parts if the STL gets huge.

## Gate

`Model.Validate()` empty (build.cs refuses otherwise) and
`dotnet test mech/tools/tests` green. Add the project's own invariants to
`ModelTests` — a lid wider than its box by exactly two walls, a board
thinner than its slot by the slip fit.
