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
# It stops at the first difference in the clearance: a run that changed something of
# this user's install leaves the next one a changed PC to test on.
#
# internals/RELEASING.md says when it runs and internals/TESTING.md how.
#
# Usage: build/invoke-release-gate.sh [runs] [prefix]
set -u

runs="${1:-3}"
prefix="${2:-rel-bash}"
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
root=$(cd "$here/.." && pwd)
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

# The installer lock, held across all runs by this bash process under its Windows pid.
# The trap lets it go on every way out.
winpid=$(cat /proc/$$/winpid)
token=$(pwsh -NoProfile -File "$windows\\build\\InstallerLock.ps1" -Take -HolderPid "$winpid") || {
  echo 'RELEASE-BASH-ABORTED-ON-LOCK'
  exit 1
}
export BROWSERAI_INSTALLER_LOCK_HELD="$token"
trap 'pwsh -NoProfile -File "$windows\\build\\InstallerLock.ps1" -Release -HolderPid "$winpid" >/dev/null 2>&1' EXIT
echo "installer lock held: $token"

# A PC with something left on it runs nothing; see Invoke-OrdinaryGate.ps1. Each run
# still takes its own snapshots.
pwsh -NoProfile -File "$windows\\build\\Get-ClearanceSnapshot.ps1" -Tag "$prefix-before" >/dev/null
if grep -q -E '<<< MUST BE ABSENT|^[[:space:]]+remove with: ' ".work/clearance/$prefix-before.txt"; then
  echo "=== CLEARANCE BEFORE $prefix FLAGS WHAT MUST BE ABSENT - NOTHING RUNS ==="
  grep -E '<<< MUST BE ABSENT|^[[:space:]]+remove with: ' ".work/clearance/$prefix-before.txt"
  echo 'RELEASE-BASH-REFUSED-ON-CLEARANCE'
  exit 1
fi

# Packed from the release publish, so the installer tests install the bytes that ship.
pack_log=".work/suite/$prefix-testpack.log"
if ! pwsh -NoProfile -File "$windows\\build\\New-Release.ps1" -TestPackOnly -FromReleasePublish > "$pack_log" 2>&1; then
  tail -20 "$pack_log"
  echo 'RELEASE-BASH-ABORTED-ON-TEST-PACK'
  exit 1
fi
grep -E '^vpk pack of .* took' "$pack_log"

n=1
while [ "$n" -le "$runs" ]; do
  tag="$prefix-$n"
  echo "=== RELEASE RUN $tag starting $(date +%H:%M:%S) ==="

  pwsh -NoProfile -File "$windows\\build\\Get-ClearanceSnapshot.ps1" -Tag "$tag-before" >/dev/null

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

  log=".work/suite/$tag.log"
  # The run writes to a file and this script waits for its process, never for the end of
  # a pipe; see Invoke-OrdinaryGate.ps1. `tail --pid` copies the log out and stops when
  # the run has ended.
  : > "$log"
  BROWSERAI_RELEASE_RUN=1 BROWSERAI_DRIVE_CASE=lower dotnet test "$forced/BrowserAI.slnx" > "$log" 2>&1 &
  run=$!
  tail -n +1 -f --pid="$run" "$log"
  wait "$run"
  cat .work/suite-coverage.txt >> "$log" 2>/dev/null
  said=$(copy_kept "$tag" "$kept_before")
  printf '%s\n' "$said"
  printf '%s\n' "$said" >> "$log"

  pwsh -NoProfile -File "$windows\\build\\Get-ClearanceSnapshot.ps1" -Tag "$tag-after" >/dev/null

  if ! diff -q ".work/clearance/$tag-before.txt" ".work/clearance/$tag-after.txt" >/dev/null; then
    echo "=== CLEARANCE DIFF ON $tag - STOPPING ==="
    diff ".work/clearance/$tag-before.txt" ".work/clearance/$tag-after.txt"
    echo 'RELEASE-BASH-ABORTED-ON-CLEARANCE'
    exit 1
  fi

  echo "=== RELEASE RUN $tag done $(date +%H:%M:%S), clearance clean ==="
  n=$((n + 1))
done

echo 'RELEASE-BASH-DONE'
