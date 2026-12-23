# 3dpart-as-code

A Claude Code / ZCode plugin skill for 3D-printable parts, in the spirit of
[pcb-as-code](../pcb-as-code/README.md): the part lives in code, the STL and
STEP files are regenerated build outputs. Geometry is **build123d**
(Python, OpenCascade); everything around it — the model, the gates, the
renderer, the exporter — is **C# — .NET 10 file-based apps
(`dotnet run tool.cs`)**. The workflow ends at a validated STL + STEP: the
printer and the slicer (Cura or any other) stay outside it.

## What the workflow is

**New project? Run `/project-as-code` first; it sets this plugin up.** It
asks one set of questions into `docs/brief.md`, checks the tools, proposes
the plugins the project needs (installing on a yes), and runs this plugin's kickoff from it
(after the boards', when there are boards).

**Adding parts to an existing repository:** open it as the working
directory — a pcb-as-code project (the parts go into a `mech/` beside its
`pcb/`) or any folder — and type `/3dpart-as-code` (or just describe the
part you want printed: the skill also triggers from its description). The
agent runs the kickoff there: a short interrogation (mode, function, mates,
environment, printer size, hardware, assembly), the `mech/` scaffold, the
Python venv, the templates and the test suite.

Then:

- **`mech/tools/part.cs`** holds every number: parameters (with tolerance,
  source and whether critical), named fits (snug, slip, loose, together —
  gap per side, chosen to work without a test print), bodies with their
  print orientation and their wall and overhang limits, expected
  dimensions, clearance, insertion-path and joint checks, the loads a body
  must bear and its filament,
  the printer envelope, and in reproduce mode the measurement sheet.
- **`mech/parts/*.py`** — build123d scripts — read those numbers, build the
  bodies in assembly coordinates and probe the features part.cs expects.
  They hold no numbers of their own.
- **The gates:** `build.cs` (valid solids) → `check.cs` (`DIM PROBLEMS: 0`:
  every probe within tolerance; `MESH PROBLEMS: 0`: watertight, oriented,
  one shell, inside the printer, volume matching the solid, no wall or
  overhang past its limit; it also estimates the filament) → `fit.cs`
  (`FIT PROBLEMS: 0`: no overlap, every gap, every insertion path and joint
  checked over its whole travel, every named fit that has a use (slide,
  snug, together) on a tight, a usual and a loose printer; and
  `SNAP PROBLEMS: 0`: every clip measured as built and bent, for whether it
  breaks, holds, goes in and has room to bend) →
  `strength.cs` (`STRENGTH PROBLEMS: 0`: each load `part.cs` declares, solved
  by finite elements as the part is printed: walls, infill, layers) →
  `render.cs` (PNG views for people and reviewers: print poses, the
  assembly with the real KiCad boards in place, open / cutaway / exploded
  views of the inside) → `export.cs` (refuses
  anything stale or dirty; writes `mech/out/`: STL per printed body in print
  orientation, STEP, assembly, renders, manifest).
- **The strength answer is an estimate**, for the declared loads only.
  Published PLA test bars bore 1.1 to 1.6 times what it promised; impact,
  heat and vibration are left out (`references/strength.md`).
- **Clips too**: how far an arm may stretch comes from makers' data sheets and
  a published design guide, for PLA, matte PLA, PETG, PCTG, ASA, ABS and a PC
  blend. How hard a clip is to open is left to a coupon: the usual formula
  promised 1 to 5 times what printed ones held (`references/snaps.md`).
- **Which way up?** `orient.cs` compares the six straight directions and
  every flat face a part can lie on (the loads and clips it bears, supports and the fits they touch, holes on their
  side) and says keep it, clearly better, or a trade, with a picture. It
  advises and never blocks (`references/orientation.md`).
- **Two modes.** *Design* invents a part — an enclosure whose slots, seats
  and bosses come straight from a pcb-as-code board, a bracket, a jig.
  *Reproduce* copies an existing part: the agent looks for the maker's
  drawing or STEP first, then renders numbered callouts for the user to
  measure with calipers, and the DIM gate refuses any critical number that
  is still a guess.
- **The parameter sheet.** `sheet.cs` writes `mech/params.xlsx` — every
  number next to the renders. The user edits the highlighted cells in Excel
  and asks the agent to apply them; `sheet.cs -- pull` writes the changes
  back into `part.cs` (which stays the single source of truth) and the
  pipeline reruns. In reproduce mode the sheet is also the measurement sheet.
- **Coupons**, optional — small slices of the critical features, cut from
  the real bodies — print in minutes, to tune a fit that really matters.
- **`/3dpart-review`** sweeps cheap read-only reviewer agents over the docs,
  part.cs, the scripts and the renders in waves (dimensions against mating
  parts' datasheets, printability, fits, loads, docs consistency); the session
  triages, fixes the source and rebuilds.

## What's in the plugin

```
├── hooks/
│   ├── hooks.json               Stop hook: list the case pipeline's stale stages
│   └── stale-status.sh          (quiet when pcb/tools/make.cs covers them)
├── agents/
│   ├── part-reviewer-claude.md  the sweep's read-only reviewer twins (identical
│   └── part-reviewer-glm.md     bodies; each harness's cheap model, no write
│                                tools, no shell, datasheet-capable)
└── skills/
    ├── 3dpart-as-code/
    │   ├── SKILL.md         the map: rules, pipeline, toolchain, templates, gotchas
    │   ├── references/      kickoff, step1 … step6, reproduce mode, pcb bridge, strength, orientation,
    │   │                    snaps, project structure, dotnet conventions, fits, make
    │   │                    (the pipeline), brief (the shared brief format)
    │   ├── templates/       copied into a project's mech/tools/ (and parts/):
    │   │     partmodel.cs   the model types: Param, Fit, Body, ExpectedDim,
    │   │                    FitCheck, SweepCheck, Joint, Snap, LoadCase, Filament, Envelope,
    │   │                    Measurement, Board, AssemblyView, Model
    │   │     part.cs        the project's model — ships a worked example
    │   │                    (L-bracket, slip-fit pin, hole coupon)
    │   │     mech.cs        mech/ layout, build inputs, the kicad-cli board
    │   │                    exports, the venv runner
    │   │     stl.cs         STL read/write + mesh checks, envelope, overhang,
    │   │                    wall thickness, filament estimate
    │   │     raster.cs      dependency-free renderer → PNG
    │   │     checks.cs      the DIM / MESH / FIT / staleness gates (content hashes
    │   │                    against build/inputs.json)
    │   │     pipeline.cs make.cs stages.cs   the incremental runner shared with
    │   │                    pcb-as-code: dotnet run mech/tools/make.cs
    │   │     partedit.cs   find and rewrite numeric literals in part.cs
    │   │     paramsheet.cs the params.xlsx writer / reader (ClosedXML)
    │   │     pac.py         the build123d helper (body, probes, coupons, clips,
    │   │                    export; fit and assembly stages)
    │   │     snap.cs        the clip gate: arms measured off the mesh and bent
    │   │     fea.cs pac_fea.py   the strength gate and its solver (NGSolve)
    │   │     direction.cs orient.cs   print directions compared, on request
    │   │     parts/bracket.py   the example's geometry
    │   │     build.cs check.cs fit.cs strength.cs render.cs sheet.cs export.cs smoke.cs
    │   │     requirements.txt requirements-fea.txt   build123d, ngsolve pinned
    │   └── tests/           xUnit suite: mesh, renderer + PNG, model, gates,
    │                        and the example through the whole pipeline with
    │                        deliberate breaks each gate must catch; clipbox/, a
    │                        second example closed with two clips
    └── 3dpart-review/         the multi-wave review sweep (its own skill)
         ├── SKILL.md
         └── references/     wave-protocol.md, zcode-wall-clock.md
```

## Prerequisites

- **.NET SDK 10.0.300+** (file-based apps with `#:include`).
- **Python 3.12**, the tested version (`py -3.12` on Windows; set
  `PAC_PYTHON_VERSION` to make the venv from another, 3.10 or newer):
  build123d's OpenCascade wheels lag new Python releases. `build.cs` creates `mech/.venv` and installs the
  pinned `requirements.txt` on first run (a few hundred MB). `strength.cs`
  makes a second one, `mech/.venv-fea` (about 380 MB), for the first load it
  solves.
- **KiCad 10** (`kicad-cli`) only for parts that mate with boards: `build.cs`
  exports the boards `part.cs` shows (with their parts' 3D models) on every
  build, for the assembly renders and `assembly.step`.
- Any CAD viewer (Fusion 360 works) to look at the STEP files; any slicer
  for the STLs.

Tests: `dotnet test 3dpart-as-code/skills/3dpart-as-code/tests`. The pipeline
tests run live when `PAC_PYTHON` is the absolute path of an interpreter —
point it at a venv made from `templates/requirements.txt` — and return early
when it is unset; set to a relative path or to no file, they fail, and an
interpreter without build123d fails them too. The strength tests want
`PAC_FEA_PYTHON` the same way (a venv from `templates/requirements-fea.txt`).
