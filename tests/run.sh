#!/bin/sh
# Builds, then runs the independent parts side by side. Usage: tests/run.sh [output folder]
cd "$(dirname "$0")" || exit 1
log=$(dotnet build -c Release -v q -nologo 2>&1) || { echo "$log" | grep -E "error" | sort -u; echo "BUILD FAILED, no tests were run"; exit 1; }
out="${1:-test-output}"; mkdir -p "$out"
# The real groups must be exactly as they were when we finish.
real() { find "$LOCALAPPDATA/TaskStack" -type f -exec md5sum {} + 2>/dev/null | sort; }
before=$(real)
for p in rules finding publishing screens moving clicks drags pulls cover program; do
  ./bin/Release/net48/TaskStack.Tests.exe "$out" $p > /dev/null 2>&1 &
done
wait
bad=0
for p in rules finding publishing screens moving clicks drags pulls cover program; do
  cat "$out/$p.log"
  # A part that crashed prints no total, and that has to count as a failure.
  grep -q "passed, 0 failed" "$out/$p.log" || { echo "FAIL  the $p part failed or never finished"; bad=1; }
done
[ "$before" = "$(real)" ] && echo "real TaskStack folder: untouched" || { echo "FAIL  the real TaskStack folder changed during the run"; bad=1; }
exit $bad
