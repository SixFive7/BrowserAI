<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# Decisions

These pages say what BrowserAI does and does not do by decision, and why, so that nobody has to find it out or decide it again.

**Every decision on these pages is the owner's. Ask before you change one.** When one changes, change its text here in the same commit. The pages hold what is so now, and git keeps what was so before.

The sentence in bold is the decision, and what follows it is why. *Not taken* names a way that somebody is likely to propose again, with what speaks against it.

| Page | What it is about | Its parts |
|---|---|---|
| [`product.md`](product.md) | What BrowserAI is and is not, what it protects and keeps private, and its licence. | [What BrowserAI is and is not](product.md#what-browserai-is-and-is-not), [Security and privacy](product.md#security-and-privacy), [The licence](product.md#the-licence) |
| [`tools.md`](tools.md) | Which tools an AI sees, what stands in their texts, and what happens to a call that is slow or held back. | [The tools and their texts](tools.md#the-tools-and-their-texts), [Slow calls and calls held back](tools.md#slow-calls-and-calls-held-back) |
| [`sessions.md`](sessions.md) | What a session keeps and where, and when it is opened, closed and ended. | [Sessions, their folders and logins](sessions.md#sessions-their-folders-and-logins), [Opening, closing and ending](sessions.md#opening-closing-and-ending) |
| [`browsers.md`](browsers.md) | Which browsers, with which settings, and why each differs from what Playwright does by itself. | [The browsers and their settings](browsers.md#the-browsers-and-their-settings) |
| [`apps.md`](apps.md) | The two halves of the program, how they talk to an AI app, and how BrowserAI adds itself to one. | [The background, the relay and the AI apps](apps.md#the-background-the-relay-and-the-ai-apps), [Setting itself up in the AI apps](apps.md#setting-itself-up-in-the-ai-apps) |
| [`page.md`](page.md) | What a person sees and can do on BrowserAI's own page, and how it is guarded. | [The page](page.md#the-page) |
| [`updates.md`](updates.md) | How a new version reaches a PC, and how a release is made. | [Updates and releases](updates.md#updates-and-releases) |
| [`building.md`](building.md) | What the program is written in, how it is built and what the tests hold. | [The code and its tests](building.md#the-code-and-its-tests) |

A new decision goes to the page of its subject, and stands on one page only. How the parts work together is in [the architecture](../architecture.md), the line between BrowserAI and Playwright in [the scope](../scope.md), the open risks in [the hazards](../hazards.md), every number with its reason in [the numbers](../facts/numbers.md), and what is decided and not built yet in [the to-do list](../../TODO.md).
