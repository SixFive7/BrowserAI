<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../README.md) / [Internals](README.md)

# Making a release

This page is the checklist for a release of BrowserAI, in the order in which it is done.

Only the owner decides that there is a release. He says when to start one, and nothing leaves this PC before he gave his go in step 6. An AI agent may point out that it is a good moment, and does not start.

| Step | What | Can it be undone? |
|---|---|---|
| [1](#1-check-the-dependencies) | Check the dependencies, on the day of the release | Yes |
| [2](#2-stamp-and-seal-the-changelog) | Stamp and seal the changelog, in one commit | Yes |
| [3](#3-tag-it-here-only) | Tag that commit, on this PC only | Yes |
| [4](#4-publish-the-program-and-pack-it) | Publish the program and pack it | Yes |
| [5](#5-test-six-times) | Six full runs of the tests, three from each shell | Yes |
| [6](#6-get-the-owners-go) | The owner reads the text and gives his go | Yes |
| [7](#7-push-and-publish) | Push, publish, and read the update feed | **No** |
| [8](#8-write-down-what-follows) | Write down what follows | Yes |

The tests run last because they test what ships: the program of the tagged commit, with its version, its changelog and its links.

**Steps 1 to 7 fall on one day.** The date in the changelog, the day of the dependency check and the day of publication are the same day, by the clock of this PC. The six runs take one to two and a half hours together. When that does not fit before midnight, wait for midnight and take the check and the stamp on the new day.

Do nothing else on this PC while the tests run.

## 1. Check the dependencies

A release contains the newest version of everything. `build/release/New-Release.ps1` refuses to pack when [`upstream/check.json`](../upstream/check.json) does not carry today's date or says of any row that there is something newer. It also refuses a row whose two versions differ, whatever the row says.

- [ ] **Look up every row** of `upstream/check.json`, those under `resolved` and the one under `vendored`, in the way its `how` says. Write down what you found, and set `lastChecked` to today. The scripts believe that date: they cannot see whether anybody looked.
- [ ] **Take what is newer**, through [the review](upstream-review.md). SQLite is not an upstream that floats: follow the `how` of its own row. Leaving a dependency behind is for the owner to decide, never for an agent.
- [ ] **Resolve everything once more.**

  ```powershell
  dotnet restore BrowserAI.slnx --force-evaluate
  dotnet restore BrowserAI.slnx --locked-mode
  pwsh -File build/payload/Build-Payload.ps1
  git status --short
  ```

  The first command takes the newest packages and the second checks the lock files. The second one alone looks as if it did the same and changes nothing. When a lock file moved, review what moved before you go on.
- [ ] **No tool that a running conversation can call has lost its name.** Claude Code and Codex keep the tool list of the start of a conversation, over an update too. To rename a tool of ours, let the old name work for one release. A new tool is always safe.
- [ ] **When the browsers moved**, the preamble of the changelog says how much each user downloads, and that going back to the version before downloads again.
- [ ] Commit all of it, with the drift check.

## 2. Stamp and seal the changelog

- [ ] **Read `## [Unreleased]` in [`CHANGELOG.md`](../CHANGELOG.md) as a user would.** Every entry there is one that a user notices or has to know. An entry has one icon of the table at the top, a bold headline of one sentence, and the details behind it.
- [ ] **Write the preamble**: a few sentences above the first group that say to somebody who never saw this repository what is new and what they have to do. It opens the text of the release on GitHub.
- [ ] **Choose the number** by semantic versioning, higher than every version that was ever published.
- [ ] **Stamp it.** The first command prints the section and refuses an empty one. The second puts the section under the version, dated today.

  ```powershell
  pwsh -File build/release/Get-ReleaseNotes.ps1
  pwsh -File build/release/Get-ReleaseNotes.ps1 -StampVersion 2.2.0
  ```

- [ ] **Seal it.** A published section does not change any more, and `AppendOnlyRecordTests` holds that by the length and the hashes of each. Add a line for the new version to its table `Sealed`: copy the one above it, change the version, and run the test. Its message holds the right line.
- [ ] **Commit the stamp and the seal together.** The date is inside what is sealed, so one without the other is red.
- [ ] **Run the tests that read the changelog** and not the whole suite, so that a mistake shows now and not in the first of six runs: `ChangelogTests`, `ChangelogPageTests`, `AppendOnlyRecordTests` and `DocumentationLinkTests`. One link test stays red until the tag of step 3 is there.

## 3. Tag it, here only

- [ ] `git tag v2.2.0` on the commit of step 2. **Do not push it yet.**
- [ ] `git describe --tags --long` ends in `-0-g` and the commit, and nothing is uncommitted: `git status --short` is empty.

The version of the program comes from this tag. Without it the build makes something like `2.1.1-alpha.0.7`, which the release script refuses.

## 4. Publish the program and pack it

- [ ] **Publish the program that the tests drive.**

  ```powershell
  dotnet publish src/BrowserAI/BrowserAI.csproj -c Release -r win-x64 --self-contained
  ```

- [ ] **Empty the feed of the last pack.** In `Releases` delete `*.nupkg`, `releases.win.json`, `RELEASES` and `assets.win.json`. Keep the folders `archive` and `test-pack`.
- [ ] **Pack.**

  ```powershell
  pwsh -File build/release/New-Release.ps1
  ```

- [ ] **Read what it says.** It ends with the three files to publish and the `gh release create` line for step 7, complete.
- [ ] **Look at the text of the release** in a browser. PowerShell makes the page on this PC. GitHub could show it to the letter, but would get the text before the owner gave his go.

  ```powershell
  (ConvertFrom-Markdown Releases/archive/BrowserAI-2.2.0-manifest/BrowserAI-2.2.0-release-body.md).Html | Set-Content .work/release-body.html
  ```

- [ ] **Have somebody else read that text**, a person or a fresh agent, for what a stranger does not understand and for sentences that sound like a machine.

`New-Release.ps1` publishes the program a second time, into `artifacts`, and packs that one. It stops when:

- a dependency was not checked today, or is behind;
- `vpk` and the library Velopack are not the same version;
- there is no tag, or the version is not a plain `major.minor.patch`;
- the feed in `Releases` holds this version, a higher one or a pre-release, or `Releases/archive` holds the package of a higher one;
- `origin` has the tag of this version or of a higher one, because then that version is published, or `origin` could not be asked;
- the native compiler did not run, or said that something will always fail;
- the program calls itself anything but exactly the version;
- a file of the release changed while the test pack was made beside it.

What it leaves in `Releases`:

| File | What it is | Published |
|---|---|---|
| `BrowserAI.exe` | The installer | Yes |
| `BrowserAI.app-<version>-full.nupkg` | The package that an installed BrowserAI updates with | Yes |
| `releases.win.json` | The feed: which version is the newest | Yes |
| `BrowserAI.zip`, `RELEASES`, `assets.win.json` | What `vpk` makes as well | No |
| `archive` | A copy of the package of every release | No, keep it |
| `archive\BrowserAI-<version>-manifest` | What the release was made from: the lock files, Playwright's list of browsers, the tool verdicts, the source of SQLite. The text of the release is in it too | Only the text. Step 8 commits the rest |
| `archive\BrowserAI-<version>-times.tsv` | The best time of each test in the six runs, for the next release to compare with. They are this PC's times | No, keep it |
| `test-pack` | The copy that the tests install | Never |

An update is always the full package. There is no package with differences only: a user can be several versions behind, and the full one always works.

## 5. Test six times

- [ ] Three runs from PowerShell, and after those three from Git Bash. Never both at the same time.

  ```powershell
  $null = New-Item -ItemType Directory -Force .work/suite
  Start-Process pwsh -WindowStyle Hidden -ArgumentList '-NoProfile','-File','build/release/Invoke-ReleaseGate.ps1' -RedirectStandardOutput .work/suite/rel-ps-driver.log
  ```

  ```bash
  mkdir -p .work/suite
  nohup bash build/release/invoke-release-gate.sh > .work/suite/rel-bash-driver.log 2>&1 </dev/null &
  ```

- [ ] The last line of the two driver logs is `RELEASE-PS-DONE` and `RELEASE-BASH-DONE`. Any other last line means that something is wrong, and [the lines above it](testing.md#how-to-run-the-suite) say what. A red run ends the three.
- [ ] In each of the six logs, `.work/suite/rel-ps-1.log` and so on, **nothing failed and nothing was skipped**.
- [ ] In each of them the row `release cut` says `THE CUT`, with the same tag and commit in all six, and the row `drive letter` says `UPPER` three times and `LOWER` three times.
- [ ] Run `pwsh -File build/release/Test-ReleaseRuns.ps1`. It counts the six, and names the tests that took longer than in the release before. **Say in one sentence why each of its first rows is there**, and the same for the first rows of `asked again` and `longest waits` in the logs. A row that nobody can explain is a slow program until somebody looked.

[How to read a run](testing.md#what-a-run-says-about-itself) explains those rows. Three runs of a kind find a fault that shows up once in a few runs.

A release run is stricter than an ordinary one. Anything that would be skipped fails, a run with a filter is refused, and `ReleaseCutTests` fails unless all of this is so:

- the tag at the commit is the newest version of the changelog, `## [Unreleased]` is empty, and nothing is uncommitted;
- the changelog and the drift check carry the same day;
- the tests, the published program and the packed program were all built as that version, and both programs carry this very changelog.

Each green run gets a line in `.work/suite/release-runs.txt`, with its commit, its shell, its counts, the digest of each of the three files to publish in `Releases` and the name of the file with the times of its tests, and step 7 counts them before it pushes. A second pack makes another program, also of the same commit, and needs six runs of its own. No test sees whether anybody really looked at the dependencies.

## 6. Get the owner's go

- [ ] Give the owner the text of the release, what it changes for users, what the runs said, and what is not sure. He can read the text while the tests run.
- [ ] Wait for his go. Green tests mean that it may be released, not that it is.

When his answer comes on another day, [start again after the stamp](#start-again-after-the-stamp), for that day's check and date.

## 7. Push and publish

From here nothing can be taken back.

- [ ] Push the commit, and then the tag. The first command counts the runs of step 5, and nothing is pushed when this commit and the three files to publish do not have three green ones from each shell.

  ```powershell
  pwsh -File build/release/Test-ReleaseRuns.ps1 && git push origin master && git push origin v2.2.0
  ```

- [ ] Publish, with the line that `New-Release.ps1` printed: three files and no more.

  ```powershell
  gh release create v2.2.0 --verify-tag --title 2.2.0 `
    --notes-file Releases/archive/BrowserAI-2.2.0-manifest/BrowserAI-2.2.0-release-body.md `
    Releases/BrowserAI.exe Releases/BrowserAI.app-2.2.0-full.nupkg Releases/releases.win.json
  ```

  Never use `vpk upload`: it uploads files of its own choice.
- [ ] **Read the feed until it names the new version.** GitHub can serve the old one for some minutes, with status 200, so look at the text and not at the status.

  ```bash
  curl -sL https://github.com/SixFive7/BrowserAI/releases/latest/download/releases.win.json
  ```

- [ ] `gh release view v2.2.0` shows three files, no draft and no pre-release, and `gh release list` calls it `Latest`. Installed copies ask for the release that carries that mark.
- [ ] Look at the release's page on GitHub. When it shows something of the text wrongly, `gh release edit v2.2.0 --notes-file <file>` replaces the text and nothing else.

## 8. Write down what follows

- [ ] **Commit what the release was made from**, in [`internals/releases`](releases), one folder for each version. In PowerShell:

  ```powershell
  $null = New-Item -ItemType Directory internals/releases/2.2.0
  Copy-Item Releases/archive/BrowserAI-2.2.0-manifest/*.json internals/releases/2.2.0
  ```

  Twelve files. The text of the release stays out: GitHub shows it, and the changelog holds it. The commit is pushed without a new tag.
- [ ] **Keep `Releases/archive`.** Git ignores it.
- [ ] **Correct the pages that name a version of this program.** The sizes of the browser downloads go with [the review](upstream-review.md) that brings the new browsers.
- [ ] **Put what you found on the way** in [`TODO.md`](../TODO.md) or [the hazards](hazards.md), and correct this page where it was wrong.

## When something is red

Before step 7 everything can be done again. A red test is never run again until it is green: find out why.

1. Stop. Save the log of the run; its driver kept the folders of the failing tests in `.work/suite/<run>-kept`.
2. Find the cause, and write the test that shows it.
3. [Start again after the stamp](#start-again-after-the-stamp), with the repair as its second step.

## Start again after the stamp

For a repair, and for a release that did not go out on the day of its stamp. The stamp has a date, and the tag, the package and the six runs belong to one commit, so all of them are made again. The version stays the same, because nobody got it.

1. **Take the stamp and the seal back out**: `git revert --no-edit v2.2.0`, or the commit of step 2 when it has no tag yet. The entries are then under `## [Unreleased]` again. Without this there is nothing to stamp.
2. **When a test was red, repair what it found**, and test that as any other change. Its entry goes under `## [Unreleased]`.
3. **[Step 1](#1-check-the-dependencies) and [Step 2](#2-stamp-and-seal-the-changelog) again**, with the check and the date of today, and the same version.
4. **Move the tag** in [Step 3](#3-tag-it-here-only): `git tag -f v2.2.0`. That is allowed because it was never pushed.
5. **[Step 4](#4-publish-the-program-and-pack-it) again**, all of it. Delete the four kinds of files there again, or the script refuses to pack one version twice. The package in `Releases/archive` can stay: as long as the tag is not pushed, the new one takes its place.
6. **[Step 5](#5-test-six-times) again, all six runs.** A run counts only for its own commit and its own package.
7. **[Step 6](#6-get-the-owners-go) again.** Tell the owner on which day you will ask, so that his answer can come on that same day.

## What can never be taken back

- **A pushed tag is never deleted.** Without its tag, GitHub turns a release into a draft, and every installed copy that looks for an update gets a 404. A pushed tag is not moved either: the published text links to it.
- **A published version is never replaced and never lowered.** An installed copy only goes up, and an older browser throws away a profile that a newer one wrote, with the logins in it. A bad release is followed by a better one with a higher number. To give users older code back, release that code under a higher number, with the browsers of the newer version.
- **The mark `Latest` stays on the newest release.** Giving it to an older one does nothing for whoever already updated.
- **The name `BrowserAI.app` and the address of the feed do not change.** Installed copies look there and nowhere else.
- **`Releases/archive` is never emptied.** It holds the only copies of the packages beside GitHub's, and `build/release/Test-ReleaseVersion.ps1` reads in it, and in the tags at `origin`, which versions there were.

## Practising a release

Do this only when the owner asks for it, for instance after a change to one of the scripts. It takes about 35 minutes.

1. Make a copy: `git clone --local . <folder>`. The folder has to be **outside the user profile**, because some tests use the checkout as an example of a folder that is not in it. Do not use a worktree: it shares its tags with this checkout.
2. Copy `payload` and `Releases`, with `archive` and `test-pack`, into it.
3. Look at `lastChecked` in the `upstream/check.json` of the copy. When it is not today, do step 1 there first, or step 4 refuses to pack.
4. Do steps 2 to 4 there with version 9.9.8, also in the paths that hold the version, and one run from each shell. Not 9.9.9: a test updates a real install to a higher version of the same length, and there is none after it.

   ```powershell
   pwsh -File build/release/Invoke-ReleaseGate.ps1 -Runs 1 -Prefix rehearsal-ps
   ```

   ```bash
   bash build/release/invoke-release-gate.sh 1 rehearsal-bash
   ```

5. Push nothing from there, and delete the folder afterwards.

## The scripts

Each says at its top what it does and how it is called.

| Script | What it does |
|---|---|
| `build/release/Test-DriftCheck.ps1` | Refuses when the dependencies were not checked today or one is behind |
| `build/release/Get-ReleaseNotes.ps1` | Prints the unreleased section, and stamps it |
| `build/release/New-Release.ps1` | Publishes, checks and packs, with the scripts below |
| `build/release/Test-ReleaseVersion.ps1` | Refuses a version that is published, by its tag at `origin`, and one that is not higher than what the feed, the archive and those tags have |
| `build/release/Test-IlcFullPass.ps1` | Refuses a publish in which the native compiler did not run |
| `build/release/Test-ShippingFiles.ps1` | Refuses a test pack whose making changed a file of a release |
| `build/release/Write-ReleaseManifest.ps1` | Writes down what the release was made from |
| `build/release/New-ReleaseNotes.ps1` | Writes the text of the release from the changelog |
| `build/release/Set-UploadAssets.ps1` | Limits the list of `vpk` to the three files |
| `build/release/Get-PublishCommand.ps1` | Gives the line that publishes them |
| `build/release/Invoke-ReleaseGate.ps1`, `build/release/invoke-release-gate.sh` | Three runs of the tests each, with a line for every green one |
| `build/release/Get-PackageDigest.ps1` | Says which release is in `Releases`, for those lines and for the script below |
| `build/release/Test-ReleaseRuns.ps1` | Refuses a push while the commit and the files to publish do not have three green runs from each shell |
| `build/release/Compare-ReleaseTimes.ps1` | Names the tests that took longer than in the release before. The script above calls it, and it refuses nothing |

The picture that GitHub shows with a link to the repository is `assets/social-preview.png`. GitHub has no command for it: the owner uploads it in the settings of the repository when it changed.

---

[All of internals](README.md)
