# Bring-up and the docs

## First power and flash

Write these into `docs/assembly.md` as numbered checks, each with its
expected reading:

1. **Before the MCU goes in** (a module in sockets) or before first power:
   every rail at its connector with a current-limited supply, against
   design.md's power tree; no rail on a GPIO.
2. **Programming.** The probe or bootloader decided at kickoff
   (`pio run -e <env> -t upload`, `upload_protocol` in platformio.ini). A
   bootloader's UART must not land on pins the design uses for something
   else; if it does, flash over SWD/JTAG and say so in platformio.ini.
3. **Pins in their safe state at reset.** Before the firmware runs, every
   GPIO is an input: outputs that drive loads need the board's pull-up or
   pull-down to hold them off (a simulation in micro-cap can prove it). The
   firmware sets each output's level before making it an output.
4. **Each interface**, one at a time, with the host tool that talks to it
   (a VISA session for USB-TMC, a terminal for a UART).
5. **The spare pins** parked (`PINS_SPARE`), the debug pins released or
   kept, as decided.

## The docs that firmware touches

- `docs/bom.md` covers the whole unit, off-board parts included.
- `docs/assembly.md` holds the build order, the enclosure checks (the panel
  outline against the real case) and the bring-up checks above.
- `docs/firmware.md`: the decisions from kickoff, the architecture (core vs
  hardware layer), the command set, the native tests and what they cover.
- `docs/pinmap.md`: the why of each pin (5 V tolerance, series resistors,
  pull-ups, boot straps). The map itself is `firmware/include/pins.h`.
- README's regeneration list stays exact: it names make.cs and the
  firmware's commands (`pio run -e <env>`, `pio run -e <env> -t upload`, the native tests).
