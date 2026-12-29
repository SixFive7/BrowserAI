<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../README.md) / [Internals](README.md)

# The scope of BrowserAI

This page draws the line between what BrowserAI does itself and what it leaves to Playwright, for anybody who wants to add or change a tool.

**BrowserAI starts Playwright's own MCP server, `@playwright/mcp`, and passes calls to it.** It is a proxy and no second implementation. The step over that line always looks small and useful, so check here before you take it.

## What BrowserAI does

- It starts the `@playwright/mcp` that ships with it for each session, watches it and ends it.
- It passes `tools/call` on and gives the answer back as it came.
- It answers `tools/list` from that server's own list, which the build compiles in (`upstream/snapshots/tools-list.json`). It leaves tools out, adds a note, and adds the arguments `session` and `why`. It never renames a tool.
- It writes the server's configuration file from the settings of the session (`BrowserConfiguration`).
- It does everything around the protocol: locks, the life of a session, folders, the log, browsers, updates.
- It has a few tools of its own for that, with names that start with `browserai_`. They are in `SessionToolSurface`.

## What BrowserAI does not do

| Not this | Do this in its place | What guards it |
|---|---|---|
| Drive Playwright itself, through `Microsoft.Playwright` or another binding | Pass a call to the server | `ForbiddenDependencyTests.NoProjectDrivesPlaywrightDirectly` |
| Write the schema or the description of one of Playwright's tools in C# | Take it from `tools-list.json`; put advice in the `note` of its row in [`tool-verdicts.json`](../tool-verdicts.json) | `BuiltInToolListTests`, `LosslessPassthroughTests` |
| Rename one of Playwright's tools | Keep the name, so that what an agent knows about Playwright stays true | `LosslessPassthroughTests` |
| Offer a tool that is put together from several of Playwright's | Let the agent make the calls | `ForbiddenDependencyTests.OnlyTheNamedPlacesCallAToolOfPlaywrightsOfTheirOwn` for a new place that calls one, a review for the rest |
| Build the page snapshot, its element references, the text of an answer or an error of Playwright a second time | Pass on what the server says | `LosslessPassthroughTests` for the bytes of an answer, a review for the rest |

BrowserAI calls a tool of Playwright's on its own account in three cases only: to bring a resumed session's tabs back (`TabRestore`, `FirefoxErrorPages`, `DeviceTabs`), to close the browser before its server ends (`LiveSession`), and to read which page is open before `browserai_page_tool` runs a tool of that page (`PageTools`).

## Why the line is there

Playwright for .NET could drive a browser just as well. What `@playwright/mcp` adds is the layer that lets a language model work with one: a snapshot of the page in text with a reference for each element, the form of the answers, and errors that say what to do. That layer is large and changes with each release. A copy of it would be behind from its first day.

So "we do not rebuild Playwright" also covers its MCP tools, even where no browser is touched.

## If a proxy is ever not enough

The package `@playwright/mcp` holds almost nothing: it hands on what `playwright-core/lib/coreBundle` exports.

### Playwright's tools can be loaded without its server

`playwright-core` names `./lib/coreBundle` in the `exports` of its `package.json`, so a Node program may `require` it and gets the tools as plain objects.

- **Holds for:** `playwright-core` 1.67.0-alpha-2026-12-17
- **Relied on by:** `build/payload/upstream-snapshots.mjs`, which reads the tools this way
- **Check again:** search `exports` in `payload/mcp/node_modules/playwright-core/package.json` for `coreBundle`

That would let BrowserAI change tools inside the Node process. It is not the plan: the file has no type definitions and no promise to stay as it is, so each new Playwright could break it.

---

[All of internals](README.md)
