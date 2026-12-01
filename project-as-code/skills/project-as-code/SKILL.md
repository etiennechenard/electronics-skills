---
name: project-as-code
description: Start a new as-code hardware project in one go — one interrogation written to docs/brief.md, a doctor that checks every tool the project needs (.NET 10, KiCad 10, Java + FreeRouting, PlatformIO, Python 3.12, Micro-Cap 12, VISA) and prints the fix for each one missing, the electronics-skills plugins it needs, the repository scaffold (git, .gitignore, AGENTS.md, CLAUDE.md, docs/), then the pcb-as-code, firmware-as-code and 3dpart-as-code kickoffs run from the brief, the pipelines wired together and proven green. Use first, in an empty folder, for any new board, firmware or printed-case project.
argument-hint: "[optional: a one-line description of the project]"
---

# project-as-code

**One command from an empty folder to a green pipeline.** The other skills each have a kickoff; this one runs them in order from a single interrogation, so no question answered there is asked again and nothing is set up by hand. Run it in the empty folder that will hold the repository.

**It resumes.** Every step first checks whether it is already done (the brief written, shown again for the user to confirm; the tools found, the scaffold there, a kickoff listed done in AGENTS.md) and skips it. Run `/project-as-code` again after a restart, a tool install or a plugin install: it picks up where it stopped.

Paths below are relative to this file; `${CLAUDE_PLUGIN_ROOT}` is this plugin's folder.

## Hard rules

1. **Ask once.** The interrogation writes `docs/brief.md` (format: `references/brief.md`). Each kickoff reads it and asks only what is `TBD`. Never re-ask a question the brief answers.
2. **Install nothing without asking.** The doctor prints the fix for each missing tool; the user installs it, or approves the command. Plugin installs are proposed with their exact command and run only on a yes.
3. **Each skill does its own setup.** This skill never copies another skill's templates or writes its stages: it calls that skill's kickoff (Skill tool), which owns its files. Only the shared repository files are this skill's: `.gitignore`, `.gitattributes`, the head of `AGENTS.md`, `CLAUDE.md`, `docs/brief.md`.
4. **Done means green.** With boards or a case, the run ends with `make.cs` passing, every test suite passing, and `--status` reporting `STALE STAGES: 0`, or with a report naming exactly what is still missing; with neither, on the doctor's verdict.
5. **Commit only when asked.** The scaffold is left uncommitted unless the user says otherwise; offer an initial commit at the end.

## The steps

| Step | Does | Done when |
|---|---|---|
| 1. Folder | check the working folder: empty, or an earlier run's (`docs/brief.md` there) | no project without a brief in it |
| 2. Interrogate | grouped questions → `docs/brief.md`; the user reviews it | the brief exists and the user agreed |
| 3. Doctor | `dotnet run "${CLAUDE_PLUGIN_ROOT}/skills/project-as-code/templates/doctor.cs" -- --need <areas>` | `DOCTOR PROBLEMS: 0`, or the user told what is missing (a missing tool blocks only the kickoffs that need it) |
| 4. Plugins | the skills the brief names are listed in this session | every needed skill is available |
| 5. Scaffold | git, `.gitignore`, `.gitattributes`, `AGENTS.md` head, `CLAUDE.md`, `docs/` | the files exist |
| 6. Kickoffs | pcb-as-code → firmware-as-code → 3dpart-as-code, the ones the brief names (the simulations become stages later, once their circuits exist) | each kickoff's own proof passes; AGENTS.md lists it done |
| 7. Wire and prove | stages linked, `make.cs`, every suite | `STALE STAGES: 0`, suites green |
| 8. Report | what was set up, what is left, the next step | — |

`references/flow.md` has each step in detail: the questions and how they group, the area names, how to tell a plugin is installed, the scaffold files, the order of the kickoffs and what each needs from the one before.

## Templates

| File | Provides |
|---|---|
| `templates/doctor.cs` | the tool check: `--need pcb,fw,case,sim,visa`; one line per tool, the fix for each missing one, `DOCTOR PROBLEMS: n` |
| `templates/toolcheck.cs` | its library: `Versions`, `Probe`, `Checks` (the defaults the skills use: KiCad 10's kicad-cli, `C:\tools` Java and FreeRouting, `~/.platformio`, `py -3.12`, `C:\MC12`) |
| `templates/gitignore.base` | the union of the skills' ignores, one section per skill |
| `templates/agents-header.md` | the head of `AGENTS.md`; each kickoff appends its section |

Tests: `dotnet test "${CLAUDE_PLUGIN_ROOT}/skills/project-as-code/tests"`.

## Not this skill

| The user wants… | Use instead |
|---|---|
| To add boards to an existing repository | `/pcb-as-code` (its kickoff alone) |
| To add printed parts to an existing repository | `/3dpart-as-code` |
| To add firmware to an existing pcb-as-code project | `/firmware-as-code` |
| Just one circuit simulated | `/micro-cap` |
| To check the tools on this machine, no project | run the doctor alone: `dotnet run "${CLAUDE_PLUGIN_ROOT}/skills/project-as-code/templates/doctor.cs" -- --need pcb,fw,case,sim,visa` |
