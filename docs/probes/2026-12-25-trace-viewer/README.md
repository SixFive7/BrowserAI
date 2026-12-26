<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-25 -- what Playwright's trace viewer asks its server for

**What it re-establishes.** That the trace viewer's own files and one route for the
files of a trace folder are the whole server it needs, and that it opens a trace that is
not a ZIP archive only when the address names it `<trace>.json`. Cited by
[the kb entry](../../../kb/playwright/tools-and-artifacts.md#the-viewers-own-files-and-one-file-route-replay-a-trace-named-as-json----measured-2026-12-25)
and by row 237 of [the re-verification index](../../../kb/re-verification.md).

**What it touches.** It reads the two folders it is given, writes the request log it is
given and listens on one port of `127.0.0.1` until its standard input closes. It asks no
token of anyone, so while it runs every program on the PC can read the trace folder:
give it a trace made for the occasion.

## Run it

Python, standard library only:

```
uv run --no-project python -I serve.py <viewer folder> <trace folder> <request log>
```

The viewer is `payload\mcp\node_modules\playwright-core\lib\vite\traceViewer`, and the
trace folder is the `output\traces` of a session whose `browser_start_tracing` and
`browser_stop_tracing` have run. It prints the port it serves on. Open these two in a browser of a
BrowserAI session, with the trace's own number:

```
http://127.0.0.1:<port>/trace/index.html?trace=file%3Fpath%3Dtrace-<ms>.trace
http://127.0.0.1:<port>/trace/index.html?trace=file%3Fpath%3Dtrace-<ms>.json
```

On 2026-12-25 the first answered *Could not load trace* and the second replayed the
recorded page. Each line of the request log is one request: its path, the status and
size of the answer, any `Range` header, and the three `Sec-Fetch` headers.
