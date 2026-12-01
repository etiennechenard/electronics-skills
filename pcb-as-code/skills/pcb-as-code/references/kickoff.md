# Step 0 — kickoff: interrogate, structure, document

Starting from nothing? Run `/project-as-code`. It writes `docs/brief.md`,
checks the tools and calls this kickoff. Run this page directly only to add
pcb-as-code to an existing repository.

New projects start with a short interrogation, then a mechanical scaffold —
before any design work. (For a large build, a formal work-order/blueprint
flow can run first; this is the hardware-specific minimum.)

## From a brief

When `docs/brief.md` exists (`references/brief.md` has its format), take the
answers from its Project, Boards, Interfaces, Power, Off-board parts, Fab,
Enclosure, Firmware and Simulation sections, and ask only what is `TBD` or
missing. Record them in docs/design.md as below; the brief is not updated.

## Interrogate

Ask the user, record the answers in docs/design.md. Pin down, in this order:

1. Function: what does the unit do; channels/ports; accuracy; speed.
2. Interfaces: how it is controlled and what it talks to (USB-TMC, serial,
   GPIB, Ethernet, plain IO); is a command set needed?
3. Power: input source, per-rail budget, safe defaults on power loss.
4. Boards and enclosure: each PCB (the main board, and which panels
   become PCBs), which case, connectors, mounting —
   get the physical case FIRST and check panel outlines against it.
5. Off-board parts: what hangs off the boards (switches, actuators) —
   net-map entries plus a BOM section, though never on the boards.
6. Fabrication: JLCPCB by default; which process (layers, copper, finish,
   mask colour: some limits depend on it); assembly wanted? SMD-only
   panels? impedance-controlled nets for RF?
7. Firmware: which MCU and interfaces; a host-testable protocol core?
   Which programming connector the board carries (SWD, serial, USB DFU):
   it is a part and nets here. (The firmware-as-code kickoff asks the
   rest: framework, budget, how it is flashed.)
8. Simulation: which sections are behavior-critical enough to SPICE before
   the design freezes (analog paths, power, precision references, and the
   power-up sequencing / timing of digital sections)?

## Structure

Create the repository layout (see `project-structure.md`), then:

- **Copy the templates and the suite.** The skill's base directory (the
  folder holding SKILL.md, shown as "Base directory for this skill" when
  the skill loads) has `templates/` and `tests/` side by side:
  - copy `templates/*.cs` into `pcb/tools/`;
  - copy `tests/` into `pcb/tools/tests/` (without its `bin/` and `obj/`).
  A file already in place (a re-run after an interruption) is the
  project's: keep it and copy only the missing ones.
- **Rewrite the csproj for the project's layout.** The copied suite's
  csproj compiles the libraries by relative path: twelve explicit
  `..\templates\<name>.cs` `Compile Include` entries, the plugin's own
  layout. With the templates flat in `pcb/tools/`, they become
  `..\sexpr.cs`, `..\design.cs`, and so on. Never use a bare `..\*.cs`
  glob: it would also compile the entry files' top-level statements
  (smoke.cs, fabcheck.cs, make.cs, route.cs, export.cs, gen_pins.cs,
  fwtest.cs, fwbuild.cs and the project's tools). A csproj kept from an
  interrupted run that still names `..\templates\` was never rewritten:
  rewrite it now.
- **Set up the pipeline.**
  - Edit `pcb/tools/stages.cs` to the project's boards: one gen and one
    route stage per board, plus verify, fab and export. The file is the
    project's from now on. Comment out each stage whose tool or board
    does not exist yet: `lib`, `schematics`, the `gen-<board>` stages and
    `verify` until their step writes the tool, route until step 5 (after
    the board's generator, step 4, writes the placed board), and fab and export until there are routed boards
    (steps 6-7). A missing tool or board
    fails the run. Each step uncomments its stages as it writes them
    (the table in `make.md`, "Writing stages.cs").
  - `route.cs` and `export.cs` are complete tools: they work for any
    board in `design.cs`. Edit them only for project specifics, such as
    GND stitching in route.cs's `Done`, or extra review outputs in export.
  - The firmware templates (`firmware.cs`, `pio.cs`, `gen_pins.cs`,
    `fwtest.cs`, `fwbuild.cs`) belong to the firmware-as-code skill: the copy
    brings them, and its kickoff sets them up. A project with no firmware (firmware-as-code not on the brief's
    Skills line, or the user said none) deletes the three
    entry files and keeps the libraries (the suite compiles them).
  - Add `pcb/.stamps/`, `pcb/build/` and `.~new-*/` (the scratch folder
    of an interrupted write) to `.gitignore`.
  - `dotnet run pcb/tools/make.cs -- --list` shows the stages with their
    resolved inputs (at the kickoff, only those left uncommented). `references/make.md` explains them.
- **Prove the copy.** From the project root, run
  `dotnet run pcb/tools/smoke.cs` (the `#:include`s resolve relative to
  the entry file), then `dotnet test pcb/tools/tests`. FileBasedAppTests
  finds smoke.cs and fabcheck.cs in both layouts, and fails when it finds
  neither.
- **Write the `design.cs` skeleton:**
  - the `Boards` registry: one entry per PCB from (4), or from the
    brief's Boards section when there is one, each with its
    `Revision` (`new Revision("A", "<today>")`, as the template's example
    board has), written commented out until step 1 gives the board its
    first parts; the example board stays registered until then;
  - power nets and `Flag` parts.

  DesignTests' invariants run over every board in `Boards`, so they keep
  testing the real design once the example board is replaced. They hold
  every registered board to them: every board needs pins, and every power
  flag a real pin on its net, so a board of flags alone would be red. A
  board is registered (uncommented) in step 1 with its first parts, and
  the example board leaves then, so the suite stays green throughout
  (`/project-as-code`'s last step checks it). Add the
  project's own invariants as it grows: cable ends that agree, net maps of
  off-board parts.
- **Fetch the fab's limits.** Fetch the chosen fab's capability page
  (WebFetch) and write `pcb/fab.json` from it, every value with the page's
  verbatim quote (`fabrication.md`). Until boards exist,
  `dotnet run pcb/tools/fabcheck.cs -- pcb/fab.json` checks the file
  alone: every key, a quote per value, and the check date.
- scaffold `AGENTS.md` once (a section already there, from an interrupted
  run, stays; thin — see `project-structure.md`; when
  `/project-as-code` already wrote its header, append this skill's section
  below it (the template's bullets under a `## Boards (pcb-as-code)`
  heading, without its H1 and intro), leave the header's make.cs bullet alone and leave out the
  section's own "Regenerate" bullet, which the header already carries; the
  Firmware bullet only when the brief names firmware-as-code) and `README.md`
  (what the unit is; regenerating is `dotnet run pcb/tools/make.cs`, with
  the per-tool command list kept below it as the manual fallback, growing
  per step).

## Deploy the documentation

`docs/` skeletons with the answers already filled in (a doc already
there, from an interrupted run, is kept); each file is grown
by the step that owns it:

| File | Starts as | Grown by |
|---|---|---|
| design.md | the interrogation record: function, interfaces, power, decisions and WHY | 1-4 |
| fab.md | chosen fab and process, why the project's rules sit where they do, add-ons (the fab's numbers live in pcb/fab.json) | 0, 7 |
| wiring.md | inter-board links: ribbons, power leads, twist/grounding plan | 1 |
| pinmap.md | placeholder until the connectors exist | 1, verify |
| bom.md | off-board parts now (on-board parts are generated later) | 1, 7 |
| assembly.md | enclosure checks, build order, bring-up checks to fill in | 8 |
| routing-comparison.md | only created when FreeRouting versions are compared | 5 |

Then continue with step 1 (`step1-design.md`), unless `/project-as-code`
ran this kickoff (it says so when it invokes the skill): then return to
it, which runs the next kickoff.
