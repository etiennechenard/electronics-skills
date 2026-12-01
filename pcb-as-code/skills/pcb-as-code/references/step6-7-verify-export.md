# Steps 6-7 — verify and export

## Step 6 — verify — everything against design.cs

For every board (`Kicad.Cli.ExportNetlist`, `DesignModel.ExpectedPins`,
`Sx.Sexpr` on the .kicad_pcb):

- Schematic netlist: every (ref, pin)→net of on-board parts matches the
  design; extras allowed only on `unconnected-*` nets, `#`-refs (power
  flags) and off-board parts (`OnBoard = false`). ExpectedPins omits the
  last two — KiCad netlists power symbols as #PWR-style nodes and includes
  off-board symbols — so the verifier must too; `unconnected-*` is a
  netlist-side net name, never an expected pin. An unlabelled `Net-(...)`
  net passes when its pins are exactly one design net's pins. Plus ERC 0/0.
- PCB pads: same pin-by-pin map; every expected footprint present; every
  footprint path-linked to its symbol.
- Project-specific construction rules as code (for example: no through-hole
  leads on a panel board except one special receptacle, no copper on the
  front panel's exterior face, every part clear of the case's slot edges).

Exit non-zero on any problem; print `TOTAL PROBLEMS: n`.

## Step 7 — export — fab + review outputs, gated

The template `export.cs` does all of this for every board in design.cs
(`dotnet run pcb/tools/export.cs [-- <board>...]`). Its renders are SVG
(top, and bottom mirrored); add `Cli.Render` PNGs or other review outputs
there when the project wants them.

Export proceeds only when all of these hold:
- **DRC is clean,** or starved-thermal-only. export.cs runs `Kicad.Cli.Drc`
  on every board itself, into its own `pcb/build/<board>-export-drc.json`,
  rather than trusting a report file. DRC only reads the board: it checks
  the zone fills route.cs saved. A missing or old report is therefore
  never a reason to re-route. Keep the report's name separate from
  route.cs's `<board>-drc.json`: that file is a route stage's output, and a
  rewrite from export reads to make.cs as a hand edit, re-running every
  route stage on each run.
- **verify passes.**
- **`fabcheck.cs` reports `FAB PROBLEMS: 0`.** That needs `fab.json`
  checked within 90 days, so re-fetch the fab's page before ordering.
- **The routed board is current.** `pcb/<board>.kicad_pcb` exists, has the
  pads of the generator's placed board, and its last route was not
  rejected (no `pcb/build/<board>.rejected.kicad_pcb`); otherwise export
  says to route it.

export.cs runs verify.cs and fabcheck.cs as child processes and refuses on
a non-zero exit (an entry file cannot be `#:include`d). Run them with the
project root as the working directory, because their arguments are
root-relative: `dotnet run pcb/tools/fabcheck.cs -- pcb/fab.json
pcb/<board>.kicad_pcb ...`. (Under `make.cs`, verify and fab are stages of
their own; export re-running them is a cheap double check.)

**Revisions guard ordered boards.** Every export writes
`pcb/gerbers/<board>/manifest.json`, holding the board's `Revision`
(letter, date, ordered) and a sha256 of each fab file (the Gerbers, the
drill files, the BOM and the placement; the upload `.zip`, made from them,
and the drill-map PDFs are left out). Gerber and drill
files are hashed with their date lines dropped
(`%TF.CreationDate`, `; #@! TF.CreationDate`, `G04 Created by … date`,
`; DRILL file … date`), so the hash follows the content, not the clock.
Export writes each board into a scratch folder (`pcb/build/export/<board>/`)
first. It then compares that folder's manifest with two others: the one
committed at HEAD (`git show HEAD:pcb/gerbers/<board>/manifest.json`), and
the one already in place, which covers an export that is not committed yet.
- Same revision letter, `Ordered` true (now or in either manifest), and
  different fab hashes: **refuse** (`<board> rev F was ordered and its fab
  output changed (<files>): give the board a new Revision in design.cs`). Nothing is written: every board's fab folder
  is exported and judged before any is moved into place.
- Same letter, not ordered, and different hashes: **warn** (`<board> rev F
  changed since its last export (<files>): bump the Revision if boards of
  rev F were ordered`).
- Same letter and the same hashes, a manifest `Ordered` and design.cs's
  `Ordered` false: **refuse** (`Ordered` is a latch: set it back, or give
  the board a new Revision).
- A new letter, or no manifest: proceed.

When the new manifest equals the one in place and every file it lists,
the zip included, is there as recorded, the folder is left alone, so
an export of unchanged boards leaves no diff (the gerbers' dates included).
A fab file deleted or edited by hand, or a replaced zip, is written again
from the board, an ordered revision's too: its manifest is unchanged, so
what is restored is what was ordered.
When only the record changed (the same fab files, `Ordered` now set), only
`manifest.json` is rewritten. Otherwise the scratch folder replaces it
whole. Renders and schematic PDFs
are kept the same way: they are replaced only when their content changes,
with date lines ignored (`FabManifest.ContentHash`).

Set `Ordered: true` on the board's `Revision` in design.cs
(`new("B", "2026-10-27", Ordered: true)`) in the commit that records the order.
Trying the guard by hand (setting `Ordered` on a revision that was never
ordered, then exporting) leaves that ordered manifest in place: afterwards
set `Ordered` back in design.cs and restore the fab folder with
`git checkout pcb/gerbers/<board>`.

Then:

- gerbers (every copper layer the board has: `In1.Cu`… too on a 4-layer
  board): `pcb export gerbers --layers F.Cu,B.Cu,F.Mask,B.Mask,F.SilkS,B.SilkS,F.Paste,B.Paste,Edge.Cuts --subtract-soldermask --no-netlist`
- drill: `pcb export drill --format excellon --excellon-separate-th --generate-map --map-format pdf`
- placement: `pcb export pos --format csv --units mm --side both --smd-only --use-drill-file-origin`
- BOM: group by (value, footprint, MPN, DNP), refs in natural order, plus
  extra rows for parts with no symbol (`ExtraBom`); write the zip.
- renders: `Cli.ExportSvg` per side (B side mirrored; the template stops
  at SVG, rasterize when a doc needs a PNG), and/or `Cli.Render` for 3D
  PNGs. `top` looks at the F face and `bottom` at
  the B face; `front`/`back`/`left`/`right` look along the board's plane,
  edge-on. A panel standing in a case is still `top` (exterior) and
  `bottom` (interior). Schematics: `sch export pdf`.
- fab: the gerber zip uploads to JLCPCB as-is (and PCBWay accepts the same
  bundle) — see `fabrication.md`.

