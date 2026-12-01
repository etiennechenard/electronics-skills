# make.cs — the incremental pipeline

After the first run of each stage, regenerating is one command:

```
dotnet run pcb/tools/make.cs                 # run every stale stage, then mech/ if present
dotnet run pcb/tools/make.cs -- --status     # what is stale, and why (read-only)
dotnet run pcb/tools/make.cs -- --dry-run    # what a run would do
dotnet run pcb/tools/make.cs -- --list       # stages, their resolved inputs and outputs
dotnet run pcb/tools/make.cs -- --only route-main | --force verify | --no-downstream
```

## How it decides

- **Stages are data.** `pcb/tools/stages.cs` (project-owned, copied from the
  template) lists one `Stage` per tool run, in run order: the tool, its
  arguments, input and output globs, an optional gate regex on its output,
  and `Cost.Slow` for the router.
- **Inputs are mostly automatic.** A stage's tool and every file its
  `#:include` lines pull in, transitively, are inputs. Only data files
  are listed: libraries, boards, `fab.json`, the `.kicad_pro`.
- **Stamps are content hashes**, never timestamps.
  - `pcb/.stamps/<stage>.json` holds the sha256 of every input and output
    from the last run that passed. A git checkout that leaves the bytes
    alone changes nothing.
  - A stage is stale when an input changed, appeared or went, or when an
    output is missing or was edited by hand.
  - `pcb/.stamps/` is gitignored, as are its per-stage logs and the run lock.
- **The run.**
  - Stages are taken in order, and each is re-judged when its turn comes.
    If an upstream stage re-ran but wrote the same bytes, nothing below it
    runs.
  - The first non-zero exit or unmet gate stops the run. That stage gets no
    stamp, and the tail of its output plus the log path are printed.
- **Downstream.** After the last stage, the pipelines in `Downstream` run
  (`mech/tools/make.cs`, the printed case that reads the boards).
  `--status` counts their stale stages too.
- **One make at a time.** A second one, or a `--status` while one runs,
  prints `MAKE RUNNING (pid n)`.

## What it asks of the tools

- **Write only on change.** Generators save through `Cli.SaveIfChanged`
  (kicad.cs) or `Files.WriteIfChanged` (pipeline.cs). A regeneration that
  produces the same board, schematic or library then leaves the file, its
  timestamp and `git status` alone, and the stages below it stay fresh.
- **No clock in generated files.** Dates in title blocks come from the
  board's `Revision` (design.cs), never `DateTime.Today`.
- **Generators never write a routed board.** They write
  `pcb/build/<board>.placed.kicad_pcb`. `route.cs` turns that into
  `pcb/<board>.kicad_pcb`, keeping the existing copper when no pad moved
  (`step5-route.md`). Regenerating a panel's silk then costs a copper copy
  and a refill, not a re-route.
- **Exit code and gate line.** Every tool exits non-zero on failure and
  prints its gate line (`TOTAL PROBLEMS: 0`, `FAB PROBLEMS: 0`).

## Writing stages.cs

- **One `gen-<board>` and one `route-<board>` per board.** The route
  stage's inputs are the placed board and the `.kicad_pro`; its outputs
  are the routed board and its DRC report.
- **Outputs name exactly what the tool writes,** so the next stage's
  inputs can match them. `--list` shows each stage's resolved inputs and
  the stages it runs after. Check it after editing stages.cs.
- **One writer per file.** A file one stage outputs and another rewrites
  (export re-running DRC into route's `<board>-drc.json`, a refill saving
  the generator's `.kicad_pro`) reads as a hand edit on the next run, and
  the first stage re-runs forever. Give the second writer its own file.
  The test is that a second `make.cs` right after the first prints
  `MAKE OK: 0 stage(s) run`.
- **A stage that writes nothing** (verify, fabcheck) is still worth a
  stamp: it records that the gate passed on those exact inputs.
- **Anything else that gates belongs here too.** A SPICE check
  (`dotnet run sim/powerup.cs`, gate `PROBLEMS 0\b`) is a stage whose
  inputs are its netlist.

## The session hook

The plugin's Stop hook runs `make.cs --status` when a turn ends in a
project that has `pcb/tools/make.cs`. If anything is stale, it shows the
list. It never blocks and never runs a stage; regenerating stays a
decision, because a full reroute can take 40 minutes.
