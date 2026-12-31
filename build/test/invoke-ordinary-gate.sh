#!/usr/bin/env bash
# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
#
# The Git Bash half of the ordinary gate: one full run of the suite with a lower-case
# drive letter. Invoke-OrdinaryGate.ps1 is the other half and gives the reasons; this
# script forces and declares its own spelling, `lower`.
#
# BROWSERAI_RELEASE_RUN stays unset here: invoke-release-gate.sh is the release's.
#
# Start it detached, and read its log for the `starting` line before waiting on it:
#   nohup bash build/test/invoke-ordinary-gate.sh > <log> 2>&1 </dev/null &
# Publish the program first: this script packs and tests a publish and makes none.
#
# Usage: build/test/invoke-ordinary-gate.sh [tag]
set -u

tag="${1:-ord-bash-1}"
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
root=$(cd "$here/../.." && pwd)
cd "$root" || exit 1

# Forced in an argument. Git Bash rewrites the path of a command and of a `cd` to the
# spelling Windows gives, and leaves an argument alone.
forced=$(cygpath -m "$root")
forced="$(printf %s "${forced:0:1}" | tr 'A-Z' 'a-z')${forced:1}"
windows=$(cygpath -w "$root")

mkdir -p .work/suite

# The scratch folders of red tests; see Invoke-OrdinaryGate.ps1.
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

echo "=== ORDINARY RUN $tag starting $(date +%H:%M:%S) ==="

# The installer lock, held for the whole gate by this bash process under its Windows
# pid. The trap lets it go on every way out.
winpid=$(cat /proc/$$/winpid)
token=$(pwsh -NoProfile -File "$windows\\build\\test\\InstallerLock.ps1" -Take -HolderPid "$winpid") || {
  echo 'ORDINARY-BASH-ABORTED-ON-LOCK'
  exit 1
}
export BROWSERAI_INSTALLER_LOCK_HELD="$token"
trap 'pwsh -NoProfile -File "$windows\\build\\test\\InstallerLock.ps1" -Release -HolderPid "$winpid" >/dev/null 2>&1' EXIT
echo "installer lock held: $token"

# A PC with something left on it runs nothing; see Invoke-OrdinaryGate.ps1.
if ! cleared "$tag"; then
  echo 'ORDINARY-BASH-REFUSED-ON-CLEARANCE'
  exit 1
fi

# The installer tests install Releases/test-pack, packed from the publish this run
# tests.
pack_log=".work/suite/$tag-testpack.log"
if ! pwsh -NoProfile -File "$windows\\build\\release\\New-Release.ps1" -TestPackOnly > "$pack_log" 2>&1; then
  tail -20 "$pack_log"
  echo 'ORDINARY-BASH-ABORTED-ON-TEST-PACK'
  exit 1
fi
grep -E '^vpk pack of .* took' "$pack_log"

# A test host that has printed its summary can still hold files open.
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
  echo 'ORDINARY-BASH-ABORTED-ON-COVERAGE'
  exit 1
fi

log=".work/suite/$tag.log"
# The run writes to a file and this script waits for its process, never for the end of
# a pipe; see Invoke-OrdinaryGate.ps1. `tail --pid` copies the log out and stops when
# the run has ended.
: > "$log"
BROWSERAI_DRIVE_CASE=lower dotnet test "$forced/BrowserAI.slnx" > "$log" 2>&1 &
run=$!
tail -n +1 -f --pid="$run" "$log"
wait "$run"
ended=$?
stopped=()

# The coverage block never reaches the output of `dotnet test`, so it is appended.
cat .work/suite-coverage.txt >> "$log" 2>/dev/null
# What was slow and still green stands in the block. It is shown here too, because nobody opens the
# log of a green run. No run is red because of it.
grep -aE '^  (asked again|longest waits|grew most) ' .work/suite-coverage.txt 2>/dev/null
said=$(copy_kept "$tag" "$kept_before")
printf '%s\n' "$said"
printf '%s\n' "$said" >> "$log"

# Whatever the run did, its records are kept and the PC is looked at first.
if [ "$ended" -ne 0 ]; then
  echo "=== ORDINARY RUN $tag FAILED: dotnet test ended with exit code $ended ==="
  stopped+=('ORDINARY-BASH-FAILED')
elif ! grep -aqE '^  filter +FULL RUN ' .work/suite-coverage.txt 2>/dev/null; then
  # Also for the block of a test host that a test started, which ran one test; see
  # Invoke-OrdinaryGate.ps1.
  echo "=== ORDINARY RUN $tag FAILED: it left no coverage block of a whole run ==="
  stopped+=('ORDINARY-BASH-FAILED')
fi
unchanged "$tag" || stopped+=('ORDINARY-BASH-ABORTED-ON-CLEARANCE')

if [ "${#stopped[@]}" -gt 0 ]; then
  printf '%s\n' "${stopped[@]}"
  exit 1
fi

echo "=== ORDINARY RUN $tag done $(date +%H:%M:%S), clearance clean ==="
echo 'ORDINARY-BASH-DONE'
