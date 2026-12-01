# AGENTS.md: working in this repository

<project name>: <one line from the brief's Function>.

This project was set up by `/project-as-code` and follows the as-code
workflows of the `electronics-skills` plugins (Claude Code / ZCode). Each
workflow keeps its source of truth in code and treats the files it
generates as build outputs; the sections below come from each skill's
kickoff.

- `docs/brief.md` holds the kickoff answers. It is not kept up to date:
  the docs under `docs/` and the source files are.
- **Regenerate with `dotnet run pcb/tools/make.cs`** (it runs the case's
  pipeline after the boards'). A task that touched a source is finished
  when `-- --status` reports `STALE STAGES: 0`.
- Commit or push only when asked.

<!-- each skill's kickoff appends its section below -->
