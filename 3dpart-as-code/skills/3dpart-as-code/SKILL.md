---
name: 3dpart-as-code
description: Build 3D-printable parts design-as-code — every number in a C# part.cs single source of truth, geometry in build123d scripts that hold none, STL/STEP regenerated as build outputs and gated (dimensions probed off the solid, watertight single-shell meshes inside the printer envelope, wall and overhang limits, clearances, insertion paths and joints over their full travel, fits judged on three printers, snap-fit clips judged on whether they break, hold and go in, declared loads solved for strength), with tooling as .NET 10 file-based apps (dotnet run tool.cs) in mech/tools. Design mode invents a part (an enclosure from a pcb-as-code board, a bracket); reproduce mode copies an existing one from a caliper measurement sheet. Use to work in a printed-part project (mech/, part.cs, parts/*.py) — adding a body, changing a dimension or fit, regenerating, checking, exporting STL for the slicer — or to add printed parts to an existing repository. For a new project, start with /project-as-code.
---

# 3dpart-as-code

**The part lives in code; STL and STEP are build outputs.** One C# file (`part.cs`) holds every number — parameters, named fits, bodies, expected dimensions, clearances and joints, clips, loads, the measurement sheet, the largest printable part. build123d scripts (`parts/*.py`) read those numbers from `params.json`, build the solids and probe their features; C# gates check the probes, the meshes and the fits; an exporter refuses anything stale or dirty. The workflow ends at a validated STL + STEP: printer, slicer and their settings stay out of it.

**Starting a new project? Run `/project-as-code` first.** It writes the project brief, checks the tools and runs this skill's kickoff from it (after the boards', when there are boards). This skill's own kickoff runs alone to add printed parts to an existing repository, or for a part on its own.

This file is the map; read the reference named for the stage you are working (paths relative to this file).

## Hard rules

1. **`part.cs` is the single source of truth.** Every number lives there: parameters (with tolerance, source and whether critical), named fits (snug, slip, loose, together — gap per side), bodies with their print orientation and wall/overhang limits, expected dimensions, clearances, sweeps, joints and clips, the filament and the loads each body must bear, the measurement sheet, the printer envelope. `build.cs` writes it to `build/params.json`.
2. **Geometry scripts hold no numbers.** `parts/<name>.py` reads `params.json` through `pac.py`, builds its bodies in assembly coordinates, registers them, probes the features part.cs expects, and calls `pac.finish()`. A literal dimension in a script is a bug (0, 1, 2 and ±1 as arithmetic are fine; a probe window's pads are the one exception — they place a measuring box, they never size the part).
3. **Regenerate, never hand-edit the outputs.** Opening the STEP in Fusion 360 (or any CAD) to LOOK is encouraged; a change made there is lost on the next build. Lasting changes go into `part.cs` or a script.
4. **Every stage gates**: build OK → `DIM PROBLEMS: 0` → `MESH PROBLEMS: 0` → `FIT PROBLEMS: 0` (and `SNAP PROBLEMS: 0` when part.cs has clips) → `STRENGTH PROBLEMS: 0` → renders → export. Every tool after build refuses a stale build — judged by content (sha256 of every input against `build/inputs.json`, the record a good build leaves), so a git checkout that keeps the bytes is not a change; the exporter re-runs the gates and refuses anything dirty. Regenerate with `dotnet run mech/tools/make.cs`: it runs only the stale stages (`references/make.md`).
5. **Probe the solid, never echo a parameter.** A probe measures the built geometry (`probe_cyl`, `probe_extent`, the automatic bbox and volume); recording `P["hole.d"]` as a probe proves nothing.
6. **Reproduce mode: no guessed critical number.** Every critical parameter is `Measured` or `Datasheet` with a `Ref` (measurement id, drawing), or `Derived` from those with its formula as `Ref` — the DIM gate holds it.
7. **The strength and clip gates are estimates.** They judge only the loads and clips part.cs declares; report their answers with their limits (`references/strength.md`, `references/snaps.md`), never as "strong enough", and never for something a person's safety depends on. Nobody promises how hard a clip is to open.
8. **Tests first for the tooling:** keep the copied xUnit suite green (`dotnet test mech/tools/tests`) and extend `ModelTests` with the project's own invariants.

## The pipeline

| Step | Produces | Gate | Read |
|---|---|---|---|
| 0. kickoff | interrogation (from `docs/brief.md` when /project-as-code wrote one), `mech/` scaffold, venv (build123d pinned), templates + suite copied, docs/mech.md | smoke + unit tests pass | `references/kickoff.md` |
| 1. part.cs | parameters, fits, bodies, expected dims, clearances/sweeps/joints (reproduce: the measurement sheet) | `Model.Validate()` empty, model tests | `references/step1-part.md`, `references/fits.md` (+ `references/reproduce-mode.md`) |
| 2. geometry | `parts/*.py` → STEP, STL (print pose), assembly STL, probes; `build.cs` (plus the boards' kicad-cli STEP exports) | `BUILD PROBLEMS: 0` (valid solids, every body built) | `references/step2-geometry.md` |
| 3. check | probes vs part.cs; printed meshes; envelope; thinnest wall and largest overhang against the body's limits; filament estimate; `check.cs` | `DIM PROBLEMS: 0`, `MESH PROBLEMS: 0` | `references/step3-check.md` |
| 4. fit | clearances, insertion sweeps and joints on the STEPs (mating boards and keep-outs as reference bodies), named fits on three printers; each clip measured and bent: does it break, hold, go in, have room; `fit.cs` | `FIT PROBLEMS: 0`, with clips `SNAP PROBLEMS: 0` | `references/step4-fit.md`, `references/snaps.md` |
| strength | each declared load solved on the body's STEP: how many times the load it bears, when it bows, how far it moves; `strength.cs` | `STRENGTH PROBLEMS: 0` | `references/strength.md` |
| orient (on request) | the six straight directions and every flat face the part can lie on, compared by loads borne, fits, supports and strength, with a recommendation and a picture; `orient.cs` | none: it advises | `references/orientation.md` |
| 5. render + coupons | PNG views (print poses, the assembly with the boards in place, open / cutaway / exploded views, numbered parameter dimensions, callouts, each load, each clip bent); optional coupon bodies; `render.cs` | read the renders | `references/step5-render-coupons.md` |
| sheet | `mech/params.xlsx`: every number beside the renders; the user edits cells, `sheet.cs -- pull` writes them back into part.cs | `SHEET PROBLEMS: 0` / `PULL PROBLEMS: 0` | `references/step5-render-coupons.md` (the parameter sheet) |
| 6. export | `out/`: STL + STEP per printed body, assembly.step, renders, manifest; `export.cs` | refuses stale or dirty | `references/step6-export.md` |
| make | every stale stage above (build → check → fit → strength → render → export), in order; `make.cs` | each stage's gate; `--status` = `STALE STAGES: 0` | `references/make.md` |
| review | multi-wave fresh-eyes sweep of part.cs, scripts, renders, docs | fixes in the source, rebuilt, gates re-run | the `3dpart-review` skill (`${CLAUDE_PLUGIN_ROOT}/skills/3dpart-review/`) |

Run from the project root: `dotnet run mech/tools/make.cs` (only the stale stages; `-- --status` says what is stale and why). By hand, the order is `build.cs`, `check.cs`, `fit.cs`, `strength.cs`, `render.cs`, `sheet.cs` (optional, for the user to tune numbers), `export.cs`. The user edits `mech/params.xlsx` and asks you to apply it: `dotnet run mech/tools/sheet.cs -- pull`, then rebuild (build, check, fit, strength, render, sheet). Run `3dpart-review` before printing anything big (hours of filament) and after any large change.

## Toolchain (this machine)

The versions named here are the tested ones: recommendations, not pins. A newer release usually works (point the tool's variable at it and re-run the test suite); only a hard minimum is required (.NET SDK 10.0.300 for `#:include`, Python 3.10 for build123d).

| Tool | Fact |
|---|---|
| .NET SDK | 10.0.300+ (`#:include`); tools are `dotnet run mech/tools/<tool>.cs` |
| Python | 3.12 tested, for the venv (`py -3.12`); `PAC_PYTHON_VERSION` (3.13) makes it from another. build123d needs 3.10+, and its OCP wheels lag new Pythons: a release too new may have none yet |
| build123d | 0.13.0 + cadquery-ocp-novtk 8.0.1.1.0, pinned in `mech/requirements.txt` (the project's file: raise the pins there, then rebuild and re-run the gates); build.cs creates `mech/.venv` on first run. `PAC_PYTHON` overrides the interpreter (tests, a shared venv) |
| ngsolve | 6.2.2608, pinned in `mech/requirements-fea.txt`, in its own `mech/.venv-fea` (about 380 MB, made when the first load is solved; its OpenCascade must not meet build123d's). `PAC_FEA_PYTHON` overrides the interpreter |
| kicad-cli | `pcb export step` for mating boards (`references/pcb-bridge.md`); `build.cs` runs it for every `Board` in part.cs (`KICAD_CLI` overrides the lookup) |
| Slicer | out of scope: `out/<body>.stl` is already in print orientation, on z = 0 |

## Templates (`templates/`, shipped, tested)

| File | Provides |
|---|---|
| `partmodel.cs` | `PartModel`: `Param`, `Fit`/`Fits` (+`FitUse`), `PrinterError`, `Body` (+`BodyKind` Part/Coupon/Reference, `Up` or `Bed`, `Color`, `MinWall`, `MaxOverhang`), `ThinOk`, `PrintEstimate`, `DirectionRules`, `Filament`/`Filaments`, `LoadCase` (+`Hold`, `Push`), `Snap`, `Board` (a KiCad board shown in the renders), `AssemblyView` (open / cutaway / exploded renders), `ExpectedDim`, `FitCheck`, `SweepCheck`, `Joint`, `Envelope`, `Measurement`, `Model` (`Validate`, `ToJson`, `Write`, `SheetMarkdown`) |
| `part.cs` | `Part.PartDesign.Model` — the project's model; ships a worked example (L-bracket, slip-fit pin, hole coupon) |
| `mech.cs` | `Mech`: `Layout` (every path under mech/, the build's inputs — following `#:include` lines, so a board project's `case.cs` counts), `Python` (venv ensure, run a script, pac stages), `KiCad` (find kicad-cli, export a board's STEPs), `Deliverables` (out/ written only on change; STEP compared without its clock, numbering and colour order) |
| `stl.cs` | `Mesh`: STL read/write, `MeshCheck.Analyze` (open/non-manifold/misoriented edges, shells, degenerate, volume, overhang), `LargestOverhang`, `Grams`, `FitsEnvelope`, `WallCheck.Measure` (thinnest wall) |
| `raster.cs` | `Raster`: software renderer → PNG (views, crease/silhouette lines, callouts, scale bar), no dependencies |
| `checks.cs` | `Checks`: `Probes.Load`, `Gates.Dims/Sources/Outputs/Meshes/Fit/PrintedFits/Stale/BuildOutputs`, `Gates.Report`, `BuildRecord` (build/inputs.json: the inputs' hashes at a good build's start) |
| `pac.py` | the build123d helper: `load`, `body`, `probe`, `probe_cyl`, `probe_extent`, `region`, `coupon`, `clip` (a snap-fit arm and its pocket), `import_step`, `finish`; stages `fit` (clearances, sweeps, joints: proven, sampled or clash) and `assembly` (assembly.step, the placed boards, the views' cut bodies) |
| `fea.cs` | `Fea`: `Strength.Solve/Check` (the STRENGTH gate), `Solver` (runs pac_fea.py), `Material`, `Printed` (what walls, infill and layers are worth), `Case`, `Result` (the verdict) |
| `snap.cs` | `Snaps`: `SnapGate.Check` (the SNAP gate), `ArmShape.Measure` (a clip's arm, off the mesh), `Bent` (that arm as a beam) |
| `direction.cs` | `Directions`: `Study` (the ways up of one body, and what each costs), `Strengths` (their loads solved), `Compare` (the recommendation), `Report` |
| `pac_fea.py` | the solver: meshes a STEP, refines until the figures settle, reports them; judges nothing |
| `parts/bracket.py` | the example's geometry |
| `partedit.cs` | `PartEdit`: `Literals.Locate/SetValue/SetArgument` — find and rewrite one numeric literal in part.cs by its syntax tree (Roslyn) |
| `paramsheet.cs` | `ParamSheet`: `Sheet.Write` (params.xlsx via ClosedXML), `Sheet.Read` (edits, problems, warnings), `Sheet.Apply` |
| `build.cs` `check.cs` `fit.cs` `strength.cs` `render.cs` `sheet.cs` `export.cs` | the pipeline's entry tools (`sheet.cs` generates the parameter sheet, or with `-- pull` applies it) |
| `orient.cs` | compares print directions on request (all parts, or `-- <body>...`); no stage |
| `pipeline.cs` `make.cs` | the incremental runner shared with pcb-as-code: stages as data, content-hash stamps in `mech/.stamps/`, `dotnet run mech/tools/make.cs [-- --status \| --dry-run \| --list \| --only a,b \| --force a,b\|all]` |
| `stages.cs` | the project's stage list (project-owned after kickoff): build, check, fit, strength, render, export; add the board files the model shows to build's inputs |
| `smoke.cs` | proves the include path: `dotnet run mech/tools/smoke.cs` |
| `requirements.txt` `requirements-fea.txt` | the pinned kernel; the pinned strength solver |

The xUnit suite in `tests/` compiles the libraries directly and runs the example through the whole pipeline — then breaks a dimension, a wall limit, a fit, a load and the build's freshness and expects each gate to catch it. `tests/clipbox/` is a second example, a box closed with two clips, broken the same way. The pipeline tests need `PAC_PYTHON` (a venv from requirements.txt) and return early, reporting as passed, without it. The strength tests need `PAC_FEA_PYTHON` (one from requirements-fea.txt) the same way; without it the example runs with no load: `dotnet test "${CLAUDE_PLUGIN_ROOT}/skills/3dpart-as-code/tests"`. Kickoff copies templates and tests into the project.

## Gotchas (each paid for)

- build123d primitives are **centred** on their origin (`Box`, `Cylinder`): place them with `Pos(...) *` from part.cs numbers, and write a body's frame down in a comment at the top of the script.
- `a.distance_to(b)` measures surface to surface: a body **buried inside** another reads a positive distance. pac's fit stage checks the overlap volume first — do the same in any ad-hoc check.
- An empty boolean result is an empty `Compound`, not `None`: test `.solids()`, never truthiness.
- The STL is in **print pose** (the `Up` axis to +Z, or the `Bed` face down; centred, on z = 0) — the STEP and `build/asm/*.stl` stay in assembly coordinates. Measure fits on the STEPs, printability on the STLs.
- Holes print small and bosses print fat on FDM: the named fits carry that, per side, and `Fit:` on a clearance judges it on a tight, a usual and a loose printer. If a print or a coupon says otherwise, tune the named fit (or `Printer`) in part.cs; never fudge one hole. No press fits: let something bend (`references/fits.md`).
- Tools that measure meshes carry `#:property Optimize=true`: `dotnet run tool.cs` builds Debug, where the wall check is ten times slower.
- **Upgrading a project from 0.6.0**: copy the templates (not part.cs or stages.cs) and `tests/` again, put back the project's own `#:include ../../pcb/tools/<name>.cs` lines and the csproj's paths, then rebuild. Nothing it builds or judges changes until part.cs has `Snaps`.
- **Upgrading a project from 0.5.0**: copy the templates (not part.cs or stages.cs) and `tests/` again, put back the project's own `#:include ../../pcb/tools/<name>.cs` lines (orient.cs needs them too) and the csproj's paths, then rebuild. Its STLs do not change.
- **Upgrading a project from before 0.5.0**: copy the templates (not part.cs or stages.cs), `requirements-fea.txt` to `mech/`, and `tests/` again, and the worked example over the tests' copy of it (`templates/part.cs` and `templates/parts/bracket.py` to `mech/tools/tests/example/`); then put back what was the project's own in them: the `#:include ../../pcb/tools/<name>.cs` lines (strength.cs needs them too) and the csproj's paths. In its stages.cs, copy the `strength` stage from the template, name `mech/tools/pac.py` instead of `mech/tools/*.py` in build's inputs, and add `mech/build/strength.json` and `mech/tools/pac_fea.py` to export's. Add `mech/.venv-fea/` to `.gitignore`. Nothing is solved until part.cs has `Loads`.
- **Upgrading a project from before 0.4.0**: copy the templates (not part.cs or stages.cs) and `tests/` again. The fits its part.cs declares stay as they are (a part.cs with no `Fits = [...]` was on the defaults and gets the new gaps: declare the old ones to keep them); add `Use` to its fits and `Fit:` to its clearances to have them judged. `Fits.Press` is gone from the defaults: a part.cs that names `press` must declare it. A sweep that passed on 25 positions may now show a clash between two of them: that one is real.
- `mech/params.xlsx` is a generated, gitignored front-end; part.cs stays the truth. **Excel locks an open file**: close it before `sheet.cs` regenerates (it prints `params.xlsx is open (close it in Excel and re-run)`); `sheet.cs -- pull` reads only what was saved. xlsx, never CSV: a French-locale Excel saves CSV with `;` and decimal commas. `sheet.cs` and `export.cs` use the ClosedXML and Roslyn packages (`#:package`), so their first run downloads from NuGet; `dotnet run` needs no `PublishAot=false` (the spike built with no trim/AOT warnings). `export.cs` refuses a sheet holding edits that were never pulled.
- File-based apps compile trimmed/AOT-checked: build JSON with `JsonNode` implicit conversions (`new JsonArray(x, y)`), not generic `Add<T>` on doubles — that throws at run time.
- An enclosure hides what it holds: declare `AssemblyView`s (open, cutaway, exploded) and, on a pcb-as-code project, a `Board` per board (`Replaces` its keep-outs) from the start, or no render ever shows a board on its standoffs. A `Board`'s Origin is the board's design centre on the KiCad page: read the pcb project's constant.
- Console text from the tools stays ASCII (`+/-`, `x`, `>=`): Windows pipes default to the OEM code page and turn `±`/`×`/`≥` into `?`.
- Two `dotnet run` of the same .cs at once fail on a locked exe — one instance per tool.
- A part bigger than the envelope is **split** in part.cs (two bodies, a joint between them, a clearance check on the joint), never scaled.

## Other references

| File | Read when |
|---|---|
| `references/fits.md` | choosing a gap; reading the three-printer line |
| `references/snaps.md` | a clip: drawing it, declaring it, reading its verdict, choosing its plastic |
| `references/strength.md` | declaring a load, choosing its limits, reading a weak or unsettled verdict, how far to trust it |
| `references/reproduce-mode.md` | copying an existing part: sheet, callouts, the measure loop |
| `references/make.md` | regenerating: make.cs, stages.cs, stamps, the board pipeline handing over, the Stop hook |
| `references/pcb-bridge.md` | an enclosure or bracket that mates with a pcb-as-code board |
| `references/project-structure.md` | repository layout, AGENTS.md convention |
| `references/brief.md` | the project brief `/project-as-code` writes, and which kickoff reads which section |
| `references/dotnet-conventions.md` | writing the C# file-based tools |
