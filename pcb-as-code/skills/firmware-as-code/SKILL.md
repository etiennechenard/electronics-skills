---
name: firmware-as-code
description: Firmware for a pcb-as-code board, tied to its design — PlatformIO (Arduino, STM32Cube or ESP-IDF; not Zephyr), the MCU pin header generated from design.cs and the MCU's KiCad symbol, the logic core as plain C/C++ under native host tests, and make.cs stages that gate the pins, the tests and the build with a flash/RAM budget. Use to add firmware to a pcb-as-code project or to work on it (pins, tests, build, bring-up). For a new project, start with /project-as-code.
---

# firmware-as-code

**The pins come from the design.** The MCU's nets live in `design.cs`, and its GPIO names on its KiCad symbol; `gen_pins.cs` writes them as `firmware/include/pins.h`, and the firmware reads every pin from there. A net renamed or a pin swapped in the design updates the header or fails its gate, and makes the firmware's tests and build stale: the board and its firmware cannot drift apart unnoticed.

It lives in the pcb-as-code plugin and uses its pipeline: the templates are in `${CLAUDE_PLUGIN_ROOT}/skills/pcb-as-code/templates/`, copied into `pcb/tools/` with the others. Paths below are relative to this file.

## Hard rules

1. **No pin number is typed in C.** Every GPIO the firmware touches is a `PIN_*` from `pins.h` (spares from `PINS_SPARE`, buses from `PIN_<BASE>_LIST`). A pin the design does not wire but the module does (a Blue Pill's PC13 LED) is an `Extra` in gen_pins.cs, never a literal.
2. **`pins.h` is generated and committed.** Never edit it; change design.cs or the `PinRules` in gen_pins.cs. Committed so `pio run` works without .NET.
3. **The logic core is plain C/C++ under native host tests.** Parsers, protocol state machines, bus handling against a simulated peripheral: no hardware needed to test. Only the thin hardware layer is untested on the host.
4. **Every stage gates**: `PIN PROBLEMS: 0` → `FIRMWARE TEST PROBLEMS: 0` → `FIRMWARE BUILD PROBLEMS: 0` (the build inside its flash and RAM budget). They are make.cs stages; `--status` must report `STALE STAGES: 0` before a task ends.
5. **PlatformIO only, versions pinned**: the platform and every `lib_deps` entry pinned to a version or tag, so a rebuild in a year makes the same binary.

## The pipeline

| Stage | Tool | Produces | Gate | Read |
|---|---|---|---|---|
| kickoff | (this skill) | `firmware/` scaffold, PinRules, stages | gen_pins + native tests pass (native tests alone while the MCU is not placed yet) | `references/kickoff.md` |
| pins | `gen_pins.cs` | `firmware/include/pins.h` | `PIN PROBLEMS: 0` | `references/pins.md` |
| fw-test | `fwtest.cs` | the native tests' run | `FIRMWARE TEST PROBLEMS: 0` | `references/pipeline.md` |
| fw-build | `fwbuild.cs` | `pio run`, sizes | `FIRMWARE BUILD PROBLEMS: 0` | `references/pipeline.md` |
| bring-up | (by hand) | first flash, the checks in docs/assembly.md | the checks pass | `references/bring-up.md` |

## Templates (in pcb-as-code's `templates/`)

| File | Provides |
|---|---|
| `firmware.cs` | `Firmware`: `McuPins` (a symbol's pin number → name, `extends` followed, the library found through `sym-lib-table` or KiCad's stock folder), `PinRules`, `PinMap` (rows, arrays, spares, `Problems`), `Header` (the text, written only on change), `Natural` order |
| `pio.cs` | `Firmware`: `Pio.Find` (PLATFORMIO_EXE when it exists, PATH, `~/.platformio/penv`), `Pio.Run`, `Pio.ParseSize`, `Pio.Judge` (the build's verdict: exit, size lines, budget), `Pio.Missing`; `TestOutput.Parse` (PlatformIO, Unity, `n checks, m failures`). No dependencies, so a design change does not make the tests stale |
| `gen_pins.cs` | the entry, with the project's MCU and `PinRules` (project-owned after kickoff) |
| `fwtest.cs` | `dotnet run pcb/tools/fwtest.cs [-- [--dir firmware] [--env native] [<command>...]]`: `pio test -e native`, or the project's own test command |
| `fwbuild.cs` | `dotnet run pcb/tools/fwbuild.cs [-- [--env e] [--flash 90] [--ram 80]]`: `pio run` and the budget |

The stages are a commented block in `stages.cs`. Tests: `FirmwareTests.cs`, and the gen_pins/fwtest run in `FileBasedAppTests.cs`.

## Not this skill

| The user wants… | Use instead |
|---|---|
| A new project from nothing | `/project-as-code`: it runs this skill's kickoff with the others |
| An MCU pin moved, a net added | pcb-as-code: change design.cs; the header follows on the next make |
| The firmware reviewed with the boards | `hw-review` (its reviewers check pin modes against the MCU datasheet) |
| A circuit simulated | `micro-cap` |

## Prerequisites

A pcb-as-code project (`pcb/tools/design.cs`, the templates copied). PlatformIO Core, from its installer script (it puts `pio` in `~/.platformio/penv`, where `Pio.Find` looks, PATH or not); `pip install platformio` works when Python's Scripts folder is on PATH, or set `PLATFORMIO_EXE`. A host C/C++ compiler: gcc or clang on PATH, which `pio test -e native` needs and the doctor checks (a project's own test script that builds with MSVC needs neither; the doctor still reports them missing).
