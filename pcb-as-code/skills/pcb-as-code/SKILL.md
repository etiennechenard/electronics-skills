---
name: pcb-as-code
description: Build hardware design-as-code — KiCad 10+ schematics and PCBs generated from a C# design.cs single source of truth, pin-verified, autorouted with FreeRouting, ERC/DRC-gated and exported for fab, with tooling as .NET 10 file-based apps (dotnet run tool.cs) in pcb/tools. Use to work in a hardware/PCB project on this pattern (generated .kicad_sch/.kicad_pcb) — adding parts or nets, regenerating, rerouting, verifying, fab export — or to add it to an existing repository. For a new project, start with /project-as-code; firmware is the firmware-as-code skill.
---

# pcb-as-code

**The design lives in code; KiCad files are build outputs.** One source file holds every part, footprint and net; generators write the libraries, schematics and placed boards from it; FreeRouting puts copper on; a verifier cross-checks every pin against the source; an exporter refuses anything not clean. Proven end to end on a multi-board RF instrument. New projects copy the tested templates below and write their own generators on top — one entry file per stage in `pcb/tools/`: `gen_lib.cs`, `gen_schematics.cs`, `gen_<board>.cs`, `route.cs`, `verify.cs`, `export.cs`.

**Starting a new project? Run `/project-as-code` first.** It writes the project brief, checks the tools and runs this skill's kickoff (and firmware-as-code's, 3dpart-as-code's) from it. This skill's own kickoff runs alone only to add pcb-as-code to an existing repository.

This file is the map; read the reference named for the stage you are working (paths relative to this file).

## Hard rules

1. **The tooling is C#**: single-entry .NET 10 file-based apps, `dotnet run tool.cs -- <args>` (SDK ≥ 10.0.300 for `#:include`). Shared code lives in library `.cs` files pulled in with `#:include` — types only, no top-level statements.
2. **`design.cs` is the single source of truth.** Schematics, boards, BOMs and verification derive from it; when a KiCad file disagrees, the design wins and the file is regenerated.
3. **Regenerate, never hand-edit.** Hand edits in KiCad are overwritten: make.cs reports an edited output stale and regenerates it. The one exception is a routed board's copper: when no pad moved, route.cs keeps it, hand-routed tracks included. Opening files in KiCad to LOOK is encouraged before ordering.
4. **Every stage gates**, each on its own: drawing self-checks, ERC 0 errors 0 warnings, netlist parity pin-by-pin, DRC 0 errors 0 unrouted, `FAB PROBLEMS: 0`; export comes last, in the order of the pipeline below. The exporter re-checks and refuses dirty boards.
5. **Regenerate with `make.cs`**: `dotnet run pcb/tools/make.cs` re-runs exactly the stale stages (content-hash stamps), in order, stopping at the first failed gate, then the case pipeline downstream; `--status` says what is stale and why. The stages are data in `pcb/tools/stages.cs`. Generators write only on change and never write a routed board (`references/make.md`).
6. **Tests first for the tooling**: keep the copied xUnit suite green (`dotnet test pcb/tools/tests`) and extend the design tests for the project's real design.cs.

## The pipeline

| Step | Produces | Gate | Read |
|---|---|---|---|
| 0. kickoff | interrogation (from `docs/brief.md` when /project-as-code wrote one), repo layout, templates copied, design.cs skeleton, fab.json, docs skeletons | smoke + unit tests pass | `references/kickoff.md` |
| 1. design.cs | the single source of truth | design tests extended | `references/step1-design.md` |
| 2. gen_lib | project symbol/footprint libraries | kicad-cli upgrade clean | `references/step2-3-libraries-schematics.md` |
| 3. gen_schematics | one .kicad_sch per board | ERC 0/0 + drawing self-checks | `references/step2-3-libraries-schematics.md` |
| 4. gen_pcb | placed, symbol-linked boards (`pcb/build/<board>.placed.kicad_pcb`) + .kicad_pro | footprint ↔ symbol links; `FabCheck.Project` empty | `references/step4-pcb.md` |
| 5. route | the routed board: kept copper when no pad moved, else FreeRouting + GND stitching | DRC 0 errors, 0 unrouted | `references/step5-route.md` |
| 6. verify | pin-parity vs design.cs | `TOTAL PROBLEMS: 0` | `references/step6-7-verify-export.md` |
| 7. export | gerbers, drill, pos, BOM, renders, fab manifest | runs DRC itself; refuses dirty boards, a board not routed from the current placement (pads moved, last route rejected), `FAB PROBLEMS` > 0, and changed fab output of an ordered revision | `references/step6-7-verify-export.md` |
| make | every stale stage above, in order, then the case downstream | each stage's own gate; `--status` = `STALE STAGES: 0` | `references/make.md` |
| 8. firmware + docs | the firmware-as-code skill: `pins.h` from design.cs, native tests, `pio run` in budget; docs complete | `PIN PROBLEMS: 0`, `FIRMWARE TEST PROBLEMS: 0`, `FIRMWARE BUILD PROBLEMS: 0` | the `firmware-as-code` skill (`${CLAUDE_PLUGIN_ROOT}/skills/firmware-as-code/`); `references/step8-firmware-docs.md` |
| review | multi-wave fresh-eyes sweep of docs, source, schematics, boards | fixes in source, regenerated, gates re-run | the `hw-review` skill (`${CLAUDE_PLUGIN_ROOT}/skills/hw-review/`) |

**Review** is the deep pass the gates cannot be (datasheet conformance, docs↔design↔board consistency, enclosure, renders): run `hw-review` once the schematics generate clean (a wrong pin found before routing saves a re-route), after step 8 before ordering with a budget ≥ 6, and after any large change — it takes several waves to find everything.

## Toolchain (this machine)

The versions named here are the tested ones: recommendations, not pins. A newer release usually works (point the tool's variable at it and re-run the test suite); only a hard minimum is required (.NET SDK 10.0.300 for `#:include`, KiCad 10 for its file format, Java 17).

| Tool | Fact |
|---|---|
| KiCad 10.0.7 | `C:\Program Files\KiCad\10.0\bin\kicad-cli.exe`, the default in `kicad.cs`; `KICAD_CLI` (or `Cli.Exe`) for a newer one — re-run the test suite to confirm it |
| kicad-cli | `sch erc`, `sch export netlist/pdf`, `sch/sym/fp upgrade --force`, `pcb drc`, `pcb export gerbers/drill/pos/svg`, `pcb render`, `pcb upgrade` |
| Zone fills | route.cs runs `pcb drc --refill-zones --save-board`, which writes the fills into the file (read with `Board.ZoneFills`); DRC (no `--refill-zones`) and every export use the fills as saved, so export a board route.cs saved |
| Board text | s-expressions, no pcbnew dependency; KiCad 10 references nets by name (`(net "GND")`, no net table) |
| Specctra DSN | kicad-cli has NO DSN export — `dsn.cs` writes it |
| FreeRouting | 1.4.5.1 known-good default: `C:\tools\freerouting-1.4.5.1\freerouting-1.4.5.1.jar`, Java 17+ at `C:\tools\jdk-25.0.4.1+1-jre\bin\java.exe` (defaults in `specctra.cs`; `FREEROUTING_JAVA` / `FREEROUTING_JAR` override them). 2.x takes the same CLI (2.5 needs Java 25) |
| .NET SDK | 10.0.401 tested; 10.0.300+ required (`#:include`) |
| PlatformIO | `pio run`; the installer leaves pio off PATH (`~/.platformio/penv/Scripts/pio.exe`), `Pio.Find` looks there; run through `fwtest.cs` / `fwbuild.cs` |

## Templates (`templates/`, shipped, tested)

| File | Provides |
|---|---|
| `sexpr.cs` | `Sx`: s-expression reader/writer for schematics/boards/footprints/SES, diff-stable dump, `Find`/`FindAll`/`S` builders |
| `design.cs` | `Design`: `Comp`, `Board` (with its `Revision`: letter, date, ordered), `Boards` registry, `Flag`, `ExpectedPins` — with a worked example board |
| `kicad.cs` | `Kicad`: kicad-cli runner + gates — `Erc`, `Drc` (JSON, `Clean(allowStarvedThermal:)`), `ExportNetlist`/`Netlist.Read`; `Upgrade`, `SaveIfChanged` (KiCad-format save that leaves an unchanged file alone), `Render` (3D PNG: `top` = F face, `bottom` = B face), `ExportSvg` |
| `specctra.cs` | `Specctra`: `Dsn.BumpClearances`, `Dsn.Shuffle` (seeded), `FreeRouting.Route` (headless, `-mt 1`), `Ses.ReadRoutes` |
| `boardfile.cs` | `PcbFile`: `Board.Load`, pads in absolute nm (`BPad.Position`, `Drill`, `LibAngle`), tracks/vias/zones (`ZoneFills`), `RoutedCopper(drop:)`, `EdgeContours`, `Courtyard`, `Contains`, `Segment`/`Via` builders, `Save` |
| `dsn.cs` | `Specctra.DsnWriter`: pcbnew-style DSN (`Write`), net classes + hole clearance from the .kicad_pro (`Project`) |
| `fab.cs` | `Fab`: `FabRules` from `pcb/fab.json`, `FabCheck.Project` / `FabCheck.Board`; `FabManifest` (clock-free hashes of the fab output, `Against` the committed one: refuses a changed ordered revision); `FabExport.Publish` (replace a file only when its content changes, date lines ignored) and `FabExport.Judge` (the guard against HEAD's manifest and the one in place) |
| `router.cs` | `Routing`: `Layout` (pcb/, the placed and routed boards, the DRC report), `Router.PadsDiffer` (the keep-the-copper test), `CopyCopper`, `FreeRoute` (DSN → FreeRouting → SES import), `Finish` (save + refill + DRC in a scratch folder; written only when `accept` takes the DRC and the bytes changed, else left as `<board>.rejected.kicad_pcb`), `Uid` (deterministic uuids) |
| `route.cs` | step 5's entry: `dotnet run pcb/tools/route.cs -- <board> [--reroute \| --from <file\|rev>] [--passes n] [--seed n] [--once]`; keeps the copper when no pad moved, else FreeRouting with 8 shuffled attempts (`--once`: one, and it always routes). Project additions (GND stitching) go in its `Done` |
| `export.cs` | step 7's entry: `dotnet run pcb/tools/export.cs [-- <board>...]`; DRC, verify.cs and fabcheck.cs as gates, every board of design.cs to `pcb/gerbers/`, `renders/` (SVG), `schematics/`, the fab manifest and its guard, each output written only on change |
| `fabcheck.cs` | fab gate: `dotnet run pcb/tools/fabcheck.cs -- pcb/fab.json pcb/<board>.kicad_pcb...` → `FAB PROBLEMS: n` |
| `pipeline.cs` | `Pipeline`: `Stage`/`Plan` (stages as data), content-hash `Stamp`s, `Runner` (stale reasons, upstream inference, run lock), `Glob`, `Includes.Closure`, `Files.WriteIfChanged`, `Make` (the CLI). Shared with 3dpart-as-code |
| `make.cs` | the entry: `dotnet run pcb/tools/make.cs [-- --status \| --dry-run \| --list \| --only a,b \| --force a,b\|all]` |
| `stages.cs` | the project's stage list (project-owned after kickoff): gen/route per board, verify, fab, export, `Downstream` = the case |
| `smoke.cs` | proves the include path: `dotnet run pcb/tools/smoke.cs` |
| `firmware.cs`, `pio.cs`, `gen_pins.cs`, `fwtest.cs`, `fwbuild.cs` | the firmware-as-code skill's: the pin header from design.cs, the native tests and the build as gates (see that skill) |

The xUnit suite in `tests/` compiles the templates directly (live kicad-cli tests early-return as passed when KiCad is absent): `dotnet test "${CLAUDE_PLUGIN_ROOT}/skills/pcb-as-code/tests"`. Kickoff copies templates and tests into the project.

## Gotchas (each paid for on a real build)

- FreeRouting: `-mt 1`, bump clearances 15%, shuffle the DSN per retry (one writer = one order, so an unshuffled retry repeats the failure); ~40 min per attempt on a dense board. Details: `references/step5-route.md`.
- ERC/DRC run `--severity-all`: warnings count (export refuses them; route.cs's accept looks only at errors and unconnected items). A DRC silk warning is a placement fix in the generator, not a waiver (fabcheck's silk warnings do not gate).
- DRC reports only via `kicad-cli pcb drc --format json` (pcbnew.WriteDRCReport aborts outside the GUI). Export runs it itself rather than trusting a report file: a missing or old report is never a reason to re-route.
- A generator that rewrites the routed board drops its copper and fills (and `DateTime.Today` in a title block makes every regen a diff): generators write the placed board to `pcb/build/` through `SaveIfChanged`, dates come from `Revision`.
- `pcb upgrade` writes a `.kicad_prl` next to the board it resaves; `SaveIfChanged` upgrades in a scratch folder so none leaks.
- Locked generator copper is contract: FreeRouting keeps locked tracks and vias as fixed wiring, and copper-copy and routing re-runs keep it; locked arcs are not written to the DSN — draw generator copper as segments.
- Off-board part pins are unverifiable by construction — keep their net maps right in the design, wired via on-board connectors.
- Fab limits come from the fab's page, never from memory — they drift and depend on the process, mask colour included (`references/fabrication.md`); fabcheck fails on a `fab.json` checked over 90 days ago.
- Two `dotnet run` of the same .cs at once fail on a locked exe — one instance per tool.
- Panels replacing enclosure end plates: legends outside, mounting screws bonding GND, no through-hole leads (unless the one special part), check the outline against the physical case first.

## Other references

| File | Read when |
|---|---|
| `references/make.md` | regenerating: make.cs, stages.cs, stamps, the Stop hook |
| `references/project-structure.md` | repository layout, AGENTS.md convention |
| `references/brief.md` | the project brief `/project-as-code` writes, and which kickoff reads which section |
| `references/fabrication.md` | choosing the fab, fetching its limits into fab.json, the fab checks |
| `references/dotnet-conventions.md` | writing the C# file-based apps |
