<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../README.md) / Internals

# For whoever builds BrowserAI

These pages are for people and AI agents who change BrowserAI itself. Do you want to use it? Then [the documentation](../docs/README.md) is for you, and nothing there needs a page from here.

## Begin here

1. Read [the rules for working here](../AGENTS.md). Most of them are tests, and it names each one.
2. Read [how the program is built up](architecture.md): which process does what, and which file to open first.
3. Go [from a fresh clone to a running program](getting-started.md).
4. Look in [the decisions](decisions/README.md) and [the open risks](hazards.md) for the thing you want to change.
5. Write the test first, and see it fail. [Testing](testing.md) says how.

## The pages

| You want to know | It is in |
|---|---|
| How the program works, and where to look for what | [`architecture.md`](architecture.md) |
| What BrowserAI may do, and what it leaves to Playwright | [`scope.md`](scope.md) |
| Why something is the way it is, and what was not chosen | [`decisions`](decisions/README.md), a page for each subject |
| What can still go wrong, and what holds it back today | [`hazards.md`](hazards.md) |
| How to build it | [`getting-started.md`](getting-started.md) |
| How to run the tests and write one | [`testing.md`](testing.md) |
| How to make a release | [`releasing.md`](releasing.md) |
| Which versions of everything a release was made from | [`releases`](releases), a folder for each release |
| How to take in a new version of Playwright or of another program | [`upstream-review.md`](upstream-review.md) |
| What the code relies on in Windows, the browsers, Playwright and the AI apps, and how to check that again | [the knowledge base](facts/README.md) |
| Where a time or another number in the program comes from | [`numbers.md`](facts/numbers.md) |
| Which programs and libraries of others come with it, and their licences | [`third-party.md`](third-party.md) |

At the root stand [`TODO.md`](../TODO.md), work that is decided and not done, [`CHANGELOG.md`](../CHANGELOG.md), what each version since 2.0.0 brought to its users ([the older ones](../changelog/1.x.md) are not compiled into the program), [`CONTRIBUTING.md`](../CONTRIBUTING.md), how somebody from outside sends a change in, and [`SECURITY.md`](../SECURITY.md), how to report a security hole.

## Words, and their names in the code

Some things have another name in the code than on these pages. [The documentation](../docs/README.md#words-used-here) explains the words that its readers need, such as session and profile.

| Word here | What it is | Search the code for |
|---|---|---|
| **relay** | The `BrowserAI.exe` that an AI app starts. The pages for users call it a connection | `Relay`, `--mcp` |
| **background** | The one `BrowserAI.exe` for each user that holds the sessions | `Background`, `Coordination`, `Coordinator`; `--background` |
| **Playwright's server** | `@playwright/mcp`, one Node process for each open session. The pages for users say browser server | `Child` |
| **AI app** | Claude Code, Codex, DeepSeek Harness | `Client`; `Harness` in `HarnessHomes` and `--harness-home`. The folder `Harness` of the tests is something else: what the tests are built with |
| **the page** | What BrowserAI shows in the user's own browser | `Page`; `DashboardTests`. The word dashboard is Playwright's, for a program of its own that BrowserAI does not offer |
| ***Your AI apps*** | The part of that page with a switch for each app | `SetupContent` |
| **notification** | The message in the corner of the screen | `Toast` |
| **record** | What a session wrote down in `browserai.data`. The pages for users call it the log of the session | `SessionStore` |
| **log** | BrowserAI's own files in `logs` | `RollingFileWriter` |

The pages say what is true now. The tag `records-2026-12-29` keeps the older records: how each decision was reached, reviews, raw measurements and the scripts that took them. Nobody needs them to work here.
