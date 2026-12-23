# Step 6 — export

`dotnet run mech/tools/export.cs` writes `mech/out/`:

| File | For |
|---|---|
| `<body>.stl` | the slicer: print pose, on z = 0, one per part and coupon |
| `<body>.step` | CAD (Fusion 360): assembly coordinates, one per part and coupon |
| `assembly.step` | every body in place, references included |
| `renders/*.png` | the review views |
| `manifest.json` | per file: sha256, bytes; per STL: body, kind, up (or bed, the point its `Bed` names), size, volume |

## It refuses

- anything stale: an input whose content changed, appeared or went away
  since the last good build (part.cs and its libraries, pac.py, the
  scripts, requirements.txt, the model's `Inputs` and its `Boards`' board
  files; judged by sha256 against
  `build/inputs.json`, so a touch is not a change), a build output,
  `fit.json` or a render written before that build started, or a
  params.json that differs from what part.cs writes now;
- missing renders;
- a `mech/params.xlsx` holding edits never pulled into part.cs
  (`SHEET <name>: sheet value <v> not pulled`): run `sheet.cs -- pull`; or
  holding a sheet problem (`SHEET <problem>`, for example a conflict because
  part.cs changed since the sheet was made), which pull refuses too: fix the
  cell, or delete the sheet to discard it;
- any DIM, MESH, FIT or SNAP problem, re-checked from the build's own files;
- a declared load that is weak, or not solved for this very solid, load and
  print setting.

It prints `EXPORT REFUSED` with the list. Fix, then re-run the chain:
build → check → fit → strength → render → export.

`out/` is committed: it is the deliverable. A file in it is replaced only
when its content changes (`Deliverables.Publish` in mech.cs), files the
build no longer makes are removed, and the manifest keeps its date when no
file changed, so an export of an unchanged build leaves no diff. A STEP file
is compared by `Deliverables.StepCanonical`: OpenCASCADE writes the clock
into the header, numbers the entities and attaches an assembly's colours to
equivalent solids in an order that changes from run to run, so those are
ignored (the geometry and the set of colours are compared). Units are millimetres throughout; Cura and every common slicer
read STL as mm.
