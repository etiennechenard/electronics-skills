# pins — the header from the design

`gen_pins.cs` joins two things the design already holds:

- **the MCU's nets**: the `Nets` of the MCU's part in design.cs (pin number →
  net);
- **the MCU's GPIO names**: the pin names on its KiCad symbol (pin number →
  name), read from the library the part's `Lib` names. The library is found
  through `pcb/sym-lib-table` (`${KIPRJMOD}` = `pcb/`), else KiCad's stock
  `share/kicad/symbols/<lib>.kicad_sym` next to kicad-cli. A symbol that
  `extends` another takes its parent's pins, as most stock MCU symbols do.

A pin whose name matches `PinRules.Gpio` is a GPIO; each part of a name
is tried (split on `/`, spaces, parentheses, commas and a `-` before a letter;
`GPIO0-27_VDD` is a range, not a GPIO), so `PA9/USART1_TX`
and `PA0 (WKUP)` are `PA9` and `PA0`. Supply, reset and NC pins
are skipped, and so, silently, is any other pin whose name matches no
part of `Gpio`, except a `P..._C` pad with a net, which is a problem: an
STM32H7's `PC2_C` (an analog-switch pad) needs
`Gpio = @"^P[A-Z]\d{1,2}(_C)?$"` before a net on it reaches the header; with a net on `PC2_C`, `PC2`
(joined to it through the analog switch) is listed reserved, never spare,
and with a net on `PC2`, `PC2_C` is. For a module (a Blue Pill in sockets), the project's own symbol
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
and pin number as a comment. A symbol pin is a GPIO when its name matches
`Gpio` (default `^P[A-Z]\d{1,2}$`, STM32's `PB12`), or when one part of
it does (`PA0/WKUP`, `PA0 (WKUP)`); when none of the MCU's
pins matches, that is a problem, not an empty header. `Value` is the GPIO
name itself for Arduino-STM32 (`PB12`). For ESP32 (`IO12`, `GPIO12`) set
both: `Gpio = @"^(GPIO|IO)\d+$"` and
`Value = g => Regex.Match(g, @"\d+").Value`. For STM32Cube's HAL, which
takes a port and a pin mask, let `Value` give both:
`g => $"GPIO{g[1]}, GPIO_PIN_{Regex.Match(g, @"\d+").Value}"` writes
(the digits alone, so an H7 `PC2_C` gives `GPIOC, GPIO_PIN_2`)
`#define PIN_LED GPIOC, GPIO_PIN_13`, used as
`HAL_GPIO_WritePin(PIN_LED, GPIO_PIN_SET)`. Zephyr is not supported: it takes its
pins from the devicetree, which this header does not write.

- **Arrays.** `Arrays = ["DIO"]` takes the names `DIO1..DIO8` (or from 0),
  consecutive, and adds `PIN_DIO_COUNT` and `PIN_DIO_LIST` (comma-separated,
  in index order): `static const uint8_t DIO[PIN_DIO_COUNT] = { PIN_DIO_LIST };`.
  The single names stay. An array, like `PINS_SPARE`, needs a one-token `Value` (`PB12`, a
  number): the STM32Cube recipe's port and mask do not fit one.
- **Extras.** A GPIO the module wires itself, with no net in design.cs: a
  Blue Pill's PC13 LED, an ESP32 DevKit's boot button. `Extra = { ["HEART"] = "PC13" }`.
  It is named, and never listed as spare.
- **Reserved.** `Reserve = ["PA13", "PA14"]`: GPIOs the firmware must
  not touch (the debug port, a boot strap) when the symbol shows them with
  no net. They are listed in the header's comment and never spare.
- **Spares.** Every GPIO with no net, no extra and no reserve, and not
  the `_C` partner of a pin with a net: `PINS_SPARE`
  and `PINS_SPARE_COUNT`. The firmware parks them (analog input, or output
  low) instead of leaving floating inputs.

## Problems (the gate)

`PIN PROBLEMS: n` counts, and no header is written while n > 0:

- a net on two GPIOs;
- two nets (or a net and an `Extra`) that make one C name;
- a name that is not a C identifier;
- an MCU pin in design.cs that the symbol does not have;
- no symbol pin matching `Gpio` (the wrong pattern for this MCU);
- an `Extra` or a `Reserve` on a GPIO that does not exist, or one that
  carries a net;
- an `Extra` on a GPIO in use through its `_C` pad, or a `Reserve` on a
  GPIO named as an `Extra`;
- a net on a `P..._C` pad that `Gpio` rejects (add `(_C)?` to it);
- a `Rename` key that names no net (a stale rule);
- an array with no member, one that starts at neither 0 nor 1, or one
  with a gap in its indexes;
- two `Extra` names on one GPIO;
- one GPIO on two pads (an STM32G0's PA10) with a different net on each.

## Why committed, why a header

Committed: `pio run` and an IDE work on a checkout without .NET, and a diff
of `pins.h` shows a pin change in review. Macros rather than `const`: they
work in C and C++, in array initializers and in `switch` cases, and a
native test's stand-in for the framework header can define the same GPIO
names as an enum.
