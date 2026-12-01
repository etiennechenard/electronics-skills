# AGENTS.md: working in this repository

<project name>: <one line from the brief's Function>.

This project was set up by `/project-as-code` and follows the as-code
workflows of the `electronics-skills` plugins (Claude Code / ZCode). Each
workflow keeps its source of truth in code and treats the files it
generates as build outputs; the sections below come from each skill's
kickoff.

- `docs/brief.md` holds the kickoff answers. It is not kept up to date:
  the docs under `docs/` and the source files are.
- **Regenerate with `dotnet run <make.cs>`**: only the stale stages run,
  in order (with boards and a case, the case's pipeline runs after the
  boards'). A task
  that touched a source is finished when `-- --status` reports
  `STALE STAGES: 0`.
- Commit or push only when asked.

<!-- kickoffs done: -->
<!-- each skill's kickoff appends its section below -->
