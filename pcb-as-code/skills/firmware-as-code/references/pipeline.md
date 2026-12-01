# The firmware stages

Three stages in `pcb/tools/stages.cs`, after the boards' (they read the
libraries gen_lib writes), before export:

```csharp
static readonly string[] Firmware = ["firmware/platformio.ini", "firmware/src/**", "firmware/lib/**", "firmware/include/**"];

new("pins", "pcb/tools/gen_pins.cs")
{
    Inputs = ["pcb/lib/**", "pcb/sym-lib-table"],
    Outputs = ["firmware/include/pins.h"],
    Gate = @"PIN PROBLEMS: 0\b",
},
new("fw-test", "pcb/tools/fwtest.cs")
{
    Inputs = [.. Firmware, "firmware/test/**"],
    Gate = @"FIRMWARE TEST PROBLEMS: 0\b",
},
new("fw-build", "pcb/tools/fwbuild.cs")
{
    Args = ["--env", "<env>"],
    Inputs = [.. Firmware],
    Gate = @"FIRMWARE BUILD PROBLEMS: 0\b",
    Cost = Cost.Slow,
},
```

- **What makes them stale.** gen_pins includes design.cs, so any design
  change re-runs it (in seconds), and it writes the header only when it
  changes. fwtest.cs and fwbuild.cs include only `pio.cs`: they re-run when a
  firmware source changes, `pins.h` included, and not on a design change
  that leaves the pins alone.
- **pio.** `Pio.Find` tries `PLATFORMIO_EXE`, then PATH, then the installer's
  virtualenv (`~/.platformio/penv/Scripts/pio.exe` on Windows). The
  installer does not put pio on PATH, so the fallback is the common case.
- **fwtest.** Default `pio test -e native`. A project with its own host
  build passes the command: `Args = ["test/native/build_native.bat"]` (a
  `.bat`/`.cmd` runs through `cmd /c`, relative to `firmware/`). List the
  folder that script builds into as the stage's `Outputs`: outputs are never
  inputs, so the build does not make its own stage stale. pio's `.pio/` is
  skipped by the globs already.
- **The summary is the gate.** fwtest reads PlatformIO's `N test cases: …`,
  Unity's `N Tests M Failures`, and `N checks, M failures` lines, and counts
  failures, a non-zero exit with no failure counted, and a run with no
  summary at all (a test command that ran nothing is not a pass). A project
  script prints one of those lines per test program.
- **The budget.** fwbuild fails a build over `--flash` (default 90 %) or
  `--ram` (80 %) of the chip's, read from pio's `RAM:` and `Flash:` lines.
  Lower them when a bootloader or an OTA slot needs room.
- **Several targets.** One fw-build stage per env (`--env`), named
  `fw-build-<env>`.
