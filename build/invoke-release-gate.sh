#!/usr/bin/env bash
# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
#
# The Git Bash half of the RELEASE gate: three full runs under
# BROWSERAI_RELEASE_RUN, each forcing a LOWER-case drive letter and declaring it.
#
# internals/RELEASING.md item 8 owns when this is run; internals/TESTING.md owns how. It is
# invoke-ordinary-gate.sh three times with the release variable set, and the two
# differences are the whole point:
#
#   - THREE RUNS, because the repetition buys the flake that appears once in
#     three. That is how the probe-report race was found on 2026-08-19. On an
#     intermediate batch it buys nothing, which is why the ordinary gate is a
#     separate file and not a switch.
#   - BROWSERAI_RELEASE_RUN=1, which turns every capability skip into a failure
#     and makes a filtered run refuse itself from the session hook.
#
# NOT THE SHARED WRAPPER AGENTS.md FORBIDS, for the reason the ordinary half
# gives: the PowerShell half forces the other spelling and is a different
# instrument, and nothing here stands in for it.
#
# IT STOPS ON THE FIRST CLEARANCE DIFFERENCE and does not run the rest: a run
# that disturbed the maintainer's Add/Remove entry, registration or Start Menu
# shortcut is a run whose successors would be measuring a changed machine.
#
# Usage: build/invoke-release-gate.sh [runs] [prefix]
set -u

runs="${1:-3}"
prefix="${2:-rel-bash}"
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
root=$(cd "$here/.." && pwd)
cd "$root" || exit 1

# The forced spelling, as an argument and not a `cd` -- see
# invoke-ordinary-gate.sh for why that is the only place it can be forced.
forced=$(cygpath -m "$root")
forced="$(printf %s "${forced:0:1}" | tr 'A-Z' 'a-z')${forced:1}"
windows=$(cygpath -w "$root")

mkdir -p .work/suite

# EVERY FOLDER UNDER .work/kept GOES INTO EACH RUN'S RECORDS, BESIDE ITS LOG -- 119, the
# maintainer's words verbatim: "119 your recommendation". See Invoke-OrdinaryGate.ps1:
# after each run and before its clearance comparison, each one is copied into
# .work/suite/<tag>-kept, made fresh for the run, and named in the run's log and in this
# driver's output, with whether that run kept it. A folder the first run kept is copied
# again by the second and the third, which name it as kept before them.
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

# THE INSTALLER LOCK, BEFORE THE FIRST CLEARANCE SNAPSHOT AND LET GO AFTER THE
# LAST -- Q291, the maintainer's words verbatim: "Q291 a". The suite takes
# .work/installer.lock itself when a session starts; this driver takes it first,
# for the Windows pid of this bash process, which lives for the whole gate, and
# declares the token so the test host it starts finds the holder it was told
# about instead of waiting for it. A live holder is waited for, and a gate that
# could not take it runs nothing. The trap lets it go on every way out.
winpid=$(cat /proc/$$/winpid)
token=$(pwsh -NoProfile -File "$windows\\build\\InstallerLock.ps1" -Take -HolderPid "$winpid") || {
  echo 'RELEASE-BASH-ABORTED-ON-LOCK'
  exit 1
}
export BROWSERAI_INSTALLER_LOCK_HELD="$token"
trap 'pwsh -NoProfile -File "$windows\\build\\InstallerLock.ps1" -Release -HolderPid "$winpid" >/dev/null 2>&1' EXIT
echo "installer lock held: $token"

# A MACHINE THAT IS NOT CLEAN RUNS NOTHING -- 212 c, the maintainer's words verbatim:
# "212 c". See Invoke-OrdinaryGate.ps1. One snapshot before the test pack, under the
# gate's own prefix; each run still takes its own before and after. A reading it flags
# as one that must be absent stops the gate with the command that removes it.
pwsh -NoProfile -File "$windows\\build\\Get-ClearanceSnapshot.ps1" -Tag "$prefix-before" >/dev/null
if grep -q -E '<<< MUST BE ABSENT|^[[:space:]]+remove with: ' ".work/clearance/$prefix-before.txt"; then
  echo "=== CLEARANCE BEFORE $prefix FLAGS WHAT MUST BE ABSENT - NOTHING RUNS ==="
  grep -E '<<< MUST BE ABSENT|^[[:space:]]+remove with: ' ".work/clearance/$prefix-before.txt"
  echo 'RELEASE-BASH-REFUSED-ON-CLEARANCE'
  exit 1
fi

# THE SUITE'S INSTALLER, PACKED FROM THIS TREE UNDER THE LOCK AND BEFORE THE FIRST
# RUN -- Q287, the maintainer's words verbatim: "Q287 a". See
# Invoke-OrdinaryGate.ps1: New-Release.ps1 -TestPackOnly packs Releases/test-pack
# from the publish this run tests (two until 2026-10-08) and touches nothing a release is made of.
# Publish the slice before starting a gate (both slices until 2026-10-08): this reads it and does not make it.
# FROM THE RELEASE PUBLISH, -FromReleasePublish -- Q305, 2026-09-25, the maintainer's
# words: "Q305 a". See Invoke-ReleaseGate.ps1: a release gate packs the suite's
# installer from artifacts/publish-release, the bytes the release ships.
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

  # The kept folders there before the run, and the run's copy of them made fresh, 119.
  kept_before=$(kept_names)
  rm -rf -- ".work/suite/$tag-kept"

  log=".work/suite/$tag.log"
  # THE RUN WRITES TO A FILE, AND THIS DRIVER WAITS FOR THE RUN'S PROCESS -- 64 c, the
  # maintainer's words verbatim: "64 c now". Until 2026-10-11 a run was read through a
  # pipe into tee, and a pipe ends only once every process holding its write end has
  # closed it. Twice that day a frozen child of a test host held it after the run had
  # printed its summary, a suspended git (pid 102292) and a suspended cmd.exe (pid
  # 23920), and the driver waited on them with nothing in any log to say why. The run's
  # output is a FILE now, which a child that inherits it cannot hold anybody up with;
  # the driver waits for the run's own process, and `tail --pid` copies the log into the
  # driver's output as it grows and stops once that process has gone. GateDriverTests
  # runs each driver against a run that leaves such a child behind.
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
