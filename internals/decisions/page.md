<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# Decisions on the page

[The page on the decisions](README.md) says how to read this, and what stands on the other pages.

## The page

### What it is

- **BrowserAI's page is a tab in the person's own browser.** *Not taken:* a window of our own, and a web view in one. Each has to be built, styled and kept up beside the page, and a browser is there already.
- **It is served by Kestrel without the rest of ASP.NET Core**: an empty builder, handlers written by hand, on `127.0.0.1` only and as long as the background runs. *Not taken:* minimal APIs, controllers and OpenAPI, which add code and memory for a page that nobody else calls.
- **Only the Windows user it belongs to can read it.** The address carries a token that a person's start gets over the named pipe, and the first visit exchanges it for a cookie (`PageGate`). A request with another `Host`, from another site or of another kind than the page sends is refused. The cookie is for one path, which begins with a random name (`PageGate.Name`), and every address of the page is below it: a browser sends the cookies of `127.0.0.1` to every port, so a cookie for all paths would also go to a server that another Windows user runs on the same PC. The name stays with the port, so that an address in a tab or in the history opens again after a restart. *Not taken:* a new name at each start with the last one kept in the browser. Nothing of the page is stored there.
- **Opening the page anew replaces the tabs of an older address.** No page can bring its own tab to the front, so a new tab opens and the old ones stop. Tabs of one and the same address live side by side, as many as the person wants.
- **After an update a notification says so, and no tab opens by itself.** The page shows the notice once. The page of changes lists every release, and its links lead to the files as they were in that release.
- **A folder opens in front of the browser through a `browserai:` link**, which starts `BrowserAI.exe` for a moment. Windows does not let the background bring a window of its own to the front. Such a link carries a token of the running background and never starts one.
- **The trace viewer is Playwright's own, from the program's folder**, on a port and a token of its own. It replays pages that an agent visited, and what runs in them must not reach BrowserAI's page.

### What it shows

- **It shows, and it neither closes nor deletes a session.** To close or delete one is the agent's work, and to delete one by hand is Explorer's. A button for it would end the work of an agent that is not looking.
- **The reasons that agents give are not shown.** They were written for the next agent.
- **It uses four words**: conversation, app, session and browser. Relay and child are the builder's words. Process numbers and command lines are folded away under the details.
- **An error is one sentence that says what to do**, with the raw text under "Show details".
- **The map shows every conversation, however many there are**, with BrowserAI's own card always in view. Below 1,200 pixels it is a list. *Not taken:* a map that shows the first so many and hides the rest: what one looks for is then what is hidden.
- **Processor and memory use is read only while a tab shows it**, so that watching does not become the load. Memory that belongs to one process is exact. Memory that processes share is counted once, and marked "about".
- **Light or dark follows the browser, and nothing is stored in it.** What the page updates by itself leaves the focus and the folded parts as the person had them.
