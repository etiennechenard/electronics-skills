#!/usr/bin/env bash
# Stop hook: when the turn ends in a project with an as-code pipeline, run
# its make.cs --status and, if any stage is stale, show the list. It only
# informs: it never blocks the stop and never runs a stage (a re-route can
# take 40 minutes; regenerating stays a decision).
#
#   stale-status.sh <make.cs, project-relative> [<skip-if-this-exists>]
#
# The second argument lets the case pipeline's hook stay quiet when the
# board pipeline's make.cs exists (its --status already covers the case).
# Shared by pcb-as-code and 3dpart-as-code (canonical copy:
# electronics-skills/shared/stale-status.sh).

root="${CLAUDE_PROJECT_DIR:-$PWD}"
make="$root/$1"
[ -f "$make" ] || exit 0
[ -n "$2" ] && [ -f "$root/$2" ] && exit 0
command -v dotnet >/dev/null 2>&1 || exit 0

# GNU timeout only (Windows' own timeout.exe takes other arguments)
if timeout --version >/dev/null 2>&1; then
  out=$(cd "$root" && timeout 100 dotnet run "$make" -- --status 2>/dev/null)
else
  out=$(cd "$root" && dotnet run "$make" -- --status 2>/dev/null)
fi
out=$(printf '%s\n' "$out" | tr -d '\r')

printf '%s\n' "$out" | grep -q '^MAKE RUNNING' && exit 0
n=$(printf '%s\n' "$out" | sed -n 's/^STALE STAGES: \([0-9][0-9]*\).*/\1/p' | tail -n 1)
[ "$n" = "0" ] && exit 0

if [ -z "$n" ]; then
  # no count: stages.cs or a tool does not compile, or the run timed out
  msg="$1 --status printed no stale count (it does not compile, or it ran past 100 s). Check with: dotnet run $1 -- --status"
else
  list=$(printf '%s\n' "$out" | sed -n 's/^STALE: //p' | head -n 8 | paste -sd ';' - | sed 's/;/; /g')
  msg="$n stale stage(s): $list. Regenerate with: dotnet run $1"
fi
esc=$(printf '%s' "$msg" | sed 's/\\/\\\\/g; s/"/\\"/g')
printf '{"systemMessage": "%s"}\n' "$esc"
exit 0
