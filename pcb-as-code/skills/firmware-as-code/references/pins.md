# pins — the header from the design

`gen_pins.cs` joins two things the design already holds:

- **the MCU's nets**: the `Nets` of the MCU's part in design.cs (pin number →
  net);
- **the MCU's GPIO names**: the pin names on its KiCad symbol (pin number →
  name), read from the library the part's `Lib` names. The library is found
  through `pcb/sym-lib-table` (`${KIPRJMOD}` = `pcb/`), else KiCad's stock
  `share/kicad/symbols/<lib>.kicad_sym` next to kicad-cli. A symbol that
  `extends` another takes its parent's pins, as most stock MCU symbols do.

A pin whose name matches `PinRules.Gpio` is a GPIO; each `/`-separated part
of a name is tried, so `PA9/USART1_TX` is `PA9`. Supply, reset and NC pins
are skipped. For a module (a Blue Pill in sockets), the project's own symbol
names each socket pin after the GPIO it carries: the symbol is the one place
that mapping is written.

## From a net to a C name

In order, first match wins:

1. `Rename[net]`;
2. strip the first `Strip` prefix that matches (`T_ATN` → `ATN`);
3. `Rename[stripped]`;
4. `~{RESET}` → `RESET_N`, a leading `+` → `P`, a leading `-` → `M`,
   upper case, anything else not `[A-Z0-9_]` → `_`, a leading digit gets `_`.

The header is `#define <Prefix><name> <Value(gpio)>` per pin, with the net
and pin number as a comment. `Value` is the GPIO name itself for
Arduino-STM32 (`PB12`); for ESP32 (`IO12`, `GPIO12`) make it the number:
`Value = g => Regex.Match(g, @"\d+").Value`.

- **Arrays.** `Arrays = ["DIO"]` takes the names `DIO1..DIO8` (or from 0),
  consecutive, and adds `PIN_DIO_COUNT` and `PIN_DIO_LIST` (comma-separated,
  in index order): `static const uint8_t DIO[PIN_DIO_COUNT] = { PIN_DIO_LIST };`.
  The single names stay.
- **Extras.** A GPIO the module wires itself, with no net in design.cs: a
  Blue Pill's PC13 LED, an ESP32 DevKit's boot button. `Extra = { ["HEART"] = "PC13" }`.
  It is named, and never listed as spare.
- **Spares.** Every GPIO with no net and no extra: `PINS_SPARE` and
  `PINS_SPARE_COUNT`. The firmware parks them (analog input, or output low)
  instead of leaving floating inputs.

## Problems (the gate)

`PIN PROBLEMS: n` counts, and no header is written while n > 0:

- a net on two GPIOs;
- two nets that make one C name;
- a name that is not a C identifier;
- an MCU pin in design.cs that the symbol does not have;
- an `Extra` on a GPIO that does not exist, or one that carries a net;
- a `Rename` key that names no net (a stale rule);
- an array with no member, or with a gap in its indexes.

## Why committed, why a header

Committed: `pio run` and an IDE work on a checkout without .NET, and a diff
of `pins.h` shows a pin change in review. Macros rather than `const`: they
work in C and C++, in array initializers and in `switch` cases, and the
native tests' fake `Arduino.h` can define the same GPIO names as an enum.
