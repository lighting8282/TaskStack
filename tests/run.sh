#!/bin/sh
# Builds, then runs the independent parts side by side. Usage: tests/run.sh [output folder]
cd "$(dirname "$0")" || exit 1
log=$(dotnet build -c Release -v q -nologo 2>&1) || { echo "$log" | grep -E "error" | sort -u; echo "BUILD FAILED, no tests were run"; exit 1; }
out="${1:-test-output}"; mkdir -p "$out"
# The real groups must be exactly as they were when we finish.
home="$LOCALAPPDATA/TaskStack"
real() { find "$home" -type f -not -path "*/Insights/*" -exec md5sum {} + 2>/dev/null | sort; }
before=$(real)
# Work insights may be recording for real meanwhile. New rows are fine; losing or changing old ones isn't.
logged=$(for f in "$home"/Insights/activity-*.csv; do [ -f "$f" ] && echo "$(wc -c < "$f") $(md5sum < "$f" | cut -c1-32) $f"; done)
kept() {
  echo "$logged" | while read -r size sum f; do
    [ -z "$f" ] || [ "$(head -c "$size" "$f" 2>/dev/null | md5sum | cut -c1-32)" = "$sum" ] || echo "$f"
  done
}
parts="rules finding publishing screens moving clicks drags pulls cover panel backups layouts badges wheel focus insights program"
for p in $parts; do
  ./bin/Release/net48/TaskStack.Tests.exe "$out" $p > /dev/null 2>&1 &
done
wait
bad=0
for p in $parts; do
  cat "$out/$p.log"
  # A part that crashed prints no total, and that has to count as a failure.
  grep -q "passed, 0 failed" "$out/$p.log" || { echo "FAIL  the $p part failed or never finished"; bad=1; }
done
[ "$before" = "$(real)" ] && [ -z "$(kept)" ] && echo "real TaskStack folder: untouched" || { echo "FAIL  the real TaskStack folder changed during the run"; bad=1; }
exit $bad
