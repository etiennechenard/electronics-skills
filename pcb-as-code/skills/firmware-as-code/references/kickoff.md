# Kickoff — firmware for a pcb-as-code project

Starting from nothing? Run `/project-as-code`. It writes `docs/brief.md` and
calls this kickoff. Run this page directly only to add firmware to an
existing pcb-as-code project.

## From a brief

When `docs/brief.md` exists, take the answers from its **Firmware** section,
the MCU part from **Boards** and the buses and command set from
**Interfaces**. Ask only what is `TBD` or missing (item 3 below usually
adds only the library and its version).

## The interrogation

Record the answers in `docs/firmware.md` (its first section, "Decisions").

1. **The MCU and its board.** Bare chip or a module (Blue Pill, ESP32
   DevKit, Pico)? Which part in design.cs is it (`U1`)? Its symbol must name
   the GPIOs (PA0, IO12); for a module, the project's own symbol (its
   library generator writes it, step 2-3) names each socket pin after the
   GPIO it carries (`pins.md`).
2. **The PlatformIO board and framework.** The `board =` id (`pio boards
   <filter>`), the framework: Arduino, STM32Cube or ESP-IDF through
   PlatformIO (not Zephyr: its pins live in the devicetree, which
   `pins.h` does not write). The platform's version, pinned.
3. **Interfaces.** USB (CDC, TMC, HID), UART, SPI, I²C, a bus: which
   library, which version.
4. **The testable core.** What logic runs on the host: a command parser, a
   protocol state machine, a bus driver against a simulated peripheral.
   Unity under `pio test -e native` by default; a project test script when
   the core needs a custom host build.
5. **Budget.** Flash and RAM limits for the build gate (default 90 % and
   80 %), tighter when a bootloader or OTA needs room.
6. **Programming.** SWD/JTAG probe, serial bootloader or USB DFU, and which
   pins that reserves (check the boot straps and debug pins against the
   datasheet). Those the board leaves with no net go in the PinRules'
   `Reserve` so they are never spare; those wired to a header already
   carry a net and are named from it (`Reserve` refuses a pin with a net).

## Scaffold

- **Copy the templates** from `${CLAUDE_PLUGIN_ROOT}/skills/pcb-as-code/templates/`
  into `pcb/tools/`: `firmware.cs`, `pio.cs`, `gen_pins.cs`, `fwtest.cs`,
  `fwbuild.cs` (one already there is the project's: keep it). The pcb-as-code suite's csproj already compiles
  `firmware.cs` and `pio.cs` (its twelve entries); a suite copied before
  pcb-as-code 0.5.0 adds those two.
- **Set gen_pins.cs**: `Board`, `Mcu` (the MCU's reference in design.cs),
  and the `PinRules` (`references/pins.md`). Run it,
  `dotnet run pcb/tools/gen_pins.cs`: `PIN PROBLEMS: 0` and a header. (No MCU in design.cs yet: see below, and skip this item.)
- **`firmware/`**:
  - `platformio.ini` (one already there, from an interrupted run, is kept): one env per target, `platform` and every `lib_deps`
    pinned, `build_flags = -Wall`; an `[env:native]` with
    `platform = native` and `test_framework = unity` for the host tests.
  - `include/pins.h` (generated), `src/` (main and the hardware layer),
    `lib/core/` (the testable core, plain C/C++, its own `library.json`),
    `test/test_<name>/` (Unity tests for `pio test`).
- **Uncomment the firmware stages** in `pcb/tools/stages.cs` (pins, fw-test,
  fw-build; fw-test alone while the MCU is not placed, below). A project test script goes in fw-test's `Args`, and the folder
  it builds into goes in its `Outputs`; fw-build's `--env` names the board
  env (`references/pipeline.md`).
- **`.gitignore`**: `firmware/.pio/`, and any native build folder.
- **Docs** (one already there, from an interrupted run, is kept): `docs/firmware.md` (decisions, architecture, the command set),
  `docs/pinmap.md` keeps the why of each pin (the generated header holds the
  map), bring-up checks into `docs/assembly.md` (`references/bring-up.md`).
- **AGENTS.md**: the pcb section's Firmware bullet (pcb-as-code's
  `references/project-structure.md`)
  carries the rule "pins come from `pcb/tools/gen_pins.cs`; never type a pin
  in C; `firmware/include/pins.h` is generated". Add that bullet once, when
  the section has none (a pcb section written before the firmware).

### MCU not placed yet

When design.cs has no MCU part yet (the boards are placeholders, as when
`/project-as-code` runs the kickoffs in a row), there is no header to
generate and nothing that uses a pin can build. Scaffold everything above
except the header: `src/` holds only a `main` that touches no pin, the
testable core goes in `lib/core/` as usual, and in stages.cs only fw-test
is uncommented (leave `pins` and fw-build commented). Prove the native
tests alone. Once the MCU is placed: set gen_pins.cs's `Board`, `Mcu` and
`PinRules`, uncomment `pins` and fw-build, write the hardware layer against
the generated `PIN_*`, and run make.cs.

## Prove it

From the project root: `dotnet run pcb/tools/make.cs` runs pins, fw-test and
fw-build (fw-test alone while the MCU is not placed), then
`dotnet run pcb/tools/make.cs -- --status` reports `STALE STAGES: 0`. Then
`dotnet test pcb/tools/tests`.

An existing firmware with pins typed in C: generate the header, replace the
literals with `PIN_*`, and check that `pio run -e <env>` makes a **byte-identical
binary** before and after (`sha256sum .pio/build/<env>/firmware.bin`): the
same pins compile to the same code.

When `/project-as-code` ran this kickoff (it says so when it invokes the
skill), return to it now: it runs the next kickoff.
