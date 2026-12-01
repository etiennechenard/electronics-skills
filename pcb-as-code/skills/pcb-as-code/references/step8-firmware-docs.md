# Step 8 — firmware + docs

Firmware is the **firmware-as-code** skill (`${CLAUDE_PLUGIN_ROOT}/skills/firmware-as-code/`):
PlatformIO, the MCU's pins generated from design.cs into
`firmware/include/pins.h`, the logic core as plain C/C++ under native host
tests (a command parser, a USB session layer, a bus simulation — no
hardware needed to test), and the pins, the tests and the build as make.cs
stages. Its `references/bring-up.md` has the bring-up checks.

`docs/bom.md` covers the whole unit including
off-board parts; `assembly.md` covers build order, enclosure checks (get the
case first, check the panel outline against its real panels) and bring-up
checks; keep README's regeneration command list exact.

