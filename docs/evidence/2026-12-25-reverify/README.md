<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-25 - the first full pass over the manual re-verification rows

**What the answers in `reverification` of
[`upstream-review.json`](../../../upstream-review.json) were read out of.** Taken on
2026-12-25 and 2026-12-26 against the tree at `79f23a48`, its payload and a published
`BrowserAI.exe` built from it: `@playwright/mcp` **0.0.88**, `playwright-core`
**1.67.0-alpha-2026-12-17**, Chrome for Testing **160.0.8195.19** (`chromium-1259`),
Firefox **162.0** (`firefox-1588`), node **v26.15.1**, ModelContextProtocol **2.5.0**,
Velopack **1.2.161**, RegisterAI **0.4.0**, .NET SDK **11.0.101**, Claude Code **2.1.358**,
codex-cli **0.180.0-alpha.5.1** and Windows **10.0.26300.10253**. Where a run compared
versions, its file names the other one.

**Read the timings with the load in mind.** Other builds and test runs were on the machine
the whole time, at 80 to 100 % processor use in most readings. A time measured here is
therefore an upper reading beside the earlier ones and replaces none of them; each row and
article that took one says so.

Browsers were headless, or ran on a private desktop where the row is about a window, and
came from the shared browsers root, into which nothing was installed. Claude Code, Codex and
RegisterAI ran with `CLAUDE_CONFIG_DIR` and `CODEX_HOME` in scratch.

## What is here

One folder per row, `row-<n>/`, for 175 rows and 636 files beside this one: the output of the run, or the
reading taken from it, and beside most of them the script that made it, as text, with `.txt`
behind its name. `shared/` holds the scripts and the logs that rows 8 to 220 of the Chromium
and Firefox launches have in common. What a row's files mean stands in that row of
[the index](../../../kb/re-verification.md) and in its answer.

- Row 116a's reading is in `row-116/`, and row 153's in `row-25/`, `row-149/` and `row-198/`.
- Row 246's browsers came from the browsers root of a scratch install, the same two revisions.
- Rows 115 and 218 were not reached and have no folder: each needs a window in front of a person.
  *Added 2026-12-28:* they were run that day, [in a batch of their own](../2026-12-28-desktop-rows/README.md).
- `row-114/station.c.txt` put a console window on the desktop in use, which it was written to
  avoid. It is kept as the record of that one round, and its first line says not to run it.
- Rows 90, 102, 123, 126, 203 and 224 have a folder and no answer in the field, because a
  test holds them. Rows 123, 126 and 224 were compared and not run.

## What was cut

- **Replaced in the text**: the user name, the home folder, and in most files the scratch
  folder and the worktree, by `<user>`, `%USERPROFILE%`, `<scratch>` and `<worktree>`; the
  secret in the page's address by `<token>`, and the identifier of the logon session.
- **Replaced as well**: the model and driver of the graphics card in rows 122, 138, 141 and 190,
  which none of them is about, and in rows 148 and 226 the place of a starter that is not Codex's own.
- **Left out of the readings of an installed BrowserAI's logs, rows 198 and 202**: how many starts
  and connections a month held, by version, and between which days. The ratios, the shares and the
  times between two starts are kept, because the rows rest on those.
- **Taken out**: six terminal colour codes in `row-190/published-server.txt`, because no text file
  here carries a control byte.
- **Not kept**: browser profiles, screenshots, recordings, traces, the two copies of a
  payload's bundle that a comparison read, and the packs. A file that counts or compares names
  what it read.
