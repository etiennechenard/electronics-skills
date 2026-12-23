# make.cs: the incremental pipeline

Regenerating the case is one command from the project root:

```
dotnet run mech/tools/make.cs                 # run every stale stage
dotnet run mech/tools/make.cs -- --status     # what is stale, and why (read-only)
dotnet run mech/tools/make.cs -- --dry-run    # what a run would do
dotnet run mech/tools/make.cs -- --list       # stages, their resolved inputs and outputs
dotnet run mech/tools/make.cs -- --only fit         # that stage alone
dotnet run mech/tools/make.cs -- --force render     # run it though it is fresh
```

`pipeline.cs` and `make.cs` are the same files pcb-as-code ships. The
stages are this project's, in `mech/tools/stages.cs`:

- **The stages.** One per tool: build, check, fit, strength, render and
  export. The first four declare a gate line (`BUILD PROBLEMS: 0`,
  `MESH PROBLEMS: 0`, `FIT PROBLEMS: 0`, `STRENGTH PROBLEMS: 0`); render and export are judged by
  their exit code alone, which every tool sets on its own gates. Clips fail the
  fit stage by its exit code too: look for `SNAP PROBLEMS` in its output.
- **Inputs.** A tool's own file and everything its `#:include` lines pull
  in are inputs without being listed. That covers part.cs, and a board
  project's `pcb/tools/case.cs` and board readers, which the entry tools
  include for part.cs (`pcb-bridge.md`). List the rest by
  hand:
  - the geometry scripts, `pac.py` and `requirements.txt` (already in the
    template);
  - **the boards the model shows** (`pcb/<board>.kicad_pcb`), added to the
    build stage's inputs.
- **Outputs are named exactly.** The template's `BuildOutputs` lists
  build's own files by type (`*.step`, `*.stl`, `probe-*.json`,
  `params.json`, `inputs.json`, its folders), because `build/` also holds fit.json,
  strength.json and the renders, which come from later stages. A glob as wide as
  `mech/build/**` would count those as hand edits of the build's output.
- **Stamps.** `mech/.stamps/<stage>.json` holds sha256 hashes of what the
  stage last passed on. It is gitignored, as are its logs and the loads already
  solved (`strength/`).
  - A stage is stale when an input changed, appeared or went, or when an
    output it wrote is missing or was edited, or when its `Args`, `Gate`,
    `Outputs` or `Cwd` in stages.cs changed (a stage whose `Outputs`
    match nothing draws a warning to check the globs).
  - Each stage is re-judged when its turn comes. A build always re-runs
    the stages after it (`build/inputs.json`, one of its outputs, records
    when it started); further down, a stage whose inputs came out the same
    is skipped.
  - A board the model reads must be in the build stage's `Inputs`: make.cs
    stamps only what stages.cs lists, beyond build.cs's own `#:include`
    closure (`pcb-bridge.md`).
- **One make at a time.** A second one, or a `--status` while one runs,
  prints `MAKE RUNNING (pid n)`. A make that was killed leaves
  `.stamps/make.lock`; it is ignored once that pid is gone, but if another
  program has taken the pid since, delete the lock by hand.

The tools keep their own guard, independent of make.cs.

- **build.cs records the build.** When it finishes clean, it writes
  `build/inputs.json` (`BuildRecord`): the build's start time and the hash
  of every input.
- **The later tools check that record** through `Gates.Stale`:
  - an input whose content changed since the build makes the build stale;
  - a git checkout that only touched mtimes does not;
  - an output written before the build started (an old fit.json or render)
    is stale.

**With a board project (pcb-as-code).** The board pipeline's
`pcb/tools/stages.cs` lists `mech/tools/make.cs` as `Downstream`, so
`dotnet run pcb/tools/make.cs` regenerates the boards and then the case.
Its `--status` counts this pipeline's stale stages too.

**The Stop hook.** The plugin's Stop hook runs `--status` when a turn ends
and lists any stale stages. It never blocks and never builds anything. It
stays quiet when `pcb/tools/make.cs` exists, because the board pipeline's
hook already reports this pipeline.
