# pcb-bridge — parts that mate with a pcb-as-code board

An enclosure, a bracket or a front bezel for a pcb-as-code project takes
its interface numbers from the board, never retyped: when the board moves
a connector, the case moves its cutout on the next build: the stale check
reports the build stale, and export refuses it until it is rebuilt.

A project may keep the numbers both sides share (panel size, mounting
holes, the board outline's datum, the generators' page offset) in one
dependency-free file in `pcb/tools/` (`case.cs` by convention): a
`public static class Case` of constants with no includes of its own. The
board's generator step writes it (pcb-as-code's `step4-pcb.md`); a case
started before its board writes it at its step 1. The generators and
part.cs read it from then on.

**part.cs carries no `#:include`.** Every consumer of part.cs includes
what part.cs uses: once part.cs uses `Case` or the board readers below,
add each file to `mech/tools/tests/`'s csproj as
`..\..\..\pcb\tools\<name>.cs` and to every entry tool that includes
part.cs (build.cs and the gates after it) as
`#:include ../../pcb/tools/<name>.cs` (`kickoff.md`).

**Answers left `TBD` at the kickoff** (the mates and panel size, under
`/project-as-code` before the boards existed): step 1 takes them from the
routed boards (`pcb/<board>.kicad_pcb`, which route.cs writes; the
generator's `pcb/build/<board>.placed.kicad_pcb` is not what part.cs
reads) and `case.cs`, as below, and records them in `docs/mech.md` in
place of the `TBD`. A board not routed yet keeps its `TBD`, and the
part keeps the example's numbers for it until it is.

## Reading the board in part.cs (C#)

The project's `pcb/tools/` already has the board reader. Include it by
relative path in every consumer of part.cs (each entry tool and the test
csproj, as above) rather than copying it (part.cs then also needs `mech.cs`, which
every consumer already includes):

```csharp
#:include ../../pcb/tools/sexpr.cs
#:include ../../pcb/tools/kicad.cs
#:include ../../pcb/tools/boardfile.cs
```

(in the csproj: `<Compile Include="..\..\..\pcb\tools\sexpr.cs" />` and
the same for the other two). Then, in part.cs:

```csharp
var root = Mech.Layout.Here([]).Root;                 // mech/, from a tool or from the tests
var board = PcbFile.Board.Load(Path.Combine(root, "../pcb/controller.kicad_pcb"));
var edge = board.EdgeContours();                      // outlines, nm, KiCad page coords
var holes = board.Footprints.Where(f => f.Ref.StartsWith("H")).SelectMany(f => f.Pads)
    .Where(p => p.Type is "thru_hole" or "np_thru_hole");
```

- **Units and axes.** boardfile works in nm integers with **y down** in
  KiCad page coordinates. Convert to mm (`/ 1e6`), flip y, and re-centre on
  the board (the outline's bounding-box centre) or on whatever datum the
  case uses. Do this once, in a helper in part.cs, with a test.
- **Make the numbers parameters**: `new Param("board.w", w, Source:
  Source.Derived, Ref: "controller.kicad_pcb Edge.Cuts")`, mounting holes,
  connector centres. Scripts never read the board.
- **Inputs.** A board the model declares in `Boards` is an input of the
  model's gates already (check.cs, export.cs);
  a board file read any other way goes in `Model.Inputs`
  (`"../pcb/controller.kicad_pcb"`). An edited board then makes the build
  stale (by content: a re-saved board with the same bytes does not). The
  `pcb/tools` files the entry tools include for part.cs (`case.cs`, the
  board readers) are inputs automatically. Add the same board files to the
  build stage's inputs in `mech/tools/stages.cs`, project-root relative
  there (`"pcb/controller.kicad_pcb"`): `Model.Inputs` is mech-relative,
  stages.cs is not. The board pipeline's
  `make.cs` runs this one downstream (`make.md`), so one
  `dotnet run pcb/tools/make.cs` covers board and case.
- Where pcb-as-code's `design.cs` holds the number (a slot width, a panel
  constant in a library file), include it instead and use the constant —
  the design wins over its outputs. A constant that only lives in an entry
  file (`gen_*.cs`) cannot be included: move it to a library file in the
  pcb project first.

## The board in the renders (Board)

Declare each board in `Model.Boards` (`step1-part.md`): `build.cs` exports it
with kicad-cli on every build (the bare board with its silkscreen and mask,
then its parts' 3D models, into `build/boards/`), pac.py places it, and every
assembly render and `AssemblyView` show the real board with its parts in
place of the keep-out boxes it `Replaces` (assembly.step itself keeps every
body — the keep-outs included — beside the boards).

- kicad-cli: `KICAD_CLI`, then PATH, then the newest KiCad install; a model
  with boards and no kicad-cli is a BUILD problem. A model with no boards
  never needs it.
- **Origin** is the page point of the board's design centre: for a
  pcb-as-code board, the generators' page offset. Keep that constant in
  `pcb/tools/case.cs` (beside the case's interface constants) and use it,
  never the literal.
- Footprints without a 3D model export nothing (build.cs counts the model
  files kicad-cli could not find); a board with none leaves no parts mesh.
- kicad-cli writes a `.kicad_prl` beside the board: keep `*.kicad_prl`
  gitignored in the pcb project.
- The board models are never fit-checked: component models are rarely
  clean solids. Fit against the keep-outs below.

## The board as a reference body (fit)

```
kicad-cli pcb export step --subst-models --min-distance 0.01mm -f -o pcb/build/controller.step pcb/controller.kicad_pcb
```

- `--board-only` gives the bare FR4 (edges, slots, holes); without it the
  parts' 3D models come too — the tall ones are what collide with a lid.
  Footprints without a 3D model export nothing: cover them with keep-out
  boxes from their datasheet heights.
- Run it by hand after a board change (or from a small tool added as a
  stage to the board's `pcb/tools/stages.cs`, ahead of the case) and list the STEP
  in `Model.Inputs` (mech-relative) and in the build stage's `Inputs` in
  `mech/tools/stages.cs` (project-root relative; beyond build.cs's own `#:include` closure,
  make.cs stamps only what stages.cs lists). The script imports it as a `Reference` body
  (`pac.import_step`) and places it from part.cs numbers (KiCad's STEP
  origin is the page origin unless `--grid-origin`/`--drill-origin`/
  `--user-origin` is given: pick one and keep it).
- Typical checks: the board against every case body (`FitCheck` with
  `Fit: "loose"`), the board's slide into its slots (`SweepCheck`), connector
  mates (a keep-out the size of the mating plug, in front of the cutout,
  against the case).

## Panels that are boards

When PCBs replace an enclosure's end panels, the case's interface is the
panel's outline and screw holes: read them from the panel boards' Edge.Cuts
and holes, give the case a seat (rabbet or ledge) per panel and a boss per
screw, and sweep the boards that slide in past those bosses.
