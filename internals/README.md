<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../README.md) / Internals

# For whoever builds BrowserAI

This folder is for building BrowserAI, and it is written for AI agents first. Its pages are long on purpose: they hold every decision, measurement and correction, so that an agent can look a thing up in place of finding it out again.

Do you want to use BrowserAI? [The documentation](../docs/README.md) is for you, and nothing there needs a page from here.

## Begin here

1. Read [`AGENTS.md`](../AGENTS.md), the rules for working in this repository. Most of them are tests, and it names each one.
2. Find the code: [the parts](parts.md) says which process and which project a change belongs to, and which file to open first.
3. Before you add a tool, read [the scope](scope.md): what BrowserAI may do and what it leaves to Playwright. A new tool that combines a few of Playwright's is refused.
4. Search [`HAZARDS.md`](../HAZARDS.md) and [`DECISIONS.md`](../DECISIONS.md) for the thing you want to change. It has often failed or been decided before.
5. Write the test first and see it fail. [Build and test](build.md) goes from a fresh clone to a program, an installer and a full run.

Most records are too long to read whole. Search them for a name, a number or a heading, and read what stands around it.

## The records

The documentation says what BrowserAI does today. The records below say why, and what was measured. Each keeps its history: a correction names what it replaced.

| You want to know | It is in |
|---|---|
| Why something is the way it is, and what it was chosen over | [`DECISIONS.md`](../DECISIONS.md) |
| Which code does what, area by area | [`ARCHITECTURE.md`](../ARCHITECTURE.md) |
| How it is known to fail, and what closed that. Rows are added and never removed | [`HAZARDS.md`](../HAZARDS.md) |
| How the test suite is run, and what it must fail on | [`TESTING.md`](../TESTING.md) |
| What a release has to pass, step by step | [`RELEASING.md`](../RELEASING.md) |
| How a new version of Playwright or of another upstream is taken in | [`UPSTREAM-REVIEW.md`](../UPSTREAM-REVIEW.md) |
| Which component does which job, and where the MCP library is deviated from | [`STACK.md`](../STACK.md) |
| What was measured of browsers, Playwright, Windows and the AI apps, with dates, versions and how to measure it again | [the knowledge base](../kb/README.md) |
| Where a time or another number in the program comes from | [`numbers.md`](../kb/numbers.md) |
| Which measurements a new version of something makes doubtful | [`re-verification.md`](../kb/re-verification.md) |
| What a decision was chosen from: drafts, drawings and variants | [the design folder](../docs/design/README.md) |
| What a measurement was taken from: logs and raw output | [the evidence](../docs/evidence/README.md) |
| The scripts and small programs that measured it | [the probes](../docs/probes/README.md) |
| What a review of the code found, as it was written | [the reviews](../docs/reviews/README.md) |
| What a working session noted while it ran | [the ledger](../docs/ledger/README.md) |
| How many tests there are, which came with which change, and what each release was | [the status records](status/README.md) |
| Which programs and libraries of others are in it, with their licences | [what comes with it](third-party.md) |
| What was decided without the owner in August 2026. Closed; nothing is added to it | [`QUESTIONS.md`](../QUESTIONS.md) |

At the root stand [`TODO.md`](../TODO.md), work that is decided and not done, and [`CHANGELOG.md`](../CHANGELOG.md), what each version brought to its users.

They are apart because they go out of date at different speeds. A decision holds until somebody changes it, a description of the code until the code moves, and a measurement until the next version of a browser. When a record states a measured fact, the article in the knowledge base has the number, the date and the versions.

**Where a record says that the README says something**, it means the README until 28 December 2026. What it told users is in [the documentation](../docs/README.md) now, and in its old words among [the status records](status/README.md#what-the-readme-said).

There was also a plan for building BrowserAI, one file for each part. It was deleted on 2026-08-17, when every part was built. `git log` has it.

---

Next: [Build and test](build.md)
