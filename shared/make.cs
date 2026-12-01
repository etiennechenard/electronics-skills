// Run the project's pipeline incrementally: every stage whose inputs changed
// since it last passed (content hashes, so a git checkout that leaves the
// bytes alone changes nothing), in order, stopping at the first failed gate;
// then the downstream pipelines (the case after the boards).
//
//   dotnet run <pipeline>/tools/make.cs                  run what is stale
//   dotnet run <pipeline>/tools/make.cs -- --status      what is stale, and why
//   dotnet run <pipeline>/tools/make.cs -- --dry-run     what a run would do
//   dotnet run <pipeline>/tools/make.cs -- --list        the stages, inputs, outputs
//   dotnet run <pipeline>/tools/make.cs -- --only a,b | --force a,b|all | --no-downstream
//
// The stages are the project's: stages.cs, next to this file.
// Shared by pcb-as-code and 3dpart-as-code (canonical copy:
// electronics-skills/shared/make.cs).

#:sdk Microsoft.NET.Sdk
#:property TargetFramework=net10.0
#:property NoWarn=CA2266
#:include pipeline.cs
#:include stages.cs

using Pipeline;

var here = (string)AppContext.GetData("EntryPointFileDirectoryPath")!;
return Make.Main(args, Stages.Plan(here));
