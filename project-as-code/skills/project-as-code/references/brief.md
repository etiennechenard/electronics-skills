# The project brief (`docs/brief.md`)

One file holds the answers every kickoff needs, written once by
`/project-as-code` before any skill's kickoff runs. Each skill's kickoff
reads it, takes its answers from the sections it names, and asks only what
is `TBD` or missing. The answers then go where they always have (design.md,
mech.md, firmware.md): the brief is the starting point, not a second source
of truth, and it is not updated after kickoff.

The headings are fixed, in this order, so a kickoff can find its section.
A section that does not apply says `n/a` (no printed case, no firmware). An
unanswered item says `TBD`. Keep each item one line where it can be.

```markdown
# Brief: <project name>

## Project
- Name: <repo and folder name>
- Function: <what the unit does, in two lines>
- Specs: <channels, accuracy, speed, ranges>
- Skills: pcb-as-code, firmware-as-code, 3dpart-as-code, micro-cap   (the ones this project uses)

## Boards
- <board>: <what it carries; size or the case it fits; layers>   (one line per PCB)
- MCU: <part, module or bare chip; which board>

## Interfaces
- Control: <USB-TMC, serial, GPIB, Ethernet, buttons>
- Command set: <SCPI subset, custom, none>
- Other: <buses, connectors to the outside>

## Power
- Input: <source, voltage, connector>
- Rails: <rail: budget>
- On power loss: <the safe state>

## Off-board parts
- <part>: <what it is, how it connects (harness, ribbon, panel)>

## Fab
- Fabricator: <JLCPCB by default>
- Process: <layers, copper, finish, mask colour, assembly, impedance control>

## Enclosure
- Kind: <printed (3dpart-as-code), bought (model), none>
- Panels as PCBs: <which>
- Printer: <envelope x × y × z mm, nozzle>   (printed only)
- Environment: <indoor bench, heat, outdoor>   (printed only)
- Hardware: <screws, inserts, standoffs>
- Assembly: <the order parts go in>

## Firmware
- Board env / framework: <PlatformIO board id, Arduino / STM32Cube / ESP-IDF>
- Testable core: <parser, protocol, bus simulation>
- Programming: <SWD probe, serial bootloader, DFU>
- Budget: <flash %, RAM %>

## Simulation
- <section>: <why it must be simulated before the design freezes>

## Tools
- <tool: version or path, when not the default>
```

Which kickoff reads which section:

| Kickoff | Sections |
|---|---|
| pcb-as-code | Project, Boards, Interfaces, Power, Off-board parts, Fab, Enclosure (panels), Firmware (the MCU), Simulation |
| firmware-as-code | Boards (MCU), Interfaces, Firmware |
| 3dpart-as-code | Project (function), Enclosure, Power (heat), Off-board parts (what mounts in it) |
| micro-cap stages | Simulation |
