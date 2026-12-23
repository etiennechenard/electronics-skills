// The project's case pipeline, as data: one Stage per tool run, in run
// order. make.cs runs the stale ones (pipeline.cs); the board pipeline's
// make.cs (pcb-as-code) runs this one after itself on every run, so a board
// change reaches the case.
//
// Paths are project-root relative, forward slashes; globs allowed. A tool's
// own file and its #:include closure (part.cs, and a pcb/tools/case.cs it
// includes) are inputs without being listed: list the data it reads. The
// tools find mech/ from their own location; they run from the project root.
//
// Library file for #:include — types only, no top-level statements.

namespace Pipeline;

public static class Stages
{
    // build.cs's outputs, named exactly, so fit.json and the renders (written
    // into build/ by later stages) are not mistaken for hand edits of them.
    static readonly string[] BuildOutputs =
    [
        "mech/build/*.step", "mech/build/*.stl", "mech/build/probe-*.json", "mech/build/params.json",
        "mech/build/inputs.json", "mech/build/asm/**", "mech/build/boards/**",
    ];

    /// `tools` is make.cs's folder (mech/tools); the project root is two up.
    public static Plan Plan(string tools) => new(
        Root: Path.GetFullPath(Path.Combine(tools, "..", "..")),
        StampDir: "mech/.stamps",
        Stages:
        [
            new("build", "mech/tools/build.cs")
            {
                // + every board and imported STEP the model reads, e.g. "pcb/main.kicad_pcb":
                // make.cs stamps only what is listed here and build.cs's own
                // #:include closure, so an unlisted
                // board edit leaves this stage fresh (check.cs still refuses)
                Inputs = ["mech/parts/**/*.py", "mech/tools/pac.py", "mech/requirements.txt"],
                Outputs = BuildOutputs,
                Gate = @"BUILD PROBLEMS: 0\b",
                Cost = Cost.Slow,
            },
            new("check", "mech/tools/check.cs")
            {
                Inputs = BuildOutputs,
                Gate = @"MESH PROBLEMS: 0\b",
            },
            new("fit", "mech/tools/fit.cs")
            {
                Inputs = BuildOutputs,
                Outputs = ["mech/build/fit.json"],
                Gate = @"FIT PROBLEMS: 0\b",
            },
            // solves the loads part.cs declares; without any it is done at once
            new("strength", "mech/tools/strength.cs")
            {
                Inputs = [.. BuildOutputs, "mech/tools/pac_fea.py", "mech/requirements-fea.txt"],
                Outputs = ["mech/build/strength.json"],
                Gate = @"STRENGTH PROBLEMS: 0\b",
                Cost = Cost.Slow,
            },
            new("render", "mech/tools/render.cs")
            {
                Inputs = BuildOutputs,
                Outputs = ["mech/build/renders/**"],
            },
            new("export", "mech/tools/export.cs")
            {
                Inputs = [.. BuildOutputs, "mech/build/fit.json", "mech/build/strength.json", "mech/tools/pac_fea.py", "mech/build/renders/**", "mech/params.xlsx"],
                Outputs = ["mech/out/**"],
            },
        ]);
}
