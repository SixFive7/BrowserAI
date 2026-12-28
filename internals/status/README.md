<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../../README.md) / [Internals](../README.md)

# The status records

This page is the index of what BrowserAI's README recorded under *Status* until 28 December 2026: its tests, its releases, and what the README said before.

[How many tests there are](count.md) has the number. It stands on that page and on no other.

Every change of BrowserAI's behaviour comes with a test that failed before the change. A tool can count tests. It cannot see whether somebody watched one fail, so each batch of work left a paragraph that says which tests came, why, and what they were seen to fail on. Those paragraphs stood in the README. They are here in the same words, cut by date, with line breaks added in the longest and with the links adjusted.

## The tests and the releases

| Page | What it is about |
|---|---|
| [What was released, as the README said it](releases.md) | What the README said of the state of BrowserAI, release by release, from August to December 2026. |
| [How many tests there are](count.md) | The number of test cases, and every earlier number with the run it was taken from. |
| [The tests of December 2026](tests-2026-12.md) | Phones and tablets, answers within 45 seconds, RegisterAI 1.0.0, an app switched off. |
| [The tests of November 2026](tests-2026-11.md) | The move to .NET 11 and Playwright's server 0.0.85, and a start that Windows refuses. |
| [The tests of 13 and 14 October 2026](tests-2026-10-13.md) | The map at any number of conversations, Firefox bringing its tabs back, tool lists after an update. |
| [The tests of 11 and 12 October 2026](tests-2026-10-11.md) | The page's home and map, and no thread that waits. |
| [The tests of 10 October 2026](tests-2026-10-10.md) | The one program, its second night, and the review of its texts. |
| [The tests of 8 October 2026](tests-2026-10-08.md) | BrowserAI becomes one program with one background. |
| [The tests of 4 October 2026](tests-2026-10-04.md) | The settings a person notices, one minute for every close, RegisterAI in public. |
| [The tests of 3 October 2026](tests-2026-10-03.md) | Sessions that outlive their conversation, the page in the browser, RegisterAI. |
| [The tests of 24 and 25 September 2026](tests-2026-09-24.md) | Codex, the focus guard, and the first work on a shared background. |
| [The tests of 16 to 24 September 2026](tests-2026-09-16.md) | WebMCP, a dead browser server, a read-only file, and what the gate found. |
| [The tests of 15 and 16 September 2026](tests-2026-09-15.md) | Two programs in one installer, the icon, and a review of the whole code. |
| [The tests up to 17 September 2026](tests-2026-08.md) | From the first suite in August to the published 1.0.0, in one long account. |

## What the README said

| Page | What it is about |
|---|---|
| [The README's guide to the tools, up to 2026-12-28](guide-tools.md) | BrowserAI's own tools and a page's tools as the README explained them, with every correction. |
| [The README's guide to sessions, up to 2026-12-28](guide-sessions.md) | Settings, the log, folders and browsers as the README explained them, with every correction. |
| [What the README's first part said before](guide-corrections.md) | What it said of installing, updating and setting up apps, what was wrong in it, and when that was found. |

## Add a record

1. Add the paragraph at the top of the page of the month, or make a new page for a new month and give it a row here.
2. Change the number on [the page with the count](count.md), and put the old one behind it as *previously*.
3. Take the number from the built suite's own list, which its option `--list-tests` prints, and not from adding up.

---

Previous: [What comes with it](../third-party.md) | [All of internals](../README.md)
