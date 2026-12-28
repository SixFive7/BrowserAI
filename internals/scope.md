<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../README.md) / [Internals](README.md)

# The scope of BrowserAI

This page draws the line between what BrowserAI does itself and what it leaves to Playwright, for anybody who wants to add or change a tool.

**Two things before you read it.** What it says of schemas is about Playwright's tools: the ten of BrowserAI's own have theirs in `src/BrowserAI/Sessions/SessionToolSurface.cs`. And its numbers belong to the version named beside each: today's tools are in `upstream-snapshots/tools-list.json`, and today's versions in [`upstream-review.json`](../upstream-review.json).

## Scope: proxy, not implementation

**BrowserAI spawns `@playwright/mcp` as a child process and forwards JSON-RPC to it.**

This is a hard boundary. It exists because the temptation to cross it is real and will present itself as a reasonable next step.

### In scope

- Spawning and supervising a pinned `@playwright/mcp` child over stdio
- Forwarding `tools/call` to that child and returning its response verbatim
- Answering `tools/list` from the child's own list, compiled in when BrowserAI is built, and rewriting it -- filtering, adding notes, adding parameters. *Corrected 2026-12-28 (previously "Fetching `tools/list` **from the child at runtime** and rewriting it -- filtering, re-describing, adding parameters."): the list is compiled in since 2026-10-08, and each session's child is held to it.* **Not renaming:** upstream names pass through byte-for-byte ([Tool naming](../DECISIONS.md#licence-release-policy-and-the-tool-surface))
- Generating the child's `--config` JSON at launch time from BrowserAI's own session state
- Everything *around* the protocol: locking, lifecycle, directories, artifacts, diagnostics, updates

### Out of scope -- explicitly forbidden

- **Driving Playwright directly** (via `Microsoft.Playwright` / Playwright for .NET or any other binding)
- **Hand-writing tool schemas in C#.** Every schema must originate from the child's `tools/list` response. If a tool definition is being typed into a `.cs` file, the boundary has been crossed.
- **Reimplementing the snapshot/ref system**, the accessibility-tree serialization, response formatting, or error shaping

### Why the boundary sits exactly there

`@playwright/mcp` 0.0.79 is a **20-line shim**. The entire package is `cli.js`, `index.js`, and type definitions:

```js
// node_modules/@playwright/mcp/index.js
const { tools } = require('playwright-core/lib/coreBundle');
module.exports = { createConnection: tools.createConnection };
```

The implementation lives in `playwright-core/lib/coreBundle.js` -- 3,677,231 bytes, esbuild-bundled, containing an 83-entry tool array. The numbers matter, because a golden test written against the wrong one fails on day one: **83 is the internal registry; 72 is the maximum ever exposed over MCP** (11 are `skillOnly` and always stripped), and **25 is the default** with no `capabilities` set -- all three in [kb: tool surface](../kb/playwright/tools-and-artifacts.md#the-tool-surface-and-the-package-shape), which also carries the per-capability breakdown, counted. *Corrected 2026-12-28 @ `playwright-core` 1.67.0-alpha-2026-12-17 (previously "3,536,648 bytes ... **74 is the maximum ever exposed over MCP** (9 are `skillOnly` and always stripped), and **27 is the default**"), read off the resolved payload and `upstream-snapshots/tools-list.json`.*

*Corrected 2026-09-17 @ `playwright-core` 1.64.0-alpha-2026-09-17 (previously "3,503,383 bytes ... an 82-entry tool array ... **82 is the internal registry; 73 is the maximum ever exposed over MCP** ... and **26 is the default**"). Re-measured off the resolved payload, not incremented: the [dated override](../DECISIONS.md#the-two-exceptions-to-the-versioning-policy) added one `core` tool, `browser_emulate_media`, and nothing else moved. **`core` again, so the default moved again** -- three bumps running now, and the only one that left the default alone was the 0.0.80 pair, which landed in `devtools`.* *Corrected 2026-09-15 @ `playwright-core` 1.64.0-alpha-2026-09-14 (previously "3,469,825 bytes ... an 80-entry tool array ... **80 is the internal registry; 71 is the maximum ever exposed over MCP** ... and **24 is the default**"). Re-measured off the resolved payload, not incremented: the roll inside `@playwright/mcp` 0.0.81 added two `core` tools and nothing else moved. **The default moved this time and did not last time** -- `core` is unconditional, so a tool arriving there is in the default surface, where the 0.0.80 pair landed in `devtools` and was not.*

*Corrected 2026-09-14 @ `playwright-core` 1.63.0-alpha-2026-08-31 (previously "3.4 MB ... a 78-entry tool array ... **78 is the internal registry; 69 is the maximum ever exposed over MCP** ... which also records that the per-capability breakdown was never counted"). Re-measured off the resolved payload, not incremented: the roll inside `@playwright/mcp` 0.0.80 added two `devtools` tools and nothing else moved. The last clause was separately stale -- that breakdown was counted on 2026-08-16 and the section it links to has said so since.* Its value is not browser control; Playwright for .NET does browser control perfectly well. Its value is the **ref-based accessibility snapshot system**, the response formatting, and the error handling -- the layer that turns a browser into something a language model can operate. That layer is large, subtle, actively developed upstream, and would drift permanently the day it is forked.

"We don't want to reimplement Playwright" is the easy half of this rule. The half that matters: **reimplementing the MCP tool layer is also reimplementation**, even though it never touches a browser API.

### The one sanctioned exception, if it is ever needed

`playwright-core` explicitly whitelists `"./lib/coreBundle"` in its `exports` map, so `require('playwright-core/lib/coreBundle')` is a supported import, not a blocked deep path. It exposes `browserTools` (a flat array of plain, inert objects), `filteredTools`, `createConnection`, and `BrowserBackend`. `defineTool` is literally the identity function -- there is no class, no registry, no side effect ([kb: tool surface](../kb/playwright/tools-and-artifacts.md#the-tool-surface-and-the-package-shape)).

This means in-process tool manipulation is *available* if the proxy approach ever proves insufficient. It is **not** the plan, it carries no type definitions and no semver guarantee, and taking it requires pinning `@playwright/mcp` and `playwright-core` together and re-verifying the tool array on every bump. Documented here so it is a considered decision, not a discovery.

---

Previous: [The parts](parts.md) | Next: [What comes with it](third-party.md) | [All of internals](README.md)
