# Steps 2-3 — libraries and schematics

## Step 2 — gen_lib — project libraries

Write `pcb/lib/<proj>.kicad_sym` (custom symbols) and `pcb/lib/<proj>.pretty`
(footprints) plus the sym/fp lib tables, each resaved by kicad-cli so
KiCad owns the format, and each written only when its content changed, or
every library file is a diff on every run: the symbol library through
`Kicad.Cli.SaveIfChanged("sym", …)`, the footprints through a scratch
`.pretty` (the recipe is at the end of Step 3: `fp upgrade` rewrites the
whole folder with new UUIDs, so never upgrade `pcb/lib/` in place). Symbols' pin order and spacing decide where schematic wires can run.

## Step 3 — gen_schematics — one .kicad_sch per board

The design supplies parts and nets; the generator holds the DRAWING: one
layout function per board placing symbols and drawing wires on a 2.54 mm
grid (0.001 mm file resolution). Drawing invariants that make the sheet
self-checking:

- Every wire tagged with the design net it carries; wires split at every
  connection point (pin, label, power symbol, wire end) so connectivity
  never depends on a wire END landing mid-wire.
- No item of one net may touch another net; every net one connected piece
  (far-apart pieces joined by local labels or same-name power symbols);
  every pin wired or explicitly no-connect; no undrawn parts.
- Label the widest clear stretch of a net's horizontal wire with the design
  net name, so "Update PCB from schematic" matches the generated boards;
  KiCad's automatic `Net-(...)` names are tolerated by the verifier when
  the pins match exactly one design net.
- Embed symbols from KiCad's libraries or lib/<proj>.kicad_sym; give every
  symbol a deterministic UUID (uuid5 of a project namespace +
  `board|sym|ref`) — the PCB generator links footprints to symbols by it.

Save each sheet with `Kicad.Cli.SaveIfChanged("sch", path, text)`, and the
symbol library of step 2 with `SaveIfChanged("sym", path, text)`: KiCad's
own format, and an unchanged file keeps its bytes, so `make.cs` sees
nothing to do below it. Footprints cannot go through it (`fp upgrade`
takes the whole `.pretty` folder and gives new UUIDs): write them into a
scratch `.pretty`, upgrade it, read each upgraded file back and replace
every `(uuid "…")` with a deterministic one (uuid5 of the footprint name
and the item's index, as the symbols' UUIDs are made), then write each
`.kicad_mod`'s rewritten text with `Pipeline.Files.WriteIfChanged` (it
writes only when the text differs from the file) (gen_lib.cs then
`#:include`s pipeline.cs, as gen_pins.cs does).
The title block's date and revision come from the board's `Revision` in
design.cs — never `DateTime.Today`, which turns every regeneration into a
diff.

Gate: `kicad-cli sch erc --severity-all` → 0 errors AND 0 warnings
(`Kicad.Cli.Erc`), then netlist parity (step 6, `step6-7-verify-export.md`).

