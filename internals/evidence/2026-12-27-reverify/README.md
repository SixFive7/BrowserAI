<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-27 - the manual re-verification rows RegisterAI 1.0.0 put in play

**What six answers in `reverification` of
[`upstream-review.json`](../../../upstream-review.json) were read out of**: rows 85, 148, 226,
231, 249 and 250. Taken on 2026-12-27 with the released RegisterAI **1.0.0** (3,994,624 bytes,
SHA-256 `2fb95f911aca8128a1e91dec57b2075d0f750b1f6f21c9d21bac1ec5f96a7ffe`), Claude Code
**2.1.358**, codex-cli **0.180.0-alpha.5.1**, DeepSeek Harness **0.4.0-rc.1** and Windows
**10.0.26300.10253**. Row 85's two packs are of the tree at `267b999a`, with `@playwright/mcp`
0.0.88, node v26.15.1, Velopack 1.2.161, .NET SDK 11.0.101 and ILC 11.0.1.

**No run touched a person's own folders.** Every start of an app or of RegisterAI had
`CLAUDE_CONFIG_DIR`, `CODEX_HOME`, `DSH_HOME`, `USERPROFILE`, `HOME`, `APPDATA`, `LOCALAPPDATA`,
`TEMP` and `TMP` in scratch and showed no window. The timed runs were made one at a time with
nothing else of the measurement beside them; other programs were in use, and each file with
times says how much of the processor they had.

## What is here

- `row-85/`: the two packs' logs, their sizes, and the two scripts that made them.
- `row-148/`: what Codex's own `mcp` verbs accept and print and what RegisterAI wrote and removed
  (`registration.txt`), Codex's limits against stand-ins that answer late, by
  [the rig of 2026-12-21](../../probes/2026-12-21-codex-time-limits/README.md) with 15 as its third
  argument (`codex-limits.txt`), six timed `initialize` calls of a published BrowserAI, and where
  RegisterAI 1.0.0 looks for each app, from its `describe`.
- `row-226/`: thirty timed registrations into fresh homes. The rig is the one of
  [2026-11-17](../2026-11-17-codex-registration/README.md) with 1.0.0's options and a reading of the
  processor beside each run; it finds the starts of Codex through a job object it made.
- `row-231/`: RegisterAI ended inside the start of its client and while its client was at work,
  1.0.0 and, as the control, 0.4.0. The rig is the one of
  [2026-11-18](../2026-11-18-registerai-orphan/README.md); it ends processes through the job it made
  and by no other way.
- `row-249/`: every case with its action, state, approval, exit code and error (`cases.txt`), the
  times of ten rounds (`times.txt`), and the `unregister` that ends with exit code 1 with the entry
  gone and the approval still there (`exit-1.txt`).
- `row-249-at-1.0.1/`: the same evening with the released RegisterAI **1.0.1** (3,994,624 bytes, SHA-256
  `4da1960787b9f906e2fce7f7a454afb27b49c194bed8f66dc2368ea3093da7d6`): every case again, three rounds of
  times, and four holds of `claude.exe` after its write, two of them with its lock folder removed before
  the next `register` (`exit-1.txt`, made by `one.py.txt`; the other two files are by
  `row-249/r249.py.txt` with three rounds in place of ten).
- `row-250/`: each request DeepSeek Harness sent a stand-in server, its ten tries to start one that
  had gone, the same through a published BrowserAI, and what was read in its code (`read.txt`).
- `shared/lib.py.txt`: the scratch homes and the processor reading that the scripts of rows 148, 249
  and 250 use.

Every script is kept as text, with `.txt` behind its name.

## What was cut

- **Replaced in the text**: the home folder, the scratch folder and the worktrees, by
  `%USERPROFILE%`, `<scratch>`, `<worktree>` and `<worktree at 0.4.0>`, and the place of a starter of
  Codex that is not Codex's own. The secret in the address of DeepSeek Harness's page was never
  written down.
- **Not kept**: the packs, the homes, RegisterAI's full JSON of the 52 cases and of the thirty timed
  runs, and the JSON of the trials with 0.4.0, whose lines stand in `trials.out.txt`.
- **Not kept either**: a first round of the ten tries, whose stand-in declared `listChanged` and did not
  answer `subscriptions/listen`, so that the app waited 60 s before it asked for the tools.
