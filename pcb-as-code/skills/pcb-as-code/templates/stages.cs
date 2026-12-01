// The project's pipeline, as data: one Stage per tool run, in run order.
// make.cs runs the stale ones (pipeline.cs). Edit this file as the tools
// grow: a new board adds its gen and route stages and its export inputs.
//
// Paths are project-root relative, forward slashes; globs allowed. A tool's
// own file and its #:include closure are inputs without being listed: list
// only the data it reads (libraries, boards, fab.json). The tools run with
// the project root as working directory.
//
// Library file for #:include — types only, no top-level statements.

namespace Pipeline;

public static class Stages
{
    /// `tools` is make.cs's folder (pcb/tools); the project root is two up.
    public static Plan Plan(string tools) => new(
        Root: Path.GetFullPath(Path.Combine(tools, "..", "..")),
        StampDir: "pcb/.stamps",
        Stages:
        [
            new("lib", "pcb/tools/gen_lib.cs")
            {
                Outputs = ["pcb/lib/**", "pcb/sym-lib-table", "pcb/fp-lib-table"],
            },
            new("schematics", "pcb/tools/gen_schematics.cs")
            {
                Inputs = ["pcb/lib/**", "pcb/sym-lib-table"],
                Outputs = ["pcb/*.kicad_sch"],
            },
            // One gen + route pair per board. The generator writes the
            // unrouted, placed board to pcb/build/; route.cs merges it with
            // the copper of pcb/<board>.kicad_pcb (kept when no pad moved).
            new("gen-example", "pcb/tools/gen_example.cs")
            {
                Inputs = ["pcb/lib/**", "pcb/fp-lib-table", "pcb/fab.json"],
                Outputs = ["pcb/build/example.placed.kicad_pcb", "pcb/example.kicad_pro", "pcb/example.kicad_dru"],
            },
            new("route-example", "pcb/tools/route.cs")
            {
                Args = ["example"],
                Inputs = ["pcb/build/example.placed.kicad_pcb", "pcb/example.kicad_pro", "pcb/example.kicad_dru"],
                Outputs = ["pcb/example.kicad_pcb", "pcb/build/example-drc.json"],
                Cost = Cost.Slow,
            },
            new("verify", "pcb/tools/verify.cs")
            {
                Inputs = ["pcb/*.kicad_sch", "pcb/*.kicad_pcb", "pcb/lib/**"],
                Gate = @"TOTAL PROBLEMS: 0\b",
            },
            // fab: the project's boards (pcb/<board>.kicad_pcb, .kicad_pro) in Args
            // and Inputs; the example's leave with it in step 1
            new("fab", "pcb/tools/fabcheck.cs")
            {
                Args = ["pcb/fab.json", "pcb/example.kicad_pcb"],
                Inputs = ["pcb/fab.json", "pcb/example.kicad_pcb", "pcb/example.kicad_pro"],
                Gate = @"FAB PROBLEMS: 0\b",
            },
            // Firmware (firmware-as-code): fw-test once firmware/ exists; pins and
            // fw-build once the MCU is placed in design.cs (gen_pins fails without it).
            // The pin header follows design.cs and the MCU's symbol; the
            // tests and the build follow every firmware source. A test
            // script that builds into the source tree lists that folder as
            // an output (outputs are never inputs); pio's .pio is skipped.
            // new("pins", "pcb/tools/gen_pins.cs")
            // {
            //     Inputs = ["pcb/lib/**", "pcb/sym-lib-table"],
            //     Outputs = ["firmware/include/pins.h"],
            //     Gate = @"PIN PROBLEMS: 0\b",
            // },
            // new("fw-test", "pcb/tools/fwtest.cs")
            // {
            //     Inputs = ["firmware/platformio.ini", "firmware/src/**", "firmware/lib/**", "firmware/include/**", "firmware/test/**"],
            //     Gate = @"FIRMWARE TEST PROBLEMS: 0\b",
            // },
            // new("fw-build", "pcb/tools/fwbuild.cs")
            // {
            //     Args = ["--env", "<board env>"],   // one stage per target env
            //     Inputs = ["firmware/platformio.ini", "firmware/src/**", "firmware/lib/**", "firmware/include/**"],
            //     Gate = @"FIRMWARE BUILD PROBLEMS: 0\b",
            //     Cost = Cost.Slow,
            // },
            new("export", "pcb/tools/export.cs")
            {
                Inputs = ["pcb/*.kicad_sch", "pcb/*.kicad_pcb", "pcb/*.kicad_pro", "pcb/*.kicad_dru", "pcb/fab.json", "pcb/lib/**"],
                Outputs = ["pcb/gerbers/**", "pcb/renders/**", "pcb/schematics/**", "pcb/build/*-export-drc.json"],
            },
        ])
    {
        // A printed case (3dpart-as-code) that reads these boards rebuilds after them.
        Downstream = ["mech/tools/make.cs"],
    };
}
