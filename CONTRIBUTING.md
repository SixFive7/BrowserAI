<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# Sending in a change

**Open [an issue](https://github.com/SixFive7/BrowserAI/issues) first**, also for a small change. Then you hear whether it fits before you write it. A security hole goes [another way](SECURITY.md).

- **The owner of this repository decides** what BrowserAI does, which tools an AI gets, and which new version of Playwright goes in. [The scope](internals/scope.md) and [the decisions](internals/decisions/README.md) say what is settled, and why.
- **Read [the rules for working here](AGENTS.md)** before you begin. They go for people and for AI agents. [Build and test BrowserAI](internals/getting-started.md) leads from a fresh clone to a run of the tests.
- **A change of behaviour comes with a test** that fails without it.
- **Run all the tests on your own PC**, once from PowerShell and once from Git Bash. [Testing](internals/testing.md#how-to-run-the-suite) has the commands and says what the tests do on your PC. Write in the pull request what you ran and what came out, also when you could not run everything.
- **No server tests your change.** The owner runs the tests before it goes in.
- **What you send in comes under [the licence of this repository](LICENSE)**, as [GitHub's terms](https://docs.github.com/en/site-policy/github-terms/github-terms-of-service#6-contributions-under-repository-license) say.
