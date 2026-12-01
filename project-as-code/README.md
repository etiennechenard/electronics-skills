# project-as-code

**Start here.** A Claude Code / ZCode plugin that starts a new hardware
project on the as-code workflows of this marketplace in one command, from
an empty folder to a green pipeline.

## Use

1. Add the marketplace and install this plugin:
   ```
   claude plugin marketplace add https://github.com/etiennechenard/electronics-skills
   claude plugin install project-as-code@electronics-skills
   ```
   In ZCode:
   ```
   zcode plugins marketplace add https://github.com/etiennechenard/electronics-skills
   zcode plugins install project-as-code@electronics-skills
   ```
2. Open the empty folder that will hold the repository in Claude Code (or
   ZCode) and type `/project-as-code`, optionally with a one-line
   description of the project.

It then:

1. asks one set of questions (what the unit does; boards, firmware, a
   printed case, simulations) and writes the answers to `docs/brief.md`;
2. runs a doctor that checks every tool the project needs and prints the
   fix for each one missing (it installs nothing itself);
3. lists the other plugins the project needs, with their install command,
   and installs them on your yes;
4. scaffolds the repository: git, `.gitignore`, `.gitattributes`,
   `AGENTS.md`, `CLAUDE.md`, `docs/`;
5. runs the kickoffs of pcb-as-code, firmware-as-code and 3dpart-as-code
   from the brief, so no question is asked twice;
6. wires the pipelines together and proves them: `make.cs` green, every
   test suite green, `STALE STAGES: 0`.

It resumes: run it again after a restart, a tool install or a plugin
install, and it picks up where it stopped.

## What's in the plugin

```
└── skills/project-as-code/
    ├── SKILL.md              the steps, the rules, what is not this skill
    ├── references/
    │   ├── flow.md           each step in detail
    │   └── brief.md          the brief's format (a copy of shared/brief.md)
    ├── templates/
    │   ├── doctor.cs         dotnet run doctor.cs -- --need pcb,fw,case,sim,visa
    │   ├── toolcheck.cs      the doctor's checks, versions and defaults
    │   ├── gitignore.base    the union of the skills' ignores
    │   └── agents-header.md  the head of AGENTS.md
    └── tests/                xUnit: version parsing, verdicts, a live doctor run
```

Run the tests: `dotnet test skills/project-as-code/tests`

The doctor alone checks a machine with no project:
`dotnet run skills/project-as-code/templates/doctor.cs -- --need pcb,fw,case,sim,visa`.
