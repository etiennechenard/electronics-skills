# electronics-skills

Agent skills for electronics — design, simulate, source parts, and drive lab instruments — shipped as one plugin marketplace serving both Claude Code and ZCode. Its declared name — the one both harnesses install under, from [`.claude-plugin/marketplace.json`](.claude-plugin/marketplace.json) — is **`electronics-skills`**, whatever this repository's folder happens to be called. ZCode reads this same manifest (its loader probes `.claude-plugin/marketplace.json` first by design), so one listing serves both.

## Start here: `/project-as-code`

For a new hardware project, install **project-as-code** first (after adding
the marketplace, below), open the empty folder that will hold the project,
and type `/project-as-code`. It asks one set of questions into
`docs/brief.md`, checks every tool the project needs (printing the fix for
each one missing), installs the other plugins it needs on your yes,
scaffolds the repository, and runs the pcb-as-code, firmware-as-code and
3dpart-as-code kickoffs from the brief, ending with a green pipeline. Use
the other skills' own kickoffs only to add a workflow to an existing
repository.

```
claude plugin install project-as-code@electronics-skills
```

In ZCode: `zcode plugins install project-as-code@electronics-skills` (after
the `zcode plugins marketplace add` below).

## The plugins

| Plugin | What it does |
|---|---|
| [`project-as-code`](project-as-code/README.md) | **Start here.** One command from an empty folder to a green pipeline: the interrogation into `docs/brief.md`, a tool doctor, the plugins needed, the repository scaffold, then the pcb-as-code, firmware-as-code and 3dpart-as-code kickoffs from the brief. |
| [`micro-cap`](micro-cap/README.md) | Drive Micro-Cap 12 headlessly on Windows: write SPICE netlists, run AC/transient/DC/distortion analyses and digital/mixed-signal logic in batch mode, and parse the numeric output files. |
| [`parts-search`](parts-search/README.md) | Research parts against the official DigiKey, Mouser, and Newark (element14) APIs — normalized stock, unit price at quantity, price breaks, lifecycle status, substitute candidates, datasheets — plus one-time vendor API-key setup in the Windows Credential Manager. |
| [`3dpart-as-code`](3dpart-as-code/README.md) | Build 3D-printable parts design-as-code: every dimension, fit and check in a C# single source of truth, geometry in build123d scripts, print-oriented STL and STEP regenerated and gated (probed dimensions, watertight meshes inside the printer, clearance and insertion-sweep fits, snap-fit clips, strength under declared loads, print directions compared, pcb-as-code boards as mating parts, rebuilt incrementally by `make.cs`) — design mode or reproduce mode from a caliper measurement sheet, with a `3dpart-review` sweep of read-only reviewer agents. |
| [`pcb-as-code`](pcb-as-code/README.md) | Build hardware design-as-code: KiCad 10+ schematics and PCBs generated from a C# single source of truth, verified pin-by-pin, autorouted headlessly with FreeRouting, gated by ERC/DRC, exported to fab gerbers/BOM/renders, regenerated incrementally by one `make.cs` — with a `firmware-as-code` skill (the MCU pin header generated from the design, PlatformIO native tests and build as gated stages) and an `hw-review` skill that sweeps read-only reviewer agents over changed docs, design source, schematics and boards. |
| [`visa`](visa/README.md) | Control VISA-addressable lab instruments (DMMs, scopes, power supplies, signal generators) over GPIB, USB-TMC, Serial/ASRL, and TCPIP/LXI: SCPI query/write/read, multi-command scripts, GPIB bus control, attribute access, USB-TMC control transfers, binary block transfers. |

All six run on either harness — there is one edition of each plugin, not per-harness forks. Their runtime prerequisites (the .NET SDKs, Python for build123d, the VISA driver, Micro-Cap 12 itself, vendor API keys) live in each plugin's own README.

## Add the marketplace to Claude Code

**Prerequisites:** the **Claude Code CLI** on PATH (install from [claude.ai/code](https://claude.ai/code) or via npm — `npm install -g @anthropic-ai/claude-code`), and **Git** on PATH (Claude Code clones this repository when adding the marketplace).

**Windows (PowerShell) or macOS/Linux (Terminal):**
```
claude plugin marketplace add https://github.com/etiennechenard/electronics-skills
```

Or via SSH on either platform:
```
claude plugin marketplace add git@github.com:etiennechenard/electronics-skills.git
```

Or from a local checkout, no GitHub involved:
```
claude plugin marketplace add C:\path\to\electronics-skills
```

After installation, the marketplace lands under its **declared name** (`electronics-skills`), not the repository folder name. Install whichever plugins you need:

```
claude plugin install project-as-code@electronics-skills
claude plugin install visa@electronics-skills
claude plugin install micro-cap@electronics-skills
claude plugin install parts-search@electronics-skills
claude plugin install pcb-as-code@electronics-skills
claude plugin install 3dpart-as-code@electronics-skills
```

Or from inside Claude Code: run `/plugin` and enable them under the `electronics-skills` entry.

## Update (Claude Code)

```
claude plugin marketplace update
```

## Add the marketplace to ZCode

**Prerequisites:** ZCode with plugin support, and **Git** on PATH (only needed for GitHub/Git-URL sources — a local-directory source needs none).

```
zcode plugins marketplace add https://github.com/etiennechenard/electronics-skills
zcode plugins install visa@electronics-skills
```

Or point the **`+`** button on **Settings → Plugin Management → Discover** at the repository URL, or at a local checkout of it. The listing shows all six plugins — install whichever you need. Installed plugins live under `%USERPROFILE%\.zcode\cli\plugins\cache\electronics-skills\<plugin>\<version>\`.

## Update (ZCode)

Refresh or update the marketplace and its installed plugins from **Settings → Plugin Management** (the **Discover** and **Installed** tabs).

## Next steps

Runtime prerequisites and full usage live in each plugin's own README: **[project-as-code](project-as-code/README.md)** (start here), **[micro-cap](micro-cap/README.md)**, **[3dpart-as-code](3dpart-as-code/README.md)**, **[parts-search](parts-search/README.md)**, **[pcb-as-code](pcb-as-code/README.md)**, and **[visa](visa/README.md)**.

## Adding a plugin (maintainers)

1. Create a `<plugin>/` folder with its own `.claude-plugin/plugin.json` manifest (`name` — lowercase, matching `^[a-z0-9][a-z0-9._-]{0,127}$` — plus `version` and `description`; `skills/`, `commands/`, `agents/` subfolders as needed). Versions and authorship are read from this manifest, so the marketplace listing never needs touching on a version bump.
2. Add one entry to [`.claude-plugin/marketplace.json`](.claude-plugin/marketplace.json): `name`, `source` (`./<plugin>`), and a short `description` for the Discover listing.
3. Link the new README from the table above and from **Next steps**.
