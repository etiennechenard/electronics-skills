# Project structure

## Repository layout (proven)

```
<project>/
├── AGENTS.md            thin orientation file for coding agents (see below)
├── README.md            what it is + the exact regeneration command list
├── docs/                design.md, pinmap.md, wiring.md, bom.md (whole unit,
│                        incl. off-board parts), assembly.md (build order +
│                        bring-up checks), fab.md, routing-comparison.md,
│                        firmware.md (with firmware-as-code)
├── sim/                 SPICE netlists + outputs for behavior-critical
│                        sections (referenced from design.md)
├── firmware/            PlatformIO project (PlatformIO is the external
│                         tool; the firmware is a first-class deliverable,
│                         not a generated build output like pcb/), except
│                         include/pins.h: generated from design.cs by
│                         gen_pins.cs, committed (firmware-as-code)
└── pcb/
    ├── *.kicad_sch|pcb|pro   build outputs (committed, regenerated)
    ├── fab.json              the fab's limits, fetched from its capability page
    ├── lib/                  generated project symbol + footprint libraries
    ├── tools/                the C# tools (design.cs + generators + this
    │                         skill's templates, make.cs + stages.cs) and tests/
    ├── build/                placed boards, DSN/SES, DRC reports, route logs
    │                         (gitignored; not fab output)
    ├── .stamps/              make.cs's content-hash stamps + logs (gitignored)
    ├── gerbers/<board>/      fab output + <board>.zip, -pos.csv, -bom.csv,
    │                         manifest.json (revision + clock-free hashes)
    ├── renders/, schematics/ review views (PNG/SVG, schematic PDFs)
    └── <board>-backups/      zip snapshots before a destructive regen
```

## AGENTS.md — orienting any agent (thin, on purpose)

New projects scaffold a root `AGENTS.md`: the one file every coding agent
(ZCode, Claude Code, Codex, Cursor, …) reads without being asked. Keep it
thin — a pointer to the workflow plus this project's specifics. The
workflow itself is documented once, in the skill; a copied summary in
every project would drift from it (the same single-source-of-truth rule
the pipeline applies to hardware).

```markdown
# AGENTS.md — working in this repository

This project follows the **pcb-as-code** workflow (ZCode/Claude Code skill):
the design lives in code and the KiCad files are generated build outputs.

- `pcb/tools/design.cs` is the single source of truth for parts, footprints
  and nets. Never hand-edit `pcb/*.kicad_sch|kicad_pcb` or `pcb/lib/` —
  change the design or a generator and regenerate.
- Every stage gates: ERC 0/0, netlist pin-parity, DRC 0 errors / 0 unrouted,
  `FAB PROBLEMS: 0` (fabcheck against `pcb/fab.json`) before export. Run `dotnet test pcb/tools/tests` after touching tooling.
- **Regenerate with `dotnet run pcb/tools/make.cs`.** It runs only the stale
  stages (the stages are in `pcb/tools/stages.cs`), stopping at the first
  failed gate. `-- --status` shows what is stale. A change is finished when
  `--status` says `STALE STAGES: 0`. README.md keeps the per-tool command list
  as the fallback; project docs are under docs/ (design, pinmap, wiring,
  bom, assembly, fab).
- A new or changed part touches the docs too: bom.md, assembly.md (build
  and bring-up steps), wiring.md for off-board leads, design.md for power
  and ratings.
- Revisions live in design.cs (`Revision` per board). Set `Ordered: true`
  (`new("B", "2026-10-27", Ordered: true)`) when boards are ordered; export then refuses to change that revision's
  fab output.
- Fabricator: its limits are `pcb/fab.json` (fetched from its capability
  page), held by `fabcheck.cs`; the choice and its reasons in docs/fab.md.
- Firmware (with firmware-as-code only; leave this bullet out otherwise): PlatformIO (`firmware/`), the firmware-as-code workflow. Pins come
  from `pcb/tools/gen_pins.cs` into `firmware/include/pins.h` (generated,
  committed; written once the MCU is placed): never type a pin in C. The
  native tests and `pio run` are make.cs stages (`pins` and `fw-build`
  uncommented once the MCU is placed).
- **Reviews (docs, schematics, boards) run as the pcb-as-code `hw-review` sweep:** waves of read-only reviewer agents, triaged by the session; confirmed fixes land in `design.cs`, a generator or the docs, and the boards are regenerated (never hand-edited) with the gates re-run before the next wave. Run it before a fab order and after any large change.
```

(If a tool predates AGENTS.md support, a one-line `CLAUDE.md` containing
`@AGENTS.md` forwards to it.)
