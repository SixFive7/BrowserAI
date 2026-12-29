<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# To do

This page lists the work that is decided and not done, so that nobody has to remember it.

Each item says what has to be done, why, and what it waits for. When an item is done, delete it here in the same change. When you decide to do something later, add it here and not in a comment in the code. A risk that nobody is going to work on belongs on [the page of risks](internals/hazards.md).

| What | Waits for |
|---|---|
| [Take the Velopack that no longer loses an install](#take-the-velopack-that-no-longer-loses-an-install) | a stable release of Velopack |
| [Change the words for Codex after an update](#change-the-words-for-codex-after-an-update) | Codex |
| [See whether Codex gives a server time to end](#see-whether-codex-gives-a-server-time-to-end) | Codex |
| [Let network capture and isolated tabs go together](#let-network-capture-and-isolated-tabs-go-together) | Playwright |
| [Take out the limit on tall screenshots](#take-out-the-limit-on-tall-screenshots) | Chromium |
| [Read the answers to two security reports](#read-the-answers-to-two-security-reports) | Microsoft |
| [Go back to the thread pool of Windows](#go-back-to-the-thread-pool-of-windows) | .NET, and nothing here needs it |
| [Run the tests on a second PC again](#run-the-tests-on-a-second-pc-again) | the owner's choice of where |
| [Look at Velopack's support for console programs](#look-at-velopacks-support-for-console-programs) | Velopack, and nothing here needs it |

Look at the items that wait for another project whenever [the daily check](AGENTS.md#once-a-day-is-there-something-newer) finds a new version of that project.

## Take the Velopack that no longer loses an install

**What:** move to the first stable Velopack that has the repair, the tool `vpk` and the library together. Then repeat the test that showed the fault: install the test pack, let another process hold a file of the new version open while an update puts it in place, and see that the old version is back in `current\` afterwards. When it is, take [the risk](internals/hazards.md#a-failed-update-can-delete-browserai) and [the text for users](docs/guide/troubleshooting.md#browserai-is-gone) out.

**Why:** with Velopack 1.2.161 an update that is blocked at the wrong moment deletes BrowserAI.

**Waits for:** a stable release after 1.2.161. The repair is [velopack/velopack#1087](https://github.com/velopack/velopack/pull/1087), for [#1086](https://github.com/velopack/velopack/issues/1086). It is merged, and only the pre-release 1.3.39 has it. BrowserAI takes stable versions only.

## Change the words for Codex after an update

**What:** when a Codex release starts a server again in the same conversation, try it: open a conversation in Codex, end its BrowserAI relay, and call a tool. When the call works, change what BrowserAI tells a Codex user after an update (`RelayReconnect.NewConversation`, the texts in `RelayErrors`, and [the guide](docs/guide/updates.md#after-an-update)), and take [the risk](internals/hazards.md#codex-does-not-start-browserai-again-after-an-update-or-a-crash) out.

**Why:** a Codex conversation loses BrowserAI for good when its relay ends, so BrowserAI tells the user to begin a new one.

**Waits for:** [openai/codex#11489](https://github.com/openai/codex/issues/11489) and [#16899](https://github.com/openai/codex/issues/16899). A command to restart one server, [#4955](https://github.com/openai/codex/issues/4955), or the open change [#30083](https://github.com/openai/codex/pull/30083) would help as well. In the release notes, look for MCP servers over *stdio* that reconnect. [What Codex does now](internals/facts/ai-apps.md#it-does-not-start-an-ended-server-again-in-the-same-thread) names the version it was last tried with.

## See whether Codex gives a server time to end

**What:** nothing in the code. When Codex changes this, test once that a relay in Codex ends by itself and writes the end of its log.

**Why:** Codex ends an MCP server some milliseconds after it closes the connection, before the server can clean up. BrowserAI is built so that it loses nothing by it, because the sessions are in the background and not in the relay.

**Waits for:** [openai/codex#48524](https://github.com/openai/codex/issues/48524), which has [our measurements](https://github.com/openai/codex/issues/48524#issuecomment-5969839400). Look for a wait before the server is ended.

## Let network capture and isolated tabs go together

**What:** when Playwright's MCP server can start and stop the recording of a network capture, decide whether `captureNetwork` moves to that. If it does, the refusal of `isolatedContext` goes: it is the `refuse` in the row of `browser_tabs` in [`tool-verdicts.json`](tool-verdicts.json).

**Why:** the capture now has one file for the whole browser. A tab with its own cookies would write over the capture of the others, so BrowserAI refuses such a tab while capture is on.

**Waits for:** a tool or an option in `@playwright/mcp` that starts and stops an HTTP Archive. There is no issue for it. Playwright's own people named the idea in the review of [microsoft/playwright#44212](https://github.com/microsoft/playwright/pull/44212). Look at the tool list and the options of each new version, in [the review](internals/upstream-review.md).

## Take out the limit on tall screenshots

**What:** measure a page of 16,400 pixels high with each new Chromium: take it whole as PNG, and compare the rows below 16,384 with the ones at the top. When they are the page's own, or Chromium answers with an error, delete `ScreenshotLimit` and its call in `BrowserProxy`, `SessionErrors.ScreenshotPastChromiumsLimit`, `ScreenshotLimitTests`, and the sentence about it in the note of `browser_take_screenshot`.

**Why:** Chromium repeats the first 16,384 rows below that line and reports success. BrowserAI refuses such a picture, because nobody can see that it is wrong.

**Waits for:** [Chromium issue 41347676](https://issues.chromium.org/issues/41347676). Playwright closed its own issue, [microsoft/playwright#32373](https://github.com/microsoft/playwright/issues/32373), as not planned.

## Read the answers to two security reports

**What:** read what Microsoft answers to the two reports about Playwright's dashboard, and look whether the answers change anything here.

**Why:** BrowserAI ships Playwright. It does not start that dashboard: the tool that would, `browser_annotate`, is denied.

**Waits for:** mail from Microsoft's security team to the owner. By its source, `playwright-core` 1.67.0-alpha-2026-12-17 has a repair for the first of the two; that was read and not tried.

## Go back to the thread pool of Windows

**What:** when a .NET that BrowserAI is built with has the repair, take `UseWindowsThreadPool` out of `BrowserAI.csproj`, with its test in `AppBinaryTests` and [the fact](internals/facts/toolchain.md#the-thread-pool-of-windows-can-end-a-native-program).

**Why:** a setting that differs from what everybody uses needs a reason, and the reason is then gone.

**Waits for:** a .NET release with the repair of [dotnet/runtime#137737](https://github.com/dotnet/runtime/issues/137737), which is in [#137800](https://github.com/dotnet/runtime/pull/137800) and [#139212](https://github.com/dotnet/runtime/pull/139212). It is planned for .NET 12, and .NET 11 can still get it.

## Run the tests on a second PC again

**What:** run the whole suite on every change on a machine that is not the owner's PC.

**Why:** two things are missing without it. A machine with few processors, an empty cache, no desktop or a disk without short file names finds faults that the owner's PC cannot show, and has done so. And the change of a contributor is tested on the owner's PC alone before it goes in, [as he promises](CONTRIBUTING.md).

**Waits for:** machines of the owner's own to run it on, and the owner's choice of where the repository is hosted. Do not take GitHub Actions for granted.

**To start from:** the workflow that there was, `git show 7f296b2:.github/workflows/build.yml`. A machine that lacks something, such as a desktop, says so in `BROWSERAI_EXPECTED_ABSENT` (`SuiteEnvironment.ExpectedAbsentVariable`). The test that held the workflow to that list is gone and has to be written again.

## Look at Velopack's support for console programs

**What:** read what Velopack makes of it, and close this item if it brings nothing.

**Why:** after an install with a window, Velopack starts the program in a way that shows a console window for a console program. `BrowserAI.exe` is a Windows program without a console for that reason, so nothing here needs a change.

**Waits for:** [velopack/velopack#38](https://github.com/velopack/velopack/issues/38).
