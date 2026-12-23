# Step 0 — kickoff: interrogate, structure, document

Starting from nothing? Run `/project-as-code`. It writes `docs/brief.md`,
checks the tools and calls this kickoff after the boards'. Run this page
directly to add printed parts to an existing repository, or for a part on
its own.

A part starts with a short interrogation, then a mechanical scaffold —
before any geometry. The scaffold may land in an existing repository (a
pcb-as-code project gets a `mech/` beside its `pcb/`) or a fresh one.

## From a brief

When `docs/brief.md` exists (`references/brief.md` has its format), take
the answers from its Project (function), Enclosure (printer, environment,
hardware, assembly), Power (its Heat line) and Off-board parts (what
mounts in the case) sections, and ask only what is `TBD` or missing. In a
pcb-as-code project the board-derived answers come from the boards, not the
user: the mates from the boards and design.cs, through `pcb/tools/case.cs`
when the project keeps one (`pcb-bridge.md`). Under `/project-as-code`
the boards are still placeholders: record those answers `TBD` in `docs/mech.md`;
step 1 takes them from the boards once they are routed (`pcb-bridge.md`).
Record the answers in `docs/mech.md` as below; the brief is not updated.

## Interrogate

Ask the user, record the answers in `docs/mech.md`. Pin down, in this order:

1. **Mode.** Design (a new part) or reproduce (a copy of a part that
   exists). Reproduce → also read `reproduce-mode.md` now: the maker's
   drawing or STEP is looked for before anything is measured.
2. **Function.** What the part does, what holds it, what it holds; which
   surfaces matter (mating, sealing, visible) and which are free. Then the
   loads, which the brief has no line for, so always ask: what pushes or
   pulls on it, how hard (a weight in kg will do), for how long (a moment, or
   weeks), and what happens if it breaks. Each steady one becomes a `LoadCase`
   (`strength.md`); impacts are noted, no gate judges them. What clips shut,
   and how often it is opened, becomes a `Snap` (`snaps.md`).
3. **Mates.** Everything it touches: boards (pcb-as-code →
   `pcb-bridge.md`), screws and inserts (size, type), other printed parts,
   bought parts with a datasheet drawing. Each mate becomes a fit or a
   reference body.
4. **Environment.** Temperature (a 13 W box, a car dashboard, outdoors),
   UV, solvents, food contact. It decides the material class (PLA softens
   around 55 °C, PETG around 80 °C, ASA/ABS around 95–100 °C) — recorded as a
   note in docs/mech.md, never as a slicer setting.
5. **Printer envelope.** The largest part the user's printer takes (x × y ×
   z, mm). It goes into part.cs as `Envelope`; a body larger than it is
   split in the design, with a joint.
6. **Hardware.** Screws, heat-set inserts, magnets, bearings the design
   uses — each one's datasheet dimensions as `Datasheet` parameters.
7. **Assembly.** How the pieces go together and in which order: every
   insertion path becomes a sweep check. And what moves in use (a hinge, a
   slider, a knob), how far: each becomes a joint, checked over its travel.

## Structure

Create the layout (see `project-structure.md`), then:

- **Copy the templates and the suite.** The skill's base directory (the
  folder holding SKILL.md) has `templates/` and `tests/` side by side:
  - `templates/*.cs`, `templates/pac.py` and `templates/pac_fea.py` → `mech/tools/`;
  - `templates/parts/bracket.py` → `mech/parts/`;
  - `templates/requirements.txt` and `templates/requirements-fea.txt` → `mech/`;
  - `tests/` → `mech/tools/tests/` (without its `bin/` and `obj/`);
  - the worked example a second time, as the pipeline test's fixture:
    `templates/part.cs` and `templates/parts/bracket.py` →
    `mech/tools/tests/example/` (the csproj never compiles that folder).
  A file already in place (a re-run after an interruption) is the
  project's: keep it and copy only the missing ones.
- **Rewrite the csproj for the project's layout.** It compiles the
  libraries by relative path, `..\templates\<name>.cs` in the plugin; in
  `mech/tools/tests/` they become `..\partmodel.cs`, `..\part.cs`, and so
  on. Never a bare `..\*.cs` glob: it would also compile the entry files'
  top-level statements. When a kept part.cs (a re-run)
  already uses `pcb/tools` files (`case.cs`, the board readers `sexpr.cs`,
  `kicad.cs`, `boardfile.cs`), add each of them too, as
  `..\..\..\pcb\tools\<name>.cs`, and the same files to every entry tool
  that includes part.cs (build.cs and the gates after it), as
  `#:include ../../pcb/tools/<name>.cs` lines (a kept build.cs without
  them gets them now). Otherwise step 1 adds them when part.cs starts
  using them (`pcb-bridge.md`). A csproj kept from an
  interrupted run that still names `..\templates\` was never rewritten:
  rewrite it now.
- **Set up the pipeline.** `mech/tools/stages.cs` is the project's from now
  on. Add the boards the model shows to the build stage's inputs.
  `dotnet run mech/tools/make.cs -- --list` shows each stage's resolved
  inputs (`make.md`).
- **Ignore the generated and local files** in the root `.gitignore`
  (create it in a fresh folder): `mech/.venv/`, `mech/.venv-fea/`, `mech/build/`, `mech/.stamps/`, `.~new-*/`,
  `mech/params.xlsx`, `mech/~$params.xlsx`, `mech/params.tmp.xlsx`, `mech/tools/tests/bin/`, `mech/tools/tests/obj/`. `mech/out/` IS committed
  — it is what gets printed.
- **Prove the copy** from the project root:
  1. `dotnet run mech/tools/smoke.cs` → `smoke ok`;
  2. `dotnet run mech/tools/build.cs` (creates `mech/.venv` and installs the
     pinned kernel on first run, a few minutes), then `check.cs`, `fit.cs`,
     `strength.cs` (its first run makes `mech/.venv-fea`, about 380 MB more, for
     the example's load), `render.cs`, `sheet.cs`, `export.cs` on the example — every gate at 0 (`sheet.cs` and `export.cs` download the ClosedXML and Roslyn packages on their first run);
  3. `dotnet test mech/tools/tests` with `PAC_PYTHON` set to the
     absolute path of `mech/.venv/Scripts/python.exe` (Windows) so the
     pipeline tests run live rather than early-returning (they run from
     their output folder, where a relative path finds nothing), and
     `PAC_FEA_PYTHON` to `mech/.venv-fea`'s the same way for the strength tests;
  4. `dotnet run mech/tools/make.cs` (it runs the gates once more to stamp
     them), then `-- --status`: `STALE STAGES: 0`.
- **The example stays until the project's own part builds.** It is what the copied part.cs
  builds, so the pipeline stays green through the kickoff. Steps 1-2 write
  the project's own `part.cs` and scripts; once `dotnet run mech/tools/build.cs`
  passes on them (SKILL.md's step 2), delete `mech/parts/bracket.py` and `mech/out/` (the example's
  exports; the project's own export writes the folder anew). The fixture in `tests/example/`
  stays for good: it keeps the pipeline tests independent of the
  project's model.
- **Scaffold `AGENTS.md`** once (thin — see `project-structure.md`; append
  a section if the repository already has one, none if this skill's is
  there; under the header `/project-as-code` wrote, leave out the section's
  Regenerate bullet: the header's carries make.cs) and the root `README.md`'s
  regeneration list: append the case's commands to it (the pcb kickoff
  created it in a board project; create it in a case-alone one).

## Deploy the documentation

`docs/mech.md` (kept when already there, from an interrupted run) starts as the interrogation record and grows with the part:

| Section | Holds | Grown by |
|---|---|---|
| Purpose | function, the surfaces that matter | 0 |
| Mates | each mate, its fit or reference body, and why | 0, 1, 4 |
| Material and environment | the class and the reason (temperature, UV…) | 0 |
| Bodies | each printed body, its print orientation and why | 1, 2 |
| Hardware | screws, inserts, magnets, with datasheet references | 0, 1 |
| Loads | each load, where its figure comes from, and the solver's margin | 0, 1 |
| Fits | the named fits' values, and any coupon results that tuned them | 1, 5 |
| Measurement sheet | reproduce mode: `Model.SheetMarkdown()` pasted after each measuring round | 1 |
| Assembly | the order, insertion paths, what to check on the first print | 4, 6 |

Then continue with step 1 (`step1-part.md`), unless `/project-as-code`
ran this kickoff (it says so when it invokes the skill): then return to
it, which runs the next kickoff.
