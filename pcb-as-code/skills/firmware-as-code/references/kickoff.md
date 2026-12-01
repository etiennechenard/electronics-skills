# Kickoff — firmware for a pcb-as-code project

Starting from nothing? Run `/project-as-code`. It writes `docs/brief.md` and
calls this kickoff. Run this page directly only to add firmware to an
existing pcb-as-code project.

## From a brief

When `docs/brief.md` exists, take the answers from its **Firmware** section
(and the MCU part from **Boards**). Ask only what is `TBD` or missing.

## The interrogation

Record the answers in `docs/firmware.md` (its first section, "Decisions").

1. **The MCU and its board.** Bare chip or a module (Blue Pill, ESP32
   DevKit, Pico)? Which part in design.cs is it (`U1`)? Its symbol must name
   the GPIOs (PA0, IO12): a module symbol written by gen_lib names its
   socket pins after the GPIOs they carry.
2. **The PlatformIO board and framework.** The `board =` id (`pio boards
   <filter>`), the framework: Arduino, STM32Cube, ESP-IDF, Zephyr through
   PlatformIO. The platform's version, pinned.
3. **Interfaces.** USB (CDC, TMC, HID), UART, SPI, I²C, a bus: which
   library, which version.
4. **The testable core.** What logic runs on the host: a command parser, a
   protocol state machine, a bus driver against a simulated peripheral.
   Unity under `pio test -e native` by default; a project test script when
   the core needs a custom host build.
5. **Budget.** Flash and RAM limits for the build gate (default 90 % and
   80 %), tighter when a bootloader or OTA needs room.
6. **Programming.** SWD/JTAG probe, serial bootloader or USB DFU, and which
   pins that reserves: the PinRules must not hand them to the design
   (check the boot straps and debug pins against the datasheet).

## Scaffold

- **Copy the templates** from `${CLAUDE_PLUGIN_ROOT}/skills/pcb-as-code/templates/`
  into `pcb/tools/`: `firmware.cs`, `pio.cs`, `gen_pins.cs`, `fwtest.cs`,
  `fwbuild.cs`. Add `firmware.cs` and `pio.cs` to the test csproj's
  `Compile Include` list.
- **Set gen_pins.cs**: `Board`, `Mcu`, and the `PinRules`
  (`references/pins.md`). Run it: `PIN PROBLEMS: 0` and a header.
- **`firmware/`**:
  - `platformio.ini`: one env per target, `platform` and every `lib_deps`
    pinned, `build_flags = -Wall`; an `[env:native]` with
    `platform = native` and `test_framework = unity` for the host tests.
  - `include/pins.h` (generated), `src/` (main and the hardware layer),
    `lib/core/` (the testable core, plain C/C++, its own `library.json`),
    `test/test_<name>/` (Unity tests for `pio test`).
- **Uncomment the firmware stages** in `pcb/tools/stages.cs` (pins, fw-test,
  fw-build). A project test script goes in fw-test's `Args`, and the folder
  it builds into goes in its `Outputs`.
- **`.gitignore`**: `firmware/.pio/`, and any native build folder.
- **Docs**: `docs/firmware.md` (decisions, architecture, the command set),
  `docs/pinmap.md` keeps the why of each pin (the generated header holds the
  map), bring-up checks into `docs/assembly.md` (`references/bring-up.md`).
- **AGENTS.md**: add the rule "pins come from `pcb/tools/gen_pins.cs`; never
  type a pin in C; `firmware/include/pins.h` is generated".

## Prove it

From the project root: `dotnet run pcb/tools/make.cs` runs pins, fw-test and
fw-build, then `--status` reports `STALE STAGES: 0`. Then
`dotnet test pcb/tools/tests`.

An existing firmware with pins typed in C: generate the header, replace the
literals with `PIN_*`, and check that `pio run` makes a **byte-identical
binary** before and after (`sha256sum .pio/build/<env>/firmware.bin`): the
same pins compile to the same code.
