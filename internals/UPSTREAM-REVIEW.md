<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# Reviewing an upstream version bump

**Read this before editing [`upstream-review.json`](../upstream-review.json).** This is the procedure that file's failure is asking you to run.

## Why this exists

Every dependency floats to latest at build time ([DECISIONS → Versioning policy](DECISIONS.md#versioning-policy-everything-floats-the-build-freezes-it)). Our suite going green after a bump means **our assumptions still hold**. It cannot mean **we noticed what upstream learned**.

The golden `tools/list` snapshot catches surface changes -- a new tool, a renamed one, a changed schema. It is blind to:

- behaviour changes behind an identical schema
- a new or renamed **config key** -- and `loadConfig` is a bare `JSON.parse` with no schema validation, so a renamed key is discarded in silence
- a changed **default** (this is the `channel: "chrome"` class of failure)
- a fixed bug that changes response shape
- a new capability worth enabling, or worth deliberately declining

So the marker gates adoption. When the build resolves a version newer than the reviewed one, the marker test fails and [the release gate](TESTING.md#the-release-gate) cannot pass.

**This is now a proof, not a speed bump.** An earlier design gated the marker behind a human approval prompt; it was abandoned on 2026-08-15 after measurement showed it inert against delegated agents and, against a human, evidence only that someone clicked. [The gate is mechanical](TESTING.md#the-upstream-review-gate): four snapshots -- `tools/list`, `--help`, `config.d.ts`, `browsers.json` -- are regenerated from the resolved payload and diffed, the suite runs in full, and the marker entry must adjudicate every snapshot that changed and answer every manual re-verification row by name. **A review that ignores what the build observed fails the build.** What is left to a person is judgement -- whether a change touches an abstraction of ours -- not vigilance.

## What a review consists of

Read these, in this order. The first two carry most of the value.

| Read | Catches |
|---|---|
| `git diff <old>..<new> -- tests/` in the upstream repo | **What upstream now asserts.** Better signal than the changelog -- tests are executable, changelogs are editorial. This is the whole point of the exercise |
| `git diff <old>..<new> -- config.d.ts` (`@playwright/mcp`) | Renamed or removed config keys. **Highest-value diff of the set**, because this failure is silent by construction |
| `browsers.json` | A moved browser revision. **Nothing in the payload changes** -- browsers are [provisioned on first run](ARCHITECTURE.md#the-runtime-it-ships), not built into the installer -- but every machine re-downloads **331.1 MB** and re-extracts 685.48 MiB. *Corrected 2026-12-21 (previously "re-downloads **217.6 MB** and re-extracts 454.15 MiB"), both re-measured that day at chromium 1259.* *Corrected 2026-11-17 (previously "re-downloads **208.8 MB** and re-extracts 440.61 MiB"), both re-measured that day at chromium 1254.* *Corrected 2026-10-03 (previously "re-downloads **207.3 MB** and re-extracts 437.24 MiB"), both re-measured that day at chromium 1247.* *Corrected 2026-09-17 (previously "every machine re-downloads **203.8 MB** and re-extracts 433 MiB"), both re-measured 2026-09-16 at chromium 1244.* **Updated 2026-08-17 (previously "and the old revision sits on disk until something prunes it").** `RevisionPrune` does, on the next successful provision -- so the cost of a moved revision is the download, and the one to state in the release notes is that a **rollback** re-downloads too. (This row previously said "~700 MB", which was MiB-on-disk for *both* browsers back when the payload carried them.) |
| CLI surface: `--help` on old vs. new | Flags that vanished. This is the `--output-mode` class |
| Release notes / changelog | Intent and rationale the diffs do not carry |
| For `ModelContextProtocol`: `Directory.Packages.props` | Whether the SDK changed *its own* test framework. `Verified 2026-08-14 @ 2.2.0`: `xunit.v3`. We are on TUnit deliberately, and a move upstream is worth knowing about |
| **[`internals/kb/`](kb/README.md) → [Re-verification index](kb/re-verification.md)** | **Measured facts this project depends on that a bump can silently invalidate.** Work the table top-down; the first three each falsify a design decision if they move. Each row links to the article that established it. This is the half of the review that catches "upstream did not change its surface, it changed its behaviour" |

**One specific thing to watch in the `playwright-core` diff.** Upstream passes `["chrome-win"]` to the `winldd` dependency check while Chromium extracts to `chrome-win64`, so for Chromium the check is a **permanent no-op**. `Verified 2026-08-15 @ playwright-core 1.63.0-alpha-2026-08-05`. If that one-character mismatch is ever fixed, Chromium starts validating its binaries **on every cold start**, cached for 30 days -- Firefox's measured figures for the same check are 39 binaries and +329 ms, and Chromium's own count is unmeasurable while the check does not run *(corrected 2026-08-19, previously "**39 binaries on every cold start** -- +329 ms", which asserted Firefox's measurement of Chromium)* -- and a bug fix upstream arrives here as a latency regression with nothing announcing it. The check is [re-verification row 10](kb/re-verification.md); this paragraph is why that row exists. *Corrected 2026-12-26 @ `playwright-core` 1.67.0-alpha-2026-12-17 (previously "**One specific thing to watch**", for as long as the mismatch stood):* upstream took the check away instead of mending it. Chromium's registry entries carry no host validation since 1.67, so nothing is checked on a cold start and there is nothing left to be switched on by a one-character fix. What to watch for is a `_validateHostRequirements` coming back on them.

## What to write down

Update the entry in [`upstream-review.json`](../upstream-review.json):

- `reviewed` -- the version you actually reviewed, matching what the build resolved
- `date` -- today, ISO 8601
- `snapshots` -- one line per golden snapshot, `unchanged` or `changed` and the adjudication
- `notes` -- **not optional.** What changed, what was adopted, and **what was explicitly declined and why**

⚠️ **And, since 2026-08-26, a verdict for every tool the `tools-list.json` diff added, in [`tool-verdicts.json`](../tool-verdicts.json).** BrowserAI **denies by default**, so a new tool with no row is a tool no call can reach -- `ToolVerdictTests` is red until one exists, in both directions, and a tool upstream *removed* needs its row deleted with a note saying what went. A `deny` needs the reason a caller will read, because that `why` **is** the refusal. This is the same principle as the line below: *a decline with a reason is worth as much as an adoption*, applied one tool at a time.

And answer the manual re-verification rows the bump put in question, in the block the next section describes.

A decline with a reason is worth as much as an adoption: it stops the same question being re-litigated at the next bump. An empty note is a review that did not happen, and it is visible as such in the diff.

If the review surfaces work that is settled in intent but not yet done, it belongs in [`TODO.md`](../TODO.md). If it surfaces a new failure mode, it belongs in the plan's [hazard index](HAZARDS.md#hazard-index), and the fact behind it in the [`internals/kb/`](kb/README.md) article that owns the topic -- that list is what a reviewer checks the implementation against, and it says plainly: *if you find a new hazard, add it here*.

**If a re-verification comes back different, update the [`internals/kb/`](kb/README.md) article that carries the fact by re-running the measurement -- never by reasoning.** An entry whose number was adjusted to match an expectation reads identically to one that was measured, which makes it worse than no entry at all. If a check is owed and has not been run, mark it `[STALE]` and say so; a gap that announces itself is recoverable, a confident wrong number is not.

## The manual re-verification rows

A row of [the index](kb/re-verification.md) whose **`Automated by`** cell says *manual* leaves something to a person. Every such row has one answer in the block `reverification` of [`upstream-review.json`](../upstream-review.json), beside the entries and not inside them, because one row can rest on several upstreams. `at` in an answer names each thing the row rests on, with the version the answer was established at. A name there is an entry of this file, spelled as it is there, or one of the list `ThingsNoEntryReviews` in `UpstreamReviewTests`; the test refuses any other, because it would compare a misspelt one with nothing.

**To see which rows a bump puts in question, set `reviewed` and run `UpstreamReviewTests`.** The failure names every row that rests on the upstream you moved and no other. Each of them then gets one of these:

| What you did | What you write |
|---|---|
| Ran it again | The row's answer anew: `outcome` `run`, `date`, `at`, and in `says` what came out. A fact that came out different is corrected in its article and its row as well |
| Showed that nothing it rests on moved | The row's number in one line of `carried_over`: `upstream`, `from`, `to`, `proof` and `rows`. The row keeps its answer, `run` with the version it was run at, and there is no outcome *carried*. One proof answers every row it holds for. Proof is a file or a function that is byte for byte the same in both versions, or a diff that does not touch it. That it looks unlikely to have moved is no proof |
| Neither | `outcome` `not reached`, with `last` for when it was last run, `says` for why not now, and `needs` for what it takes. Its `at` holds the versions of the day it was not reached, so it has no run to carry over and is answered anew at every bump |

**`from` is the version the row was last answered at, and the test refuses any other.** At the second bump in a row the comparison is therefore between the version somebody ran and the newest one, and a row is never carried in small steps that nobody added up. Replace the line of the last bump; do not put a second one beside it. When a row is run again its number leaves the list.

A new manual row needs its answer in the same commit, and a row that a test takes over loses its answer.

⚠️ **Nothing goes red when Windows, Claude Code, Codex or the .NET SDK moves**, because no entry of this file reviews them. Their versions stand in `at`. When one of them has moved, search the block for its name and answer those rows the same way: the answer anew, since `carried_over` takes only the upstreams this file has.

The first pass over all of them was taken on 2026-12-25 and 2026-12-26, with [its evidence](evidence/2026-12-25-reverify/README.md).

## If the diff is large

A big upstream jump is not a reason to skip the review; it is the reason the review exists. Split it: bump to an intermediate version, review, land it green, then bump again. Adopting several versions in one step and reviewing none of them is the exact state this file was built to prevent.

## If a change breaks us

**Fix forward. Do not pin back.** The response to a breaking upstream change is to make the newest version work -- that is [rule 4](DECISIONS.md#the-five-rules-that-make-floating-safe) of the versioning policy, and "pin it back for now" is the failure the policy exists to prevent. A red suite blocks the *release*, never the *update*.
