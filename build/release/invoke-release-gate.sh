#!/usr/bin/env bash
# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
#
# The Git Bash half of the release gate: three full runs of the suite with a lower-case
# drive letter. It is invoke-ordinary-gate.sh with two differences:
#
#   - three runs, which find a failure that shows up once in a few runs;
#   - BROWSERAI_RELEASE_RUN=1, which turns every test that would skip for a missing
#     capability into a failure and refuses a filtered run.
#
# It stops after the first run that fails, and at the first difference in the clearance: a
# run that changed something of this user's install leaves the next one a changed PC to
# test on.
#
# Each green run gets a line in .work/suite/release-runs.txt, with its commit, the package
# that lay in Releases and the name of the file with the times of its tests, which
# build/release/Test-ReleaseRuns.ps1 counts before a release is pushed.
#
# internals/releasing.md says when it runs and internals/testing.md how.
#
# Usage: build/release/invoke-release-gate.sh [runs] [prefix], the prefix in one word
set -u

runs="${1:-3}"
prefix="${2:-rel-bash}"
if [[ $prefix =~ [[:space:]] ]]; then
  echo "The prefix '$prefix' is not one word, and Test-ReleaseRuns.ps1 would count none of its runs."
  exit 1
fi
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
root=$(cd "$here/../.." && pwd)
cd "$root" || exit 1

# Forced in an argument; see invoke-ordinary-gate.sh.
forced=$(cygpath -m "$root")
forced="$(printf %s "${forced:0:1}" | tr 'A-Z' 'a-z')${forced:1}"
windows=$(cygpath -w "$root")

mkdir -p .work/suite

# The scratch folders of red tests; see Invoke-OrdinaryGate.ps1. A folder an earlier
# run kept is copied again and named as kept before.
kept_names() {
  find .work/kept -mindepth 1 -maxdepth 1 -type d -printf '%f\n' 2>/dev/null | LC_ALL=C sort
}

copy_kept() {
  local records=".work/suite/$1-kept" before="$2" names name when failed
  names=$(kept_names)
  if [ -z "$names" ]; then
    echo 'kept folders: none under .work\kept'
    return
  fi
  mkdir -p "$records"
  while IFS= read -r name; do
    if printf '%s\n' "$before" | grep -qxF -- "$name"; then when='kept before this run'; else when='kept during this run'; fi
    if failed=$(cp -r -- ".work/kept/$name" "$records/" 2>&1); then
      echo "kept folder copied: $name, $when, to .work\\suite\\$1-kept\\$name"
    else
      echo "kept folder $name, $when, could not be copied whole to .work\\suite\\$1-kept\\$name: $(printf '%s\n' "$failed" | head -n 1)"
    fi
  done <<< "$names"
}

# What the summary in a run's log says for one count, such as `failed`.
count_of() { # <count> <log>
  tr -d '\r' < "$2" | sed -n "s/^ *$1: \([0-9][0-9]*\) *\$/\1/p" | tail -n 1
}

# Writes down a run that ended with 0, when its summary says too that nothing failed and
# nothing was skipped, and every file of a release was there. Of any other it says that it
# does not count. It fails when the line could not be written.
add_green_run() { # <commit> <package> <tag> <log>
  local failed skipped said times end='' record=.work/suite/release-runs.txt
  failed=$(count_of failed "$4")
  skipped=$(count_of skipped "$4")
  said="total $(count_of total "$4") failed $failed skipped $skipped"
  if [ "$failed" != 0 ] || [ "$skipped" != 0 ]; then
    echo "run $3 does not count for the release: $said"
    return
  fi
  if [ -z "$2" ]; then
    echo "run $3 does not count for the release: the package, the installer and the feed were not all in Releases when it started"
    return
  fi
  # The run says itself which file has the times of its tests. One that could not keep them says none.
  times=$(tr -d '\r' < .work/suite-coverage.txt | sed -n 's/^  times kept  *\([^ ]*\.tsv\) *$/\1/p' | tail -n 1)
  # On a line of its own, also behind one that was never finished: only whole lines count.
  if [ -s "$record" ] && [ "$(tail -c 1 "$record" | wc -l)" -eq 0 ]; then end=$'\n'; fi
  echo "$end$1 GitBash $3 $(date -u +%Y-%m-%dT%H:%M:%SZ) $said package $2${times:+ times $times}" >> "$record"
}

# One reading of this PC into .work/clearance/<tag>.txt. It fails when the reading was not
# made.
read_clearance() {
  pwsh -NoProfile -File "$windows\\build\\test\\Get-ClearanceSnapshot.ps1" -Tag "$1" >/dev/null && grep -q '[^[:space:]]' ".work/clearance/$1.txt"
}

# Takes a before snapshot and says why nothing may run after it. It succeeds when something
# may.
cleared() { # <tag>
  local flagged
  if ! read_clearance "$1-before"; then
    echo "=== CLEARANCE BEFORE $1 COULD NOT BE READ - NOTHING RUNS ==="
    return 1
  fi
  flagged=$(grep -E '<<< MUST BE ABSENT|^[[:space:]]+remove with: ' ".work/clearance/$1-before.txt")
  # 1 is grep's answer for no such line; 2 is an error.
  [ $? -eq 1 ] && return 0
  echo "=== CLEARANCE BEFORE $1 FLAGS WHAT MUST BE ABSENT - NOTHING RUNS ==="
  printf '%s\n' "$flagged"
  return 1
}

# Takes the after snapshot and compares it. It succeeds when nothing changed.
unchanged() { # <tag>
  if ! read_clearance "$1-after"; then
    echo "=== CLEARANCE AFTER $1 COULD NOT BE READ - STOPPING ==="
    return 1
  fi
  diff -q ".work/clearance/$1-before.txt" ".work/clearance/$1-after.txt" >/dev/null && return 0
  echo "=== CLEARANCE DIFF ON $1 - STOPPING ==="
  diff ".work/clearance/$1-before.txt" ".work/clearance/$1-after.txt"
  return 1
}

# A run counts for the package in Releases, so the tests may look at no other one.
for elsewhere in BROWSERAI_RELEASE_FEED BROWSERAI_RELEASE_PACKAGE; do
  if [ -n "${!elsewhere:-}" ]; then
    echo "$elsewhere is set, so the tests would look at another package than the one in Releases, which the runs are counted for. Unset it."
    echo 'RELEASE-BASH-REFUSED-ON-ENVIRONMENT'
    exit 1
  fi
done

# The installer lock, held across all runs by this bash process under its Windows pid.
# The trap lets it go on every way out.
winpid=$(cat /proc/$$/winpid)
token=$(pwsh -NoProfile -File "$windows\\build\\test\\InstallerLock.ps1" -Take -HolderPid "$winpid") || {
  echo 'RELEASE-BASH-ABORTED-ON-LOCK'
  exit 1
}
export BROWSERAI_INSTALLER_LOCK_HELD="$token"
trap 'pwsh -NoProfile -File "$windows\\build\\test\\InstallerLock.ps1" -Release -HolderPid "$winpid" >/dev/null 2>&1' EXIT
echo "installer lock held: $token"

# A PC with something left on it runs nothing; see Invoke-OrdinaryGate.ps1. Each run
# still takes its own snapshots.
if ! cleared "$prefix"; then
  echo 'RELEASE-BASH-REFUSED-ON-CLEARANCE'
  exit 1
fi

# Packed from the release publish, so the installer tests install the bytes that ship.
pack_log=".work/suite/$prefix-testpack.log"
if ! pwsh -NoProfile -File "$windows\\build\\release\\New-Release.ps1" -TestPackOnly -FromReleasePublish > "$pack_log" 2>&1; then
  tail -20 "$pack_log"
  echo 'RELEASE-BASH-ABORTED-ON-TEST-PACK'
  exit 1
fi
grep -E '^vpk pack of .* took' "$pack_log"

n=1
while [ "$n" -le "$runs" ]; do
  tag="$prefix-$n"
  echo "=== RELEASE RUN $tag starting $(date +%H:%M:%S) ==="

  if ! cleared "$tag"; then
    echo 'RELEASE-BASH-REFUSED-ON-CLEARANCE'
    exit 1
  fi

  waited=0
  while [ -d .work/test-scratch ] && [ -n "$(ls -A .work/test-scratch 2>/dev/null)" ] && [ "$waited" -lt 120 ]; do
    find .work/test-scratch -mindepth 1 -maxdepth 1 -exec rm -rf {} + 2>/dev/null
    sleep 2
    waited=$((waited + 2))
  done
  echo "scratch released after ${waited}s"

  # What was kept before this run, and a fresh folder for its own copies.
  kept_before=$(kept_names)
  rm -rf -- ".work/suite/$tag-kept"

  # The coverage block of an earlier run would end up in the log of a run that wrote none.
  if ! rm -f .work/suite-coverage.txt; then
    echo '=== THE COVERAGE BLOCK OF AN EARLIER RUN COULD NOT BE REMOVED - NOTHING RUNS ==='
    echo 'RELEASE-BASH-ABORTED-ON-COVERAGE'
    exit 1
  fi

  commit=$(git rev-parse HEAD)
  package=$(pwsh -NoProfile -File "$windows\\build\\release\\Get-PackageDigest.ps1" | tr -d '\r')
  log=".work/suite/$tag.log"
  # The run writes to a file and this script waits for its process, never for the end of
  # a pipe; see Invoke-OrdinaryGate.ps1. `tail --pid` copies the log out and stops when
  # the run has ended.
  : > "$log"
  BROWSERAI_RELEASE_RUN=1 BROWSERAI_DRIVE_CASE=lower dotnet test "$forced/BrowserAI.slnx" > "$log" 2>&1 &
  run=$!
  tail -n +1 -f --pid="$run" "$log"
  wait "$run"
  ended=$?
  stopped=()
  cat .work/suite-coverage.txt >> "$log" 2>/dev/null
  # What was slow and still green stands in the block. It is shown here too, because nobody opens the
  # log of a green run. No run is red because of it.
  grep -aE '^  (asked again|longest waits|grew most) ' .work/suite-coverage.txt 2>/dev/null
  said=$(copy_kept "$tag" "$kept_before")
  printf '%s\n' "$said"
  printf '%s\n' "$said" >> "$log"

  # Whatever the run did, its records are kept and the PC is looked at first.
  if [ "$ended" -ne 0 ]; then
    echo "=== RELEASE RUN $tag FAILED: dotnet test ended with exit code $ended ==="
    stopped+=('RELEASE-BASH-FAILED')
  elif ! grep -aqE '^  filter +FULL RUN ' .work/suite-coverage.txt 2>/dev/null; then
    # Also for the block of a test host that a test started; see Invoke-OrdinaryGate.ps1.
    echo "=== RELEASE RUN $tag FAILED: it left no coverage block of a whole run ==="
    stopped+=('RELEASE-BASH-FAILED')
  fi
  unchanged "$tag" || stopped+=('RELEASE-BASH-ABORTED-ON-CLEARANCE')

  if [ "${#stopped[@]}" -gt 0 ]; then
    printf '%s\n' "${stopped[@]}"
    exit 1
  fi

  echo "=== RELEASE RUN $tag done $(date +%H:%M:%S), clearance clean ==="
  if ! add_green_run "$commit" "$package" "$tag" "$log"; then
    echo 'RELEASE-BASH-ABORTED-ON-ERROR'
    exit 1
  fi
  n=$((n + 1))
done

echo 'RELEASE-BASH-DONE'
