# shared/

This folder holds the canonical copies of files that more than one plugin
ships. Each plugin installs on its own, so each needs its own copy. The
copies must stay byte-identical: `SharedCopyTests` in pcb-as-code's and
3dpart-as-code's suites (DoctorTests' brief check in project-as-code's)
fails when one drifts.

| File | Shipped as |
|---|---|
| `pipeline.cs` | `pcb-as-code/skills/pcb-as-code/templates/`, `3dpart-as-code/skills/3dpart-as-code/templates/` |
| `make.cs` | the same two `templates/` folders |
| `PipelineTests.cs`, `SharedCopyTests.cs` | the same two skills' `tests/` |
| `stale-status.sh` | `pcb-as-code/hooks/`, `3dpart-as-code/hooks/` |
| `brief.md` | the two skills' `references/`, and `project-as-code/skills/project-as-code/references/` (its suite checks that copy) |

To change one, edit it here and then copy it out:

```bash
for s in pcb-as-code/skills/pcb-as-code 3dpart-as-code/skills/3dpart-as-code; do
  cp shared/pipeline.cs shared/make.cs $s/templates/
  cp shared/PipelineTests.cs shared/SharedCopyTests.cs $s/tests/
  cp shared/brief.md $s/references/
done
cp shared/brief.md project-as-code/skills/project-as-code/references/
cp shared/stale-status.sh pcb-as-code/hooks/
cp shared/stale-status.sh 3dpart-as-code/hooks/
```

Then run the three suites.
