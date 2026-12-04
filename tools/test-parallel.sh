#!/usr/bin/env bash
# Runs the test project as several processes at once. The headless UI session of one process is single threaded,
# so the speed-up comes from splitting the test classes over processes (each has its own session and static state).
# Usage: tools/test-parallel.sh [shards] [previous.trx]   (shards can also come from TEST_SHARDS, the output folder from TEST_OUT; default shards = min(cpu/3, 6): more processes only fight over the cores; the trx, by default the last run, only balances the split)
# A test that only missed a time budget in a shard runs once more on its own: budgets measured while the other shards draw use more than they would alone.
# It counts as passed only when that run passes, and the summary names it. Any other failure fails the run. TEST_CONFIGURATION picks the build configuration (Debug by default).
# TEST_PARTS and TEST_PART (1-based) run one part of the classes, so several CI jobs share the suite; tools/test-weights.tsv (class, seconds) balances the parts.
set -uo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
cd "$root"
cpus="$(nproc 2>/dev/null || sysctl -n hw.ncpu 2>/dev/null || echo 4)"
config="${TEST_CONFIGURATION:-Debug}"
# python3 first, except where it is the Windows store stub that does nothing
py=python3; "$py" -c '' 2>/dev/null || py=python
shards="${1:-${TEST_SHARDS:-$(( cpus / 3 > 6 ? 6 : (cpus / 3 < 2 ? 2 : cpus / 3) ))}}"
trx="${2:-}"
out="${TEST_OUT:-$root/.test-shards}"
weights="${TMPDIR:-/tmp}/shard-weights.trx"
# The folder is wiped next, and the file may live in it. Without a file, the last run's own results balance this split.
if [ -n "$trx" ] && [ -f "$trx" ]; then cp "$trx" "$weights"; elif ls "$out"/shard*.trx >/dev/null 2>&1; then cat "$out"/shard*.trx > "$weights"; else weights=""; fi
trx="$weights"
rm -rf "$out"; mkdir -p "$out"

dotnet build G3MStudio.Tests --nologo -v q -warnaserror -c "$config" 2>&1 | tail -3 || exit 1

dotnet test G3MStudio.Tests --no-build --nologo -c "$config" --list-tests 2>/dev/null | tr -d '\r' \
  | sed -En 's/^ *(G3MStudio\.Tests\.[A-Za-z0-9_]*)\.[A-Za-z0-9_]*(\(.*\))?$/\1/p' | sort | uniq -c | sort -rn > "$out/classes.txt"
[ -s "$out/classes.txt" ] || { echo "no tests found"; exit 1; }

"$py" - "$out" "$shards" "$trx" "${TEST_PARTS:-1}" "${TEST_PART:-1}" "$root/tools/test-weights.tsv" <<'PY'
import sys, re, os, collections
out, n, trx, parts, part, saved = sys.argv[1], int(sys.argv[2]), sys.argv[3], int(sys.argv[4]), int(sys.argv[5]), sys.argv[6]
weight = collections.defaultdict(float)
if trx:
    for name, dur in re.findall(r'<UnitTestResult [^>]*?testName="([^"]*)"[^>]*?duration="([^"]*)"', open(trx, encoding='utf-8').read()):
        h, m, s = dur.split(':')
        weight[name.split('(')[0].rsplit('.', 1)[0]] += int(h) * 3600 + int(m) * 60 + float(s)
elif os.path.exists(saved):
    # Seconds per class from an earlier full run: every CI job of a split computes the same parts from it.
    for line in open(saved, encoding='utf-8'):
        name, seconds = line.split('	')
        weight[name] = float(seconds)
classes = []
for line in open(out + '/classes.txt'):
    count, name = line.split()
    classes.append((weight.get(name, int(count) * 0.2), name))
classes.sort(reverse=True)

def split(items, k):
    loads, groups = [0.0] * k, [[] for _ in range(k)]
    for w, name in items:
        i = loads.index(min(loads))
        loads[i] += w; groups[i].append((w, name))
    return groups

if parts > 1:
    classes = split(classes, parts)[part - 1]
# An empty filter would run every test, so a part with fewer classes than shards uses fewer processes.
groups = [[name for _, name in g] for g in split(classes, n) if g]
for i, g in enumerate(groups):
    open(f'{out}/shard{i}.filter', 'w').write('|'.join('FullyQualifiedName~' + c + '.' for c in g))
PY
[ $? = 0 ] && ls "$out"/shard*.filter >/dev/null 2>&1 || { echo "could not split the tests"; exit 1; }

start=$(date +%s)
pids=()
for f in "$out"/shard*.filter; do
  i="$(basename "$f" .filter)"
  ( dotnet test G3MStudio.Tests --no-build --nologo -c "$config" --filter "$(cat "$f")" --blame-hang-timeout 12m \
      --logger "trx;LogFileName=$out/$i.trx" > "$out/$i.txt" 2>&1; echo $? > "$out/$i.code" ) &
  pids+=($!)
done
wait "${pids[@]}"

bad=0
for f in "$out"/shard*.txt; do
  grep -E "^(Passed|Failed)!" "$f" | sed "s|^|$(basename "$f" .txt): |"
  grep -E "^  Failed " "$f"
  [ "$(cat "${f%.txt}.code")" = 0 ] || bad=1
done

# A test that only missed a time budget runs again alone: budgets measured while the other shards draw use more time than they would alone.
# Every other failure stands, also when it would pass on a second try: a test that fails only sometimes is a bug to fix.
failed="$(grep -hE "^  Failed " "$out"/shard*.txt | sed -E 's/^  Failed ([^ (]*).*/\1/' | sort -u)"
if [ "$bad" = 1 ] && [ -n "$failed" ]; then
  crashed=0
  for f in "$out"/shard*.txt; do
    [ "$(cat "${f%.txt}.code")" = 0 ] || grep -qE "^  Failed " "$f" || crashed=1
    grep -qE "^(Passed|Failed)!" "$f" || crashed=1
  done
  timing="" real=""
  for t in $failed; do
    # The error block of the test: from its Failed line to the next result line.
    reason="$(awk -v t="  Failed $t" 'index($0, t) == 1 { on = 1; next } on && /^  (Failed|Passed|Skipped) |^(Passed|Failed)!/ { on = 0 } on' "$out"/shard*.txt)"
    if echo "$reason" | grep -qE "budget [0-9]+ ms|blocked the UI thread for"; then timing="$timing $t"; else real="$real $t"; fi
  done
  if [ "$crashed" = 0 ] && [ -z "$real" ]; then
    filter="$(echo $timing | tr ' ' '\n' | sed 's/^/FullyQualifiedName=/' | paste -sd '|' -)"
    if dotnet test G3MStudio.Tests --no-build --nologo -c "$config" --filter "$filter" --blame-hang-timeout 12m > "$out/rerun.txt" 2>&1; then
      echo "within their time budgets when run alone (they missed them beside the other shards):"
      echo $timing | tr ' ' '\n' | sed 's/^/  /'
      bad=0
    else
      grep -E "^(Passed|Failed)!|^  Failed " "$out/rerun.txt" | sed 's/^/rerun: /'
    fi
  elif [ -n "$real" ]; then
    echo "failed (not a time budget, so not run again):"
    echo $real | tr ' ' '\n' | sed 's/^/  /'
  fi
fi
echo "elapsed $(( $(date +%s) - start )) s, shards $shards"
exit $bad
