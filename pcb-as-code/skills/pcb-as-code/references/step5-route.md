# Step 5 — route — FreeRouting headless (the hard-won recipe)

`route.cs <board>` turns the generator's `pcb/build/<board>.placed.kicad_pcb`
into the routed `pcb/<board>.kicad_pcb`. The template `route.cs` (logic in
`router.cs`) does everything below but the GND stitching (item 5), which
goes in its `Done` hook. This page is what it does and why, for when a
board needs more (stitching, a different retry policy).

**First, keep what can be kept:**

- **Pad signature.** Read both boards with `PcbFile.Board.Load` and
  compare their `PadSignature()` lists (`Router.PadsDiffer`): every copper
  pad's ref, number, net, absolute position, angle, size, drill and layers.
  The layers are sorted, because KiCad's upgrade rewrites a pad's
  `F.Paste F.Mask` as `F.Mask F.Paste`. Copper on `unconnected-*` nets is
  never copied.
- **When the signatures match, copy the copper.** Take the routed board's
  unlocked tracks and vias (`RoutedCopper`, matched by net name) onto the
  placed board. Then save, refill and gate (item 6 below). That is seconds,
  not a re-route, and it is what a silk, outline-note or zone change
  costs. A net-class change moves no pad but leaves the kept tracks at
  their old widths: route it again (`--reroute`).
- **`--from <file|git-rev>` picks a different copper source**, such as
  `--from HEAD`. With it, a pad mismatch is refused, not copied blindly:
  copper at old coordinates only surfaces later as DRC shorts.
- **When the pads moved, or no routed board exists yet**, route it with the
  recipe below. `--reroute` forces this.

Write the routed board only when it changed (`Router.Finish` does), so an
unchanged route leaves `make.cs`'s downstream stages fresh.

The full route, per board, using `Specctra.Dsn` / `FreeRouting` / `Ses`:

1. Write the Specctra DSN. kicad-cli has no DSN export, so `dsn.cs` writes
   it from the board text:
   `DsnWriter.Write(board, classes, holeClearance, name)`, with
   `(classes, holeClearance) = DsnWriter.Project(<board>.kicad_pro)` and
   `name` the DSN's `(pcb <name>)` header (the board's file name).
   Load `board` with `PcbFile.Board.Load`, drop its routed copper
   (`RoutedCopper(drop: true)`) and write from that copy; the writer also
   leaves out every pour (rule areas stay), so FreeRouting routes with no
   pour copper and the refill below restores it. The writer follows pcbnew's ExportSpecctraDSN (its
   header lists the conventions), for two-layer boards:
   - back-side parts are placed `back` at orientation + 180°, with images
     in the front frame;
   - consecutive locked segments chain into one fixed wire, and locked
     vias are fixed vias (locked arcs are not written);
   - padstack names follow pcbnew's, and round NPTH holes become keepouts;
   - the text layout is the one `Dsn.Shuffle` reads (a test holds that).
2. On that text, `Dsn.BumpClearances` (+15% on rules ≥ 100 µm) and, per
   attempt, `Dsn.Shuffle` (Retries below); write the result to
   `pcb/build/<board>.dsn`, the file `FreeRouting.Route(dsn, ses)` takes, with
   the SES path next to it. The bump because FreeRouting's checks are
   optimistic vs KiCad DRC; the smd_smd pad-pad rule is left alone.
3. Run `FreeRouting.Route` — start with `-mt 1`: on 1.4.5.1 the
   multi-threaded optimizer put tracks through pads (shorts on every
   multi-threaded run tested); widen the thread count only after a version
   proves DRC-clean multi-threaded. A dense board takes ~40 min per
   attempt (2 h timeout); simple ones minutes.
4. `Ses.ReadRoutes`, merge into the .kicad_pcb as track/via nodes. Each
   SES wire is a polyline: split it into its segments, then skip segments
   < 10 µm (a pad's dot), any segment matching a locked track (the SES
   echoes the fixed wiring, a chained wire included) and any via at a
   locked via's position; nets by name.
5. Add GND stitching (vias tying the two GND pours: a fence along both
   sides of chosen nets' tracks — think return-current paths for buses —
   then a coarse grid). Placement is computed from the board text: clear
   of tracks, pads, courtyards (`Board.Courtyard`) and other holes, with
   the via's clearance. Pour coverage IS checkable in code:
   `kicad-cli pcb drc --refill-zones --save-board` on a scratch copy writes
   the `filled_polygon`s of every zone; `Board.ZoneFills(zone)` reads them
   (one polygon per island and layer; `ZoneOutline` is the drawn outline,
   not the copper). A candidate via goes in only where a fill of each GND
   layer contains it (`Board.Contains`, which follows KiCad's edge rule). Still look at the result in KiCad before export: that is the
   sanctioned LOOK step (SKILL.md hard rule 3). The hook must be
   idempotent: on the keep path the board already carries the last run's
   stitching (copied with the copper), so add a via only where there is
   none.
6. Save (`Board.Save`, which also runs `pcb upgrade`) and refill the zones
   (`pcb drc --refill-zones --save-board`, with a scratch report), both in a
   scratch folder that holds copies of the project's `.kicad_pro` and
   `.kicad_dru`: the fill reads their clearances, and a `--save-board` in
   `pcb/` would also rewrite the `.kicad_pro` in KiCad's expanded form,
   which the generator then writes back compact on the next run (a change
   on every make). Gate that scratch copy: `Kicad.Cli.Drc` →
   `pcb/build/<board>-drc.json` (the last attempt's report, so after a
   rejection it describes the rejected board), **0 errors, 0 unrouted**
   (`Router.Finish`'s `accept`). A clean board is copied over
   `pcb/<board>.kicad_pcb` only when its bytes differ; one that is not is
   left in `pcb/build/<board>.rejected.kicad_pcb`, and the routed board
   stays as it was, so a failed reroute never loses the last good routing. route.cs's `accept` takes a board with no
   unconnected item and no error-severity violation; its warnings are
   placement fixes in the generator (a starved thermal on a pad also tied
   to copper elsewhere is tolerable: export's gate,
   `Clean(allowStarvedThermal: true)`, accepts it too).

Retries: FreeRouting's result depends on the DSN's component/net order,
and one writer writes one order — so attempt `a` (from 0) re-runs with
`Dsn.Shuffle(dsn, seed + a)` in a fresh process, ≤ 8 attempts; seed 0 is
the writer's own order, so with the default `--seed 0` the first attempt
is unshuffled. If all fail, change the pass count (route.cs `--passes`) or
nudge the placement near the failing net. Snapshot boards to `<board>-backups/` before a full re-route.

Versions: 1.4.5.1 is the known-good default — intermediate releases routed
worse on the boards tested — but it is a default, not a pin. The 2.x line
(e.g. 2.5, a claimed major optimizer overhaul) takes the same CLI, so
evaluating it is one setting: point `FREEROUTING_JAR` (and
`FREEROUTING_JAVA`, 2.5 needs Java 25) at the candidate, route a known board, and
adopt it only if it beats the default on the same gates — 0 unrouted /
0 DRC errors, faster or more reliably — keeping the comparison in the
project's `routing-comparison.md` and the old jar installed as fallback.

