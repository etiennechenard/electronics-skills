# The flow, step by step

## 1. Folder

The working folder becomes the repository. Look at it first:

- **Empty, or an earlier run's** (`docs/brief.md` is there: the scaffold
  and some kickoffs may be done too): go on; each step skips what is done.
- **An existing project with no brief** (`pcb/tools/design.cs`,
  `mech/tools/part.cs`, `firmware/platformio.ini`, or any file beyond `.git/`, a
  README, a LICENSE, `.gitignore` and tool settings (`.claude/`, `.vscode/`), and no `docs/brief.md`): stop. This skill
  starts projects; point the user to the one skill that adds what they
  want (the "Not this skill" table in SKILL.md).

The folder's name is the project's default name.

## 2. Interrogate

Ask in groups, not one question at a time, and use AskUserQuestion where
the answer is a choice. Start from the argument, if one was given (a
one-line description), and fill what it already says.

1. **What and which skills.** The function in two lines and the specs.
   Then a multi-select: boards (pcb-as-code), firmware (firmware-as-code),
   a printed case or bracket (3dpart-as-code), simulations (micro-cap),
   part prices and stock (parts-search, recommended with boards), lab
   instruments driven over VISA (visa). The answer is the brief's Project
   Skills line.
   Firmware needs boards: choosing it adds boards to the Skills line. A
   case can stand alone (a part with no board).
2. **Boards** (when chosen): each PCB and what it carries; interfaces and
   the command set; power input, rails, the safe state on power loss;
   off-board parts; the fab (JLCPCB by default) and its process.
3. **Firmware** (when chosen): the MCU (part or module) and which board;
   the PlatformIO board id and framework; the testable core; programming;
   the flash and RAM budget (default 90 % / 80 %).
4. **Enclosure** (when chosen): printed or bought; the panels that are
   PCBs; the printer's envelope; the environment; the heat dissipated
   inside (Power's Heat line); screws, inserts, standoffs; the assembly
   order.
5. **Simulation** (when chosen): each section that must be simulated
   before the design freezes, and why.
6. **Bench** (when visa was chosen): the lab instruments the project is
   tested with, and how each is connected (Interfaces' Bench line).

Write `docs/brief.md` in the format of `references/brief.md`, headings in
order, `n/a` for a section that does not apply, `TBD` for what the user
does not know yet. Show the user the file and let them edit it before
going on. A `TBD` is fine: the skill that needs it asks again later.
On a re-run that finds the brief, show it again and ask whether it still
stands before going on: nothing records the earlier agreement.

## 3. Doctor

The areas come from the brief's Project Skills line: `pcb` for
pcb-as-code, `fw` for firmware-as-code, `case` for 3dpart-as-code, `sim` for
micro-cap, `visa` for visa (Interfaces' Bench line names the instruments).
parts-search needs no tool of its own beyond .NET. Run it from the
project root (it judges `PAC_PYTHON` against this folder's `mech/.venv`);
with no area, leave out `--need` (.NET and git alone):

```
dotnet run "${CLAUDE_PLUGIN_ROOT}/skills/project-as-code/templates/doctor.cs" -- --need <the brief's areas>
```

(`--need pcb,fw` for boards with firmware, `--need case` for a case
alone: an area the brief does not name is not checked.)

- `dotnet` itself missing: the command cannot run. Say so, with the fix:
  the .NET 10 SDK, 10.0.300 or newer.
- Each `MISSING` line carries its fix: show them all at once. The user
  installs them (or approves a command, such as PlatformIO's installer),
  then run the doctor again.
- Versions are recommendations: the doctor fails a tool only when it is
  missing or below a hard minimum (.NET SDK 10.0.300 for `#:include`,
  KiCad 10 for its file format, Java 17, Python 3.10 for build123d). A
  version other than the tested one passes, its line ending `tested with
  <version>`; tell the user, and let them keep theirs.
- A tool installed elsewhere than the skills' default, or another version
  the user prefers: the line names the variable that points to it
  (`KICAD_CLI`, `FREEROUTING_JAVA`, `FREEROUTING_JAR`, `PLATFORMIO_EXE`,
  `PAC_PYTHON`, `PAC_PYTHON_VERSION` for the venv's Python, `MC12_EXE`); the
  skills' tools read the same variables. Have the user set it in their
  environment (`setx NAME <path>` on Windows, then a new session), and
  record it in the brief's Tools section for the next reader.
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

(in ZCode: `zcode plugins install pcb-as-code@electronics-skills`). Run it
only on a yes; on a no, that skill's kickoff is held back (§6) and named
in the report. A newly installed plugin's skills load in a new
session: ask the user to restart Claude Code in this folder and run
`/project-as-code` again: it resumes, step 4 confirming the skills now
load before step 5. parts-search's vendor
keys are set up separately: the user runs its `key set <vendor>` command
in their own terminal (the parts-search skill gives the full
`dotnet run --project …` line; its prompts are hidden input).

## 5. Scaffold

- `git init` when the folder is not a repository (`git rev-parse`).
- `.gitignore`: `templates/gitignore.base`, keeping the sections of the
  skills the project uses; an existing `.gitignore` is kept, with the
  base's missing lines appended.
- `.gitattributes`: `* text=auto` and `*.sh text eol=lf` (a shell script the
  project adds keeps LF line ends, which Git Bash needs).
- `AGENTS.md`: `templates/agents-header.md`, its placeholders filled from
  the brief: `<make.cs>` is `pcb/tools/make.cs` when there are boards (it
  runs the case's pipeline after them), `mech/tools/make.cs` for a case
  alone; with neither, drop the Regenerate bullet. Each kickoff appends its section and leaves the header alone.
- `CLAUDE.md`: the single line `@AGENTS.md`.
- `docs/`: the brief is there; the kickoffs add the rest.

## 6. Kickoffs

Invoke each skill the brief's Skills line names, and only those, with
the Skill tool, in this order. Hold back a kickoff whose own proof needs
a tool the doctor found missing (firmware-as-code: pio and the host
compiler; 3dpart-as-code: Python; pcb-as-code's proof needs .NET
alone, KiCad from its step 2 on and FreeRouting from its step 5), and the kickoffs
that read it (after a held-back pcb-as-code: firmware-as-code, and the
case of a board project); name each in the report.
When a kickoff returns with its proof passed, add the skill's name, as on
the brief's Skills line, to AGENTS.md's `<!-- kickoffs done: ... -->` line,
comma-separated (`<!-- kickoffs done: pcb-as-code, firmware-as-code -->`);
a re-run skips the skills listed there. A kickoff that stopped part-way
(not listed) runs again: tell it so; its copy step keeps every file the
earlier run left (`stages.cs`, `design.cs`, `gen_pins.cs`, the rewritten
csproj, `part.cs`, `platformio.ini`) and copies only the missing ones;
an AGENTS.md section or README list already there is not appended again.
parts-search, visa and micro-cap have no kickoff to invoke: the doctor
checked what they need, the brief records their use, and the simulations
become stages later (item 4). A brief with no boards, firmware or case
has no kickoff and no make.cs: §7 is then the doctor's verdict alone, and
the Simulation list stays in the brief: §8 names it as the next step
(`/micro-cap` on each circuit). Tell each skill the
brief is at `docs/brief.md`, and that a `TBD` an earlier kickoff already
asked is answered in that kickoff's doc (`docs/design.md`, `docs/firmware.md`, `docs/mech.md`):
read it there before asking again. Tell it too that `/project-as-code` is running it
(its kickoff then returns here instead of going on to its step 1). Each kickoff runs its own scaffold and its
own proof (smoke, tests); let it finish before the next one starts. A
kickoff whose proof fails stops the run there, reported.

1. **pcb-as-code** (`pcb-as-code:pcb-as-code`): design.cs skeleton, the
   templates, fab.json, stages.cs, the docs. Its skeleton (the
   boards listed but not yet registered, the template's example board kept
   until step 1, so the suite is green at §7) is what the firmware and the
   case read next.
2. **firmware-as-code** (`pcb-as-code:firmware-as-code`): needs the MCU
   part in design.cs and its symbol in a library. When the boards are
   still placeholders it takes its kickoff's "MCU not placed yet" path:
   `firmware/` and the native tests now, the `pins` and fw-build stages once the MCU is
   placed.
3. **3dpart-as-code** (`3dpart-as-code:3dpart-as-code`): in a board
   project, the case reads the boards (and `pcb/tools/case.cs`, the
   shared interface file, once the project has one: `pcb-bridge.md`); it
   is set up after them.
4. **Simulations**: nothing runs at kickoff (there is no circuit yet).
   The pcb kickoff has recorded the brief's Simulation list in
   `docs/design.md`; each item becomes a `sim/<name>.cs` gate and a stage
   once its circuit exists (the micro-cap skill's "In an as-code project's
   pipeline" section).

## 7. Wire and prove

- With boards and a case: pcb-as-code's `stages.cs` lists `mech/tools/make.cs` in
  `Downstream` (its template already does).
- `dotnet run pcb/tools/make.cs` (or `mech/tools/make.cs` for a case
  alone): green over the stages whose tools and boards exist (each pcb
  step uncomments its stages as it writes them).
- Every suite the project has, from the project root: `dotnet test pcb/tools/tests` (boards),
  `dotnet test mech/tools/tests` (a case)
  (with `PAC_PYTHON` set to the absolute path of
  `mech/.venv/Scripts/python.exe`: the tests run from their output folder,
  so a relative path finds nothing and the suite fails on it; unset, the
  live tests skip and prove nothing. A `setx` reaches only new sessions:
  for this run, set it in the command, `PAC_PYTHON="$PWD/mech/.venv/Scripts/python.exe" dotnet test mech/tools/tests`
  in Bash, `$env:PAC_PYTHON="$PWD\mech\.venv\Scripts\python.exe"; dotnet test mech/tools/tests`
  in PowerShell). When part.cs declares loads, set `PAC_FEA_PYTHON` to
  `mech/.venv-fea`'s Python the same way, for the strength tests.
- `dotnet run pcb/tools/make.cs -- --status` (`mech/tools/make.cs` for a
  case alone): `STALE STAGES: 0`.

## 8. Report

A short report: the tools (doctor's verdict), the plugins, the files the
scaffold and each kickoff wrote, the gates' results, every `TBD` left in
the brief and which skill will ask it, the kickoffs held back and why,
the stages still commented out
and what turns each on (pcb-as-code's `make.md` table, "Writing
stages.cs"; `pins` and fw-build: the MCU placed in design.cs), and the
next step (usually: the
first real board in design.cs; for a brief with no boards, firmware or
case, `/micro-cap` on each circuit of its Simulation list). Offer an initial commit; make it only on a
yes.
