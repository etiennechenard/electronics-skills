# Fits: choosing a gap that works off the printer

A gap in `part.cs` is **per side**, as drawn. The printer then takes some
of it: plastic squeezes out past the drawn line, on every printed face.
The fits here are chosen so that a part works on an ordinary, untuned FDM
printer without a test print first.

These figures are good defaults, not measurements of your printer and not
quoted from a standard; `snug` in particular is our own estimate. A fit
that passes has an *expected* gap that works. When a fit really matters,
print a coupon (`step5-render-coupons.md`) and put the result in part.cs.

## What the printer takes

`Model.Printer` holds how far each printed face ends up outside its drawn
line, on three printers. `PrinterError.Fdm`, the default:

| Printer | Error per printed face |
|---|---|
| tight | +0.10 mm |
| usual | +0.05 mm |
| loose | -0.05 mm |

Real gap = drawn gap - error x **printed sides**. Two printed parts lose it
twice; a printed part around a board, a rod or a screw loses it once. If a
coupon shows your printer is better, set `Printer = new(tight, usual,
loose)` rather than changing each fit.

## The default fits

| Fit | Drawn | Use | Real gap, both printed (tight / usual / loose) | Real gap, one printed |
|---|---|---|---|---|
| `snug` | 0.15 | goes in by hand, may need a push | -0.05 / 0.05 / 0.25 | 0.05 / 0.10 / 0.20 |
| `slip` | 0.20 | slides or turns, little play | 0.00 / 0.10 / 0.30 | 0.10 / 0.15 / 0.25 |
| `loose` | 0.35 | drops in, visible play | 0.15 / 0.25 / 0.45 | 0.25 / 0.30 / 0.40 |
| `together` | 0.40 | both printed assembled, in one job | must not fuse: at least 0.40 drawn | - |

There is no press fit. A rigid press works only within about 0.05 mm, and
the printers above differ by 0.15 (one side printed) to 0.30 mm (both). To
hold something, let a part bend (below), or use a screw, an insert or glue.

## What the FIT gate does with it

Name the fit in the clearance, `new FitCheck("pin", "bracket", minGap,
Fit: "slip")`, and `fit.cs` prints a line per mate:

```
fit slip, pin in bracket: drawn 0.20, both printed: tight 0.00, usual 0.10, loose 0.30: OK
```

The fit's `Use` says what counts as working:

| `FitUse` | Problem | Warning |
|---|---|---|
| `Slide` | under 0.05 mm on a usual printer | binds on a tight one |
| `Snug` | does not go in on a usual printer | force needed on a tight one; over 0.15 mm on a usual one |
| `Together` | drawn under 0.40 mm | |
| `Other` (the default) | never: only reported | |

Printed sides are counted from the two bodies' `Kind`: `Part` and `Coupon`
are printed, `Reference` is not.

The gate judges the fit's **drawn gap**, and the clearance check that the
solids really have it: keep `MinGap` close under the fit's gap. Asking for
more than the fit draws is refused by `Validate`.

Leave more than the fit says under a bridge or on a face printed on
support: it sags or comes out rough, by a few tenths.

## Shape matters as much as the gap

- **Bed edge.** The first layer spreads. Chamfer the edge of any fitted
  face that touches the bed, about 0.4 mm.
- **Lead-in.** Chamfer the entry of everything that slides or clicks in.
- **Printed threads.** Stop the thread about one pitch short of a floor or
  a shoulder, so it does not jam on the last turn.
- **Long parts shrink.** Leave end room in a long groove or rail, as its
  own parameter, besides the side gap.

## Holding things without a press fit

- **Let something bend**: a slit wall, a finger, a thin leaf. A few tenths
  of printer difference then change the force a little, instead of
  deciding between "falls out" and "does not go in".
- **A clip** is a straight arm with a hook: declare it in `Snaps` and `fit.cs`
  judges whether it breaks, holds, goes in and has room to bend
  (`snaps.md`, with the limits per plastic).
- **Any other catch** (a leaf, a ring, a finger that curves) no gate judges.
  It holds only by what is left when all the play is taken up on the loose
  printer; it must be at rest once closed, since plastic kept bent goes
  slack; and it may stretch no further than an arm.
- **A finger pushes** 10 to 40 N comfortably.

## Not covered

Shrinkage over a long part, and resin and SLS printers. Whether the part is
strong enough is the STRENGTH gate's question (`strength.md`); a clip bent on
purpose is the SNAP gate's (`snaps.md`), not that one's.
