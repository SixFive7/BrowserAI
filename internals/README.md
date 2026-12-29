<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../README.md) / Internals

# For whoever builds BrowserAI

These pages are for people and AI agents who change BrowserAI itself. Do you want to use it? Then [the documentation](../docs/README.md) is for you, and nothing there needs a page from here.

## Begin here

1. Read [the rules for working here](../AGENTS.md). Most of them are tests, and it names each one.
2. Read [how the program is built up](ARCHITECTURE.md): which process does what, and which file to open first.
3. Go [from a fresh clone to a running program](build.md).
4. Look in [the decisions](DECISIONS.md) and [the open risks](HAZARDS.md) for the thing you want to change.
5. Write the test first, and see it fail. [Testing](TESTING.md) says how.

## The pages

| You want to know | It is in |
|---|---|
| How the program works, and where to look for what | [`ARCHITECTURE.md`](ARCHITECTURE.md) |
| What BrowserAI may do, and what it leaves to Playwright | [`scope.md`](scope.md) |
| Why something is the way it is, and what was not chosen | [`DECISIONS.md`](DECISIONS.md) |
| What can still go wrong, and what holds it back today | [`HAZARDS.md`](HAZARDS.md) |
| How to build it | [`build.md`](build.md) |
| How to run the tests and write one | [`TESTING.md`](TESTING.md) |
| How to make a release | [`RELEASING.md`](RELEASING.md) |
| How to take in a new version of Playwright or of another program | [`UPSTREAM-REVIEW.md`](UPSTREAM-REVIEW.md) |
| What the code relies on in Windows, the browsers, Playwright and the AI apps, and how to check that again | [the knowledge base](kb/README.md) |
| Where a time or another number in the program comes from | [`numbers.md`](kb/numbers.md) |
| Which programs and libraries of others come with it, and their licences | [`third-party.md`](third-party.md) |

At the root stand [`TODO.md`](../TODO.md), work that is decided and not done, and [`CHANGELOG.md`](../CHANGELOG.md), what each version brought to its users.

The pages say what is true now. The tag `records-2026-12-29` keeps the older records: how each decision was reached, reviews, raw measurements and the scripts that took them. Nobody needs them to work here.

---

Next: [The rules for working here](../AGENTS.md)
