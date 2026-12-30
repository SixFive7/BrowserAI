<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# Decisions on the browsers

[The page on the decisions](README.md) says how to read this, and what stands on the other pages.

## The browsers and their settings

### Where they come from

- **The full Chrome for Testing always, also for a hidden session**, and Playwright's own Firefox. The headless shell is a different program: it does not even stop a second one from opening the same profile, and it would be a second way for everything to behave. *Not taken:* the person's own Chrome or Edge (`channel: chrome`), whose version moves without us and whose policies are not ours.
- **A browser is downloaded at its first use, once for each Windows user, and is not in the installer.** Not everybody needs both, and one browser is larger than all the rest together. The revision is the one that belongs to the Playwright shipped. A call waits for the download.
- **A download ends when it stands still, and not when it is slow.** A failed one is told before the next is tried, with a pause of five minutes between, so that a full disk or a blocked address does not become a loop.
- **A whole browser is kept when only a helper program beside it is missing.** What is missing is fetched by itself.
- **`browserai_reinstall_browser` must be told which**: `chromium`, `firefox` or `shared`. It refuses while any session is open and has no way to force it, because the sessions belong to other conversations.
- **Older revisions are removed at each start of the background, and never a newer one** (`RevisionPrune`). A test build beside the installed program would otherwise delete the browsers of the version that a person uses.

### How they run

- **Each session's processes are in a job object of their own**, from the moment they are created, and Windows ends the job when BrowserAI goes. Nothing is ever ended by its name: a `chrome.exe` can be the person's.
- **BrowserAI, its relays, the browsers and the downloads run at a lower priority**, Below Normal for the processor and Low for the disk. What opens for the person, a page or a folder, is at the normal one, and so is an update. An AI's work is not to be felt by whoever sits at the PC.
- **Chromium's sandbox is on**, because an agent visits sites that nobody chose. It is asked for with `--sandbox` on the command line, because an older Playwright ignored the key for it in the configuration.
- **The browser server gets a chosen list of environment variables and not all of them.** A `PLAYWRIGHT_MCP_` variable somewhere on the PC overrules the configuration without a word.
- **Three options of Playwright's are never used.** `--isolated` puts the profile in a folder that goes when the browser closes. `--output-max-size` deletes the oldest files in a folder that the agent chose. `--caps` on the command line overrules the configuration, where every capability is named.
- **The console of a page is kept with its `debug` messages**, which Playwright leaves out by default. They are often what an agent looks for.
- **The configuration is generated for each start, and every key that differs from Playwright's default is written out**, so that a changed default at Playwright changes nothing here.
- **Windows does not open a session's browser again after a restart.** Chromium is started so that it does not ask Windows for that, and in Firefox a setting switches it off. The person's own setting for restarting apps is not touched.
- **A login is written to disk at the browser's own pace.** *Not taken:* shorter times for Chromium's cookies and Firefox's session file, which cost more disk work the whole day for a gain only a crash would show.

### How a site sees them

- **A hidden Chromium names itself as the visible one does.** Its user agent is read off the browser itself (`HeadedUserAgent`). By itself a hidden one says that it is headless, and sites answer it differently.
- **Screen size, theme, language, time zone and pop-up blocking are those of the person's Windows and browser**, because a site should show an AI what it shows the person.
- **A page in Chromium may do what a plain Chromium allows without asking**, as far as Playwright has a name for it, and read the clipboard. Whatever would ask the person is refused, since in a hidden browser nobody can answer. Firefox keeps its own rules, because Playwright cannot set them there.
- **Chromium does not offer to save a password.** It is a window of its own that no agent can answer (`--enable-automation`).
- **`captureNetwork` blocks service workers for that session**, as they fetch past the archive. The setting's description says so.
