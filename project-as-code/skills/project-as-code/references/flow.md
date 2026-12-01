# The flow, step by step

## 1. Folder

The working folder becomes the repository. Look at it first:

- **Empty, or only an earlier run's files** (`docs/brief.md`, the scaffold,
  some kickoffs done): go on; each step skips what is done.
- **An existing project** (`pcb/tools/design.cs`, `mech/tools/part.cs`,
  `platformio.ini`, or source files of another kind): stop. This skill
  starts projects; point the user to the one skill that adds what they
  want (the "Not this skill" table in SKILL.md).

The folder's name is the project's default name.

## 2. Interrogate

Ask in groups, not one question at a time, and use AskUserQuestion where
the answer is a choice. Start from the argument, if one was given (a
one-line description), and fill what it already says.

1. **What and which skills.** The function in two lines and the specs.
   Then a multi-select: boards (pcb-as-code), firmware (firmware-as-code),
   a printed case or bracket (3dpart-as-code), simulations (micro-cap).
   Firmware needs boards; a case can stand alone (a part with no board).
2. **Boards** (when chosen): each PCB and what it carries; interfaces and
   the command set; power input, rails, the safe state on power loss;
   off-board parts; the fab (JLCPCB by default) and its process.
3. **Firmware** (when chosen): the MCU (part or module) and which board;
   the PlatformIO board id and framework; the testable core; programming;
   the flash and RAM budget (default 90 % / 80 %).
4. **Enclosure** (when chosen): printed or bought; the panels that are
   PCBs; the printer's envelope; the environment; screws, inserts,
   standoffs; the assembly order.
5. **Simulation** (when chosen): each section that must be simulated
   before the design freezes, and why.

Write `docs/brief.md` in the format of `references/brief.md`, headings in
order, `n/a` for a section that does not apply, `TBD` for what the user
does not know yet. Show the user the file and let them edit it before
going on. A `TBD` is fine: the skill that needs it asks again later.

## 3. Doctor

The areas come from the brief: `pcb` for boards, `fw` for firmware, `case`
for a printed part, `sim` for simulations, `visa` when the project drives
lab instruments (a bench test plan).

```
dotnet run "${CLAUDE_PLUGIN_ROOT}/skills/project-as-code/templates/doctor.cs" -- --need pcb,fw,case,sim
```

- `dotnet` itself missing: the command cannot run. Say so, with the fix:
  the .NET 10 SDK, 10.0.300 or newer.
- Each `MISSING` line carries its fix: show them all at once. The user
  installs them (or approves a command, such as `pip install platformio`),
  then run the doctor again.
- A tool installed elsewhere than the skills' default: the line names the
  variable that points to it (`KICAD_CLI`, `PLATFORMIO_EXE`, `PAC_PYTHON`,
  `MC12_EXE`, `FREEROUTING_JAR`). Record it in the brief's Tools section.
- Missing tools block only the kickoffs that need them: the scaffold
  (step 5) can go ahead.

## 4. Plugins

The skills available in this session show which plugins are installed:
`pcb-as-code:pcb-as-code` (and `pcb-as-code:firmware-as-code`),
`3dpart-as-code:3dpart-as-code`, `micro-cap:micro-cap`,
`parts-search:parts-search`, `visa:visa`. For each one the brief needs and
the session lacks, propose:

```
claude plugin install pcb-as-code@electronics-skills
```

Run it only on a yes. A newly installed plugin's skills load in a new
session: ask the user to restart Claude Code in this folder and run
`/project-as-code` again, which resumes at step 5. parts-search is
recommended for any board project (part prices and stock); its vendor keys
are set up separately (`parts-search key set <vendor>`, run by the user).

## 5. Scaffold

- `git init` when the folder is not a repository (`git rev-parse`).
- `.gitignore`: `templates/gitignore.base`, keeping the sections of the
  skills the project uses.
- `.gitattributes`: `* text=auto` and `*.sh text eol=lf` (the skills' Stop
  hooks are shell scripts).
- `AGENTS.md`: `templates/agents-header.md`, its placeholders filled from
  the brief; the make.cs bullet only when there are boards (a case alone:
  `dotnet run mech/tools/make.cs`). Each kickoff appends its section.
- `CLAUDE.md`: the single line `@AGENTS.md`.
- `docs/`: the brief is there; the kickoffs add the rest.

## 6. Kickoffs

Invoke each skill with the Skill tool, in this order, and tell it the
brief is at `docs/brief.md`. Each kickoff runs its own scaffold and its
own proof (smoke, tests); let it finish before the next one starts.

1. **pcb-as-code** (`pcb-as-code:pcb-as-code`): design.cs skeleton, the
   templates, fab.json, stages.cs, the docs. Its placeholder boards are
   what the firmware and the case read next.
2. **firmware-as-code** (`pcb-as-code:firmware-as-code`): needs the MCU
   part in design.cs and its symbol in a library: when the boards are
   still placeholders, it scaffolds `firmware/` and leaves gen_pins.cs's
   `Board`/`Mcu` set and its stages commented, to enable once the MCU is
   placed.
3. **3dpart-as-code** (`3dpart-as-code:3dpart-as-code`): in a board
   project, the case reads `pcb/tools/case.cs` and the boards; it is set
   up after them.
4. **Simulations**: the brief's Simulation list goes into
   `docs/design.md` as the sections to simulate. Each becomes a
   `sim/<name>.cs` gate and a stage once its circuit exists (the
   micro-cap skill's "In an as-code project's pipeline" section): there is
   no circuit at kickoff.

## 7. Wire and prove

- With a case: pcb-as-code's `stages.cs` lists `mech/tools/make.cs` in
  `Downstream` (its template already does).
- `dotnet run pcb/tools/make.cs` (or `mech/tools/make.cs` for a case
  alone): green.
- Every suite: `dotnet test pcb/tools/tests`, `dotnet test mech/tools/tests`
  (with `PAC_PYTHON` set to `mech/.venv/Scripts/python.exe`).
- `dotnet run pcb/tools/make.cs -- --status`: `STALE STAGES: 0`.

## 8. Report

A short report: the tools (doctor's verdict), the plugins, the files the
scaffold and each kickoff wrote, the gates' results, every `TBD` left in
the brief and which skill will ask it, and the next step (usually: the
first real board in design.cs). Offer an initial commit; make it only on a
yes.
