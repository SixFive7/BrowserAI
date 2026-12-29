<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../README.md) / [Internals](README.md)

# Taking a new version of an upstream

This page says what to do when a program that BrowserAI builds on has a new version.

Every dependency floats to its newest version when something is built. Green tests then say that what we assumed still holds. They cannot say what changed that we did not know about: a new default, a renamed setting that is dropped in silence, a tool that does more than it did. So somebody reads each new version, and writes in [`upstream/upstream-review.json`](../upstream/upstream-review.json) what he found. Until that is done, `UpstreamReviewTests` is red and nothing can be released.

A red `UpstreamReviewTests` is therefore a review that has not been done. Never edit that file, or one in `upstream/snapshots/`, to get it green.

## Who has to look, and how you find out

| Program | You learn of a new version from | It is in `upstream/upstream-review.json` |
|---|---|---|
| `@playwright/mcp`, and `playwright-core` with the browsers it names | The daily look at [`upstream/check.json`](../upstream/check.json), and `build/payload/Build-Payload.ps1` | Yes |
| Node, RegisterAI | The same | Yes |
| `ModelContextProtocol`, Velopack | The daily look, and a restore with `--force-evaluate` | Yes |
| SQLite | The daily look, in its own row under `vendored` | No: its row in `upstream/check.json` says how to take it |
| Every other package, such as TUnit or an analyzer | A lock file that changes | No |
| Windows, .NET, Claude Code, Codex, DeepSeek Harness | **Nothing tells you** | No |

For the last row, look yourself when you notice that one of them moved, and do step 6 for it.

A newer version is information and not an order. The one exception is a newer Chromium: propose a release with it to the owner within a week, because users get a newer browser only with a newer BrowserAI.

## The steps

1. **Take the version.** For the payload: `pwsh -File build/payload/Build-Payload.ps1`. For a package: `dotnet restore BrowserAI.slnx --force-evaluate`. `playwright-core` is never taken by itself: it is the exact version that `@playwright/mcp` asks for. When the payload script stops because a package wants to run a script while it is installed, find out what that script does before you let it.

2. **Build, and read the difference.** The build makes the four files in `upstream/snapshots/` again from the payload and stops with the difference:

   | File | What a change in it means |
   |---|---|
   | `tools-list.json` | A tool or an argument that came, went or is described anew. BrowserAI hands all of this to an AI |
   | `cli-help.txt` | A switch of the command line that came or went |
   | `config-schema.d.ts` | A setting that was renamed or removed. **Read this one first**: the browser server reads its settings without checking them, so an old name is dropped without a word |
   | `browsers.json` | Another Chromium or Firefox. Every user downloads it, and going back downloads the old one again. Measure [the downloads](facts/playwright-files.md#the-first-download-of-each-browser) again and correct the totals there. Then `ProvisioningTests` and `UserPagesTests` name the code and the pages for users that still have the old size |

3. **Read what upstream says about it.** In this order, from the reviewed version to the new one:
   - the difference in their tests, which say what they now promise;
   - the difference in the code that BrowserAI depends on; the points in `upstream/upstream-review.json` name it;
   - the release notes, for the reason behind a change.

   Look for: a changed default, another form of an answer, a repaired fault for which we have a workaround, and something new that is worth having or has to be switched off.

4. **Judge the tools.** Every tool in `tools-list.json` has a row in [`tool-verdicts.json`](../tool-verdicts.json). A new tool without a row is refused, and `ToolVerdictTests` is red.
   - `allow` hands it to the AI. `deny` leaves it out of the list, and its `why` says for the next builder why it was judged so.
   - A `note` puts our own advice behind upstream's description. Read each existing note when its tool changed: no test sees that it no longer fits.
   - Take out the row of a tool that is gone.
   - The owner approves every new or changed verdict.

5. **Accept the snapshots**, when you have read them:

   ```powershell
   pwsh -File build/payload/Update-UpstreamSnapshots.ps1 -Accept
   ```

   `ModelSurfaceTests.EveryLoadBearingUpstreamPhraseSurvivesOurRewrite` is red when a sentence of upstream that an AI needs has gone from a description.

6. **Go through the facts.** Search [`internals/facts/`](facts/README.md) for every fact whose *Holds for* names the program, and do what its *Check again* says. [The index there](facts/README.md#when-a-program-gets-a-new-version) says which page is about which program, and what to do when a fact no longer holds. Do not change a fact by reasoning: check it, or leave the old version standing in it.

7. **Repair what broke**, in our code. A version is never held back to get round a problem: that is how a project comes to be years behind. When something cannot be repaired, the owner decides.

8. **Look at the licence.** `ThirdPartyNoticeTests` holds the names and versions in [`THIRD-PARTY-NOTICES.txt`](../THIRD-PARTY-NOTICES.txt) and on [the page about them](third-party.md). A new package is red there until somebody says how its licence ships. It does not see that the text of a licence changed.

9. **Write the review down**, as the next section says.

10. **Publish and run all tests** from both shells: [Testing](testing.md#how-to-run-the-suite).

## What to write in `upstream/upstream-review.json`

| Field | What goes in it |
|---|---|
| `reviewed` | The version you read. It has to be the one that the build took |
| `date` | Today: year, month, day, with hyphens |
| `snapshots` | On the entry of `@playwright/mcp` only. One line for each of the four files. It opens with `unchanged` or `changed`, and after `changed` it says what changed and what that means for us |
| `notes` | What is true now and what the next reader needs |

The points in `notes` are of four kinds:

- how we use this program, and what to read in a new version;
- **what we did not take, and why.** This is worth as much as what we did take: it keeps the next reader from asking the same question again;
- each workaround, with the test that shows when it can go;
- a known fault that we live with.

Rewrite a point when it changes, and take it out when it no longer holds. Do not put the story of this review below the last one: git has that.

What you decided to do and did not do goes in [`TODO.md`](../TODO.md). A new thing that can go wrong goes on [the page of hazards](hazards.md). What users notice goes in the changelog.

## When the step is large

Take it in parts: an intermediate version, its review, green tests, and then the next. Several versions at once that nobody read is what this page exists to prevent.

## What no test can see

The tests see that every snapshot has a line and that every tool has a row. They cannot see whether somebody read what the line is about. That is up to you.

---

[All of internals](README.md)
