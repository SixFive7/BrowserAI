<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# The MCP protocol, and the client at the other end

**Versions in force** unless an entry says otherwise: `@playwright/mcp` 0.0.79 · `playwright-core` 1.63.0-alpha-2026-08-05 · `ModelContextProtocol` 2.2.0 · MCP protocol revision `2025-11-25` · Windows 11 Pro 26200.
Measured on [the reference machine](../README.md#the-reference-machine).

## The protocol split

**`@playwright/mcp` 0.0.79 caps at protocol `2025-11-25`.** The child never
*rejects* a version -- it caps or echoes silently: verified, offering
`1999-01-01` returned `2025-11-25` with no error, so a mis-negotiation produces
nothing to catch and the negotiated value must be asserted. `[FLOATS]`

> `Verified 2026-08-16 @ @playwright/mcp 0.0.79 / playwright-core
> 1.63.0-alpha-2026-08-05.` Re-measured from the other side as well as the
> original one: offering the deliberately-future `2999-01-01` returned
> `2025-11-25`, and offering `2025-06-18` returned `2025-06-18` -- so it caps a
> newer revision and echoes an older one, and does neither with an error. Both
> probes are now part of the snapshot generator, so the ceiling is recorded in
> [`upstream-snapshots/tools-list.json`](../../upstream-snapshots/tools-list.json)
> and a move is a diff.
>
> **The product half landed 2026-08-16, with the first published-AOT vertical
> slice.**
> `BrowserProxy.ConnectAsync` pins `McpClientOptions.ProtocolVersion`, logs
> `requested=... negotiated=...`, and throws if the two differ; `ProtocolSplitTests`
> asserts the logged pair against the ceiling the snapshot recorded, so the pin
> and the measurement can no longer drift apart silently.

**The two halves of the split are distinguishable by a method, not only by a
version string.** Measured 2026-08-16 by sending `server/discover` as the first
frame to each end of the running proxy: **BrowserAI answers `-32602`** -- *"The
`server/discover` request requires per-request metadata declaring a supported
protocol version"* -- while **the child answers `-32601` Method not found**. The
method exists on one side and not on the other, which a version string cannot
show, because a version can be echoed. Re-establish by running
`ProtocolSplitTests.TheServerKnowsTheNewOpeningMethodAndTheChildDoesNot`, which
asks both ends the same question in the same run. `[FLOATS]` *Renamed 2026-10-08
(previously `ProtocolSplitTests.TheServerReachesARevisionTheChildDoesNotImplement`)*:
BrowserAI no longer serves that revision, and refuses a request naming it
([below](#the-new-opening-request-and-the-one-revision-browserai-offers----measured-2026-10-08)).
*Corrected 2026-12-25 (previously that sentence alone)*: BrowserAI serves that revision
again to a request that names it ([below](#both-revisions-served----measured-2026-12-25)), and a
`server/discover` that names none is still answered `-32602`.

> The same run also confirms the downward pin is independent of the caller:
> offering `2025-06-18` to BrowserAI returns `2025-06-18` while the child
> session in that same process is at `2025-11-25`. A server that merely
> forwarded the child's answer would return `2025-11-25` there.
>
> ⚠️ `Corrected 2026-10-08 @ ModelContextProtocol 2.2.0 (previously "offering
> 2025-06-18 to BrowserAI returns 2025-06-18")` -- **true of every build until
> the pin, and not since.** BrowserAI offers exactly `2025-11-25`, and the SDK
> answers a caller offering `2025-06-18` with it;
> `ProtocolSplitTests.ACallerOfferingAnOlderRevisionIsAnsweredWithTheOneBrowserAiOffers`
> holds the new answer, and was watched red against the unpinned build, which
> still answered `2025-06-18`. The two negotiations stay separate in the code; they
> happen to name one revision. *Added 2026-12-25 by addition:* `initialize` still answers
> `2025-11-25` whatever it is offered, and BrowserAI offers `2026-07-28` beside it, to a
> client that opens without one ([below](#both-revisions-served----measured-2026-12-25)).

**The current spec is `2026-07-28`, a breaking rewrite.** It removes `initialize`
and `notifications/initialized`, adds `server/discover`, replaces server→client
requests with the MRTR retry pattern, and deprecates Roots, Sampling and Logging.
**SEP-2567 removed protocol-level sessions outright**, and *Tools § Capabilities*
states the tool set "MAY change over time ... but MUST NOT vary per-connection or
as a side effect of other requests on the connection." `ping` was removed at
`2026-07-28`. SEP-2567 also names `destroy_*` and `list_*` as the documented
companions to a creation tool. `[STABLE]` -- a published revision does not move.

**The .NET SDK implements every revision from `2024-11-05` through `2026-07-28`**
and shipped `2026-07-28` support on the spec's release date. `[FLOATS]`

**`DiscoverProbeTimeout` is 5 seconds by default.** With the client version left
unpinned, the client probes the child with `server/discover` first; if the child
drops the unknown method instead of answering, **every child spawn costs a flat
5 s against a baseline of about 450 to 500 ms**, presenting as "browser automation got slow"
with no error anywhere. The SDK's own test base class pins it explicitly, citing
[csharp-sdk#1701](https://github.com/modelcontextprotocol/csharp-sdk/issues/1701)
-- CI slowness tripped the probe there. *Read 2026-11-17*: #1701 is still open, labelled
bug, area-tests, ready for work and P3, milestone 2.x, unchanged since 2026-08-09; and the
5 s default is unchanged at ModelContextProtocol 2.4.0, read off the shipped assembly. *Read 2026-12-21*:
#1701 is still open with the same labels and milestone, its `updatedAt` 2026-07-27T10:41:04Z, which
is earlier than the 2026-08-09 named above; and the 5 s default is unchanged at ModelContextProtocol
2.5.0, read off the shipped `lib/net11.0` assembly. `[FLOATS]`

*Measured 2026-12-25 @ ModelContextProtocol 2.5.0 on .NET 11.0.1 by addition (previously
"a ~300 ms baseline", which had no dated run).* A probe timed `McpClient.CreateAsync` from
the spawn of the payload's `node` with its `@playwright/mcp` (Playwright
1.67.0-alpha-2026-12-17) to a connected client, pinned to `2025-11-25` and unpinned in
turn, three batches of ten pairs on a machine doing other work. In the two quieter batches
the best was 449 ms pinned and 428 ms unpinned, the medians 507 and 481 ms pinned and 509
and 498 ms unpinned; under heavy load the best was 536 and 602 ms. **So the baseline is
about 450 to 500 ms here, and the probe adds nothing to it**, because this child answers
the unknown `server/discover` with an error instead of dropping it. The flat 5 s would be
ten times the start.

> **Asserted, not remembered, since 2026-08-16.**
> `FakeChildHarnessTests.TheClientPinIsWhatSkipsTheDiscoverProbe` reads the 5 s
> default off `McpClientOptions` and then proves the mechanism from three sides
> against an in-process double: pinned, **no** `server/discover` is sent;
> unpinned, it is; unpinned against a double that drops the method, the connect
> pays the whole timeout. Our `TestDefaults` pins the probe **short** (250 ms),
> the opposite of upstream's fixtures, because every peer in that layer is a
> double that answers instantly -- so a probe running to its timeout is a defect
> to surface fast, not latency to tolerate. That is also why the row's
> wall-clock half is now [row 16a](../re-verification.md) and stays
> manual: a deliberately short pin cannot measure the production
> baseline of about 450 to 500 ms.

## The client: Claude Code

`[FLOATS]` on a client version this project does not control.

**Tool names and server `instructions` load eagerly; schemas are deferred --
measured 2026-09-23 @ Claude Code 2.1.281, from inside a session with this
server connected and no tool of it called.** The `instructions` string was
present in full and **all 79 tool names** arrived as a bare list carrying
the client's own sentence *"Their schemas are NOT loaded -- calling them
directly will fail with InputValidationError"*; no description and no
`inputSchema` existed for any of them until one was fetched on demand, which
then returned the whole definition. ⚠️ **Two corrections to what this used
to imply. The split is per TOOL, not per server** -- three tools of another
server arrived with full schemas unasked while five of that same server
arrived deferred -- **and `instructions` is not the only channel that
reaches the model**: the names reach it too, and an eagerly-loaded tool's
description reaches it as well. What is true is narrower and is what the
design rests on: **for a tool the client defers, nothing but its name
reaches the model until something fetches the schema**, so `instructions` is
the only channel *this server* can count on. `[FLOATS]` on a client version
this project does not control.

*Run again 2026-12-25 @ Claude Code 2.1.358 by addition, and unchanged:* inside a live
session, all 72 tool names of this server came as a bare list under the same sentence, its
`instructions` in full, and `browserai_list`'s whole definition once it was asked for. Two
tools of another server came with full schemas unasked. What decides it per tool was
captured too: a stand-in server with nine tools marked one of them with `_meta:
{"anthropic/alwaysLoad": true}`, and that one arrived with its description and schema in
the first request while the other eight arrived by name, 9 of 9.

**Server `instructions` and every tool description are truncated silently at
2 KB.** The tail simply does not exist and nothing a server can see reports it.
[What *"2KB each"* means is measured below](#what-2kb-each-means----measured-2026-08-18--claude-code-21234).

> **What BrowserAI actually spends of that, re-measured 2026-09-21 off the
> published binary's own `initialize` response: 2,026 characters and `2,036`
> bytes, leaving 22.** *Corrected 2026-09-21 (previously "re-measured
> 2026-08-18 ... 1,261 characters and `1,276` bytes, leaving 772. The three mode
> lines cost **106, 121 and 92 bytes** apiece, plus a newline each, measured from
> the same emitted string").* The mode lines were deleted on 2026-08-20 and six
> further changes have landed in the string since; the 2026-08-18 reading was
> true when it was taken and none of them came back here. The figure is reported
> and not gated -- `ModelSurfaceTests` gates the 2,048 cap -- which is why
> nothing went red while it aged.
>
> ⚠️ **Corrected 2026-08-18 (previously "measured 2026-08-16 at build-order step
> 13: 1,613 characters and `1,628` bytes, leaving 420 ... the difference is almost
> entirely the mode lines carrying what each mode *refuses* as well as what it
> grants -- which is the half a model needs to choose correctly ... **Planting a
> fourth mode measured its cost at 223 bytes**, so the headroom absorbs exactly
> one more mode and a fifth would need the lines shortened").** The `refuses`
> half was rendered from the `(tool, mode)` permission policy, and that policy
> was removed -- it was never a boundary against the caller, who chooses the
> session directory and reads the profile inside it as the same Windows user. So
> the string lost 352 bytes and the mode lines now say only what a mode **is**.
> **The 223-byte figure is not carried forward**: it was measured against a line
> shape that no longer exists, and an adjusted number is indistinguishable from a
> measured one. What replaces it is the per-line costs above, taken from the
> emitted string, which is the same question asked in a form anybody can re-ask.
>
> Re-establish by running
> `ModelSurfaceTests.TheInstructionsStringFitsTheClientsSilentTruncationBudget`,
> which measures in **characters**, because that is the unit the client counts.
> *Corrected 2026-08-18 (previously "which measures in **bytes**: the string
> carries `·` (2 bytes) and `-` (3 bytes), so a character count under-reports
> precisely the string that uses them").* The byte figure is still printed and is
> still the larger of the two; it is simply not the one that is capped -- see the
> measurement below. `[FLOATS]` on our own wording, not on a client
> version.

### What *"2KB each"* means -- measured 2026-08-18 @ Claude Code 2.1.234

The documented sentence is *"Claude Code truncates tool descriptions and server
instructions at 2KB each"*, and **"each" does not say each what.** Two readings
were live: per string, or per whole serialized tool -- name, description and the
entire `inputSchema` in one bucket. This project read it per string and
[said in the constant that it was an assumption](../../src/BrowserAI/Proxy/ClientTruncationBudget.cs);
a maintainer of another MCP server had reported trimming a description and fixing
nothing, which is what the per-tool reading predicts. **It is per string.**
`[FLOATS]` on a client version this project does not control.

**Method -- the client's own outbound request, never a model's recollection.**
Claude Code honours `ANTHROPIC_BASE_URL`, so it was pointed at a local HTTP
server on `127.0.0.1` that records the request body and answers with a minimal
SSE stream; `ANTHROPIC_AUTH_TOKEN` was set to a throwaway string, so no real
credential and no real API call was involved and the experiment costs nothing.
A probe MCP stdio server published strings of exact length carrying unique
end-markers, registered with `claude mcp add --scope user` against a **scratch
`CLAUDE_CONFIG_DIR`**. The `tools` array in the captured
`POST /v1/messages?beta=true` body is then byte-for-byte what the model receives,
so every figure below is read, not inferred. **Reproduced twice, against
`sonnet` and `haiku`, identical both times** -- the cut is client-side and
model-independent.

| Question | Answer | The probe that settles it |
|---|---|---|
| Per string, or per serialized tool? | **Per string.** There is no per-tool bucket | A tool whose whole entry was **4,578 B** -- a 1,500-character description plus four 700-character parameter descriptions, every string under the cap -- arrived **intact**. Entries of **17,411 B** and **20,172 B** arrived intact too |
| Bytes, or characters? | **UTF-16 characters. A byte count is never consulted** | A 2,048-character description weighing **6,004 bytes** of em dashes arrived **whole**, while a 2,600-character ASCII one was cut |
| Where exactly? | The predicate is **`length > 2048`**, and the cut is to 2,048 | 2,047 intact · 2,048 intact · 2,049 cut, published as a triple in one run |
| Code units, or code points? | **UTF-16 code units**, and the cut is surrogate-aware | 1,539 code points spread over 3,000 units was cut. Where unit 2,048 would split a surrogate pair the cut backs off to **2,047**, and the delivered string is well-formed |
| Are `inputSchema.properties[*].description` strings truncated? | **No. Not at all** | A parameter description of **20,000** characters arrived whole, on a tool whose own description was 39 characters |
| Is there a total budget across `tools/list`? | **No** | **202 tools totalling 348,314 B** of tool entries went in one request (body 392,983 B): nothing dropped, nothing cut, every end-marker present |
| What does truncation look like? | A hard positional cut with **`... [truncated]`** appended -- U+2026, a space, `[truncated]`; 13 characters -- so a truncated string arrives at **2,061** | Every cut string in every run ended in exactly that, and the surviving prefix was identical to the published one |

⚠️ **The suffix is visible to the model and invisible to the server.** It is added
after the JSON-RPC response has left the server, so nothing a server can observe
reports it -- **a server cannot detect its own truncation**, which is why the gate
is a build failure, not a run-time check. A *model* can see it, so
*"did this arrive whole?"* is answerable by asking and unanswerable by logging.

**Server `instructions` are capped the same way and delivered somewhere else than
the obvious place.** They arrive inside a `<system-reminder>` block in the
**`messages`** array, under a `## <server-name>` heading alongside every other
connected server's, and not in the `system` prompt -- cut at 2,048 characters
with the same suffix. A 2,600-character probe `instructions` string lost
everything past 2,048.

> ⚠️ *Corrected 2026-11-17 @ Claude Code 2.1.326 by addition (previously "The predicate is
> **`length > 2048`**, and the cut is to 2,048", for tool descriptions and server
> `instructions` alike).* **The cut is at `length > 4096` now, for a tool description sent
> up front and for server `instructions`, and with the client's defaults no MCP tool
> description is sent up front at all.** Re-measured with the probe record's own
> `capture.js` and a fourth probe server publishing descriptions of 2,047, 2,048, 2,049,
> 2,600, 4,095, 4,096, 4,097 and 5,000 characters, a 20,000-character parameter description
> and `instructions` of 5,000, through `claude -p` with `--strict-mcp-config`, a scratch
> `CLAUDE_CONFIG_DIR` whose settings refuse this repository's project servers, and a
> throwaway `ANTHROPIC_AUTH_TOKEN`, so no model was called and no credential used. With
> the defaults the captured request carried 14 tools, `ToolSearch` among them, and none of
> the probe's: an MCP tool waits behind tool search. With `ENABLE_TOOL_SEARCH=false` all
> nine went up front: 4,096 characters and fewer arrived whole, 4,097 and 5,000 arrived as
> their first 4,096 and the same 13-character suffix, 4,109 in all, and the parameter
> description arrived whole. `instructions` was cut at 4,096 with the suffix in every
> capture, inside `messages` as before. Reproduced against `sonnet` and `haiku`,
> identical. Claude Code's changelog, read on 2026-11-17, says the same under 2.1.296,
> *"Changed the default limit on MCP tool descriptions sent up front and on MCP server
> instructions from 2,048 to 4,096 characters"*, and under 2.1.295 that a description the
> model loads through tool search is cut at 16,384. That second figure was read there and
> not measured: loading a description through tool search takes a model turn that calls
> the search. `ModelSurfaceTests` still holds every string to 2,048, which is inside both
> limits. [Evidence](../../docs/evidence/2026-11-17-description-limit/README.md).
>
> *Run again 2026-12-25 @ Claude Code 2.1.358 by addition, and unchanged, with the second
> figure measured.* A stand-in server and a local model stub, through `claude -p`, the
> stream-json transport and the terminal UI, three runs each. With
> `ENABLE_TOOL_SEARCH=false`, descriptions of 2,048, 2,049, 4,095 and 4,096 characters
> arrived whole, and 4,097, 5,000, 16,385 and 20,000 as their first 4,096 and the
> 13-character suffix; `instructions` of 4,097 were cut the same way,
> and of 4,096 arrived whole in two further runs, through `claude -p` alone and with the
> client's defaults. With the client's defaults and a turn that loaded every tool through `ToolSearch`,
> 2,048, 4,097, 16,383 and 16,384 arrived whole, and 16,385 and 20,000 as 16,384 and the
> suffix, 9 of 9. The 20,000-character parameter description was whole in both. In the
> captured request a `<` inside `instructions` is written `&lt;`, which BrowserAI's own
> instructions do not contain.

**What it means for BrowserAI: nothing is truncated, and nothing ever was.**
Measured against the same capture with the shipped binary registered, the surface
sends **65 tools totalling 51,149 B** of tool entries and not one of them is cut.
The largest description is `browserai_init` at **1,623 characters** of 2,048; its
whole entry is **3,360 B**, which is over 2,048 and irrelevant, because the bucket
it would have overflowed does not exist. `instructions` is **1,261 characters**.
*This retires the standing worry that `browserai_init` was silently truncated on
every session.*

⚠️ **Both figures in that paragraph are the 2026-08-18 reading and both have
moved. Re-measured 2026-09-21** off the published binary's own wire, through
`ModelSurfaceTests.EveryModelFacingStringFitsTheClientsSilentTruncationBudget`,
which writes every length to `.work/description-budget.txt` on a run that
passes: `instructions` is **2,026 characters / 2,036 B** and `browserai_init` is
**1,877 characters / 1,889 B**, the largest description in the
surface. The paragraph above is left standing because what it establishes -- that
there is no per-tool bucket and nothing is truncated -- is unaffected by either
number; what has aged is the two measurements inside it.

**Re-establish it** in about fifteen minutes, with no cost and no credential:

1. Write a capture server: an HTTP listener on `127.0.0.1` that writes each
   request body to a file and replies to `/v1/messages` with a minimal
   `message_start` ... `message_stop` SSE sequence, and to `count_tokens` with
   `{"input_tokens":1}`. Redact `authorization` before writing anything.
2. Write a probe MCP stdio server -- raw JSON-RPC over stdin/stdout answering
   `initialize`, `tools/list` and `tools/call` -- publishing descriptions of exact
   length whose final token is a unique marker, at sizes straddling 2,048.
3. `claude mcp add <name> --scope user -- <node> <probe.js>` with
   `CLAUDE_CONFIG_DIR` pointed at a scratch directory. **Never the operator's
   own.**
4. Run `claude -p "Reply with the single word OK."` with
   `ANTHROPIC_BASE_URL=http://127.0.0.1:<port>` and a throwaway
   `ANTHROPIC_AUTH_TOKEN`. `ANTHROPIC_API_KEY` does **not** work -- the client
   reports *"Not logged in"* against an unapproved key, and the bearer-token
   variable is the one that bypasses that.
5. Read `tools` out of the largest captured body and diff each string against
   what the probe published.

The scripts as run are in
[`docs/probes/2026-08-18-truncation/`](../../docs/probes/2026-08-18-truncation/README.md),
and the complete recipe, written for a project that has never heard of
BrowserAI, is [`RECIPE.md`](../../docs/probes/2026-08-18-truncation/RECIPE.md)
beside them. *Corrected 2026-09-16 (previously "live in `.work/truncation/` on
the machine that ran them and are deliberately untracked -- they are scratch, not
product").*

**`notifications/tools/list_changed` handling changed, and the charter's citation
is stale.** *"Claude Code registers no handler"* was accurate at **2.0.65**
(Dec 2025) -- issues
[#13646](https://github.com/anthropics/claude-code/issues/13646) and
[#4118](https://github.com/anthropics/claude-code/issues/4118). At **2.1.231 it
is false**: measured twice, the client re-listed in **1-2 ms** and the model
called a tool that appeared only in the second list. This does **not** unlock a
per-connection tool list -- SEP-2567 stands -- but the cited issues need re-dating.

> ⚠️ *Narrowed 2026-10-03 @ Claude Code 2.1.288 by addition.* **The handler is
> registered only for a server that declares `capabilities.tools.listChanged`.**
> Read in the 2.1.288 bundle at all three places Claude Code registers one, the
> headless and SDK client, the terminal UI and the device bridge, each gated on
> that capability; and measured: against a server answering `"tools":{}`, which is
> what BrowserAI declares, the notification was ignored 9 of 9 on 2026-10-03,
> through `claude -p` and the stream-json transport, and 3 of 3 on 2026-09-25;
> with `"listChanged":true` declared it re-listed at once, 3 of 3 and 6 of 6. So a
> re-list is a property of the pair, and this product's half of it is not there.
> [Evidence](../../docs/evidence/2026-10-03-q369-tool-list-refresh/README.md).
>
> *Corrected 2026-12-25 @ Claude Code 2.1.358 by addition (previously "The handler is
> registered only for a server that declares `capabilities.tools.listChanged`").* **The
> client re-lists for a server that declares `"tools":{}` too, on a first connection.** A
> stand-in answered its first call and sent the notification at once: against `"tools":{}`
> the client sent `tools/list` again 9 of 9, 2 to 411 ms after it, through `claude -p`,
> the stream-json transport and the terminal UI, three runs each, and with
> `"listChanged":true` 6 of 6; the tool that only the second list held was then in the
> model's next request. The bundle could not be read for the gate: at 2.1.356 and 2.1.358
> `claude.exe` carries no readable JavaScript any more. So BrowserAI could now move a live
> Claude Code session to a new tool list by sending the notification, which at 2.1.288 it
> could not.

> ⚠️ *Re-dated 2026-11-17 by addition, read through GitHub's API on 2026-10-14 and
> 2026-11-17, unchanged between the two.* **#13646** was closed as a duplicate by its own
> author on 2025-12-11, the day it was opened, and locked on 2025-12-19. **#4118** was
> closed as completed on 2026-05-23 by a Claude Code collaborator, in these words:
> *"Handling for `notifications/tools/list_changed` shipped in 2.1.0 and is active in
> current versions"*, and locked on 2026-09-02. So the change the paragraph above dates
> between 2.0.65 and 2.1.231 came with 2.1.0, by Claude Code's own word; the 2.1.231
> measurement stands as taken.

## Registering BrowserAI with the client

Measured 2026-08-16 @ **Claude Code 2.1.233** (`claude.exe`, native install at
`%USERPROFILE%\.local\bin`), while building
[BrowserAI's own client registration](../../ARCHITECTURE.md#the-mcp-server). Every run below wrote into a
**scratch `CLAUDE_CONFIG_DIR`**, never the operator's real configuration.
`[FLOATS]` on a client version this project does not control.

**`claude mcp add --scope user` writes `mcpServers.<name>` into
`$CLAUDE_CONFIG_DIR\.claude.json`** -- one entry, `{type, command, args, env}` --
and prints the file it modified. Unset, that directory is `%USERPROFILE%`. The
override is what makes a real registration testable without touching the file
the operator's own client is using.

**No elevation.** Both `add` and `remove` succeeded from a **non-elevated,
non-administrator** token (`WindowsPrincipal.IsInRole(Administrator)` = false) --
they write the invoking user's own file. Stated because
[the logon-task assumption was wrong the same way](../windows/detection.md#the-logon-sweep-task):
`schtasks` and the Task Scheduler COM API both answer `Access is denied` from
that same token, so *"a per-user operation needs no elevation"* is not something
this machine grants for free.

**Timings, three runs each:** `add` **613 / 645 / 636 ms**, `remove` **671 / 668 /
646 ms**. Against the fast-exit hook budgets -- `--veloapp-install` 30 s,
`--veloapp-updated` 15 s, `--veloapp-uninstall` 60 s
([kb](../packaging/velopack.md#nativeaot-hooks-and-vpk-output)) -- that is 15×
headroom on the tightest one. `[MACHINE]`

⚠️ **`add` is not idempotent, and every failure it has exits 1.** A second `add`
of the same name exits **1** printing *"MCP server browserai already exists in
user config"*; a `remove` of a name that is not there exits **1** printing *"No
MCP server named \"browserai\" in user scope"*. There is no exit code that
distinguishes either from a real failure, so **the words are the only
discriminator there is** -- which is why RegisterAI reads the entry before every
write, so it never asks for an `add` that exists or a `remove` that does not, and
reads it back after, and why its own `RealClientTests` holds both texts against
the real client. *Corrected 2026-10-03 (previously "which is why
`McpClientRegistration` matches on them and why
`RegistrationTests.TheClientStillSaysWhatTheExitCodesCannot` asserts both against
the real client on every run that has one. Getting it wrong is safe in one
direction only: an unrecognised wording reports the pass as failed, which is
loud; it never reports a registration that did not happen as done"), when
BrowserAI's registration moved to RegisterAI.*

**`claude mcp get` starts the server.** It health-checks, so it reported
*"✘ Failed to connect"* for a path that does not exist -- **and still exited 0**,
which is the `list`/`get` behaviour already recorded below. It is therefore
unusable as a presence check inside an install hook: it is slow, it has a side
effect, and against a real registration it would spawn BrowserAI from inside
BrowserAI's own installer.

### The whole lane, against a real installer -- 2026-08-16

`Setup.exe --silent --installto <scratch>` at 0.9.0, updated to 0.9.1, rolled
back to 0.9.0, uninstalled. `CLAUDE_CONFIG_DIR` was pointed at a scratch
directory for every process in the chain, and the operator's real
`~\.claude.json` was **SHA-256-identical before and after** the whole run. That
hash comparison is the assertion, not a courtesy: an installer that registered
itself into the wrong file would otherwise pass every test in this table.
`[MACHINE]`

| Step | What the registration did | Time in the hook |
|---|---|---|
| Install 0.9.0 | `Registered`, command = `<root>\current\BrowserAI.exe` | **1.41 s** of a 30 s budget |
| Stub vs. registered binary | **392,704 b** at the root against **17,911,808 b** in `current\` -- the registered path is the second | - |
| Update 0.9.0 → 0.9.1 | `AlreadyRegistered`; the entry and its path **unchanged** | **0.67 s** of a 15 s budget |
| Rollback 0.9.1 → 0.9.0 (`rollback=True deltas=0`) | `AlreadyRegistered`; unchanged again | 0.67 s |
| Uninstall | `mcpServers` is `{}` | whole uninstall **1.78 s** of a 60 s budget |

**Why an update changed nothing was the finding of the day, and both halves of
it have since stopped being true.** ⚠️ *Corrected 2026-09-16 (previously "The
registered path is `<root>\current\BrowserAI.exe`; an update replaces that
directory wholesale and the path is identical either side, so there is nothing to
correct").* The registered path is
**`<root>\current\BrowserAI.Server.exe`** since the two-binary split of
2026-09-15 -- `BrowserAI.exe` is the configuration app now -- and *"nothing to
correct"* was the premise that split destroyed: every registration written before
that day names a file the update deletes, and leaving it alone gives a person a
window where they asked for a server. `McpRegistrar.Repair` exists for exactly
that case and re-points an entry of ours that no longer resolves. The half that
survives is the last one: the client's configuration lives outside the install
root entirely, where no update can reach it. **The measurements in the table above
are unchanged** -- they were taken against the layout of their own date and are
what that day's `AlreadyRegistered` cost.

**A hook must write its own log inside itself.** `VelopackApp.Run()` exits the
process once it has served a hook, so anything buffered for later replay is
discarded -- `Program.Main`'s replay of Velopack's own records can never run on a
hook path. Confirmed by reading `<root>\logs\browserai-*.log` after the install:
all three registration records are on disk, written by the hook's own pid.

⚠️ **A clientless machine could not be simulated and the gap is named.** The
fallback directory resolves from the process token, not from
`%USERPROFILE%`, so it cannot be redirected
([kb](../windows/processes.md#the-win32-interop-surface)), and moving the
operator's installed `claude.exe` aside was refused as too destructive to run. What *was* measured on the real
installed binary: the hook exits **0 in 1,367 ms** with `PATH` stripped to
`system32`, registering through the fallback. The absent-client path is exercised
through the `IRegistrationCommand` seam instead.

### The SDK refuses EVERY protocol version but the pinned one -- measured 2026-09-23

`[FLOATS]` ModelContextProtocol 2.2.0.

**Against a fake server echoing a chosen `protocolVersion`, with the client
pinned to BrowserAI's own `2025-11-25`, seven arms:** the exact echo **connected**;
`2025-06-18`, `2024-11-05`, `2026-07-28`, `1999-01-01` and an explicit `null` all
threw `ModelContextProtocol.McpException` -- *"Server protocol version mismatch.
Expected 2025-11-25, got X"* -- out of `McpClient.CreateAsync`; and omitting the
field threw `JsonException` for a missing required property.

⚠️ **So it is not a downgrade check, it is an equality check -- and the
CONTRACT is the weaker one.** The SDK's own XML doc for
`McpClientOptions.ProtocolVersion` promises only that the client *"refuses to
downgrade below it"*, so an upward or lateral echo is unpoliced by contract even
though 2.2.0 polices it in fact. `ChildConnection` keeps its explicit check for
that reason and says in place that it cannot currently fire.

**Re-establish** by driving `McpClient.CreateAsync` at a stdio server that answers
`initialize` with a chosen `protocolVersion`, one arm per value, with the exact
echo as the control. The rig is `.work/assumed-2026-09-23/src/probes/`; the output
is `probe-C-negotiation.txt`.

*Run again 2026-12-25 @ ModelContextProtocol 2.5.0 (4e4544d1) on .NET 11.0.1 by addition,
and unchanged:* the same seven arms answered as at 2.2.0.
`McpClientOptions.DiscoverProbeTimeout` reads 5 s by default there. The rig named above no
longer stands in `.work`, which is cleared of what nobody touched for a month, so the run
used a new probe of one project and one stand-in server; it is kept with that day's
evidence.

## Registering with Codex, and what its startup timeout costs -- measured 2026-09-24

`[FLOATS]` codex-cli **0.155.0-alpha.9.2**, Windows 10.0.26200, BrowserAI's published
NativeAOT server. Every reading below was taken with `CODEX_HOME` forced at a
scratch directory; the real `~/.codex` was never written.

**The CLI is not on PATH for a desktop-app install, and that is the finding the
discovery order exists for.** On this machine `codex` resolves through
`%LOCALAPPDATA%\OpenAI\Codex\chrome-native-hosts-v2.json`, whose
`entries[].paths.codexCliPath` names
`~\.codex\plugins\.plugin-appserver\codex.exe`. `command -v codex` finds
nothing. A product that looked only at PATH would report no client on a machine
with Codex installed, which reads as *BrowserAI does not support Codex*.

**What `mcp add` writes**, read straight back off disk:

```
[mcp_servers.browserai]
command = 'C:\x\BrowserAI.Server.exe'
```

A TOML **literal** string, so a Windows path needs no escaping and BrowserAI never
has to produce one.

**What `mcp list --json` answers** is a bare array, and it carries more than the
command:

```
[{"name":"browserai","enabled":true,"disabled_reason":null,
  "transport":{"type":"stdio","command":"C:\\x\\BrowserAI.Server.exe","args":[],
               "env":null,"env_vars":[],"cwd":null},
  "startup_timeout_sec":null,"tool_timeout_sec":null,"auth_status":"unsupported"}]
```

That is why BrowserAI asks the client instead of reading the TOML: the JSON answers
the ownership question directly, and a client that changed its own file format costs
this product nothing.

**Idempotent in both directions, confirmed first-hand.** Three consecutive
`mcp add browserai -- <cmd>` calls each exit **0**; `mcp remove browserai` exits
**0**; and a second `mcp remove` of a server that is no longer there also exits
**0**. So there is no already-exists and no nothing-to-remove failure to recognise,
which is the opposite of Claude Code on both counts.

**Project scope is the same command with `CODEX_HOME` moved.**
`CODEX_HOME=<repo>\.codex codex mcp add ...` exits 0 and writes
`<repo>\.codex\config.toml`. The directory must exist first.
⚠️ *The `tmp\arg0` residue an earlier run of this rig recorded did NOT appear
here*: the only file under `<repo>\.codex` afterwards was `config.toml`. So the
residue is not reliably produced, and anything that cleans it up has to tolerate its
absence.
⚠️ *Added 2026-09-24 at 08:20Z, by addition: a later run DID produce it, and it is
two DIRECTORIES.* An `mcp add`, an `mcp list --json` and an `mcp remove` under a
scratch project home left `tmp\` and `tmp\arg0\`, both empty, beside a
`config.toml` of 0 bytes; the CLI's own warning line calls what it tried to put
there *PATH aliases*. Both readings are true of their moment. The registrar removes
the two innermost first and only while they are empty, and never the `config.toml`
-- see [what Codex hands a stdio server](#what-codex-hands-a-stdio-server-and-how-it-ends-one----measured-2026-09-24).
⚠️ *Corrected 2026-09-24 @ codex-cli 0.155.0-alpha.9.2, by addition (previously "So
the residue is not reliably produced").* **The Q288 rig produced it every time: 18 of 18
project setups**, each an `mcp add` and an `mcp get --json` with `CODEX_HOME` at a
scratch project's `.codex`, listed `config.toml`, `tmp` and `tmp\arg0` there afterwards
([evidence](../../docs/evidence/2026-09-24-codex-expansion/README.md),
`files.projectDotCodexListing` in each run's `setup.json`). The same runs show what it
is for: every server an app-server started carried `<CODEX_HOME>\tmp\arg0\codex-arg0`
and a random suffix as the FIRST entry of its PATH, unless its own entry set a PATH. The
one earlier run that left nothing is unexplained and stays recorded above; the cleanup
still tolerates an absent residue, which costs nothing.

⚠️ **`codex mcp add` ACCEPTS NOTHING THAT PERSISTS A STARTUP TIMEOUT.** Its whole
option set is `-c key=value`, `--env KEY=VALUE`, `--enable FEATURE`, `--url` and
`--bearer-token-env-var`. `startup_timeout_sec` is a `config.toml` key
(`mcp_servers.<id>.startup_timeout_sec`, default **10** seconds) and there is no flag
for it. And `-c` is not a way in: `codex mcp add browserai -c
mcp_servers.browserai.startup_timeout_sec=30 -- <cmd>` **fails** with *"failed to
load configuration ... invalid transport in `mcp_servers.browserai`"* and writes
nothing, because the override creates a partial server table the loader then rejects.
So a product that does not write the TOML cannot set this key, and BrowserAI does not
write the TOML.

**Which is fine, because nothing needs it.** Measured over three rounds against the
published `BrowserAI.Server.exe`, driving `initialize` and then `tools/list` over
stdio and timing from `spawn`:

| | round 1 | round 2 | round 3 |
|---|---|---|---|
| `initialize` answered | **342.4 ms** | **340.1 ms** | **332.0 ms** |
| `tools/list` answered, 79 tools | 350.4 ms | 347.7 ms | 339.3 ms |

The handshake is **three hundred and forty milliseconds against a ten-second
budget**, and the surface child's own `tools/list` is inside it -- the 79 tools come
from a node child that was spawned, handshaken and answered within that figure.
*Added 2026-10-08 by addition: since that day the server spawns no child for its
tool list, which is compiled into the binary
([kb](../playwright/tools-and-artifacts.md#the-list-compiled-into-the-binary-is-the-childs-own-bytes----measured-2026-10-08)),
so these figures are a measurement of the build that did, and have not been
re-taken.*

⚠️ **WHAT WAS NOT MEASURED, and it is the only path that could approach the
budget.** These rounds are warm: the binary had just been published and the payload
was in the file cache. A genuinely cold first start reads a 19 MB server, a 93 MB
`node.exe` and a ~117 MB payload from disk for the first time, and nothing here
establishes what that costs on a slow or contended disk. **The first-run browser
download is NOT this path**: provisioning is 331.1 MB and 21 to 22 s (re-measured 2026-12-21 at chromium 1259, previously 217.6 MB and 17 to 21 s at 1254; re-measured 2026-11-17 at chromium 1254, previously 208.8 MB and 13 to 17 s at 1247; re-measured 2026-10-03 at chromium 1247, previously 207.3 MB and ~10.8 s), and it happens on
the first browser call and not during startup, so it cannot reach a startup timeout
-- it reaches a TOOL timeout instead, which Codex defaults to 60 s.

> ⚠️ *Corrected 2026-10-03 @ codex-cli 0.155.0-alpha.9.2 and 0.160.0, by
> addition (previously "default **10** seconds", "a ten-second budget" and
> "which Codex defaults to 60 s").* **Codex's default startup timeout is 30 s,
> and its default tool timeout is more than 75 s.** Measured with a
> `config.toml` that sets neither key, against a stand-in server that answers
> late, with `CODEX_HOME` in scratch and no window. Through `codex app-server`, a
> server answering `initialize` after 15 s was reported `ready` at 15.1 s, and one
> answering after 35 s was reported `failed` at 30.0 s with Codex's own *"MCP
> client for `browserai` timed out after 30 seconds. Add or adjust
> `startup_timeout_sec` in your config.toml"*, at both versions. Through `codex
> exec`, a tool call answered after 75 s completed and the answer reached the
> model, at both versions. Codex's source names 30 s and 300 s at both tags
> (`rmcp_client.rs:103-104` and `connection_manager.rs:332-338` at 0.155,
> `rmcp_client.rs:105-106` at 0.160); the 300 s was read there and not measured.
> So BrowserAI's 340 ms handshake sits against thirty seconds, and the 13 to 17 s
> first-run download against a tool timeout no measured provisioning reaches.
> ⚠️ **And `codex exec` does not wait for a slow server at all.** With
> `initialize` answered after 15 s or 35 s, its first turn went to the model
> about 1.2 s after the server started, with no BrowserAI tool in the list, and
> the run ended about 2 s after it began, 4 of 4 over the two versions; a server
> that answered at once was in the list and was called, 2 of 2. Under `exec`, a
> server that is still starting a second in misses that turn, whatever the
> startup timeout says. The runs and the rig:
> [the batch](../../docs/evidence/2026-10-03-codex-default-timeouts/README.md).
>
> *Added 2026-12-21 by addition:* at codex-cli 0.178.0-alpha.5 a server that had not
> answered within the 30 s was started a second time and reported failed at
> 60.03 to 60.06 s, and a call was given up at 300 s, measured to the end:
> [the measurement](#a-start-made-twice-and-a-call-given-up-at-300-s----measured-2026-12-21).
> The readings above stand for 0.155 and 0.160.

**Re-establish** by pointing a stdio driver at the published server, writing
`initialize` and timing the first framed answer, then `tools/list`; and by reading
`codex mcp add --help` for the option set. The probe is
`.work/startup-probe.mjs` in the batch that produced this entry.

### A start made twice, and a call given up at 300 s -- measured 2026-12-21

codex-cli **0.178.0-alpha.5**, and **0.179.0-alpha.5.1** for the progress arm alone,
Windows 11 Pro 10.0.26300, through `codex app-server` and `mcpServer/tool/call`
against stand-in stdio servers that answer late, never BrowserAI: five runs on
2026-12-21 between 05:44Z and 05:56Z, each with an app-server of its own and a scratch
`CODEX_HOME`, `CLAUDE_CONFIG_DIR`, `HOME` and `USERPROFILE`, no window and no model
turn. The [rig](../../docs/probes/2026-12-21-codex-time-limits/README.md), and
[the runs](../../docs/evidence/2026-12-21-codex-time-limits/README.md) with the line each
figure below rests on.

| Set in the server's table | The stand-in | What Codex did, at 0.178.0-alpha.5 unless named |
|---|---|---|
| nothing | answers a call after 330 s | failed the call at **300.014 s**, *"timed out awaiting tools/call after 300s"*, and sent the server `notifications/cancelled` for it, which arrived 300.013 s after the call had |
| `tool_timeout_sec = 700` | the same | delivered the answer at 330.003 s |
| `tool_timeout_sec = 5` | answers a call after 12 s | failed it at 5.018 s and 5.003 s and sent the cancellation, 2 of 2 |
| nothing | answers `initialize` after 45 s | started it **twice** and reported it `failed` at **60.056, 60.060 and 60.031 s**, 3 of 3, in its own words still *"timed out after 30 seconds"*; in the one run that timed the two starts, the second came 30.026 s after the first |
| `startup_timeout_sec = 4` | answers `initialize` after 9 s | the same with 4 s: a second start 4.022 s after the first, `failed` at 8.043 s, *"timed out after 4 seconds"* |
| `startup_timeout_sec = 60` | answers `initialize` after 45 s | `ready` at 45.122 s and 45.247 s, one start each, 2 of 2 |
| `tool_timeout_sec = 5` | answers a call after 12 s, with a `notifications/progress` every second under the call's own `progressToken` | failed it at 5.004 s, and at 5.011 s at 0.179.0-alpha.5.1, against 5.012 s and 5.003 s for the same limit with no progress |
| `tool_timeout_sec = 20` | the same, with the same progress | delivered the answer at 12.003 s, and at 12.006 s at 0.179.0-alpha.5.1 |

A call's figure is the probe's, from its `mcpServer/tool/call` to the answer; a start's
is Codex's own `durationMs`. Two controls ran beside them: a stand-in answering a call
after 2 s was answered at 2.015 s and 2.002 s, and with nothing set a call answered
after 15 s was delivered at 15.015 s.

**A server that refuses `server/discover` and never finishes its handshake fails at
twice its startup limit, 60 s by default.** Codex starts it, gives the start
`startup_timeout_sec`, starts it again, and reports it failed when the second start has
waited as long. Its message names one wait, and so does its answer to a call made after
the failure, *"timed out handshaking with MCP server after 29.9999996s"*. A stand-in that
logs its process id and a heartbeat every 0.25 s shows the two processes: the second
started 30.026 s after the first, and the first logged its last heartbeat 0.143 s before
the second started, and none after. At 0.155 and 0.160 a server answering after 35 s
was started once and failed at 30.0 s, one launch in each stand-in log of
[that batch](../../docs/evidence/2026-10-03-codex-default-timeouts/README.md)'s
`runs-app/A35-*` runs, so the second start is new since 0.160.

**The first start opens with `server/discover`, and the second with `initialize`
alone.** Every stand-in of these runs, whose entries set no `env`, was sent
`server/discover` before `initialize` at its first start, 20 of 20, and answered it with
`-32601`, and each of the four second starts was sent `initialize` alone. Codex 0.161.0
and 0.159.0-alpha.12.1 opened with `initialize` and sent no `server/discover`
[on 2026-10-08](#what-a-stdio-server-can-see-of-the-client-that-started-it----measured-2026-10-08),
and [the section on the new opening request](#the-new-opening-request-and-the-one-revision-browserai-offers----measured-2026-10-08)
says what a Codex in its modern mode would do with BrowserAI's `-32022`. What
0.178.0-alpha.5 does with that answer was not measured here. *Added 2026-12-25 by
addition:* 0.180.0-alpha.5.1 ends the server that gave it and starts a second one, which it
sends `initialize` alone ([below](#both-revisions-served----measured-2026-12-25)).

**A call is given up at 300 s, measured to the end**, where 2026-10-03 and 2026-10-04
read the figure in the source and delivered calls of 75 s and 90 s. The cancellation
names the call's id and the reason *"MCP request cancelled by caller"*, as the one at a
5 s limit does. No call held up to 90 s was cancelled,
[below](#a-held-call-both-clients-wait-for-it-and-deliver-it), and a call held past the
limit is.

**Progress does not move a call's limit.** Codex put `progressToken` 1 in the call's
`_meta`, and a stand-in that sent `notifications/progress` with it every second failed at
the same 5 s as one that sent nothing, at both versions; with 20 s set it completed. It
was measured against a limit set to 5 s and not against the default, and the stand-in
records the end of its progress loop and not each notification, so what Codex did with
them is not in the record.

**Both keys are honoured per server, up and down**: 60 s let a 45 s start through, 700 s
a 330 s call, and 5 s and 4 s cut a call and a start short.

**BrowserAI sets neither key.** Nothing under `src/` writes one, and RegisterAI registers
BrowserAI with Codex through `codex mcp add`
([below](#how-long-browserais-registration-with-codex-takes----measured-2026-11-17)),
which took no flag for either at 0.155.0-alpha.9.2, above. So BrowserAI's server has
Codex's defaults: 30 s for each start and 300 s for a call, which the 150 s after which the
relay calls a background hung is half of ([the numbers index](../numbers.md#the-clients-limits----clientlimits)).
*Corrected 2026-12-28 (previously "which the relay's two 150 s bounds are half of"):* the other
one, how long the relay holds a call, is 45 s since that day, inside the shortest limit of the
three apps, [DeepSeek Harness's 60 s](#how-long-each-app-waits-for-one-call----measured-2026-12-28).
Its longest first call is the first-run browser download, which
[the provisioning entry](../playwright/provisioning-and-timings.md#first-run-provisioning)
measures.

**Not established:** a server that answers during its second start, which no run made,
so whether a late second start comes up ready is not known; a server that answers
`server/discover` otherwise, BrowserAI's `-32022` among them, so whether such a server is
started a second time at all is not known (*measured 2026-12-25 at 0.180.0-alpha.5.1: it is,
[below](#both-revisions-served----measured-2026-12-25)*); `codex exec`, the terminal
UI and a model turn, since only `mcpServer/tool/call` was driven; the default limits at
0.179.0-alpha.5.1, where only the progress arm ran; why the second start skips
`server/discover`; and the binary's path and digest, which the runs did not record.

**Re-establish** with [the rig](../../docs/probes/2026-12-21-codex-time-limits/README.md):
`probe.py` twice, with 15 and with 330 as its third argument, then `probe_progress.py`
and `probe_overlap.py`, each into a scratch folder of its own, about eight minutes in
all, and compare each `out.txt` with the batch's.

### The approval RegisterAI 0.4.0 writes, and what it takes away -- measured 2026-12-21

RegisterAI **0.4.0** (`RegisterAI.exe` 3,100,160 bytes, SHA-256
`abb2e0564e16d8103088aaf5a8e789a9fccc48a1001b6feeb2868d12fb731994`) in the payload of a
BrowserAI built from the sources of commit `619f46bd` before they were committed, on a tree
that still carried `@playwright/mcp` 0.0.85, so that it named itself 2.0.1-alpha.0.131; the
first run's build lacked three of that commit's changes, the log line of a pass that could
not make an app follow, Codex's sentence about a new conversation and the gap under a
switch. codex-cli **0.166.0-alpha.6**,
the same `~\.codex\plugins\.plugin-appserver\codex.exe` as on
[2026-11-17](#how-long-browserais-registration-with-codex-takes----measured-2026-11-17),
Claude Code **2.1.353** at `~\.local\bin\claude.exe`, Windows 11 Pro 10.0.26300. Two runs
on 2026-12-21, from 11:12Z and from 11:26Z
([the runs](../../docs/evidence/2026-12-21-registration-approval/README.md)). Each step
started a background from a folder
named `current` with `--data-root`, `--claude-config-dir` and `--codex-home` naming
scratch folders, read the two files and BrowserAI's record once the pass had logged its
end, and stopped the background through its pipe; between steps the setup page's
switches were turned in a BrowserAI session. Every background was started with
`CLAUDE_CONFIG_DIR` and `CODEX_HOME` naming two other empty folders, which stayed empty,
so the arguments named the homes. No background was handed a person's home, and the
page's read of a project still reached one, below.

| Step | Codex's `config.toml` | Claude Code's entry |
|---|---|---|
| a first start, both apps on and the approval switch never used | `[mcp_servers.browserai]` with `command`, `args = ["--mcp"]` and `default_tools_approval_mode = "approve"` | `{"type": "stdio", "command": "<install>\current\BrowserAI.exe", "args": ["--mcp"], "env": {}}` under `mcpServers` |
| a second start | the same bytes | the same bytes, and BrowserAI's record was not written again |
| the approval switched off on the page | the approval line gone, `command` and `args` kept | the same bytes |
| a start after that | the same bytes: the line did not come back | the same bytes |
| Codex switched off on the page | **0 bytes**: the file is kept, empty | the same bytes |
| a start after that | 0 bytes | the same bytes |
| another install's entry written into Claude Code's file, then a start | 0 bytes | the other install's entry, byte for byte |

The two runs' files differ only by the length of their folder names: 178 and 179 bytes
for the first table, 138 and 139 without the approval.

**The approval is one line of the server's own table, and RegisterAI's default writes
it.** BrowserAI hands RegisterAI no `--tool-approval` while the switch has never been
used, and RegisterAI 0.4.0 then writes `approve` where the entry has no mode, as
[its README](https://github.com/SixFive7/RegisterAI/blob/v0.4.0/README.md) says of the
option left out. With the switch off BrowserAI hands it `unset`, which took that one line
out; RegisterAI answered with the entry kept and its settings written, which BrowserAI
records as `Updated`. RegisterAI's `toolApproval` for Codex read `approve`, then `none`,
then null once the entry was gone; for Claude Code it read null at every step, which is
what 0.4.0 says it reads for Claude Code.

**Claude Code got no approval of any kind.** The scratch `settings.json` was written once,
at the first `claude` call, 11:13:00Z and 11:26:27Z, and read after the last step:
`{"env": {"DISABLE_AUTOUPDATER": "1"}}` and nothing else. The `autoUpdates: false` the rig
had seeded into `.claude.json` was gone from that file, and neither file held a
`permissions` key.

**A first registration leaves Codex's own state in its home.** After the first start the
scratch `CODEX_HOME` also held five SQLite databases, `state_5`, `logs_2`, `goals_1`,
`memories_1` and `queue_1` with their journals, an `installation_id` and the folders
`.sandbox`, `skills` and `tmp`, all written during the pass. RegisterAI writes a Codex
entry's settings through `codex app-server`, and its README keeps that out of project
scope because the app-server would put its state files into the project's `.codex`
folder. By their times the databases were written again at the approval change and not
at the removal. Which of RegisterAI's runs wrote them was not traced.

**The page's read of a project reached the person's own Codex home.** Each background
ran in its install folder, under the user profile, and the page reads a project from the
nearest folder at or above the working directory that holds an app's project file. For
Codex that was the profile folder, whose `.codex\config.toml` is the person's own; for
Claude Code the walk found no `.mcp.json`. RegisterAI reads a Codex project with
`codex mcp list --json` and `CODEX_HOME` set to the project's `.codex`, so every page read
of the two runs, at a load of the setup page and after a turned switch, ran Codex with the
person's own home. That `config.toml` and its `browserai` table read the same before and
after both runs, and its `tmp\arg0-windows` folder carries a write time of 11:28:16.726Z,
0.56 s after the pass the second run's last switch started had written its record. In a
scratch home holding only a `config.toml`, `codex mcp list --json` made
`tmp\arg0-windows` and changed nothing else. The installed background started on
2026-12-14 logged `cwd=C:\WINDOWS\system32`, where the Task Scheduler started it and the walk
finds no project file. ⚠️ *Added 2026-12-21 by addition:* the walk passes over the user profile
and every folder whose `.claude` or `.codex` is a home RegisterAI's runs read since a change of
the same day (`HomesInUse`), so a page read from a folder under the profile reads no project in
the person's own `.codex`; the runs above were made with the build before it, and
[the hazard index](../../HAZARDS.md#hazard-index) has the row. ⚠️ *Added 2026-12-25 by addition:*
the walk and `HomesInUse` are deleted with the setup in one project,
[235](../../DECISIONS.md#the-setup-in-one-project-removed-decided-2026-12-25), so no page read
looks for a project's file.

**How long it took, on this machine.** From the background's process creation to the line
its pass logged at its end: 2.12 s and 1.93 s for the first start, both registrations
included, and 0.24 to 0.62 s for the eight starts that wrote nothing.

**Not established:** a kept entry whose settings could not be
read (*corrected 2026-12-27, previously with "a Codex entry whose mode is `prompt`,
`writes` or `auto`, which RegisterAI's README says it leaves as it is" before it: RegisterAI
1.0.0 kept each of the three and started nothing that writes*), where RegisterAI reports `codex-settings-not-set`; a project's registration; a Codex
home a person is signed in to while the desktop app runs; an install through the real
installer, since both runs started the published program from a folder of their own; and
how many page reads each run made, which no log records.

**Re-establish it** with the published program and a payload holding RegisterAI 0.4.0:
copy the publish into `<scratch>\install\current\`, seed `<scratch>\claude\.claude.json`
as onboarded, and for each step start `BrowserAI.exe --background --pipe <a name of its
own> --data-root <scratch>\data --claude-config-dir <scratch>\claude --codex-home
<scratch>\codex` (*since 2026-12-26 one `--harness-home <VARIABLE>=<folder>` for each folder*) with `C:\Windows\System32` as its working directory, where the page's
read of a project finds no person's file. Wait for the pass's line in the data root's log,
read `.claude.json`, `config.toml` and `mcp-registration.json`, and send `browserai/stop`
on the pipe. Between steps send `browserai/show` with the page `setup` and turn the
switches in a BrowserAI session. About seven minutes. Never name a real home.

### What one run of RegisterAI 1.0.0 costs with three apps -- measured 2026-12-26

*Added 2026-12-27:* **the released 1.0.0 answers as its previews did**, and its times stand at the
end of this entry, with the one answer 1.0.1 gives otherwise.

A **preview** of RegisterAI 1.0.0, `1.0.0-alpha.0.97` (`RegisterAI.exe` 3,986,944 bytes, SHA-256
`6ff002e3f4d081b42c4243e86b3ceefe4c16e1cae42e671ca03d24b18e249844`), against Claude Code 2.1.358,
codex-cli 0.180.0-alpha.5.1 and DeepSeek Harness 0.3.0-rc.5, on Windows 11 Pro 10.0.26300 in
ordinary use, with every app's folder and the user profile in scratch. No run named an app.
`[FLOATS]`

| Run | End to end | Exit code |
|---|---|--:|
| `register` over entries as BrowserAI 2.0.0 left them in Claude Code and Codex, and none in the third | 2,095 ms | 0 |
| `register` where no app has an entry | 2,831 and 3,045 ms | 0 |
| `register` with nothing to change, as at a start of BrowserAI | 781 to 1,083 ms, 9 runs | 0 |
| `register --tool-approval approve` against a deny rule of the person's | 650 to 1,358 ms, 5 runs | 0 |
| `status` | 279 to 827 ms, 8 runs, 279 to 334 with no entry anywhere | 0 |
| `unregister`, and again with nothing there | 1,954 to 3,575 ms, and 559 to 737 | 0 |
| `register` while another program holds Claude Code's `settings.json` open | 731 ms | 6 |

**An entry as 2.0.0 left it is kept, and its approval written**: `claude mcp add` and `codex mcp add`
made one each with `--mcp` as its one argument, which are the arguments of today, `status` read both
`ours` with the approval `none`, and the first `register` answered `updated` for both and `added` for
DeepSeek Harness. The next one answered `none` for all three.

**A settings file that cannot be read is exit code 6**, with the action `none`, `toolApproval` null, the
advice `settings-not-set` and an error that names the file and says why; `status` answers 6 as well.
The two other apps are done all the same, and the first run after the file was let go answered 0.
**DeepSeek Harness has no setting for asking**: under `--tool-approval unset` it reads `approve`, with
the advice `settings-not-set` and exit code 0.

**A second preview the same day, `1.0.0-alpha.0.98`** (3,995,648 bytes, SHA-256
`5717a82df6050c0e468b0231ca3322bd5729f754fdcf232dd864ad9c6d7df096`), rewrote the text of the errors and
advices. All but two of the runs above, the one with no
entry anywhere and the one against a deny rule, were taken again, once each, with the same actions,
codes and exit codes:
`register` over the entries of 2.0.0 in 1,827 ms, the next in 978, `status` in 286 to 1,033,
`unregister` in 2,037 and again in 638, and exit code 6 with Claude Code's `settings.json` held open.

**A third preview, `1.0.0-alpha.0.99`, 2026-12-27** (4,002,816 bytes, SHA-256
`46fff314c01ed613235e257eedff7ca7c3378d4b6a3f37b3d3f7446ba3d3d87e`), whose `register` takes
`--except-harness <id>`, against the same three apps. Ten rounds, each begun with 17 to 36 % of the
processor in use by other programs:

| Run | End to end | Exit code |
|---|---|--:|
| `describe`, which starts no app | 45 to 598 ms, 10 runs, median 52 | 0 |
| `register` with nothing left out and nothing to change | 710 to 1,307 ms, 10 runs, median 770 | 0 |
| `register --except-harness codex`, nothing of Codex's to say | 549 to 1,466 ms, 10 runs, median 680 | 0 |
| The same with an entry of ours in Codex | 747 to 1,362 ms, 5 runs, median 791 | 0 |
| `unregister --harness codex` of that entry | 480 to 1,587 ms, 5 runs, median 530 | 0 |
| `register` for every app after it, which adds Codex's again | 1,331 to 2,232 ms, 5 runs | 0 |

**An app that is left out is read and never written.** Its action is `excepted`, and `after` is what
stands there: `absent`, `ours`, `foreign` or `unreadable`, each seen, with no error and no advice, and
exit code 0 for the run, also with all three left out. The `unregister --harness codex` after it
answered `removed` where the entry was ours, `refused-foreign` with exit code 3 where another
program's stood, and `refused-unreadable` with exit code 4 and the reason where `config.toml` was
broken, which stayed as it was. An id RegisterAI does not know, and `--except-harness` beside
`--harness`, or on `status` or `unregister`, is exit code 2 with nothing registered.

**A fourth preview the same day, `1.0.0-alpha.0.115`** (3,994,624 bytes, SHA-256
`f360fa1082312e4becf983de211c6f96bfb53a0a02ed652e6bd4695d7a944aa6`), after RegisterAI's own review of its
code. `describe` prints the same keys, verbs, options, words and exit codes as the third's, compared
value by value, and other sentences. The times above are the third's and were not taken again. The
cases its guide for installers has more to say about, once each against the same three apps:

| Run | Answer | Exit code |
|---|---|--:|
| `register` over an entry of ours that names an older file, with Codex's `config.toml` read-only, or held open by another program | `failed`, and the entry stands as `ours-stale` | 1 |
| The same with Claude Code's `.claude.json` read-only | `failed`, and the entry stands as `ours-stale` | 1 |
| `unregister --harness codex` with `config.toml` read-only | `failed`, and the entry stands as `ours` | 1 |
| `register --except-harness claude-code` where its entry is gone and its approval is not | `excepted` and `absent`, with nothing said of the approval | 0 |
| `unregister --harness claude-code` after it | `none` and `absent`, nothing said, and the rule is gone from `settings.json` | 0 |
| `unregister --harness claude-code` of an entry while `settings.json` is no JSON | `removed` and `absent`, with an error and the advice `settings-not-set` in the same words | 6 |
| The same again | `none` and `absent`, with that error and advice | 6 |
| The same again with the file made good | `none` and `absent`, nothing said, and the rule is gone | 0 |
| The same with no entry, no rule and no JSON | `none` and `absent`, with that error and advice | 6 |

**`manual` holds a line with every change, whatever became of it**: the one that adds for a `register`,
the one that removes for an `unregister`, and null for DeepSeek Harness, whose file RegisterAI writes
itself. In the two failed registers above it was `codex mcp add` and `claude mcp add` over an entry
that stood. Claude Code refused the add RegisterAI made there itself, with *already exists*; that Codex's
would write a new entry over the old is what RegisterAI's guide says, and was not run.

**No reading says that an approval was left without an entry**, and an `unregister` takes one out, also
one a person wrote as `mcp__browserai__*`. Without an entry it starts no app: 50 to 65 ms, five runs with
`--harness claude-code`.

**The released 1.0.0, 2026-12-27** (3,994,624 bytes, SHA-256
`2fb95f911aca8128a1e91dec57b2075d0f750b1f6f21c9d21bac1ec5f96a7ffe`), against Claude Code 2.1.358,
codex-cli 0.180.0-alpha.5.1 and DeepSeek Harness 0.4.0-rc.1
([evidence](../../docs/evidence/2026-12-27-reverify/README.md), `row-249/`). **Every case above was taken
again and each action and exit code came out the same**, a `register` that failed over an entry that
stands among them: Claude Code refused the remove and then the add, and Codex refused its app-server's
write of the new command. Ten rounds, one run at a time, each round begun with 18 to 72 % of the
processor in use by other programs:

| Run | End to end | Exit code |
|---|---|--:|
| `describe`, which starts no app | 46 to 102 ms, median 53 | 0 |
| `status` with no entry anywhere | 495 to 824 ms, median 615 | 0 |
| `register` where no app has an entry | 2,484 to 3,957 ms, median 2,775 | 0 |
| `register` with nothing to change, as at a start of BrowserAI | 680 to 961 ms, median 774 | 0 |
| `status` with an entry in each | 689 to 940 ms, median 759 | 0 |
| `register --except-harness codex` with an entry of ours in Codex | 660 to 1,670 ms, median 814 | 0 |
| `unregister --harness codex` of that entry | 416 to 536 ms, median 439 | 0 |
| `register --except-harness codex`, nothing of Codex's to say | 528 to 827 ms, median 603 | 0 |
| `register` for every app after it, which adds Codex's again | 1,230 to 1,491 ms, median 1,330 | 0 |
| `unregister` | 1,920 to 2,583 ms, median 2,111 | 0 |
| `unregister` again with nothing there | 588 to 736 ms, median 627 | 0 |

**Exit code 1 of an `unregister` whose entry is gone and whose approval is not comes from the real
program, and it took force to get it.** `claude.exe` was suspended the moment its write showed in
`.claude.json`, 363 to 375 ms after the start, so that RegisterAI's own limit ran out over it, 3 s twice
and 5 s once. Three of three: exit code 1, the action `failed`, `ours` before and `absent` after, the rule
still in `settings.json`, no advice, and the error *"claude.exe did not finish in time and was stopped
while removing the entry. It printed nothing."* The same call again answered `none` with exit code 0 in 73
to 108 ms and the rule was gone. Without the force it did not come: 20 runs with a limit of 1 s all ended
well, in 482 to 926 ms, begun with 98 % of the processor in use. With two apps in one run no force is needed: an `unregister`
with a `settings.json` that is no JSON and a read-only `config.toml` ends with exit code 1, for Codex, and
Claude Code's entry is gone and its approval is not; the next one, both files made good, took both out.

**The answer does not name the approval it left.** The error of that exit code 1 speaks of the entry
alone, where exit code 6 names the rule and the file, and its `manual` line, `claude mcp remove browserai
--scope user`, takes no rule out. **And a `claude.exe` stopped in the middle of its write leaves its lock
folder, `.claude.json.lock`, behind**: the `register` after it took 13.9 s and 9.1 s, where one takes 1 s.

**The released 1.0.1, the evening of 2026-12-27** (3,994,624 bytes, SHA-256
`4da1960787b9f906e2fce7f7a454afb27b49c194bed8f66dc2368ea3093da7d6`), against the same three apps
([evidence](../../docs/evidence/2026-12-27-reverify/README.md), `row-249-at-1.0.1/`). *Corrected with it:*
**the exit code 1 above is gone, and so is the approval it left.** `claude.exe` held still after its write, 361 to
418 ms after the start, with limits of 3 s twice and 5 s twice: 4 of 4 ended with exit code 0, the action
`removed`, no error, and the rule gone from `settings.json`. **An `unregister` can still end with exit code 1
and leave an approval, in the run for two apps** that the paragraph on 1.0.0 describes, where the 1 is
Codex's. Every other case above was taken again, with the same actions and exit codes. Three rounds, begun with 41
to 53 % of the processor in use: `register` with nothing to change 809 to 879 ms, with Codex left out 672
to 948, and `register` where no app has an entry 2,833 to 3,436.

**The lock folder is what makes the next `register` slow.** It was there after 4 of 4 of these stops. Left
there, the next `register` took 9.5 and 10.0 s; with the folder removed first, 0.5 and 0.6 s. RegisterAI leaves
it where it is, and the 30 s BrowserAI gives a run are enough for it.

**Not established:** *(corrected 2026-12-27, previously with "the released 1.0.0;" before it)* a machine
under load, for which
[the times with 0.4.0](#with-registerai-040-on-a-busy-machine----measured-2026-12-25) are the nearest;
and an app that does not keep what was written, which none of the three did.

**Re-establish it** with a payload's `RegisterAI.exe`: point `CLAUDE_CONFIG_DIR`, `CODEX_HOME`,
`DSH_HOME`, `USERPROFILE`, `HOME`, `APPDATA`, `LOCALAPPDATA`, `TEMP` and `TMP` at empty scratch folders,
set `PYTHON_MANAGER_AUTOMATIC_INSTALL` and `DOTNET_ADD_GLOBAL_TOOLS_TO_PATH` to `false` beside them,
start any script outside that environment (the .NET SDK puts the tools folder of the profile it is
started with on the user's `Path` at a first run, and Python's install manager, started with a moved
one on 2026-12-26, registered the person's Python anew),
copy any program to `<scratch>\BrowserAI.app\current\BrowserAI.exe`, and run
`status --name browserai --owned-root <scratch>\BrowserAI.app --timeout 60 -- <that program>`, then
`register` with ` --mcp` after the program, twice, `unregister`, twice, and between them the same with
a deny rule for `mcp__browserai__*` in Claude Code's `settings.json` and with that file held open; then the
table of 2026-12-27, with one of the three left out, and the cases of the fourth preview, with an entry
whose command is another file under the same folder, `attrib +R` on an app's file, and `settings.json`
with its last brace taken off. Five minutes. Never with a folder of a person's.

### What DeepSeek Harness's MCP client says of itself -- measured 2026-12-26

DeepSeek Harness **0.3.0-rc.5**, the installed app's own program started by its command line without a
window, against the published BrowserAI. **Its client calls itself `dsh-mcp-client`, version `0.0.1`**,
both fixed in its code, so neither the name nor the version is the app's; it speaks revision
`2026-07-28`; and it starts a server twice for a connection, once to ask its version and once for
good. A row added to its settings while it ran started BrowserAI within 2.5 s, all 72 tools were
listed, and BrowserAI ended when the row was taken out. `[FLOATS]`

**Run again 2026-12-27 at DeepSeek Harness 0.4.0-rc.1, and unchanged**: the same name and version, the
same revision, two starts for a connection, BrowserAI up 3 s after the row was added, 72 tools listed,
and BrowserAI ended with exit code 0 when the row was taken out
([evidence](../../docs/evidence/2026-12-27-reverify/README.md), `row-250/`).

**The ten tries are measured now**, *corrected 2026-12-27 (previously read in its code, "about two and a
half minutes in all")*. A stand-in that ended itself 0.2 s after it was asked for its tools was started
again 1.03, 2.50, 4.98, 9.49, 18.08, 34.68, 65.14, 95.62, 126.10 and 156.58 s after its first start, so
after 0.5 s at first and twice as long each time up to 30 s, ten times in 2 min 37 s; in the 15 s after
the tenth there was no other. That it does not try again before the app is started again is read.

**A second name, read and not run**: the button of its Connectors tab that tests a server starts it as
`dsh-mcp-probe`, version `0.0.1`, for up to 10 s. The published 0.3.0-rc.4 and 0.3.0-rc.5 of its package
have it as well. BrowserAI knows the first name and not this one, so it would show the probe under that
name.

**Read in its code and not measured:** one connection serves the whole app, made before any
conversation from the folder of its profile, and nothing it sends names a conversation.

**Not established:** a call by a model in a conversation, which needs an account, and what the app's
own window shows.

**Re-establish it** with a stand-in stdio server that writes each request it is sent to a file: give it
to the app in a scratch `DSH_HOME` as `cordis.patch.yml` names a server, start the app's program without
a window, and read `clientInfo` in the first request. For the ten tries, end the server and note when
each start comes. *Added 2026-12-27:* let the stand-in declare no `listChanged`, or answer
`subscriptions/listen`: against one that declares it and answers nothing the app waited 60 s before it
asked for the tools.

### The same questions at codex-cli 0.180.0-alpha.5.1 -- measured 2026-12-25

On scratch homes, with RegisterAI 0.4.0 out of the payload and no window.

**What Codex's own verbs do is unchanged.** Three `mcp add` calls in a row and a `mcp
remove` of a server that is not there each exit 0; the entry is the same literal string;
`mcp list --json` is the same bare array with the same keys. `mcp add --help` now also
lists `--disable`, `--oauth-client-id`, `--oauth-client-secret`,
`--oauth-client-registration` and `--oauth-resource`, and still nothing that writes
`startup_timeout_sec`; `-c mcp_servers.browserai.startup_timeout_sec=30`, before or behind
the verb, exits 1 with *"failed to load bootstrap configuration ... invalid transport in
`mcp_servers.browserai`"* and writes nothing. RegisterAI 0.4.0 can write the key since
that release, through Codex's app-server, with `--codex-startup-timeout`; BrowserAI does
not ask it to.

**The limits are unchanged**, with [the rig of
2026-12-21](../../docs/probes/2026-12-21-codex-time-limits/README.md): a stand-in that
answers `initialize` after 45 s is started twice and reported failed at 60.055 and 60.075
s, with `startup_timeout_sec = 60` it is ready at 45.96 and 46.10 s, with 4 s one that
answers after 9 s fails at 7.03 s, below; a call is given up at 300.002 s, answered at
330.003 s with `tool_timeout_sec = 700`, and with 5 s it fails at 5.005 to 5.021 s whether
or not the server sends progress.

**A server that says nothing to `server/discover` is asked again in the old way, on the
same connection, after about ten seconds.** With the default limits a stand-in that never
answers that question was sent `initialize` 9.65 to 9.83 s after its start and served, on
one start, 6 of 6 through `codex exec` and `codex app-server`. A short start limit ends it
sooner: read in `local_stdio_transport.rs` (lines 200 to 206) at
`rust-v0.180.0-alpha.5.1`, the question may stand for 3 s, but no less than half of the
limit and no more than three quarters of it, and then the process is ended and started
again with `initialize` alone. One run shows that: with `startup_timeout_sec = 4` on the
busy machine the first process had written nothing after 3 s, a second one was sent
`initialize`, and Codex reported the server failed at 7.028 s, where 2026-12-21 had 8.043
s for a first process that did refuse the question.

**The approval line is unchanged**: a first register wrote it, a second one wrote nothing,
`--tool-approval unset` took that one line out and kept the table, a register without the
word wrote it again, and an unregister left the file at 0 bytes.

**The manifest names an older CLI than the app that is running.**
`%LOCALAPPDATA%\OpenAI\Codex\chrome-native-hosts-v2.json` was last written on 2026-11-12,
says app version 26.1002.52244, and names `~\.codex\plugins\.plugin-appserver\codex.exe`,
a file of 2026-11-05 whose SHA-256, `925c7d06...`, is the one that answered
0.166.0-alpha.6 on 2026-11-17. The app running that day was the package 26.1218.6710.0,
whose own `app\resources\codex.exe` is 0.180.0-alpha.5.1, and no entry of the manifest
names it. RegisterAI 0.4.0 looks on the PATH, in `~\.local\bin`, in that manifest and in
npm's global folder, in that order. So on a PC that has only the desktop app, BrowserAI
would be registered through a CLI fourteen minor versions behind the app that then reads
the entry. ⚠️ *Corrected 2026-12-27 for RegisterAI 1.0.0:* it looks in the desktop app's own
package, `OpenAI.Codex_2p2nqsd0c76g0`, before that manifest, so such a PC is registered
through the CLI the app itself runs; read in its `describe` and not run, for the reason
that follows, and the manifest was still the one of 2026-11-12. That route was not run today, because the machine measured has a small starter
outside the app, which calls itself a proxy for the app's `codex.exe`, in one of the places
looked at first.

**BrowserAI's own handshake is far inside these limits in use.** The figure of 2026-09-24
came from a build that asked a child for its tool list. In the logs of the installed
2.0.0, 346 Codex connections of nine versions, 0.171.0-alpha.13.2 to 0.180.0-alpha.5.1,
had their `initialize` answered in the background 47 to 1,636 ms after the relay's process
was created, median 73 and 95th 200 ms; the relay answers the client before it greets the
background, so the client had its answer no later than that. *Corrected 2026-12-27
(previously "A run of today's published build beside a stopwatch was not made"):* a build
published on 2026-12-26, 2.0.1-alpha.0.292, answered `initialize` 47 to 74 ms after its
start, six runs, three of them each with a new data root, and `tools/list` 2 ms later.

**Run again 2026-12-27 with the released RegisterAI 1.0.0, codex-cli the same**
([evidence](../../docs/evidence/2026-12-27-reverify/README.md), `row-148/`), and Codex's own
verbs, options and refusals are unchanged. RegisterAI wrote the approval line, wrote
nothing the second time, took that one line out for `--tool-approval unset`, wrote it again
without the word, and left 0 bytes after an unregister. An entry whose mode is `prompt`,
`writes` or `auto` was kept as it was. Three things are new against 0.4.0: the limits are
set with `--startup-timeout` and `--tool-timeout`, which wrote `startup_timeout_sec` and
`tool_timeout_sec`; the advice after a change is `restart-session` where it was
`codex-new-thread`; and an entry of ours whose command is out of date is written over
through the app-server, without `mcp add`. Of the limits, a server that answers after 45 s
failed at 60.08 s, still "timed out after 30 seconds", and was ready at 45.13 s with
`startup_timeout_sec = 60`; a call was given up at 5.01 s with a limit of 5 s and answered
after 15 s without one. The 300 s of a call were not run again.

## How long BrowserAI's registration with Codex takes -- measured 2026-11-17

`[FLOATS]` `[MACHINE]` codex-cli **0.166.0-alpha.6**, RegisterAI **0.3.0** as BrowserAI
2.0.0 installed it, Claude Code **2.1.326**, Windows 11 Pro 10.0.26300. Taken for the
maintainer's question 174, which offered *"measure Codex's cold start after the next
reboot, then decide"* and was answered *"174 b - I have rebooted."* 25 timed runs of the
command line `McpRegistrar` builds, each into a fresh scratch `CODEX_HOME` and
`CLAUDE_CONFIG_DIR`, one at a time, at normal priority, which is the priority BrowserAI's
background runs at. [Evidence](../../docs/evidence/2026-11-17-codex-registration/README.md).

**Which Codex.** RegisterAI found `~\.codex\plugins\.plugin-appserver\codex.exe` through
the desktop manifest, as on 2026-09-24: no `codex.exe` was on the process, user or machine
PATH, in `~\.local\bin` or under npm. The file is 371,731,248 bytes, written
2026-11-05T02:11:03Z, SHA-256 `925c7d0665ffa49b0dcf748e034a805a04da984164ac92301432073b47789b99`.
It carries no version resource. Its own `--version` answered `codex-cli 0.166.0-alpha.6`,
asked after the first run so that nothing read the file before it, and the first entry of
`%LOCALAPPDATA%\OpenAI\Codex\chrome-native-hosts-v2.json` that names the file says
`26.1002.52244`, the desktop app's numbering.

**The two command lines**, as `McpRegistrar.Arguments` builds them for this install:
`register --name browserai --client all --scope user --owned-root <install root> --timeout 12 -- <install root>\current\BrowserAI.exe --mcp`
is the install and update hooks' form, both clients in one run, and the same with
`--client codex` is the page's register for Codex. RegisterAI runs Claude Code's
`mcp add` first, then Codex's `mcp list --json`, `mcp add` and `mcp list --json`, one
after another, so the 12 s covers all four.

| Condition | Runs | End to end | Each Codex call | Claude Code's `mcp add` |
|---|--:|---|---|---|
| The first start of that `codex.exe` since 06:45:10Z the same day, 8 h 18 min before, both clients | 1 | **1,681 ms** | 232, 68 and 64 ms | 1,102 ms |
| Warm, both clients | 10 | 866 to 2,223 ms, median 1,443 | 53 to 369 ms, median 69 | 594 to 1,640 ms, median 785 |
| Warm, Codex alone | 10 | 280 to 2,450 ms, median 417 | 61 to 2,181 ms, median 74 | - |
| The first run ever of a fresh copy at a new path, named with `--client-exe`, Codex alone | 1 | **1,157 ms** | 123, 106 and 84 ms | - |
| Warm, the fresh copy | 3 | 402 to 518 ms | 71 to 133 ms | - |

⭐ **No run came near 12 s.** The slowest took 2,450 ms end to end, a warm run in which one
`mcp list --json` took 2,181 ms, and the budget is 4.9 times that. The first start in eight
hours was not slow: its first Codex call took 232 ms against a warm median of 69 ms. A file
Windows had never run cost about 0.65 s once, all of it before the first Codex process
existed, which was created 713 ms after RegisterAI against 44 to 191 ms warm, and nothing
after it. The machine was quiet: a processor queue of 0 to 2 at 24 of the 25 starts and 40
at one, whose run took 512 ms, and a commit charge of 58.3 to 64.9 %.

⚠️ **Not established:** a first start after a reboot, when the 354.5 MiB file has to come
off the disk; a run under the suite's load; and a run against a real Codex home, whose
state database and logs a fresh scratch home does not have. The machine had been up since
2026-11-13T10:14:07Z and the file had last started at 06:45:10Z that day, so whether its
pages were still in memory was not read. The fourth sighting in
[the hazard index](../../HAZARDS.md#hazard-index), the first gate after a reboot, had all
three. ⚠️ *Added 2026-11-17 by addition:* under the suite's load later that day, with the
commit charge at 90 to 92 %, two runs of this command line outlasted BrowserAI's 14 s,
one starting with Codex and one with Claude Code; they were seen in a gate and not timed,
and the hazard index has them.

**How it was timed.** RegisterAI's document gives no times, so the rig put RegisterAI in a
job object of its own with a completion port: every process it started was reported as it
was created and as it exited, and a handle opened at its creation gave the kernel's own
creation and exit times. The rig selects no process by name.

**Earlier readings, for comparison:** a Codex-alone registration took 229 to 256 ms at
codex-cli 0.159.0-alpha.12.1 on 2026-10-10, thirty runs
([batch](../../docs/evidence/2026-10-10-registerai-eof/README.md)); one
`codex mcp list --json` took 0.67 s on 2026-10-14; a pass took 1 to 2 s in the 2026-10-01
survey.

**Re-establish** with the rig in the evidence batch's `rig` folder, stored under `.txt`
names: `run-registerai.ps1` takes one run with the installed BrowserAI's RegisterAI,
`series.ps1` takes serial runs, and `tabulate.ps1` and `stats.ps1` print the tables. The
paths are compiled in. A first start after a reboot has to be taken before anything else
on the machine starts Codex.

### With RegisterAI 0.4.0, on a busy machine -- measured 2026-12-25

codex-cli 0.180.0-alpha.5.1, RegisterAI **0.4.0**, Claude Code 2.1.358, the same rig with
`--timeout 30`, 30 runs one at a time into fresh scratch homes between 23:05Z and 23:22Z,
while other work held the processor at 94 to 100 %. Every run exited 0.

*Corrected for RegisterAI 0.4.0 (previously "then Codex's `mcp list --json`, `mcp add` and
`mcp list --json`"): six Codex starts, not three. The times are an addition, taken under
load, and no correction of those above:*

| Condition | Runs | End to end | The app-server call | Every other Codex call | Claude Code's `mcp add` |
|---|--:|---|---|---|---|
| Both clients, Codex through a starter outside the app | 10 | 7,970 to 15,863 ms, median 11,565 | 2,177 to 4,540 ms | 461 to 1,838 ms | 2,056 to 10,143 ms |
| Codex alone, the same way | 10 | 6,886 to 19,805 ms, median 13,127 | 1,918 to 11,087 ms | 539 to 5,457 ms | - |
| Codex alone, the app's own `codex.exe` named | 10 | 3,760 to 18,425 ms, median 4,800 | 1,345 to 7,034 ms | 174 to 4,229 ms | - |

**RegisterAI 0.4.0 starts Codex six times where 0.3.0 did three times**: `mcp list
--json`, `mcp add`, `mcp list --json`, `mcp get`, `app-server`, `mcp get`. The app-server
writes the tool approval, and it was the longest of the six in 28 of 30 runs. The slowest
registration used 19.8 s of the 30 s BrowserAI allows.

**Not established:** the first start after a reboot, and a real Codex home. *Corrected
2026-12-27 (previously with "the same on a quiet machine, so how much of this is the
release and how much the load is open" before them): the next entry has it.*

### With RegisterAI 1.0.0, on a quieter machine -- measured 2026-12-27

codex-cli 0.180.0-alpha.5.1, RegisterAI **1.0.0**, Claude Code 2.1.358 and DeepSeek Harness
0.4.0-rc.1, the same rig with `--timeout 30`, 30 runs one at a time into fresh scratch homes
between 16:44Z and 16:51Z. **The processor was at 13 to 59 % in the second before a run and
at 19 to 69 % during it**, where 2026-12-25 had 94 to 100 %. Every run exited 0.
[Evidence](../../docs/evidence/2026-12-27-reverify/README.md), `row-226/`.

| Condition | Runs | End to end | The app-server call | Every other Codex call | Claude Code's `mcp add` |
|---|--:|---|---|---|---|
| All three apps, Codex through a starter outside the app | 10 | 2,595 to 8,672 ms, median 3,129 | 449 to 1,482 ms | 132 to 230 ms | 478 to 5,380 ms, median 592 |
| Codex alone, the same way | 10 | 1,074 to 1,881 ms, median 1,314 | 386 to 1,011 ms | 112 to 197 ms | - |
| Codex alone, the app's own `codex.exe` named | 10 | 690 to 2,068 ms, median 883 | 295 to 1,644 ms | 50 to 82 ms | - |

**So the load was most of what 2026-12-25 measured**: the medians are a quarter, a tenth and
a fifth of that day's, with a third app in the first row. RegisterAI 1.0.0 still starts Codex
six times for a first registration, in the same order, and the app-server is the longest of the
six in 30 of 30. The slowest run took 8.7 s of the 30 s, 5.4 s of it in one `claude mcp add`.
DeepSeek Harness's own program is started twice, 0.7 to 1.1 s together.

## What Codex hands a stdio server, and how it ends one -- measured 2026-09-24

`[FLOATS]` codex-cli **0.155.0-alpha.9.2**, Windows 10.0.26200, measured while
building the Codex hooks and window (Q258 steps 2 to 4). **Every call ran under a
scratch `CODEX_HOME`**; the real `~/.codex` was never written.

**Four findings, and each one changed code or a test.**

**1. The environment a stdio server gets is an allowlist, 3/3.** A stand-in server
that recorded its own environment (`envdump.js` in
[the Q261 rig](../../docs/probes/2026-09-24-q261/README.md)) was handed exactly
**20** variables: `APPDATA`, `COMSPEC`, `HOMEDRIVE`, `HOMEPATH`, `LOCALAPPDATA`,
`PATH`, `PATHEXT`, `PROGRAMDATA`, `PROGRAMFILES`, `PROGRAMFILES(X86)`,
`PROGRAMW6432`, `SHELL`, `SYSTEMDRIVE`, `SYSTEMROOT`, `TEMP`, `TMP`, `USERDOMAIN`,
`USERNAME`, `USERPROFILE` and `WINDIR`. A `BROWSERAI_ROOT` and a marker variable set
on the `codex app-server` process were not among them, in any round. **So a
variable reaches a Codex-started BrowserAI only through the registration's own
`env` table** (`codex mcp add ... --env K=V`). `LOCALAPPDATA` is on the list, which
is why a Codex-hosted BrowserAI finds its ordinary app root; `BROWSERAI_ROOT` in a
person's environment does nothing to it.

**2. A home that does not exist is refused, by every verb.** With `CODEX_HOME` at a
missing directory, `mcp list --json`, `mcp remove` and `mcp add` each exit **1**
with *CODEX_HOME points to "...", but that path does not exist*, followed by
*failed to resolve CODEX_HOME* or *failed to load configuration*, and create
nothing. **The registrar's first project registration asked about a repository
before creating its `.codex`, read that exit as UNREADABLE, and refused** -- so a
repository could never be registered the first time. The real-client arm found it
and the double did not, because the double answered regardless; the double
models the refusal now, and `CodexRegistryView.ReadProject` answers *absent* for a
home that is not there instead of asking.

**3. The project-scope residue is two empty directories**, `tmp\` and `tmp\arg0\`
-- recorded above as a correction to the earlier reading that saw none.

**4. Codex ends a server by TERMINATING it, not by closing its stdin, 3/3.** The
published BrowserAI server was registered in a scratch home, started by a real
`codex app-server`, and served one `browserai_list`; then the driver ended the
app-server's stdin and waited ten seconds before killing anything:

| | round 1 | round 2 | round 3 |
|---|---|---|---|
| app-server exits after its stdin EOF, exit code 0 | 56 ms | 50 ms | 47 ms |
| BrowserAI server gone, polled every 100 ms from the EOF by a copy of the driver that also watched the pid | 101 ms | 115 ms | 100 ms |

**The server's own log carries no end-of-stream line and no client-exit line**,
and its `live\<pid>-<guid>.live` marker was left behind -- the shape of a process
that was ended from outside before it could tear down. ⭐ **That marker is not
held**: it opened exclusively in all four runs, so the census in `LiveInstances`
does not count it and an update is not blocked by a Codex-hosted server whose host
has gone. The suite holds this half on every run where Codex is installed:
`ClientReconnectTests.ABrowserAiRegisteredInCodexServesACallAndLeavesNothingThatHoldsAnUpdate`,
with the positive control inside the arm -- the same reclaim pass finds the marker
HELD while the server is serving.

⚠️ **What this does not establish.** It says nothing about how long a desktop-app
thread keeps its server; nothing written down measures that, and the census after
the 2026-09-24 reboot found the desktop app-server holding no BrowserAI server to
measure. And no run had a browser open, so what a termination does to a session's
browser tree was not exercised here.

**Re-establish** finding 1 with `envdump.js` as its rig row describes, finding 2 by
running any `codex mcp` verb with `CODEX_HOME` at a directory that is not there,
and finding 4 with `appserver.js` and `DRIVER_KILL_AFTER_MS=10000`: the driver log
carries `APPSERVER EXIT` before `KILLING`, and the server's pid is read off its own
start line under the scratch app root. The millisecond row above came from a copy of
the driver that polled that pid every 100 ms after the EOF, which is one
`setInterval` around `process.kill(pid, 0)`. *Added 2026-12-25 by addition:* that copy
and the logs of the three rounds are in
[the evidence](../../docs/evidence/2026-09-24-codex-eof/README.md).

*Corrected 2026-12-25 @ codex-cli 0.180.0-alpha.5.1 (previously "Codex ends a server by
TERMINATING it, not by closing its stdin" and "The server's own log carries no
end-of-stream line and no client-exit line").* Codex closes the server's input now and
ends its process right behind it. A stand-in in .NET read an end of its input in 4 of 12
runs, 3 to 25 ms before it was ended
([below](#what-each-client-does-to-a-stdio-server-when-the-session-ends----measured-2026-10-03));
a stand-in in Node, in 47 runs through `app-server` and `exec` whose server had served a
call, never did. In the logs of the installed BrowserAI 2.0.0, 194 of 346 relays that
Codex 0.171.0-alpha.13.2 to 0.180.0-alpha.5.1 had started logged that their client went
away, a third at 0.180.0-alpha.5.1; a relay without that line was ended first or was
still running when the logs were read, on 2026-12-26.

*Run again 2026-12-25 @ codex-cli 0.180.0-alpha.5.1 by addition.* `WINDOWS_CORE_ENV_VARS`
in `codex-rs` is the same list at `rust-v0.155.0-alpha.9.2` and `rust-v0.180.0-alpha.5.1`,
read side by side; a stand-in server received 17 names of it under `codex exec`, `codex
app-server` and both forms of the terminal UI, 12 of 12, because the rig's own environment
held no `PROGRAMFILES(X86)`, `SHELL` or `SYSTEMDRIVE`, and never the marker variable or a
`BROWSERAI_ROOT` set on the client. `codex mcp list`, `list --json`, `get`, `add` and
`remove` under a `CODEX_HOME` that does not exist each exit 1 with *CODEX_HOME points to
..., but that path does not exist* and create nothing. *Corrected the same day (previously
"`tmp\` and `tmp\arg0\`")*: the two empty folders a run leaves are `tmp\` and
`tmp\arg0-windows\`. The published server of this tree was not driven here, so the times
above stand as measured.

## Codex expands nothing in a server's command, and finds a bare name on the server's PATH -- measured 2026-09-24

`[FLOATS]` codex-cli **0.155.0-alpha.9.2**, Windows 10.0.26200, measured 2026-09-24
between 13:41Z and 13:57Z for Q288 under a scratch `CODEX_HOME` per run
([evidence](../../docs/evidence/2026-09-24-codex-expansion/README.md)). **The question
was whether a Codex project entry can be committed in a form that resolves on every
machine**, the way `${LOCALAPPDATA}/...` does for Claude Code
([the registration section](#registering-browserai-with-the-client)). **It cannot.**

| Spelled in `command` | Started |
|---|---|
| `${LOCALAPPDATA}`, `$LOCALAPPDATA`, `%LOCALAPPDATA%` and `~`, each with `/` and with `\`, at user and at project scope, three rounds | **0 of 48**, every one *"MCP startup failed: The system cannot find the path specified. (os error 3)"* |
| An absolute path, the controls | 45 of the 45 Codex loaded |
| A bare name, `probe-stub.exe`, with the entry's own `env.PATH` naming its directory | 3 of 3 |

The same four spellings in `args` reached the server as written, 24 of 24, and
`codex mcp add` stores whatever it is handed: 78 of 78 adds read back byte for byte
through `codex mcp get --json`. **So a variable in a Codex entry is text**, and an
entry written the Claude Code way is a registration Codex cannot start.

**The source agrees, at the tag the CLI was built from**, `rust-v0.155.0-alpha.9.2`,
commit `4607249e430dac1c961df4dc615beae88e33cec8`:
`codex-rs/rmcp-client/src/stdio_server_launcher.rs:263-285` builds the server's
environment, resolves the configured program with
`program_resolver::resolve(program, &envs, &cwd)` and starts what that returns;
`program_resolver.rs:41-65` is `which::which_in` over the `PATH` in that environment,
falling back to the text as given; and `utils.rs:16-57`,
`create_env_for_mcp_server`, reads each allowlisted variable, `PATH` among them, from
Codex's own environment and lays the entry's `env` table over it. Nothing on that
path expands anything. On `main` at `282cd7b0` (2026-09-24T13:09:49Z) the resolver
and the environment builder are byte-identical once line endings are set aside, and
`launch_server` still resolves and starts the program the same way. Expansion is
[openai/codex#2680](https://github.com/openai/codex/issues/2680), *"Support environment
variable expansion"*, **open since 2025-08-25** (read 2026-09-24).

⚠️ **What the bare-name row does and does not show.** It was measured with the PATH in
the entry's own `env`. The route BrowserAI takes -- no `env` in the entry, the install's
`current\` folder on the user's PATH, and Codex's own inherited `PATH` carrying it to the
resolver -- is the same resolver reading a different `PATH`, and is **read from the
source above, not measured**. It also means **a Codex process started before the install
has no such entry in its PATH**, so it cannot find the server until it is started again;
that is inferred from the same source and is not measured either. `which` resolves a
leading `~` in a PATH entry as well (`finder.rs:242` in `which` 8.0.0): the same case
with `env.PATH` spelled `~\AppData\Local\...` started 3 of 3.

✅ *Added 2026-10-03 by addition: both halves are measured now, 2026-09-25 @
codex-cli 0.155.0-alpha.9.2, through the suite's test installer* (Q304,
[evidence](../../docs/evidence/2026-09-25-client-behaviour/README.md)). A project
entry written by `codex mcp add` as the bare `BrowserAI.Server.exe`, with no PATH
in it: **an app-server started AFTER the install started the server from the
install's `current\` folder, 3 of 3**, its log naming that image and the
app-server as its parent; **one started BEFORE the install never did, 3 of 3**,
answering *"MCP startup failed: program not found"* on the old thread, on a new
thread and after `config/mcpServer/reload`. Each app-server ran with the
environment Windows builds for a new process of the user at its start, which is
how a Codex launched after the install gets the new PATH. The user PATH read back
byte-identical after the uninstall. The Codex desktop app and a Codex started from
a terminal were not driven.

**What BrowserAI does with it is Q294, decided 2026-09-24 by the maintainer, verbatim:
*"Q294 b"*: a Codex project entry names the server by its bare file name, and the
install puts its own `current\` folder on the user's PATH.** Claude Code's project entry
keeps its `${LOCALAPPDATA}` spelling, which that client expands. **And the ownership
check expands nothing for Codex** (`CodexRegistryView.Classify`): an entry spelled with a
variable is not one BrowserAI writes, so it reads as another install's and is never
touched. Until this measurement the check borrowed Claude Code's expansion, and such an
entry read as ours and present while Codex could not start it.

**Re-establish** with the rig in the evidence batch: `rig/matrix.sh` runs every case three
times under scratch homes, and `rig/summarize.js` prints the table above from the
result files. Against a newer CLI the first thing to look at is the `_cmd` rows: one
that starts means Codex has begun expanding.

⚠️ *Re-measured 2026-10-10 by addition @ codex-cli 0.162.0-alpha.2, with one round at
0.159.0-alpha.12.1*, for the maintainer's 21 of that day
([evidence](../../docs/evidence/2026-10-10-codex-project/README.md)). **Nothing above has
moved**: the eight spellings in `command` started 0 of 48 at both scopes, and 0 of 8 at
0.159. The launch chain, `stdio_server_launcher.rs`, `program_resolver.rs` and `utils.rs`
among six files, is byte-identical at the measured build's tag `rust-v0.162.0-alpha.2`, at
the newest release `rust-v0.162.1` and at the newest pre-release `rust-v0.163.0-alpha.5`,
so the run speaks for those two by source identity and not by a run of them; and #2680 is
still open, with no linked pull request (read 2026-10-10). This time the stand-in was named
`BrowserAI.exe` and built as a Windows-subsystem binary, as the real one is, under a
scratch `LOCALAPPDATA` and `USERPROFILE`, so that the forms a committed project entry could
take were measured against the folder every PC has:

| The project entry | Started | What the server received |
|---|---|---|
| The bare `BrowserAI.exe`, the install on Codex's own PATH: Q294 b's entry | 24 of 24; **0 of 6 for an app-server started before the install**, *"MCP startup failed: program not found"*; and **the other copy, 3 of 3**, when another `BrowserAI.exe` came first on that PATH | the arguments the entry configures |
| The same name with the entry's own `env = { PATH = '~\AppData\Local\BrowserAI.app\current' }` | **33 of 33**, the install's copy each time: an app-server started before the install, another copy first on Codex's PATH, and a space and `& ! ^ % ( )` in the profile path | the arguments the entry configures, under a PATH of that one entry as written |
| `cmd.exe /d /v:on /c !LOCALAPPDATA!\BrowserAI.app\current\BrowserAI.exe --mcp` | 27 of 27 | **a split argument list wherever the profile path holds a space**, 6 of 6, the tail of the path arriving as the first arguments |
| A committed `.codex/browserai.cmd`, named relatively | 15 of 15 for a thread at the project root; **0 of 3 for a thread in a subfolder with the app-server outside the project**, which is how the desktop app runs it | the arguments the entry configures |

The second row starts because `which` expands a leading `~` in each PATH entry from
`USERPROFILE` (`finder.rs:151-154, 242-262` in `which` 8.0.0, through `env_home`), and an
entry whose own PATH finds nothing falls back to the first row, because Rust's own search
ends in Codex's PATH: 3 of 3 with the install on that PATH, 0 of 3 without. Codex starts
every stdio server with `CREATE_NO_WINDOW` (`child_command.rs:104-105`), and no process of
any app-server tree owned a top-level window in 48 sessions.

**A project's entries load only in a trusted project, and a full-access app-server trusts
one itself.** A project with no trust entry under a read-only sandbox loaded 0 of 12; one
marked `trust_level = "untrusted"`, 0 of 12; and one under workspace-write on a machine
with no Windows sandbox set up, which Codex turns into read-only (`config_toml.rs:821-833`),
0 of 12, each with the app-server's *"Project-local config, hooks, and exec policies are
disabled in the following folders until the project is trusted, but skills still load."*
A project with no trust entry under full access was trusted by the app-server at
`thread/start`, which wrote `trust_level = "trusted"` for its folder into the user's
`config.toml`, 3 of 3, and then loaded 12 of 12 (`thread_processor.rs:1350-1377` at
`rust-v0.162.1`, the same code as at 0.155.0-alpha.9.2). That workspace-write does the same
once the Windows sandbox is set up is read from that source and not measured. **And Claude
Code 2.1.296 expanded `${LOCALAPPDATA}` in a project `.mcp.json` command, 6 of 6
connected**, three of them with a space in the expanded path, which is the measurement
behind *"the way `${LOCALAPPDATA}/...` does for Claude Code"* above.

⚠️ *Corrected 2026-10-10 by addition*, three readings of the 2026-09-24 record:

- its `cmdwrap_space_v`, *"3 of 3 with `/v:on` and `!LOCALAPPDATA!`"*, counted starts
  only: that batch's own `summary.txt:127` shows the server received the tail of the
  spaced path as its first argument, which the third row above reproduces at 0.159 and
  0.162;
- its *"an untrusted project's own entries, which Codex does not read"* held because that
  rig ran read-only: a project with no trust decision is trusted by a full-access
  app-server itself, as above;
- and the remark on `RegistrationClient.CodexProjectNote` that a Codex started before the
  install cannot see the server *"was not measured"* had been stale since the measurement
  of 2026-09-25 above, in which such a Codex never started it, 3 of 3; here it started it
  0 of 6.

**What it means for BrowserAI**: Q294 b's bare name is the entry BrowserAI writes, and its
two failures above are a Codex started before the install, which does not find the server
until it is started again, and another `BrowserAI.exe` earlier on the PATH, which starts
silently. The entry with its own PATH started in every condition measured; its costs are a
server whose PATH is that one entry, and a reliance on `which` expanding `~`, which Codex
neither documents nor tests. Which entry BrowserAI writes is the maintainer's to decide. ⚠️ *Decided later that day,
by addition: his 30 took the bare name for both clients, which the section below measures for Claude Code.*

⚠️ *Verified 2026-11-17 by addition, by reading and not by a run.*
[openai/codex#2680](https://github.com/openai/codex/issues/2680) is still open, with no
linked pull request and no word from OpenAI; one user's comment of 2026-10-21 asks for
the same expansion in an entry's `env` table. The newest stable Codex is `rust-v0.169.0`,
of 2026-11-13 *(previously "the newest release `rust-v0.162.1`", read 2026-10-10)*. At that
tag `program_resolver.rs` and `utils.rs` are byte-identical to `rust-v0.162.1`, whose copies
give the SHA-256 prefixes the 2026-10-10 evidence recorded, `e0c81492e5d9` and
`90e35a8811aa`, once given CRLF line endings; and `stdio_server_launcher.rs` still builds
the server's environment with `create_env_for_mcp_server`, resolves the program with
`program_resolver::resolve` and starts what that returns. It, `mcp_types.rs`,
`child_command.rs` and `win/job.rs` changed: the launcher's process lifecycle, the Windows
pipe handles, the job's restart and membership handling, and the configuration's
authentication and deferred-start fields. None of those changes expands a variable or `~`
in `command`. So the measurement speaks for 0.169.0 by this reading and not by identity;
the rig has not been run against it.

*Run again 2026-12-25 @ codex-cli 0.180.0-alpha.5.1 by addition, and unchanged:* the rig
of 2026-10-10, `matrix.sh`, `matrix2.sh` and `matrix4.sh`, three rounds each, 48
app-server runs under scratch homes. The eight spellings started 0 of 48; a bare
`BrowserAI.exe` started 24 of 24 through Codex's own PATH, 0 of 6 for a Codex started
before the install, and the other copy 3 of 3; the entry with its own `env.PATH` started
33 of 33; and 48 of 48 user-scope controls started. The table of starts, answers and
received arguments is the same as that of 2026-10-10 line for line. What differs is how
often a status list starts a project's entry, which [the section
below](#every-status-list-starts-one-more-copy-of-each-codex-server----measured-2026-09-24)
has. At `rust-v0.180.0-alpha.5.1` `program_resolver.rs` and `utils.rs` are byte-identical
to `rust-v0.162.1`; `stdio_server_launcher.rs` is not, and still resolves the program through
`program_resolver::resolve`. [openai/codex#2680](https://github.com/openai/codex/issues/2680)
is still open, last updated 2026-12-06.

## Claude Code finds a bare name in a project entry on the PATH it was started with -- measured 2026-10-10

`[FLOATS]` **Measured 2026-10-10 @ Claude Code 2.1.296**, Windows 11 Pro 10.0.26300, with the
stand-in of the 2026-10-10 Codex measurement above, named `BrowserAI.exe` and built as a
Windows-subsystem binary, under a scratch `CLAUDE_CONFIG_DIR`, `CODEX_HOME`, `LOCALAPPDATA`
and `USERPROFILE` per run ([evidence](../../docs/evidence/2026-10-10-claude-bare/README.md)),
for the maintainer's 30 of that day: a project's `.mcp.json` names the bare `BrowserAI.exe`,
as a Codex project entry has since Q294 b. Each run checked a project entry
`{"type": "stdio", "command": "BrowserAI.exe", "args": ["--mcp", ...]}` beside an absolute
control with `claude mcp list`, which starts every server to check it, and
`claude mcp get`, three rounds of five kinds:

| Claude Code's own PATH | The bare name |
|---|---|
| ends with the install's `current\` folder, the profile spelled `user`, `Jo Smith` and `Jo Smith & Co (!x^ 100%)` | connected 9 of 9, the install's copy each time, the arguments as configured |
| does not hold the folder, as for a Claude Code started before the install | *Failed to connect* and *CONNECTION_CLOSED: Connection closed*, 3 of 3, and nothing started |
| holds another `BrowserAI.exe` first | connected 3 of 3, **the other copy** each time |

The absolute control connected 15 of 15, and no stand-in had a console window, 39 of 39
launches by its own reading; the process-tree census the rig took came after each stand-in
had gone, so it says nothing about windows. **So the bare name behaves in Claude Code as it
does in Codex**, with the same two failures: a Claude Code whose PATH predates the install,
and another `BrowserAI.exe` earlier on that PATH, which a shipping copy outside the standard
folder can no longer be since the same day's 21. RegisterAI 0.3.0 wrote the entry through
`claude mcp add --scope project` as `{"type": "stdio", "command": "BrowserAI.exe", "args":
["--mcp"], "env": {}}`, and with the folder off its own PATH it read it back as
*ours-stale* and gave the *path-missing* advice (read the same day, in a scratch project).

**Re-establish it** with the batch's rig: `rig/matrix.sh` runs every kind three times under
scratch profiles, and each run's `result.json` holds what `claude mcp list` said and every
launch the stand-in recorded. Never against the real `~/.claude`.

*Run again 2026-12-25 @ Claude Code 2.1.358 by addition, and unchanged:* 9 of 9, 3 of 3
and 3 of 3, the absolute control 15 of 15, no console window. BrowserAI's own setup in one
project was removed the same day, so the product writes no such entry any more.

## Every status list starts one more copy of each Codex server -- measured 2026-09-24

`[FLOATS]` codex-cli **0.155.0-alpha.9.2**, Windows 10.0.26200, from the same Q288 runs
([evidence](../../docs/evidence/2026-09-24-codex-expansion/README.md)). **A
`mcpServerStatus/list` does not ask the servers a thread already holds. It starts each
configured server again, asks it, and lets it go.** The driver sent two lists per run
after the thread's servers were up, one with the thread's id and one without:

| | |
|---|---|
| launches of each server that started, per run | **3**, in all 31 app-server runs: the thread's own and one per list |
| the pid the list without a thread reported, against the list with one | different in **84 of 84** rows |
| the pid either list reported, against the pid that answered the thread's own tool call | different in **86 of 86** rows |
| the copies still running when the driver next took a census, after its tool calls | **none**, in 31 of 31 runs |

**What that costs BrowserAI, read from its own startup and not measured under Codex:**
every copy is a whole `BrowserAI.Server.exe` start. It joins the live census, opens its
pipe, starts the stray sweep in the background, starts its Playwright child to learn the
tool surface it reports, and on an installed build that is not a pre-release starts its
one feed check once it is serving. How much of that a copy finishes before Codex ends it
was not measured. The Codex desktop app and `/mcp` both ask for this list; how often the
desktop app does was not measured either. See [the hazard index](../../HAZARDS.md#hazard-index).

**Re-establish** with the evidence batch's rig: `result.json` of any run carries both
lists' `serverInfo` and every tool call's own launch record, and `summary.json`'s rows
put the pids side by side.

*Corrected 2026-12-25 @ codex-cli 0.180.0-alpha.5.1 by addition (previously "It starts
each configured server again").* **A list without a thread id now starts the user's
servers only.** In 48 app-server runs of the project-registration rig it named the one
user entry and no project entry, and each project entry was started twice per run, by the
thread and by the list with the thread's id; at 0.162.0-alpha.2 the same rig counted three
starts for the project the app-server ran in. For a server of the user's configuration it
is as measured: three lists in each of three runs of a stand-in started nine copies, each
with a pid of its own, sent `server/discover`, `initialize`, `tools/list`,
`resources/list` and `resources/templates/list`. After a list without a thread id the
copy's input is closed and it exits by itself, 16 to 27 ms after its start, 6 of 6; after
a list with one it is ended without that, and when was not logged, 3 of 3. How much of its own start a published BrowserAI
finishes in that time was again not measured.

## What a client does when the server exits, and what the pipe decides -- measured 2026-09-24

`[FLOATS]` **Claude Code 2.1.281** and **codex-cli 0.155.0-alpha.9.2**, Windows
10.0.26200. Measured against a purpose-built dummy MCP server with one tool and a
scripted exit, driven through a local API stub so the model's tool calls are
deterministic, with **every request body captured byte for byte**. Three rounds
per scenario; every count below is out of three. Rigs, captures and logs:
[`docs/evidence/2026-09-23-client-reconnect`](../../docs/evidence/2026-09-23-client-reconnect/README.md).

⚠️ **This section answers a product question and not a curiosity.** BrowserAI's
update applies only when it is the last live instance, and every client session
holds one server alive for its whole life, so what a client does with a server
that ends is what decides whether an update can ever be let in. The decision it
fed is [Q254 and Q261](../../DECISIONS.md#the-update-lane-the-sessions-that-hold-it-and-the-second-client).

### Claude Code re-launches a dead server transparently, and never re-lists its tools

> ⚠️ *Corrected 2026-10-03 @ Claude Code 2.1.288 by addition (previously the
> heading above and its first sentence, read as true of Claude Code as a
> whole).* **It holds for `claude -p` and for the stream-json transport the VS
> Code extension drives, and NOT for the terminal UI.** Every run below was `-p`.
> Driven in a pseudoconsole with no window, the terminal UI never started a dead
> stdio server again: the server was shown as failed and the next call was
> refused by Claude Code itself, 9 of 9, whether the server ended with
> `TerminateProcess` and exit code 1, with a clean exit 0, or holding the real
> tool list; `/mcp`, the server, Reconnect brought it back every time. Automatic
> reconnection after a close is skipped for stdio in the client's own code (read
> at 2.1.288), and the transparent re-launch is the headless client's
> `ensureConnectedClient`. `-p` and the stream-json transport re-launched on the
> next call, 6 of 6 and 12 of 12, and never re-listed, as below.
> [Evidence](../../docs/evidence/2026-10-03-q369-tool-list-refresh/README.md).
>
> ⚠️ *Added 2026-10-03 @ Claude Code 2.1.288 by addition.* **These runs had
> tool search off, and a first-party session has it on.** A custom
> `ANTHROPIC_BASE_URL` turns it off, and the batch's own debug logs say so:
> `[ToolSearch:optimistic] disabled: ANTHROPIC_BASE_URL=http://127.0.0.1:<port> is not a first-party Anthropic host`.
> So the model here was handed every
> tool's full definition from the first turn, where a session against
> Anthropic's own API is handed only the deferred tools' names until a ToolSearch
> call loads them ([the client](#the-client-claude-code)). What crossed the pipe
> and what the client did hold either way; what the model was shown before it
> searched does not.
>
> ⚠️ *Added 2026-12-21 @ Claude Code 2.1.353 by addition, the 2.1.288 reading above
> kept as measured.* **At 2.1.353 a custom `ANTHROPIC_BASE_URL` left tool search on, and
> `--tools ""` is what turned it off in the held runs of that day.** One run of the real
> Claude Code arm's harness without `--tools ""`, against a local model stub at
> `http://127.0.0.1:<port>`, logged
> `[ToolSearch:optimistic] mode=tst, ENABLE_TOOL_SEARCH=undefined, result=true` and
> `Dynamic tool loading: 0/84 deferred tools included`, and both of its requests offered
> 14 tools, `ToolSearch` among them and none of BrowserAI's, and named BrowserAI's 72 by
> name alone. The three held runs log the same `result=true` line and then
> *Tool search disabled: ToolSearchTool is not available*, with all 72 definitions in
> every request. The capture of 2026-11-17 at 2.1.326, against a local base URL too, had
> found tool search on by default
> ([the description limit](#what-2kb-each-means----measured-2026-08-18--claude-code-21234)).
> The stub's scripted call, made with no search before it, was sent and answered, and
> its result reached the model. One run, not repeated; a session against Anthropic's
> own host, a model that searches first and a re-dialled connection with tool search on
> were not run.
> [Evidence](../../docs/evidence/2026-12-21-q261-redial/README.md#an-eighth-run-with-the-clients-built-in-tools-on).
>
> ⚠️ *Added 2026-12-21 @ Claude Code 2.1.353 by addition, the readings of this
> section kept as measured.* **On the one path measured at 2.1.353, the re-launched
> server is still sent no `tools/list` before the first call, and the client lists
> after it.** Through `claude -p` against BrowserAI's published slice, the
> re-launched server was sent `server/discover`, `initialize`,
> `notifications/initialized` and `tools/call`, with no `tools/list` before that
> call, 6/6. After BrowserAI's Q261 refusal and its
> `notifications/tools/list_changed` the client asked for the list within 2 ms,
> 6/6, and on a connection held idle a second time 1.0 s after its handshake, 3/3.
> So the heading's *never re-lists its tools* does not hold on that path at
> 2.1.353. A re-launched server that sends no notification, the case measured below
> at 2.1.281, the stream-json transport and the terminal UI were not run at
> 2.1.353; whether the model is then shown the list the client fetched was not
> measured, because both servers were the same build; and tool search was off here
> too, with the client's built-in tools switched off by `--tools ""`.
> [The runs](#what-q261s-refusal-does-at-the-other-end----measured-2026-09-24),
> [their wire records](../../docs/evidence/2026-12-21-q261-redial/README.md).

**A stdio server that exits cleanly is started again on the next tool call, 3/3 in
every scenario measured**: inside one session registered with `--mcp-config`,
inside one registered with `claude mcp add --scope user`, after an idle exit that
happened before any tool call, across `claude -p --continue`, and in a fresh
`claude -p`. The model sees a clean result; nothing in the transcript says a
process died. Each run's `*.launches.log` carries one `LAUNCH` line per server
process, which is how *a new process answered* is established and not inferred.

⭐ **The re-launched server is sent `initialize` and `tools/call`, and never
`tools/list`.** Its `instructions` are read and discarded: the session keeps the
tool list and the instructions it took at first connect. **That is the whole
reason a rename or a removal across an update is dangerous** -- the model goes on
calling a name the new server no longer has, and the error it gets back reads to
it as its own mistake. Held over the captured request bodies, which are what the
model actually saw.

**It does honour `notifications/tools/list_changed`, 3/3**, and says so in its own
`--debug-file`: *Received tools/list\_changed notification, refreshing tools*. One
frame is enough; nothing else measured moves that cached list.

> ⚠️ *Narrowed 2026-10-03 @ Claude Code 2.1.288 by addition.* **The dummy server
> here declared `capabilities.tools.listChanged`** (`rig/server.js`, line 86 of
> the batch), and that is what the 3/3 rests on. Against `"tools":{}`, which is
> what BrowserAI declares, Claude Code ignored the notification 9 of 9 on
> 2026-10-03 and 3 of 3 on 2026-09-25; see
> [the narrowing above](#the-client-claude-code).
>
> ⚠️ *Added 2026-12-21 @ Claude Code 2.1.353 by addition:* on a connection
> `claude -p` re-dialled and BrowserAI refused once, the client acted on the
> notification against BrowserAI's `"tools":{}`, 6 of 6, as the note under this
> section's heading says.

⚠️ **A failed re-launch is sticky for the rest of the session.** When the server
cannot start, the tool result is an error reading *MCP server "probe" is not
connected*, and **no second dial is attempted** -- a third call, 3/3, produced no
new `LAUNCH` line. So a window during which the binary is unstartable is not a
window that heals itself.

**Two channels a server might hope to reach the model with do not.**
`notifications/message` is dropped outright, because the client declares no
logging capability at `initialize`; **stderr reaches `--debug-file` and nothing
else**, and the 42 zero-byte `*.stderr.txt` files in the batch are that result.
The only channel to the model is a tool result.

**At exit the client kills the server tree**, `taskkill /T /F` on the server's
pid, which is why nothing of ours runs after the client goes.

⚠️ *Corrected 2026-10-03 @ Claude Code 2.1.288 by addition (previously "At exit
the client kills the server tree, `taskkill /T /F` on the server's pid, which is
why nothing of ours runs after the client goes").* **The kill is real and the
conclusion was too strong.** Measured over 168 graceful Claude Code exits, the
server's stdin reaches end of file first, every time, and the tree kill lands
**0.53 to 1.15 s** later; a server that finishes inside about half a second
gets out by itself. When `claude` is itself killed there is no end of file at
all, and the server dies within 19 ms. No capture behind the sentence above was
found in the batch it sits beside. See
[what each client does to a stdio server when the session ends](#what-each-client-does-to-a-stdio-server-when-the-session-ends----measured-2026-10-03).

**What the documentation says and what the code does are not the same thing, and
the difference is load-bearing.** `code.claude.com/docs/en/mcp` says a stdio
server is *not* reconnected automatically, and that is true of the transport: the
client does not reconnect, it **re-dials**. The `onclose` handler clears the
cached client, so the next call constructs a new one. Read in the client's own MCP
module at offset 230,400,000 of `claude.exe`, in `ensureConnectedClient`, and
confirmed by the launch lines.

> ⚠️ *Added 2026-10-13 by addition, for the maintainer's 127 c.* **The server it
> starts again is the child of the same client process.** Read on 2026-10-13 out of
> the Q369 batch of 2026-10-03, at Claude Code 2.1.287 and 2.1.288: in all 27 runs in
> which `claude -p` or the stream-json transport launched the stand-in again and sent
> the second launch no `tools/list`, both launches' parent was the Claude Code process
> the harness had started, which ran from before the first launch until after the
> second, 1.8 to 11.0 s later; and so in all 69 runs with two launches, the
> reconnects and the kills before a handshake among them. Two positive controls: the
> same rows compared with a client pid one higher hold in none, and 18 `codex exec`
> runs, started once per turn, had launches with more than one parent. So the process
> that holds the list a re-dialled server is called from is the one a server can read
> as its parent, and what that process was answered can be recorded under its pid and
> creation time. The parent's creation time was not written per launch, which the
> client running throughout makes unnecessary, and no BrowserAI relay was in these
> runs. [Evidence](../../docs/evidence/2026-10-13-redial-parent/README.md).
>
> ⚠️ *Added 2026-10-13 by addition, the maintainer's 151 b, measured once.* **A BrowserAI
> relay Claude Code starts again on the same build passes its first call, and one whose
> record names another list refuses it once, as Q261 b does.** Measured 2026-10-13 at
> 10:34Z with Claude Code **2.1.296**, the CLI under `claude -p` and the VS Code
> extension's own binary through the stream-json transport, and the relay published from
> the tree as **2.0.1-alpha.0.12**, under a scratch `CLAUDE_CONFIG_DIR` and `CODEX_HOME`;
> a stand-in background ended the first relay after its first call with `browserai/end`,
> the way an update ends one. In 6 of 6 runs with the record as the first relay wrote it,
> the second relay was asked for no tool list, both relays named the client as their
> parent, and the model was handed four answers and no refusal; the relay logged
> `Relay[27]`. In 6 of 6 with another digest written into the record, the model was
> handed the refusal once and the next two calls' answers. The extension's binary with
> `CLAUDE_CODE_ENTRYPOINT=claude-vscode` set, as the extension sets it, answered *"Not
> logged in"* to a scratch configuration given an API key and never called the model, so
> those runs set no entrypoint. Re-establish it with
> [the rig](../../docs/probes/2026-10-13-127c-redial/README.md);
> [evidence](../../docs/evidence/2026-10-13-127c-redial/README.md).

### Codex never re-launches on the failure path, and does on the next refresh

⚠️ ***Corrected 2026-09-24, and the maintainer was right to push back.*** The
first round of this measurement concluded *Codex never re-launches a dead stdio
server*, on three scenarios that all sat inside one turn. That is false as a
general claim. **What is true is narrower: Codex re-launches on the next
REFRESH, and nothing on the failure path fires one.**
`reusable_client` rejects a client whose transport is closed on any refresh --
`connection_manager.rs:93-107`, identical at tag `rust-v0.155.0-alpha.9.2`
(commit `4607249e430dac1c961df4dc615beae88e33cec8`) and on `main`
(`5f371ba30ae4a4bf4527eb0729ab6b36e3a0c123`, read 2026-09-23T21:35Z) -- and
`Op::RefreshMcpServers` has **no production caller**.

**Measured, 3/3 each. Does NOT recover:** a new tool call; a new turn in the same
thread; `/mcp`, which reports the server's `runtimeStatus` as *failed* and dials a
throwaway probe to find that out; an edit to `config.toml` on disk, because
nothing watches the file. The model is told *Transport closed*.

**Recovers:** `config/mcpServer/reload` from an app-server host, which is what an
IDE or the desktop app is; a settings change on the thread, `cwd` or permissions,
which the TUI reaches through `/cd` and `/permissions`; and a new thread. **A
crash exit behaves exactly like a clean one** -- the exit code changes nothing.

**Codex ignores `notifications/tools/list_changed`**, 3/3: one line in its own
tracing log, *MCP server tool list changed*, and nothing else. On `main` as well.
**It does not need to honour it**, and that is why this is recorded and not filed
as a defect: a Codex thread's tool list is taken at first connect, and a restart
or a new thread lists fresh by construction. The server's log notification and its
stderr reach Codex's tracing log only. At exit it hard-kills the server.

**Both behaviours are known upstream and open**: `openai/codex` **#16899** is
exactly this, and **#4955** asks for a restart command.

> ⚠️ *Verified 2026-11-17 @ codex-cli 0.169.1 by addition, the maintainer's 195 a, with this
> section's own rig (previously measured at 0.155.0-alpha.9.2 only).* **A dead stdio server is
> still not started again inside the same thread.** A second call in the same `codex exec`
> turn answered *Transport closed* after the server exited cleanly, 3 of 3, and after it
> crashed with exit code 3, 3 of 3; in an app-server thread a new turn's call failed the same
> way after a crash, 3 of 3; and `config/mcpServer/reload` still started a second server
> that answered, 3 of 3, which is the rig's positive control. 0.169.1 was the newest stable
> release that day, published 2026-11-17T22:21Z, run from a copy of the release asset in
> scratch with no model called. [Evidence](../../docs/evidence/2026-11-17-codex-dead-server/README.md).

### Both clients decide from the PIPE, not from the process

⭐ **Nothing on either side watches the child exit.** Claude Code's transport
reports closed on Node's `close` event after the streams shut; Codex's `rmcp`
transport reports the same thing from its own reader. **So a process that keeps
the pipes open keeps the session alive, whatever happens behind it.**

**A relay holds a transport across a full swap.** A process spawned by the client
that never exits, forwards stdio to a child server and re-spawns that child from
the replaced location: **3/3 Claude Code in one session, 3/3 `codex exec` in one
turn, 3/3 Codex app-server on the second turn of the same thread** with no reload,
no new thread and no user action. Swap **308-365 ms**.

⚠️ **The handover shape is the one that looks equivalent and is not.** A server
that hands its inherited pipes to a helper and exits works 3/3 under Codex, whose
parent is a Rust/tokio process -- and **collapses 3/3 under Claude Code**, where
the helper's inherited **stdin** reports EOF the moment the original exits. The
minimal Windows experiments underneath that are in the batch: with `'inherit'` and
no `detached`, the helper is killed with the parent's job object; with `detached`,
**stdout survives** the parent's exit (`exit` fires on the parent, `close` does
not) and **stdin still EOFs**, in all three of `destroy`, `pause` and doing
nothing, and the parent's later write is lost.

⚠️ **An in-flight request across the swap is recovered only by re-sending the
frame**, 3/3 in both clients. That is at-least-once delivery, and a tool with side
effects cannot have it. This is the measurement that priced the relay out of
[the update-lane decision](../../DECISIONS.md#the-update-lane-the-sessions-that-hold-it-and-the-second-client),
and the relay prototype is kept in the batch as the direction not taken.

**Re-establish it** with `rig/server.js` and `rig/apistub.js` (or
`rig/openaistub.js` for Codex) out of the batch: point `CLAUDE_CONFIG_DIR` or
`CODEX_HOME` at a scratch directory, set `PROBE_MODE` on the dummy server to
`exit-after-first`, and read `logs/<run>.launches.log` for the process count and
`logs/<run>.requests*.jsonl` for what the model was sent. ⚠️ **Never against the
real client configuration** -- every run here wrote inside its own scratch home,
and the runs that omitted `--strict-mcp-config` also connected this repository's
own committed `.mcp.json` servers, which is noted in the batch because it is
visible in the captures.

*Corrected 2026-12-25 @ Claude Code 2.1.358 and codex-cli 0.180.0-alpha.5.1 by addition
(previously "terminal UI never started a dead stdio server again").* That a re-dialled
connection is listed after its first call was already recorded on 2026-12-21. The same
arms ran against a new stand-in and local model stubs, with tool search on, three runs per
arm and transport.

**`claude -p` and the stream-json transport re-dial on the next call and list a second
later.** The second server is sent `server/discover`, `initialize`,
`notifications/initialized` and the call, no list before the call, and then `tools/list`
1.0 to 1.2 s after its handshake although it sent no notification, 24 of 24 that stayed
open that long; three `claude -p` runs that ended sooner had no list. With a notification
sent right after its first answer it is listed at once and once more at about 1.0 s, 6 of
6. A server that ended while the stream-json session was idle is started again the same
way on the next turn's call, 3 of 3.

**A failed re-dial is tried twice and then never again.** A second start that exits before
its handshake is followed by a third 0.1 to 0.4 s later. If that one works the call is
served, 6 of 6; if it fails too the call answers that the server is not connected, and
nothing is started again in that session, the next turn included, 12 of 12.

**The terminal UI is its own case.** A server that ends inside a turn is started again on
the next call of the same turn and serves it, 6 of 6 (clean exit and crash), and that
connection is never listed. From the next turn on the client answers *No such tool
available: mcp__sv__ping. Its MCP server 'sv' has disconnected. Continue without this
tool; it becomes callable again only if the server reconnects.* while that second server
is still running, 6 of 6. A server that ends between two turns is not started again, 6 of
6, and `/mcp`, the server, *Reconnect* starts it, lists it and serves it, 3 of 3. So a
person at the terminal still has to reconnect by hand.

**Codex is unchanged**: after a clean exit and after a crash the second call and a new
turn answer *Transport closed*, `config/mcpServer/reload` starts the server again and the
next turn is served, 6 of 6; `codex exec` never starts a second one, 6 of 6;
`list_changed` is ignored with and without the capability declared, 9 of 9. Every second
start of Claude Code's was the child of the same client process, 60 of 60, with a client
pid 4 higher holding in none. BrowserAI's own refusal and its record of the tool list were
not run here; the suite's `ClientReconnectTests` hold them.

## What each client does when `tools/list` fails at the first connection -- measured 2026-09-25

`[FLOATS]` **Claude Code 2.1.282** and **codex-cli 0.155.0-alpha.9.2**, BrowserAI
1.1.1-alpha.0.130 published from the tree, Windows 11. A stand-in server answered
`initialize` normally, with `"tools":{}` as BrowserAI declares it, and answered
`tools/list` with a JSON-RPC error carrying BrowserAI's own updating sentence
(Q296); the real server in its real updating mode was run once per client
beside it. Every client ran under a scratch configuration against a local API
stub, three runs per arm unless stated, and every request body the model was
sent was captured. [Evidence](../../docs/evidence/2026-09-25-client-behaviour/README.md),
[rig](../../docs/probes/2026-09-25-client-behaviour/README.md).

**Claude Code keeps a server that failed its first `tools/list` connected and
toolless for the rest of the session.** It sent `tools/list` four times, with
retries at 250, 500 and 1,000 ms, logged *"Failed to fetch tools"* to its debug
log, offered the model no BrowserAI tool in any of four turns, and did not start
the server again when it ended, 3 of 3; a server that ended inside the retries
and one that ended 91.5 s earlier changed nothing. Each call the model tried
answered *"No such tool available"*, while the server's instructions, which
still say to call `browserai_init` first, stayed in its context. `claude -p
--continue`, a new process, listed and served normally. The real server
behaved the same.

**Codex marks the server failed and terminates it.** `codex exec` sent
`tools/list` once, logged *"MCP startup failed"* with the sentence, terminated
the server and offered the model no `mcp__browserai` namespace, 3 of 3; `exec
resume --last` started it again and served. The app-server reported
`mcpServer/startupStatus/updated` *failed* with the sentence, the server was gone
within 0.57 s, and a direct tool call answered a JSON-RPC error; a
`config/mcpServer/reload` or a new thread started it again and served, 3 of 3.

**Neither client showed the model the sentence**: it is in 0 of the captured
request bodies. Only Codex's host sees it, in the startup status.

⚠️ *Added 2026-10-03 @ Claude Code 2.1.288 by addition.* **The Claude Code runs
here had tool search off, and a first-party session has it on.** A custom
`ANTHROPIC_BASE_URL` turns it off, and the batch's own Claude Code debug logs
carry `[ToolSearch:optimistic] disabled: ANTHROPIC_BASE_URL=http://127.0.0.1:<port> is not a first-party Anthropic host`.
So what the model was offered in each turn is the full-definition list, where a
session against Anthropic's own API is offered the deferred tools' names until a
ToolSearch call loads them ([the client](#the-client-claude-code)). The wire, the
retries and what each client did hold either way.

⚠️ *Added 2026-12-21 @ Claude Code 2.1.353 by addition, the 2.1.288 reading above kept
as measured.* At 2.1.353 a custom `ANTHROPIC_BASE_URL` did not turn tool search off in
one run of the real Claude Code arm's harness without `--tools ""`, against a stub at
`http://127.0.0.1:<port>`;
[the addition under the re-launch section](#claude-code-re-launches-a-dead-server-transparently-and-never-re-lists-its-tools)
has the run. This section's runs were not repeated with tool search on.

**The shapes measured beside it, all with the stand-in, 3 of 3 each:**

| What the updating server does | Claude Code | Codex |
|---|---|---|
| Real `tools/list`, calls refused with the sentence, ends when the updater does | the model saw the refusal; after the end the next call started the server again, without a new `tools/list`, and was served | the model saw the refusal; after the end every call answered *"Transport closed"* until a reload, a new thread or a resume |
| The same, and keeps serving after the updater ends | served by the same process, no relaunch | served by the same process, no reload |
| Holds `tools/list` until the updater ends, 1.3 to 2.8 s | waited, then served | waited, inside its 10 s startup timeout, then served. *Corrected 2026-10-03 by addition: the default is 30 s, measured at 0.155.0-alpha.9.2 and 0.160.0 ([above](#registering-with-codex-and-what-its-startup-timeout-costs----measured-2026-09-24)); under `codex exec` a server still starting after about a second misses the first turn* |
| Keeps the error, then sends `notifications/tools/list_changed` | with `"tools":{}` the notification was ignored and the session stayed toolless; with `"listChanged":true` it listed again and served | had already terminated the server |

**Two client habits found on the way.** `codex --version` writes
`<CODEX_HOME>\tmp\arg0` like any other verb, and a scratch Codex run clones
the curated plugins from GitHub and calls `chatgpt.com` at its start. Claude
Code rewrites a `tool_use` id that a conversation reuses across `--continue` to
*"[Tool use interrupted]"*.

⚠️ **Not established:** the Codex desktop app and an interactive Claude Code
with `/mcp`, which were not driven; and every shape in the table against a
BrowserAI built to do it, because only the stand-in did.

**Re-establish** with the rig: the run scripts drive each client against the
stand-in and the stubs, `runs-index.json` in the evidence lists all 51 runs, and
`texts.json` holds every sentence byte for byte.

*Corrected 2026-12-25 @ Claude Code 2.1.358 and codex-cli 0.180.0-alpha.5.1 by addition
(previously "with `"tools":{}` the notification was ignored and the session stayed
toolless").* The first-connection arms ran again with tool search on, three runs per arm
and transport. **Claude Code** sends `tools/list` four times, 250, 500 and 1,000 ms apart,
then stays connected with no tool. When the server then sends
`notifications/tools/list_changed` the client lists again and the tool is called, with
`"tools":{}` declared 9 of 9 (`claude -p`, the stream-json transport, the terminal UI) and
with `"listChanged":true` 6 of 6. The error's text was in no request to the model; what
the model is told since is `ToolSearch`'s own sentence, that these MCP servers are
connected but listing their tools failed, and to treat it as a failure to load them.
**Codex** lists once, ends the server and marks it failed; `config/mcpServer/reload` and a
new thread each start it again and serve, 3 of 3 each, and `codex exec` runs its turn
without the tool, 3 of 3.

## What Q261's refusal does at the other end -- measured 2026-09-24

`[FLOATS]` **Claude Code 2.1.281** and **codex-cli 0.155.0-alpha.9.2**, Windows
10.0.26200, against the **published** BrowserAI -- 1.1.1-alpha.0.64 for the runs
that established the behaviour and 1.1.1-alpha.0.65 for the three that re-took it
against the wording they corrected. Eleven runs, three rounds per claim; a local
API stub scripts the model's moves, so no credential is used and no inference
happens anywhere. Rig:
[`docs/probes/2026-09-24-q261`](../../docs/probes/2026-09-24-q261/README.md).
Captures:
[`docs/evidence/2026-09-24-q261`](../../docs/evidence/2026-09-24-q261/README.md).

⚠️ **The section above establishes the DEFECT; this one establishes what the
answer to it actually achieves.** They are separate measurements against separate
servers: that one drove a dummy server, this one drives the product.

⚠️ *Added 2026-10-03 @ Claude Code 2.1.288 by addition.* **The Claude Code runs
here had tool search off, and a first-party session has it on.** A custom
`ANTHROPIC_BASE_URL` turns it off, and the batch's own debug logs carry
`[ToolSearch:optimistic] disabled: ANTHROPIC_BASE_URL=http://127.0.0.1:<port> is not a first-party Anthropic host`.
So *"the model was offered 79 tool definitions on every turn"* below is a
property of that setting: a session against Anthropic's own API is offered the
deferred tools' names until a ToolSearch call loads them
([the client](#the-client-claude-code)). The frames, the refusal and the retry
are the wire's and hold either way; how the refusal reads to a model that had to
search for the tool first was not measured.

⚠️ *Added 2026-12-21 @ Claude Code 2.1.353 by addition, the 2.1.288 reading above kept
as measured.* At 2.1.353 a custom `ANTHROPIC_BASE_URL` did not turn tool search off: in
the held runs of 2026-12-21 the arm's `--tools ""` did, and one run without it was
offered `ToolSearch` and BrowserAI's 72 tools by name alone
([the addition under the re-launch section](#claude-code-re-launches-a-dead-server-transparently-and-never-re-lists-its-tools)).
Its scripted call, made with no search before it, was answered and its result reached
the model; how the refusal reads to a model that had to search for the tool first is
still not measured.

### The refusal fires on exactly the connection it was designed for, 3/3

**A Claude Code session whose BrowserAI exits after answering one call re-dials and
sends `initialize`, `notifications/initialized` and `tools/call` -- and no
`tools/list`.** So the per-connection flag is unset when that call arrives, the
call is refused once, `notifications/tools/list_changed` goes out ahead of the
refusal on the same pipe, and **the next call is forwarded and answered**. 3/3 in
`CCQ7`-`CCQ9`, read off the shim's wire log, which carries one line per frame with
the pid of the shim it passed through -- so *two server processes* is counted and
not inferred.

⭐ **The exact sentence reaches the model, once, as `is_error: true`.** Read out of
the API request bodies, which are literally what the model was sent: the refusal
appears as a `tool_result` in turn 3 and the ordinary answer to the same tool
appears after it in turn 4. It is also in the client's own `--debug-file` twice,
once at `[ERROR]` and once as `Tool 'browserai_list' failed after 0s`. The model
was offered **79** tool definitions on every turn of every run, unchanged --
which is the control that says nothing about the surface actually moved between
the two servers, so what the arms measure is the mechanism and not a real rename.

⚠️ **Two corrections from the independent re-measurement of 2026-09-24, both by
addition.** *(1)* **The 79 is BrowserAI's own list and not the turn's total, and
the turn's total is configuration-specific** -- *previously "the model was offered
**79** tool definitions on every turn", which reads as a property of the run.* A
re-run from a working directory inside this repository was offered **121**,
because the repository's committed `.mcp.json` servers connected as well;
`browserai`'s own contribution was 79 on every connection in both. The control
the sentence above rests on is unaffected -- what it needs is *unchanged across
the two servers*, which held -- but a reader comparing a future run's total
against 79 would be comparing two different configurations. *(2)* ⭐ **The premise
these runs are built on is simulated by process identity and never by a real
surface difference.** *"A tool the old server advertised has gone"* is what makes
the refusal worth having, and no rig here ever removed a tool: what every run
establishes is that a **second server process** answered the call, read off the
shim's per-frame pid. A measurement of a real rename would need two BrowserAI
builds with different surfaces, which nothing here has yet done -- so the
mechanism is measured and its premise is assumed.

### The list-changed notification does NOTHING on a re-dialled connection, 3/3

> ⚠️ *Added 2026-12-21 @ Claude Code 2.1.353 by addition:* the heading holds at
> 2.1.281, as measured below. At 2.1.353 the notification makes the client list on
> the re-dialled connection, 6/6, and the refusal still reaches the model, as the
> addition at the end of this section says.

⚠️ **This is the finding that corrected the product's own wording before it
shipped.** `CCQ4`-`CCQ6` left **5.1 s of idle connection deliberately between the
refusal and the retry** -- the only window in which a refresh could land and still
be the thing that fixed the turn -- and **no `tools/list` reached the re-dialled
server at all**, in any of the three. `CCQ3` left the same window after the retry,
with the same result. The client's debug log carries
`Cleared connection cache for reconnection` and **no** refresh line; the string
`refreshing tools` appears **0** times in any of these runs.

**That does not contradict the 3/3 refetch measured on 2026-09-23** -- those runs
sent the notification to a connection the client had established and listed from,
unprompted, mid-session. A **transparently re-dialled** connection is a different
connection and behaves differently. Both are true; the second is the one Q261's
path meets.

**The consequence is the useful half.** On the one path this mechanism exists for,
the notification alone recovers nothing -- so the refusal is not belt-and-braces
beside it, it is the only thing that reaches the model. BrowserAI still sends the
notification, because it costs one frame and a client that honours it is helped,
and the refusal's wording now says *do not assume it refreshed anything* and no
longer promises a refresh.

⚠️ *Added 2026-12-21 @ Claude Code 2.1.353 by addition, against the published
slice at 2.0.1-alpha.0.130 and 2.0.1-alpha.0.135, between which no file under
`src/` differs and `CHANGELOG.md`, which is compiled in, does (corrected the same
day, previously "whose product source is the same"):* **at 2.1.353 the
notification makes the client list on the re-dialled connection, and the refusal
still reaches the model, once.** The runs of
2026-09-24 above stay as measured at 2.1.281.

- **Up to the call, the order is the one above, with `server/discover` first.**
  The re-dialled connection sends `server/discover`, `initialize`,
  `notifications/initialized` and `tools/call`, and no `tools/list` before that
  call, 6/6, read off the shim's wire log.
- **A `tools/list` follows the notification within 2 ms**, 6/6, and the client's
  debug log carries `Received tools/list_changed notification, refreshing tools`
  once in each of the three runs that kept one, where the runs above carry it 0
  times.
- **Held idle 5.2 s before the retry, the connection is listed a second time 1.0 s
  after its handshake**, 3/3, which the debug log carries as
  `Synthesized tools refetch (no notification received)`, 1001 ms after its
  `Connection established` line. The three runs that were not held carried their
  last frame 41 to 118 ms after the handshake, and one `tools/list` each.
- **The refusal is still what reaches the model.** In the three held runs the
  model was handed the refusal once, as an `is_error` `tool_result`, and the
  retry's ordinary answer after it, read out of the request bodies the stub
  captured, 3/3. In the other three the re-dialled relay logged its refusal of
  call 1 and the retry was answered on the wire, 3/3; what the model was handed
  was not kept. The list arrives after the call it would have had to precede, so
  the retry is what recovers the turn, as at 2.1.281.
- **The capability gate read at 2.1.288 does not stop it.** Re-verification row
  153's addition of 2026-10-03 reads the notification as ignored from any server
  that does not declare `capabilities.tools.listChanged`. BrowserAI still declares
  `"tools":{}`: read off the `initialize` answer of the published
  2.0.1-alpha.0.135 started with `--mcp` on 2026-12-21, which a relay answers from
  `BrowserProxy.CallerFacingOptions` whatever else it is started with. That
  binary was built against ModelContextProtocol 2.5.0, the version its publish
  resolved where the lock file names 2.4.0, and the SDK code that builds the
  capabilities reads the same at both tags. So on this path 2.1.353 acts on the
  notification without the capability; any other path was not measured. *Added 2026-12-25
  by addition:* at `2026-07-28` BrowserAI does declare it, because there Claude Code
  subscribes only to what is offered, and at `2025-11-25` it declares what it did
  ([below](#both-revisions-served----measured-2026-12-25)).

**How they were taken, and why not with `cc-q261.sh`.** That script cannot start
today's product as written: it names `BrowserAI.Server.exe` in a
`net10.0-windows` publish folder, starts the server with no arguments where the
one `BrowserAI.exe` serves a client only under `--mcp` and as a relay to a
background, and keeps the server off the real data root through
`BROWSERAI_ROOT`, which no running BrowserAI reads since 2026-10-08. So the six
runs went through the harness of
`ClientReconnectTests.ARealClaudeCodeMeetsTheRefusalOnceAndItsRetryGoesThrough`,
which starts a background of its own over a scratch data root and drives this
rig's `shim.js` and `apistub.js`. The three runs that were not held are that arm
while it still held the number of `tools/list` on the re-dialled connection to 0,
at 07:55Z and 08:01Z, `suite-cc-84c4944449b`, `suite-cc-3c0c8cfba5e` and
`suite-cc-5924615d464`, against 2.0.1-alpha.0.130; each went red on that number,
as a fourth did at 08:17Z whose records were swept before they were read. The
three held runs, at 08:52Z, 09:06Z and 09:07Z, `suite-ccq-aa7a99844f`,
`suite-ccq-8db3869b03` and `suite-ccq-a9f70d7e5d`, against 2.0.1-alpha.0.135, are
the same arm with this rig's hold added, `STUB_WAITFILE` with
`STUB_WAITBEFORE=3`, and `--debug-file` passed, never committed: the go file was
written 5.1 s after the stub received the request of the turn that emits the
retry, the stub waited 5214 to 5231 ms, and the wire shows 5.25 to 5.26 s between the
refusal's answer and the retry. A fourth held run, at 09:06Z, is not counted: the
next test host swept the suite's scratch folder before its records were read.
**Only the held runs name the client's version in their own records**,
`cc_version=2.1.353` in the debug log; the other three record none, and the
client binary all six ran was written as 2.1.353 on 2026-12-18 and not changed
since, read beside `claude --version` with scratch configuration folders. The
wire records of the six runs are kept in
[`docs/evidence/2026-12-21-q261-redial`](../../docs/evidence/2026-12-21-q261-redial/README.md),
with a seventh, the arm's run at 09:26Z once it allowed the list after the
notification, which passed and is not counted above; the debug logs and the
request bodies are left out, with their digests there. *Corrected 2026-12-21
(previously "The records were read and are not kept in this tree."), when the
wire records were cut into that batch.*

**Re-establish it** by running that arm, which holds the order up to the call on
every run where Claude Code is installed; for the rest, add the hold above to its
stub, pass `--debug-file`, and read `<run>.wire.jsonl`, `<run>.requests.jsonl`
and the debug log. **Never against the real client configuration or the default
app root.**

*Added 2026-12-25 @ Claude Code 2.1.358 by addition, against a stand-in server and not
against BrowserAI:* what 2.1.353 did holds, and it holds for any server that declares
`"tools":{}`. The re-dialled connection sent the call before any list, 6 of 6, three over
`claude -p` and three over the stream-json transport; the stand-in sent
`notifications/tools/list_changed` right after its first answer, and the client's
`tools/list` came 1 to 43 ms later, and once more about 1.0 s after the handshake. On the
connection the client had opened itself the notification brought a list in 2 to 411 ms, 9
of 9, the terminal UI among them. Tool search was on in all of them. The refusal's own
sentence and the retry behind it were not run again on this date; the arm named above
holds them.

### A Codex thread lists before it calls, so it never meets the refusal, 3/3

**`initialize`, `notifications/initialized`, `tools/list`, `tools/call`** -- in
that order, every time, driven through `codex app-server` with
`mcpServer/tool/call` and no model at all. The flag is therefore set before the
first call arrives, **no refusal is ever made and no notification is ever sent**,
and a second call on the same thread is answered normally. `CXQ1`-`CXQ3`. This is
why Codex needs the *new thread* remedy and not a retry: it is not that a
Codex thread meets the refusal and cannot recover, it is that a Codex thread never
meets it, and the case the remedy addresses is a thread whose server was replaced
and which Codex will not re-dial at all.

*Run again 2026-12-25 @ codex-cli 0.180.0-alpha.5.1 and unchanged in the order:* against a
stand-in server every start that got a call was listed before it, 18 of 18, through `codex
app-server` and `codex exec`. Codex now opens with `server/discover` and starts BrowserAI
a second time after its refusal of that request ([the
entry](#codex-opens-with-serverdiscover-too-and-starts-a-refusing-server-twice----measured-2026-12-25));
the second start is the one that is listed and called.

**Re-establish it** with `cc-q261.sh <run> <port> 5` and `cx-q261.sh <run>` out of
the rig, after `dotnet publish src/BrowserAI/BrowserAI.csproj -c Release -r win-x64
--self-contained`. Read `logs/<run>.wire.jsonl` for the frame order and the server
count, and `logs/<run>.requests.jsonl` for what the model was handed. ⚠️ **Never
against the real client configuration or the default app root** -- every run here
wrote inside its own scratch `CLAUDE_CONFIG_DIR` or `CODEX_HOME`, and every server
ran with `BROWSERAI_ROOT` at a scratch app root, because the stray sweep is
machine-wide and the default root is shared with an installed BrowserAI.

## What each client does to a stdio server when the session ends -- measured 2026-10-03

`[FLOATS]` **Claude Code 2.1.288** (the CLI) and **2.1.287** (the binary the VS
Code extension ships), **codex-cli 0.155.0-alpha.9.2** and **0.160.0**,
Windows 11. 491 runs of a purpose-built .NET server with one tool, which logs
its end of file and its own death on a QPC clock, delays its exit after end of
file by 0, 100, 1,000, 3,000, 6,000 or 15,000 ms, and keeps a stand-in child in
a `KILL_ON_JOB_CLOSE` job of its own; a harness opens a handle on every
descendant and records how and when each one died. Every client ran under a
scratch configuration against a local API stub, so no model was called. Q356 a.
[Evidence](../../docs/evidence/2026-10-03-client-exit/README.md),
[rig](../../docs/probes/2026-10-03-client-exit/README.md).

| How the session ended | Runs | End of file reached the server | How the server died, when it did not exit first |
|---|--:|---|---|
| Claude Code, every graceful end: `-p` finishing, stream-json input closed (CLI and VS Code binary), `/exit`, Ctrl+C twice, the terminal closed, an in-flight call interrupted, the SDK's `close()` | 168 | **168 of 168** | `taskkill /T /F`, exit code 1, **533 to 1,154 ms after the end of file**; per-scenario medians 681 to 911 ms |
| `claude` itself killed (CLI and VS Code binary) | 72 | **0 of 72** | with `claude`'s own job, exit code 0, **2.2 to 18.9 ms** after `claude` |
| The VS Code extension host exiting, through a stand-in for it | 18 | 0 of 18 | `claude` died 2.0 to 5.9 ms after the host and the server 0.0 to 7.7 ms after `claude`, by job |
| `codex exec` finishing | 24 | **0 of 24** | its own job terminated, exit code 1, **111 to 348 ms before** `codex exec` itself exited |
| `codex app-server`, its stdin closed | 24 | **0 of 24** | its own job terminated, exit code 1, 2.4 to 10.7 ms after the close |
| `codex app-server` killed | 12 | 1 of 12 | with the app-server's job, exit code 0, 5.4 to 49.5 ms after it |

⭐ **In Claude Code's graceful exits a server has about half a second.** A server
that exits within 0 or 100 ms of the end of file got out by itself in every run;
one that needed 1,000 ms was killed in most runs and got out in four; every
server that needed 3,000 ms or more was killed. **The order is the client's
own:** read at offset 238,874,235 of the 2.1.288 bundle, its MCP cleanup starts
`taskkill.exe /PID <pid> /T /F` without waiting for it and only then closes the
transport, which is the end of file. The measured runs agree: in all 166 runs
where the harness saw it, the `taskkill` process was created 5.2 to 112.6 ms
before the server saw its end of file. The SDK transport's
own close, which would wait 2 s before a `SIGTERM`, is never what ends the
server. The 2.1.287 binary carries the same cleanup.

> ⚠️ *Corrected 2026-11-17 @ Claude Code 2.1.326 by addition (previously "**In Claude
> Code's graceful exits a server has about half a second.** ... the `taskkill` process was
> created 5.2 to 112.6 ms before the server saw its end of file").* **Claude Code closes a
> stdio server's stdin first now, and starts `taskkill /T /F` about 300 ms later, only for
> a server still running.** Re-measured with the same rig on 2.1.326, the CLI's binary,
> which is byte for byte the binary the VS Code extension 2.1.326 ships (SHA-256
> `44e85ac6d3e36b924a0d631d3f69c13a6907491115d71e97c8eb6160c82b2aed`), after the probe
> record's 15 controls had reproduced every signature the analysis reads: 42 graceful
> exits, 21 of `claude -p` finishing and 21 of the stream-json input closed, at delays of
> 0, 100, 200, 500, 1,000, 3,000 and 15,000 ms. End of file reached the server in 42 of 42.
> `taskkill` was created after it in all 24 runs where the harness saw one, 302 to 635 ms
> after it in 23 and at 2,103 ms in one whose server, having logged its exit 306 ms after
> its end of file, took until 1,940 ms to end; none was created before it. Servers that
> exited within 0 to 500 ms of end of file got out every time, 24 of 24, at 1,000 ms 5 of
> 6, and at 3,000 and 15,000 ms none: the 13 kills landed 1,003 to 1,735 ms after the end
> of file, `taskkill` taking 0.7 to 1.4 s from its own start. So a server has about 300 ms
> before the tree kill starts and about a second before it lands. A collaborator closed
> [anthropics/claude-code#99238](https://github.com/anthropics/claude-code/issues/99238),
> filed from the 2026-10-03 measurement, on 2026-10-12, saying 2.1.296 made this change;
> only 2.1.326 was run here.
> [Evidence](../../docs/evidence/2026-11-17-client-exit/README.md).

⭐ **Codex never closes a server's stdin. It terminates the server's job, at
once.** Read in `openai/codex` at `rust-v0.155.0-alpha.9.2`: each stdio server
starts in a job created with `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`
(`codex-rs/utils/pty/src/win/job.rs:62-64`), and shutdown calls
`TerminateJobObject(job, 1)` (`:218`) through
`stdio_server_launcher.rs:139-140` and `:442`. 0.160.0 measured the same. This
is consistent with
[what Codex hands a stdio server](#what-codex-hands-a-stdio-server-and-how-it-ends-one----measured-2026-09-24),
whose fourth finding saw the BrowserAI server gone about 100 ms after the
app-server's own end of file.

> ⚠️ *Verified 2026-11-17 @ codex-cli 0.166.0-alpha.6 by addition*, with the same rig, 12
> runs of `codex exec` finishing and of the app-server's stdin closed, at 100 and 15,000
> ms: end of file reached the server in 0 of 12, and every server died with exit code 1
> by its job, 168 to 320 ms before `codex exec` exited and 4.5 to 10.3 ms after the
> app-server's stdin was closed.
> [Evidence](../../docs/evidence/2026-11-17-client-exit/README.md).

**What it means for BrowserAI, read and not measured here:** a clean shutdown
starts with end of file, closes node's stdin and waits up to 5 s for it. Under
Claude Code that wait is cut at about half a second by the tree kill, and under
Codex and a killed Claude Code it never starts. What a browser loses when it is
killed and not closed is
[a separate measurement](../playwright/provisioning-and-timings.md#a-browser-server-that-ends-itself-loses-the-same-stores-as-one-that-is-killed----measured-2026-09-22).
⚠️ *Corrected 2026-11-17 @ Claude Code 2.1.326 by addition (previously "cut at about half
a second by the tree kill"), read and not measured as before:* under 2.1.326 that wait is
cut about a second after the end of file, 1.0 to 1.7 s in the runs above, by a tree kill
that starts about 300 ms after it. Under Codex, re-measured above, it still never starts;
a killed Claude Code was not run again.

⚠️ **Not established.** The VS Code extension itself was not driven: a node
stand-in for its host was written from a reading of its `extension.js`. The Codex
desktop app was not driven either. Only one delay grid was run, so where between
100 and 1,000 ms a Claude Code server stops getting out is a range and not a
figure.

**Re-establish** with the rig: `tools\gen.ps1` writes a batch for the scenarios
and delays, `ExitRig.exe run` drives it, `tools\analyze.py` writes one row per
server instance and `tools\summarize.py` and `tools\ranges.py` print the table.
The positive controls in `runs\controls` are the first thing to run: each
signature the analysis reads, planted by a fake client.

### How each client ends a server at Claude Code 2.1.358 and codex-cli 0.180.0-alpha.5.1 -- measured 2026-12-25

The same rig, on a machine that other work kept busy. Claude Code 2.1.358's CLI is byte
for byte the binary the VS Code extension of that version ships (SHA-256
`3aa9da6362ba934b...`), so one binary was driven: 21 ends of `claude -p` finishing and 21
of the stream-json input closed, at delays of 0, 100, 200, 500, 1,000, 3,000 and 15,000
ms.

**Claude Code is as at 2.1.326.** End of input reached the server in 42 of 42, and
`taskkill /T /F` was started after it in all 26 runs that started one, 303 to 515 ms after
it in 25 and 846 ms in one. Servers that needed 0 to 1,000 ms got out every time, 30 of
30, where one of six had been killed at 1,000 ms on 2026-11-17; at 3,000 and 15,000 ms
none did, killed 1,378 to 2,650 ms after the end of input.

*Corrected by these runs (previously "Codex never closes a server's stdin."):* **Codex
closes the server's input now and ends its job right behind it.** Twelve ends of codex-cli
0.180.0-alpha.5.1, six of `codex exec` finishing and six of the app-server's stdin closed, at delays of 100
and 15,000 ms only:
the server read an end of its input in 4 of 12, and was dead 3 to 25 ms later; in the
other 8 it died without reading one. Every server ended with exit code 1 by its job, 261
to 307 ms before `codex exec` itself and 9 to 76 ms after the app-server's stdin was
closed. Read at that tag, `StdioServerTransport::close` in `stdio_server_launcher.rs`
starts the process cleanup before it closes the pipes on Unix only, and on Windows the
cleanup starts when the transport is dropped, which is after; 0.178.0-alpha.5 has the same
lines. So an end of input under Codex is no time to do anything in.

The rig's 15 controls were driven twice, and the six with `taskkill` begun a third time
and ended after two. Closes, self-exits and `TerminateProcess` came out as recorded, 9 of
9, twice; of the controls that need `taskkill`, 3 of 6 did at 22:45Z and none of six at
23:23Z, because `taskkill /PID <server> /T /F` started by the rig's own fake client took
15 s to 5 minutes on the busy machine and the control's server leaves by itself after 15
s. The same command took 1.1 to 2.8 s in the 12 runs above whose server was killed, which
carry its signature. The killed client was run again with the stub of [the windowless
server](#a-windowless-server-at-claude-code-21358-and-codex-cli-01800-alpha51----measured-2026-12-25):
a terminated `claude` took its server with it 2.8 to 10.7 ms later and a terminated `codex
app-server` 15.5 to 570 ms later, with no end of input, 6 of 6 each.

## The clients' own registration commands in a sandbox, and the tools that would register for them -- measured 2026-09-25

`[FLOATS]` **Claude Code 2.1.282** and **codex-cli 0.155.0-alpha.9.2**, copied into
scratch and run under a sandbox home named `Zoë O'Brien`, to put a space, an
apostrophe and a non-ASCII letter in every path, with a seeded configuration
holding comments, trust tables and another install's entries. No `claude mcp
get` or `list`, which start servers. Taken for the zoom-out's track A, whether a
library or tool should register BrowserAI; the answer was no, and on 2026-10-01
the maintainer chose a small command-line program of his own (Q330 to Q333 in
[`DECISIONS.md`](../../DECISIONS.md)).
[Evidence](../../docs/evidence/2026-09-25-registrar-survey/README.md),
[rig](../../docs/probes/2026-09-25-registrar-survey/README.md).

**The clients' own commands, which BrowserAI drives:** Claude Code's `add` and
`remove` took 242 to 365 ms each, and Codex's `add`, `remove`, `list` and `get`
79 to 128 ms, against the 613 to 671 ms recorded at Claude Code 2.1.233
([above](#registering-browserai-with-the-client)). Claude Code refused a second
`add` with *"already exists"* and a second `remove` with *"No MCP server named"*,
and kept a project entry's `${LOCALAPPDATA}` as written; Codex succeeded every
time and stored the apostrophe path as a `'''...'''` literal that read back
intact. ⚠️ **Codex's own `add` rewrites the server tables**: the comment above
another server's table, a comment at the end of one of its lines and the project
file's header comment were gone, and `startup_timeout_sec = 20` came back as
`20.0`; the comments at the top of the file survived. ⚠️ **Claude Code resets a
configuration it cannot parse**: with `~/.claude.json` not valid JSON it moved the
file to `backups\.claude.json.corrupted.<ms>` and started a fresh one.

*Corrected 2026-12-25 @ Claude Code 2.1.358 and codex-cli 0.180.0-alpha.5.1 by addition,
with the same rig (previously "Codex's own `add` rewrites the server tables" and "Claude
Code resets a configuration it cannot parse").* **Codex's `add` and `remove` keep the
whole file now**: after an add, a second add and a remove, at user and at project scope,
the comment above another server's table, the comment at the end of one of its lines, the
project file's header comment and `startup_timeout_sec = 20` were all as they had been,
and only the entry itself came and went. **Claude Code no longer replaces a file it cannot
parse.** `add` at user and project scope, `remove`, `list` and `get` each exited 1, said
*"Configuration error in ...\.claude.json"* and *"Fix the JSON in ..., or move the file
aside to start with default settings"*, and saved one copy of it as
`backups\.claude.json.corrupted.<ms>`. After `add` at user scope the file was byte for byte
as it had been; the hashes taken after the other verbs were not kept. An empty file was taken as
defaults, with a line that says so, and a file with a byte order mark was read. So a
registration of BrowserAI fails on such a file and costs the person nothing. The refusals,
the exit codes, `${LOCALAPPDATA}` and the apostrophe path are as written above. The times
cannot be set beside those above, because other work kept the machine busy in all three
rounds: 508 to 2,509 ms per Claude Code verb, median 747 of 21, and 203 to 1,227 ms per
Codex verb, median 507 of 27.

⛔ **What the third-party registrars did is kept as why none was adopted.** All
three were run against the same sandbox:

| Tool | What it did |
|---|---|
| add-mcp 2.4.0 | Correct JSON and TOML escaping, and a second add left the files byte-identical. But it ignored `CLAUDE_CONFIG_DIR`, so Claude Code then reported no such server; it rewrote the Codex file from scratch, comments gone, with a plain write; it refused a mixed-type array, which is valid TOML 1.0 and which Codex reads; its command line turned both of BrowserAI's project spellings into `npx -y <spelling>`; with no `~/.claude` folder its list returned nothing for Claude Code and its remove left the entry and reported success; and it replaced another install's `browserai` entry silently |
| APM 0.31.0 | Refused a path with a space on its command line; started Git Credential Manager, which put sign-in windows on the desktop, until git's credential helpers were disabled; rewrote the whole `~/.claude.json`, writing `ë` as `ë`; kept Codex's comments but added `id = ""` and an empty `env` table; looked the name up at `api.mcp.github.com` on every install; and reported another install's entry as already configured |
| install-mcp 1.10.2 | Split the path at the space in both clients and reported success, and on the TOML 1.0 file wiped the Codex configuration down to one broken `browserai` table |

add-mcp **2.4.1** still ignored `CLAUDE_CONFIG_DIR` against Claude Code 2.1.288 on
2026-10-03 ([evidence](../../docs/evidence/2026-10-03-upstream-reports/README.md));
that is [neon-solutions/add-mcp#130](https://github.com/neon-solutions/add-mcp/issues/130).
⚠️ *Verified 2026-11-17 by addition, by reading and not by a run:* the issue is open with
no reply. add-mcp is at 2.6.1 (2026-11-01), and GitHub's code search finds
`CLAUDE_CONFIG_DIR` nowhere in its repository, against five files for `COPILOT_HOME`, the
variable it began reading for Copilot CLI on 2026-09-29.

**Read and not run, on 2026-10-01, in a second look that tried to find the
wheel:** kurir 0.3.0 registers but has no remove and no presence check;
agent-install 0.0.8 shares add-mcp's gaps; the newest self-installing products,
Blender's and Serena's among them, drive `claude mcp add` and `codex mcp add`
and read the files only to classify what is there; and no MCP SDK ships a
registrar. Neither client offers an all-users registration of a local
executable, so *system wide* means per user.

⚠️ **Not established:** whether Claude Code launches an entry add-mcp wrote
without a `type`; a write racing a running Claude Code on `~/.claude.json`;
codex-cli 0.157.0, which was read and not run; and APM's project writes after
`apm init`.

**Re-establish** with the rig: `sandbox-env.sh` builds the sandbox home,
`seed.sh` writes the seeded configuration, and `snap.sh` copies every
configuration file after each step; each step's output and the copies are in the
evidence's `first-pass/sandbox/`.

## How much of a tool result each client hands its model -- measured 2026-10-03

`[FLOATS]` **Claude Code 2.1.288** through `claude -p` and through the
stream-json transport with the VS Code extension's environment, and
**codex-cli 0.160.0** and **0.155.0-alpha.9.2** through `codex exec`, Windows 11.
74 runs, 2026-10-03 from 23:24Z to 23:34Z, of a stub MCP server whose one tool
answered with a text of a chosen length, made from BrowserAI's real tools array
between a start marker and an end marker, either as an error result
(`isError: true`, the form a refusal takes) or as an ordinary one. Every client
ran with its configuration in a scratch folder against a local API stub that
recorded what the model was sent, so no model was called. The Q371 work, for the
maintainer's Q369.3 c and Q371.6 c.
[Evidence](../../docs/evidence/2026-10-03-q371-refusals-and-transcript/README.md).

| Client | Error result | Ordinary result |
|---|---|---|
| Claude Code, both transports | **Whole up to 10,100 characters**, 9 of 9 runs from 9,000 to 10,100. **12,000 and more are cut to 10,039 to 10,041**: the first and the last 5,000 or so, with `... [N characters truncated] ...` between them, 18 of 18 runs from 12,000 to 120,000 | **Whole up to 50,000**, 12 of 12 runs. At 60,000 and 120,000 the result is written to a file and the model gets `<persisted-output>` with the file's path and a preview of about 2,000 characters, 3 of 3 |
| Codex, 0.160.0 and 0.155.0-alpha.9.2 alike | **Whole up to 10,100**, after its own 34-character `Wall time ... Output:` prefix. **12,000 and more are cut to 12,018 characters, prefix included**, keeping both ends around a marker that counts tokens | The same as an error result: Codex does not tell the two apart in what it sends |

⚠️ **This is a different budget from [the 2,048 characters per
description](#what-2kb-each-means----measured-2026-08-18--claude-code-21234)**:
that one applies to the `instructions` and to each tool description; this one to
what a call returns. **What it decided:** a refusal that appended BrowserAI's
whole current tool list, 110,386 characters for 73 tools on 2026-10-04, would
reach a model with its middle cut out through both clients, so it was not built,
and the maintainer has the measured limits instead. Every refusal BrowserAI
writes is held under 10,000 characters, `ClientTruncationBudget.ErrorResultCharacters`,
and the largest, the refusal of an argument a schema does not have with the
tool's whole definition, is checked against it for every tool by
`UnrecognisedArgumentTests`.

⚠️ *Added 2026-10-04 by addition.* **What the maintainer chose instead, 2 b**:
the two refusals name every current tool with one line saying what it does.
Measured through the published binary that day, BrowserAI 1.1.1-alpha.0.206 with
72 tools: the refusal for a tool BrowserAI does not have was **5,454 characters**,
and Q261 b's refusal, in the wording a client named `claude-code` gets, **6,002**.
`ToolListInRefusalsTests` holds the longest spelling of both under the budget.

⚠️ **Not established.** The exact cut points: Claude Code's lies
somewhere between 10,100 and 12,000 for an error result and between 50,000 and
60,000 for an ordinary one, and Codex's at or just below 12,000; no run sat
between. Whether the cut is counted in characters or in tokens. The VS Code
extension itself and the Codex desktop app were not driven.

*Run again 2026-12-25 @ Claude Code 2.1.358 and codex-cli 0.180.0-alpha.5.1 by addition,
and unchanged, with the cut points closer.* Claude Code: an error result of 11,000
characters is whole and one of 12,000 is cut to 10,039; an ordinary one of 50,000 is whole
and one of 50,001 becomes a file and a preview, 9 of 9 over `claude -p`, the stream-json
transport and the terminal UI, which had not been driven before. Codex: 11,500 is whole
and 12,000 is cut to 12,018, error or not, one run through `codex exec` and one through
`codex app-server`, which had not been driven before either.

**Re-establish** with the batch's rig: `node sizes.js <batch> <clients> <sizes>
<repeats>` starts both API stubs, runs each client against `bigserver.js` at each
size, and writes `results.json` with the length each model was sent and its first
and last 300 characters. Row 192 carries it.

## An argument a tool's schema does not have -- measured 2026-10-03

**Before 2026-10-04 it was dropped without a word, and the call ran.** Measured
2026-10-03 at 23:19Z through BrowserAI 1.1.1-alpha.0.188 published at
`d8a0101a`, `@playwright/mcp` 0.0.83: `browserai_list` with an extra
`bogusArgument` answered as if it had not been sent, and so did
`browser_navigate`, whose page loaded. BrowserAI forwarded the argument as it
came, and upstream's schema validation dropped it, which is what a zod object
does with a key it does not declare. A caller that misspelled an argument, or
sent one a later build had renamed, was never told.
[Evidence](../../docs/evidence/2026-10-03-q371-refusals-and-transcript/README.md).

**Since 2026-10-04 it is refused before anything runs.** The maintainer's
decision of 2026-10-03, in his words: *"I'd expect that any call carrying any
parameter or argument that we do not recognize would be refused actively with a
syntax error. This would teach the LLM it has somethign wrong. Also, I do not
like us keeping history and translating certen arguments for historical sake.
The product is what it is and the llm needs to learn to use it."* BrowserAI
checks every argument name a call carries against the tool's schema as its own
`tools/list` serves it, the session and why it adds included, and answers an
error result that names every argument the schema does not have and gives the
tool's whole current definition, Q371.5 b. Measured again on 2026-10-04 at 00:10Z
through the build that does it: both calls above, and `browserai_init` with the
old `tracing`, were refused that way. Upstream's own validation is not changed
and is now not reached for an unknown name. What a call leaves out is not
checked: upstream marks some arguments that have a default as required, five of
them in the snapshot read 2026-10-04, `browser_take_screenshot`'s `scale` among
them, and refusing those would refuse calls upstream accepts.
`UnrecognisedArgumentTests` holds the refusal for an authored tool and for a
forwarded one, that the list the caller was given decides, and the refusal's
size against the budget above for every tool.

## The new opening request, and the one revision BrowserAI offers -- measured 2026-10-08

⚠️ *Added 2026-12-25 by addition:* **BrowserAI offers `2026-07-28` again since that day, with
its answers written for it**, and what the clients do since is in
[the section after this one](#both-revisions-served----measured-2026-12-25). This one is the record of what went
wrong and of the pin that stood from 2026-10-08 until then.

`[FLOATS]` Claude Code **2.1.285 to 2.1.289** for the failures, **2.1.288 and
2.1.294** for the code read below, `ModelContextProtocol` **2.2.0**, codex-cli
**0.155.0-alpha.9.2 and 0.160.0** with `rmcp` **3.2.0**, the installed BrowserAI
**1.1.0**, Windows 11. [Rig](../../docs/probes/2026-10-08-protocol-pin/README.md).

**From 2026-09-30T10:52Z Claude Code opened its stdio servers with
`server/discover` at `2026-07-28`, and the installed 1.1.0 accepted a revision it
could not serve.** BrowserAI set `McpServerOptions.ProtocolVersion` to `null`,
which offers every revision the SDK implements, and 2.2.0 implements
`2026-07-28`. So the client chose it, and BrowserAI's own `tools/list` answer,
rewritten from a child pinned at `2025-11-25`, carried no `resultType`. The
client's log reads *"tools/list failed (Invalid result for tools/list: missing
required resultType ... servers implementing protocol revision 2026-07-28 MUST
include it ...)"*, retries at 250, 500 and 1,000 ms and ends at *"Failed to fetch
tools"*: the session keeps BrowserAI's instructions and has no BrowserAI tool.
Counted from the client's own MCP logs, read and never written: of the **153**
connections to the installed server that started from 2026-09-30T10:52:31Z to
2026-10-04T17:56:02Z, in 12 project folders, **145 failed with the `resultType`
error**, 2 failed otherwise and 6 worked. Every failure had negotiated
`2026-07-28`; the six that worked had opened with `initialize` at `2025-11-25`.
The 443 connections from 2026-09-16 up to the first failure all opened with
`initialize` at `2025-11-25`. Where a connection's session transcript could be
matched, 73 of the 153, it names 2.1.285 to 2.1.289 for 68; five carry older
stamps and 80 have no transcript left. First counted 2026-10-04 at about 18:00Z
and re-counted 2026-10-08 to the same figures.

**No run of the suite could see it.** Every Claude Code the suite starts runs
under a scratch configuration folder, and those opened with `initialize`
throughout, 2026-10-04 included. The client carries switches named
`tengu_mcp_protocol_negotiation_stdio`, `_http`, `_claudeai` and `_ccr`, present
in 2.1.294, which reads as a rollout a scratch configuration does not receive.
That is an inference from the names and is not established. *Added 2026-12-25 by addition:*
a Claude Code 2.1.358 under a scratch configuration opens with `server/discover` too, as
2.1.353 had on 2026-12-21, so the suite's own runs see it since. When that began was not
looked for.

**Since 2026-10-08 the caller-facing server offers exactly `2025-11-25`.** With
`ProtocolVersion` set, 2.2.0's supported list is that one revision
(`GetConfiguredSupportedProtocolVersions` in `McpServerImpl.cs` at `v2.2.0`), and
a request whose per-request `_meta` names another revision is refused with
`-32022`, `UnsupportedProtocolVersionError`, with `data.supported` set to
`["2025-11-25"]` and `data.requested` to what was asked. `initialize` then
answers `2025-11-25` whatever the client offered: the handler returns the
configured revision and echoes the client's only when none is configured. The
2025-11-25 lifecycle lets a server answer the one revision it supports, and the
client decides whether to go on.
`ProtocolSplitTests.TheNewOpeningRequestIsRefusedWithTheOneRevisionBrowserAiOffersAndTheOldOneListsTheTools`
sends Claude Code's opening frames to the published binary and holds all of it;
against the unpinned build the same frame was answered with a `server/discover`
result offering `2026-07-28`, and an `initialize` at `2025-06-18` with
`2025-06-18`. *Replaced 2026-12-25 by
`ProtocolSplitTests.BothOpeningsAreServedAndEachListsEveryToolAndHasACallAnswered`, when the
opening was served.*

**Claude Code falls back to `initialize` on that refusal, read in its own code.**
A text search of the 2.1.288 and 2.1.294 binaries finds the same handler for an
error answer to `server/discover`. On `-32022` it reads `data.supported`: with no
list it falls back; with a revision of `2026-07-28` or later that it speaks, it
retries at that revision; with only later revisions it does not speak, it fails;
and with no revision of `2026-07-28` or later it falls back to `initialize` when
it speaks an earlier one, which it does. Every other error code falls back too,
which is why a server with no `server/discover` at all works. **So the list has
to be exactly `["2025-11-25"]`**: naming `2026-07-28` in it would send the client
straight back to the revision BrowserAI cannot serve.

**The installed stopgap carries the same pin on 1.1.0 since 2026-10-04T18:12Z.**
Of the 60 connections to it that started from 2026-10-04T19:26Z to
2026-10-08T12:05Z, in 8 project folders, 55 opened with `initialize` at
`2025-11-25` and listed the tools, and 5 did not, every one of them while the
client itself was shutting down. One log of the failure window holds both
halves: its connection failed at 13:36Z on 2026-10-04, and the same session
reconnected at 18:13:44Z, opened with `initialize` and served every call.

**Codex is not affected, read in its own code.** For a stdio server codex-cli
0.155.0-alpha.9.2 and 0.160.0 send `initialize` at `2025-06-18` unless the
server's own entry sets `CODEX_MCP_PROTOCOL_VERSION` to `2026-07-28` and the
client's modern mode is on (`protocol_mode.rs` in `codex-rs/rmcp-client`), and
`rmcp` 3.2.0's `legacy_startup` keeps whatever revision the server answers
without checking it (`crates/rmcp/src/service/client.rs` at `rmcp-v3.2.0`). Its
own log of 2026-10-02 shows 1.1.0 answering it `2025-06-18`; the pinned build
answers `2025-11-25`. ⚠️ **Its modern mode would fail**: `rmcp`'s automatic
lifecycle treats `-32022` as a version negotiation and gives up when the list
holds no revision it prefers, so a Codex in that mode would not fall back. No
BrowserAI registration opts in to it. ⚠️ *Corrected 2026-12-25 @ codex-cli 0.180.0-alpha.5.1
(previously "Codex is not affected", with `initialize` at `2025-06-18` unless the server's
entry opts in):* **that version opens with `server/discover` at `2026-07-28` with no opt-in**,
and it does fall back, by ending the server that refused and starting a second one. The
variable is now what makes it open with `initialize`
([below](#both-revisions-served----measured-2026-12-25)).

**Implementing `2026-07-28` is [`TODO.md`](../../TODO.md)'s**, and the condition is
[a hazard row](../../HAZARDS.md#hazard-index): a protocol revision BrowserAI
offers but does not implement. *Done 2026-12-25*, and the row says what would re-open it.

**Re-establish** with [the rig](../../docs/probes/2026-10-08-protocol-pin/README.md):
`count.py` counts the client's own logs in a window and `clientver.py` matches
each connection to its transcript, both printing counts only; `opening.py` sends
the two openings to any BrowserAI server; and the test above is the standing
check on the server's half.

### Codex opens with `server/discover` too, and starts a refusing server twice -- measured 2026-12-25

Claude Code 2.1.358 through `claude -p`, the stream-json transport and the terminal UI,
and codex-cli 0.180.0-alpha.5.1 through `codex exec` and `codex app-server`, three runs of
each against a stand-in server that answers `server/discover` in one of six ways and
everything else at once. The machine was busy, so the times are upper readings.

| The answer to `server/discover` | Claude Code, 9 runs each | Codex, 6 runs each |
|---|---|---|
| `-32601`, no such method | `initialize` at `2025-11-25` on the same connection, tools served | `initialize` at `2025-06-18` on the same connection, tools served |
| `-32022` naming `["2025-11-25"]`, as BrowserAI's SDK answers | the same | **the server is ended and started a second time**, 127 to 1,185 ms after the first, and the second start gets `initialize` alone; tools served, in 5 of 6 in the first turn |
| `-32022` naming `["2025-11-25", "2025-06-18"]` | not run | the same second start, 3 of 3 through the app-server |
| `-32022` naming `["2026-07-28"]` | asks once more, then no connection | asks once more, then no tools |
| `-32022` naming both | asks once more, then no connection | not run |
| `-32022` naming `["2027-01-01"]` | no connection, no second question | not run |
| `-32022` naming nothing | `initialize`, tools served | no tools, no second start |
| no answer at all | `initialize` on the same connection 2.3 to 2.9 s after the start, tools served, 6 of 6 | `initialize` on the same connection 9.65 to 9.83 s after the start, tools served, 6 of 6 |

*Corrected by these runs (previously "**Codex is not affected, read in its own code.**"
and "Its modern mode would fail"):* since `rust-v0.169.0` Codex has a third mode,
`DiscoverLocalStdio` in `protocol_mode.rs`, which probes a local stdio server whose entry
names no version, and the file is byte for byte the same at 0.178.0-alpha.5 and
0.180.0-alpha.5.1. It is what a plain BrowserAI entry gets. An entry cannot turn it off:
`CODEX_MCP_PROTOCOL_VERSION` takes `2026-07-28` and nothing else. When the answer is a
refusal that names an older revision, `rmcp_client.rs` stops the process and launches a
new one in the legacy mode.

**So a start of BrowserAI under Codex is two starts, and the installed one's logs show
it.** `twice.py`, run on 2026-12-26, read an installed 2.0.0's logs for relays that
a client started and that never reached the background, followed within 15 s by one of the
same client that did:

| Client | Connections that were the second start of a pair | Between the two starts |
|---|---|---|
| Claude Code 2.1.332 to 2.1.358 | none | |
| Codex 0.171.0-alpha.13.2 to 0.180.0-alpha.5.1, nine versions | 345 of 346 | 8 to 1,641 ms, medians 71 to 342 ms by version |

The first turn can go out in between: in one of the three `codex exec` runs the second
start came 1,185 ms after the first, the first request 189 ms after that, and it carried
no BrowserAI tool. A server that answered `-32601` was served on the connection it had.
*Added the same day:* BrowserAI refuses neither client any more. It answers
`server/discover` at `2026-07-28` since 2026-12-25, so its second start under Codex is gone
([below](#both-revisions-served----measured-2026-12-25)); 2.0.0 and older still meet it.

**Claude Code's half stands as written above**, and the installed server's record agrees:
`count.py` found every connection to an installed 2.0.0 working at `2025-11-25`.

**The server's half was run on the SDK alone.** A `ModelContextProtocol` 2.5.0 server
given the one option BrowserAI gives it, `ProtocolVersion = "2025-11-25"`, answered
`server/discover` and `tools/list` at `2026-07-28` with `-32022` and
`"supported":["2025-11-25"]`, and `initialize` with `2025-11-25` whether `2024-11-05`,
`2025-06-18`, `2026-07-28` or `1999-01-01` was offered. With the option left null it
listed `2026-07-28` to `server/discover` and refused `initialize` after it. The stand-in
above sent the same code, message and data, and answered `initialize` with `2025-11-25` to
Codex's `2025-06-18` as this server does. The published build of this tree was not started
for this entry.

## Both revisions served -- measured 2026-12-25

`[FLOATS]` Claude Code **2.1.358** (`-p`, and the binary the VS Code extension of that
version carries, driven over its stream-json transport), codex-cli **0.180.0-alpha.5.1**
(`app-server` and `exec`), `ModelContextProtocol` **2.5.0**, the specification's text at
commit `88fe4411`, Windows 11 Pro 10.0.26300, every client under a scratch configuration
against a local model stub. [Rig](../../docs/probes/2026-12-25-two-revisions/README.md),
[evidence](../../docs/evidence/2026-12-25-two-revisions/README.md).

**BrowserAI serves `2025-11-25` to a client that opens with `initialize` and `2026-07-28`
to one that does not, on one connection each.** The relay is the only part of it that
knows of the second: the background and every child stay at `2025-11-25`, and an answer
gains what the later revision requires on its way out. `server/discover` answers
`supportedVersions` `["2026-07-28"]` and does not name `2025-11-25`, because the list is of
revisions a request can name for itself; the TypeScript SDK at commit `09a097de` and the C#
SDK at `v2.5.0` answer the same way. A request at a revision it does not have is refused with
`-32022` and both of them in `data.supported`, since 2026-12-26 (previously the later one
alone, which is what the C# SDK's server says when it is pinned to that revision).

### What both clients open with

**Both open with `server/discover` at `2026-07-28` by themselves, under a scratch
configuration too.** Where that is served they stay there, and every request after it
names the revision, the client and what it can do in its `_meta`.

| | Claude Code 2.1.358 | codex-cli 0.180.0-alpha.5.1 |
|---|---|---|
| The opening | `server/discover`, id `server-discover-probe-1` | `server/discover`, id 0 |
| Served at `2026-07-28` | the same process goes on: with `tools.listChanged` offered `subscriptions/listen`, a second `server/discover` and `tools/list`, and without it `tools/list` alone | the same process goes on with `tools/list`; no subscription |
| Refused with `-32022` naming `2025-11-25`, as BrowserAI did from 2026-10-08 | `initialize` at `2025-11-25` on the same connection | **that server is ended and a second one started**, which is sent `initialize` at `2025-06-18` |
| Refused with `-32601` | the same `initialize` | not run at this version; at 0.178.0-alpha.5 `initialize` followed in the same process, [above](#a-start-made-twice-and-a-call-given-up-at-300-s----measured-2026-12-21) |
| Not answered, by a server slow to come up | after 3 s `initialize` on the same connection, and the answer to the first request, when it comes, is passed over | after 8 s `initialize` to the same process; when both were answered at 20 s, that server was ended and a second one started, which opened with `server/discover` and was waited for |
| What makes it open with `initialize` | `MCP_PROTOCOL_NEGOTIATION=legacy` in its environment | `CODEX_MCP_PROTOCOL_VERSION` in the server's own `env`, at `2025-06-18`, `2025-11-25` or `legacy`: it then offers `2025-06-18` |

**So the pin of 2026-10-08 cost every Codex connection a second start of the relay**, and
serving the revision takes that away.

**A Claude Code that finds BrowserAI slow to come up goes on at `2025-11-25`, and is served
there.** The 3 s were measured 2026-12-26 with a stand-in that answered nothing for 2, 5 and
40 s, and met in the suite the same night, on a machine with every core in use: a relay that
answered 3.7 s after its start was sent `initialize` 283 ms after the first request reached it.
At 40 s the client gave the server up at its limit of 30 s for a connection.

**The answer and the client's limit can cross**, met 2026-12-27 in a full run of the suite at the
same client version: the answer to `server/discover` passed the shim 2.712 s after the request and
the client's `initialize` 1 ms after the answer, and that connection went on at `2025-11-25` while
the next one of the same client took the same answer and stayed at `2026-07-28`. The client counts
from before the server's process is up, so a time read at the server's end is shorter than what it
waited. To see it again, read `*.wire.jsonl` of an arm of `ClientReconnectTests` in the run's scratch.

### A server that went away and came back

At `2026-07-28` Claude Code starts the server again as it does at `2025-11-25`: a new
process is sent `server/discover`, the subscription and the second `server/discover`, and
then the `tools/call` that met the closed pipe, **before any `tools/list`**, so the
condition Q261's refusal exists for is the same. With `notifications/tools/list_changed`
sent on the subscription it lists within 2 ms, and once more 1.0 s after it connected.
Without `tools.listChanged` offered there is no subscription to send it on, and the client
lists only at that second moment. Either way the retry goes through. Codex starts no server
again inside a thread at either revision: every later call fails until
`config/mcpServer/reload` or a new thread, and that one lists before it calls.

### What a client does with the rest of the revision

- **The end of a subscription.** The specification asks two things of a server that ends one:
  its `subscriptions.mdx` that it should answer the `subscriptions/listen` request, and its
  `cancellation.mdx` that it must send `notifications/cancelled` naming it. Measured
  2026-12-26 with a stand-in that sent either, or both in either order, and then ended:

  | Sent | What Claude Code 2.1.358 wrote in its debug log |
  |---|---|
  | the answer | *subscriptions/listen closed gracefully (server shutdown)* |
  | the answer, then the cancellation | the same, and nothing of the cancellation |
  | the cancellation | *subscriptions/listen stream dropped (remote); attempting to re-listen* |
  | the cancellation, then the answer | the same as for the cancellation, and *Received a response for an unknown message ID* as an error of the connection |

  What it did next was the same for all four: with a call to make it started the server again,
  and idle it did nothing in the 90 s after it. BrowserAI sends the answer and then the
  cancellation (previously the answer alone).
- **How long a tool list may be kept.** `ttlMs` of an hour changed nothing: on the next
  connection Claude Code listed as it did at 0. BrowserAI says 0 and `private`, because the
  next relay may be another build.
- **A result without `resultType`** is refused for `tools/list`, which is what 145
  connections met in October, and was accepted for `tools/call`.
- **What the model is handed is the same at both**, for both clients, read out of the
  requests their model stub received. The server's name and version, which every result
  carries at `2026-07-28`, reach Codex's app-server client and no model.
- **Nothing is sent for liveness.** `ping` is gone, and in 12 minutes idle neither client
  sent a frame of any kind, Claude Code at either revision and Codex at `2026-07-28`. So every request at `2026-07-28` counts as
  activity to the relay's countdown, and a client that leaves is known by its closed input.

### BrowserAI itself under both clients

Measured 2026-12-26 with the published binary, one background and its relays, each behind the pass-through
[`shim.js`](../../docs/probes/2026-09-24-q261/shim.js), 04:59Z to 05:01Z. **Every
connection of both clients listed all 72 tools and had its calls served, at either revision and
with a server started again in between**; the one refusal in each run of
Claude Code was the one a call before a list is given.

| Client | Opened with | A server that went away after the first call |
|---|---|---|
| `claude -p`, left to itself | `server/discover` at `2026-07-28` | Called before it listed, was refused once with the notification on its subscription, listed 2 ms after it, and its retry went through |
| The VS Code extension's binary, left to itself | The same | The same, 6 ms after it, and it listed once more 1.0 s after that |
| `claude -p` with `MCP_PROTOCOL_NEGOTIATION=legacy` | `initialize` | The same, with the notification sent as it always was |
| `codex app-server`, left to itself | `server/discover` at `2026-07-28` on the first start, with no second one | The next call failed; after a reload the new server was listed and called |
| `codex app-server` with `CODEX_MCP_PROTOCOL_VERSION` at `2025-06-18` | `initialize` | Not run |
| `codex exec`, left to itself | `server/discover` at `2026-07-28` | Not run |

The background was told each client's name and version at both revisions, so what hangs on them,
the page, the update's recognition and the refusal's own words, reads the same.

**What a client that opens with `initialize` reads is byte for byte what it read before.** Seven
conversations, 46 answers in all, were sent to the relay built from the commit before and to this one:
the handshake, the list, `ping`, an unknown method, a frame cut short, a call before a list, a
second `initialize`, a request that carries the later revision's metadata behind an `initialize`,
and requests before any opening that name no revision or an earlier one. Not one of them differs, once
the version number each build gives itself and the paths of the two runs are taken for the same.

## A windowless server under both clients -- measured 2026-10-04

`[FLOATS]` on the clients' releases: Claude Code **2.1.288** (`-p`, and the VS Code
extension's stream-json transport driven as the client-exit rig drives it), codex-cli
**0.155.0-alpha.9.2** and **0.160.0** (`exec` and `app-server`), Windows 11 Pro
10.0.26300. Taken 2026-10-04 between 01:19Z and 01:56Z with a stub and not BrowserAI's
binaries, every client under a scratch configuration against local API stubs.
Everything it was read from, with the stub and the rig:
[`docs/evidence/2026-10-04-onebinary-measure`](../../docs/evidence/2026-10-04-onebinary-measure/README.md).
It answers whether one program with no console of its own can be the server a client
starts. **It can, and each client ends it as it ends a console one.**

**The stub** was BrowserAI's own stdio code, `StdioChannel`, `JsonLinesTransport`,
`JsonLines`, `DirectStdioServerTransport` and `VerbatimPayload`, copied byte for byte
from `e30380ac` and checked by SHA-256, under `McpServer.Create` from
`ModelContextProtocol` 2.2.0, with stderr through the same console logger line as
BrowserAI's process log. It was published NativeAOT twice, as a Windows-subsystem
program (PE subsystem 2) and as a console one (3), with `Microsoft.Extensions.Logging`
10.0.12 and ILCompiler 10.0.12 under SDK 10.0.401. Its `big` tool answers exactly
70,000 bytes of UTF-8 with 2-, 3- and 4-byte characters. After the end of its input it
waited 3 s and exited with code 42, so every run shows whether the client let it leave
or ended it.

**Every cell, 3 of 3, both forms:** `initialize`, `tools/list` and `tools/call big`
were served; the 70,000 bytes reached the client with their SHA-256 unchanged; stderr
reached the client; nothing was left running after the client; and no window
appeared and the server owned none. `initialize` arrived 8 to 14 ms after the server
started, and the 70 KB answer left it in 3 to 7 ms.

| Client, and how it ended | Form | Client start to server start | Ended by | Timing | Exit code |
|---|---|---|---|---|---|
| Claude `-p`, normal | windowless | 710 to 798 ms | `taskkill /PID /T /F`, then stdin closed (the end of input read 5.4 to 6.8 ms after the taskkill started) | killed 533 to 580 ms after the taskkill started | 1 |
| | console | 736 to 847 ms | the same | 510 to 620 ms | 1 |
| Claude VS Code transport, stdin closed | windowless | 688 to 764 ms | the same | killed 491 to 587 ms after stdin closed | 1 |
| | console | 664 to 748 ms | the same | 559 to 612 ms | 1 |
| Claude VS Code transport, client terminated | windowless | 628 to 656 ms | Claude Code's job closing | 2.4 to 4.0 ms after the client died | 0 |
| | console | 604 to 738 ms | the same | 2.6 to 4.3 ms | 0 |
| `codex exec` 0.155 | windowless | 446 to 464 ms | the job ended, stdin never closed | 133 to 142 ms before Codex exited | 1 |
| | console | 432 to 497 ms | the same | 119 to 137 ms | 1 |
| `codex exec` 0.160 | windowless | 446 to 506 ms | the same | 127 to 136 ms | 1 |
| | console | 436 to 807 ms | the same | 116 to 141 ms | 1 |
| app-server 0.155, stdin closed | windowless | 462 to 507 ms | the job ended | 2.4 to 6.3 ms after its stdin closed | 1 |
| | console | 459 to 722 ms | the same | 1.4 to 3.0 ms | 1 |
| app-server 0.160, stdin closed | windowless | 441 to 471 ms | the same | 1.6 to 1.9 ms | 1 |
| | console | 455 to 533 ms | the same | 2.1 to 11.3 ms | 1 |
| app-server 0.155, terminated | windowless | 427 to 503 ms | Codex's job closing | 27 to 44 ms after it died | 0 |
| | console | 445 to 600 ms | the same | 27 to 32 ms | 0 |
| app-server 0.160, terminated | windowless | 440 to 548 ms | the same | 11 to 18 ms | 0 |
| | console | 414 to 511 ms | the same | 12 to 17 ms | 0 |

No console event is involved in any of these ends.

**How each client starts its server**, from the stub's own report of its
`STARTUPINFO`, its handles and its console:

- **Claude Code** passes `STARTF_USESHOWWINDOW | STARTF_USESTDHANDLES` with `SW_HIDE`.
  The console form got a console of its own with no window and a `conhost` child,
  which is consistent with `CREATE_NO_WINDOW`; the flag itself was not read.
- **Codex 0.155** passes `STARTF_USESTDHANDLES` alone, and its console form shares
  Codex's own console.
- **Codex 0.160** passes the same flags, and its console form got a console of its
  own.
- **The windowless form, under all three**, has no console and no `conhost`, its
  console code pages read 0, and `Console.OpenStandardInput` and
  `Console.OpenStandardOutput` return a `WindowsConsoleStream` over the pipes, as the
  console form's do.

**stderr.** Codex logged every stderr line it received, in both forms. Claude Code
put one `[ERROR] "Server stderr"` entry in its debug log carrying only the first
chunk, in both forms.

**What the model was handed of the 70,000 bytes**, the same in both forms: Claude
Code saved the result to `tool-results\*.json` and handed the model a 2,519-byte
preview, and Codex handed it 12,021 bytes.

**No window, and how that was checked.** Every 25 ms every top-level window on the
desktop was compared with a baseline of 129, because with Windows Terminal as the
default terminal a console's window belongs to Windows Terminal, and watching the
run's own processes would miss it; every window the run's tree owned was recorded,
visible or not. A hidden window the rig created was found and read as not visible at
the start of every batch, and the desktop scan also caught one real foreign window.
Over 54 runs and 7,862 scans: no window from any run, none owned by a server, and no
`conhost` under a windowless server.

**What it does not establish.** The one binary itself, which did not exist yet;
either client's terminal UI; the real VS Code window, which was emulated; and a
console-less parent starting the console form, the one case only the windowless form
avoids a window in, which was not run because it would have put a window on the
screen.

**Re-establish it** with the batch's `stub/` and `rig/`: the stub published both ways,
and the client-exit rig with the four files it gained here (`WindowWatch`, `RootWatch`,
`Feedback`, `Launch`), one cell at a time, every client from that rig's copies under a
scratch configuration; compare against the batch's `runs/m1/cells.tsv` and
`runs/m1k/cells.tsv`.

### A windowless server at Claude Code 2.1.358 and codex-cli 0.180.0-alpha.5.1 -- measured 2026-12-25

The same two stub programs and the same rig, 36 runs, three per cell, on a machine that
other work kept busy, so the times are not comparable with those above and only the order
is.

| Client, and how it ended | Both forms, 3 of 3 each |
|---|---|
| `claude -p`, normal, and the stream-json transport, stdin closed | end of input first, `taskkill /PID /T /F` 304 to 388 ms after it, exit code 1 |
| the stream-json transport, `claude` terminated | no end of input, dead 2.8 to 10.7 ms after the client, exit code 0 |
| `codex exec`, and `codex app-server` with its stdin closed | the job ended, exit code 1, 5 to 163 ms after the app-server's stdin was closed and before the client was gone; the stub read an end of its input in 2 of 12 |
| `codex app-server` terminated | no end of input, dead 15.5 to 570 ms after it, exit code 0 |

Every server was listed and called, the 70,000 bytes reached the client with their SHA-256
unchanged 36 of 36, and stderr reached it. No windowless server had a console or a
`conhost`, and no server and no process of a run owned a window. Four runs saw new windows
on the desktop, all of other programs. Codex passes `STARTF_USESTDHANDLES` alone and its
console form gets a console of its own, as 0.160 did.

**Both clients open with `server/discover` now**, and this stub, built on
`ModelContextProtocol` 2.2.0 with no revision set, accepted it: neither client sent an
`initialize`, and both listed and called over `2026-07-28` on the one start. So a server
that implements that revision costs Codex one start, where BrowserAI's refusal [costs
two](#codex-opens-with-serverdiscover-too-and-starts-a-refusing-server-twice----measured-2026-12-25).
Claude Code writes the large result as raw text to `tool-results\*.txt` now, not as JSON.

## When each client's first turn goes out, and a call held behind it -- measured 2026-10-04

`[FLOATS]` Claude Code **2.1.288** (`-p`, and the VS Code stream-json transport),
codex-cli **0.155.0-alpha.9.2** and **0.160.0** (`exec` and `app-server`), against a
stand-in server and never BrowserAI, every client under a scratch configuration and
against local API stubs, its model a script. Taken 2026-10-04 between 00:26Z and
02:07Z. Everything it was read from:
[`docs/evidence/2026-10-04-startup-measure`](../../docs/evidence/2026-10-04-startup-measure/README.md).

### The first turn waits about 1.3 s in Codex and about 2 s in Claude Code

A conversation's first request to the model carries only the tools of the servers that
had answered by then. How long each client waits for them:

| Client, and how the server is registered | When the first request went out | What it carried |
|---|---|---|
| Codex 0.155 and 0.160, `exec` and `app-server`, the server not `required` | 1.23 to 1.36 s after the server started | none of the tools of a server that answered after 3 s, 12 of 12 |
| Claude Code 2.1.288 at user scope, in `~/.claude.json`, which is how RegisterAI registers BrowserAI; `-p` and the VS Code transport | 1.91 to 1.98 s after the server started | none of the tools of a server that needed 3 s or 10 s, 12 of 12 |
| Claude Code 2.1.288 through `--mcp-config` | up to 30 s | the tools of a server that took 3 s or 10 s, 12 of 12; none from one that took 35 s, 6 of 6, the first request at 29.9 s |

**Read in the clients:** Claude Code's binary carries `var woe=2000` at byte
211,693,688, near "MCP startup is otherwise non-blocking by default" at byte
205,419,229; Codex's `DEFAULT_OPTIONAL_MCP_STARTUP_GRACE` is one second
(`codex-mcp/src/mcp/mod.rs:193` at 0.155, `:195` at 0.160), counted from the turn's
start, which is about 0.3 s after the server is spawned. **How a server is registered
decides how long Claude Code waits for it**, so a stand-in registered through
`--mcp-config`, as earlier rigs here registered theirs, overstates how patient Claude
Code is with BrowserAI as it is really registered. The Codex half extends the
`codex exec` reading of 2026-10-03 above, 4 of 4, to `app-server` and to 12 runs.

### A held call: both clients wait for it, and deliver it

A stand-in that answered `initialize` and `tools/list` at once and held the first
`tools/call`:

| Held for | Claude Code 2.1.288, `-p` and the VS Code transport | Codex 0.155 and 0.160, `exec` and `app-server` |
|---|---|---|
| 1 s | waited and delivered, 6 of 6 | 12 of 12 |
| 5 s | 6 of 6, and 6 of 6 more at user scope | 12 of 12 |
| 30 s | 6 of 6 | 12 of 12 |
| 90 s | 6 of 6 | 12 of 12 |

In all 78 runs the first request carried the tools, and **no client cancelled a
call**: no `notifications/cancelled` frame in any stand-in run, against 176
`tools/call` frames as the positive control. **Claude Code sends a `tool_progress`
heartbeat every 30 s** while it waits (at 30, 60 and 90 s), and the VS Code extension
receives them; read in its binary, a stdio call is abandoned after 30 minutes with no
answer, and the default hard limit is 100,000,000 ms. **Codex** shows the call as in
progress, and the model then reads "Wall time: 90.02 seconds" ahead of the output; its
default tool timeout is 300 s (`rmcp_client.rs:104` at 0.155, `:106` at 0.160).
*Added 2026-12-21 by addition:* measured to the end at codex-cli 0.178.0-alpha.5, where a
call held 330 s was given up at 300.014 s and the server was then sent
`notifications/cancelled` for it,
[above](#a-start-made-twice-and-a-call-given-up-at-300-s----measured-2026-12-21).

### What the model is shown when a held call fails

| The server answers with | Claude Code, 6 runs each | Codex, 12 runs each |
|---|---|---|
| an `isError` result | the sentence, with `is_error: true` | "Wall time: ... / Output: " and then the sentence; the item is marked `failed` |
| a JSON-RPC error | the sentence, with `is_error: true` | "tool call error: tool call failed for `browserai/browserai_list` / Caused by: / Mcp error: -32603: " and then the sentence |
| nothing, because the server exits | "Connection closed", with `is_error: true` | "... Caused by: Transport closed" |

So a server that answers a held call with a sentence is heard by the model in both
clients, and one that dies tells the model nothing.

### Codex with `required = true`

| The server | `codex exec` | `codex app-server` |
|---|---|---|
| answers after 3 s | waits; the first turn has the tools, 6 of 6 | the same, 6 of 6 |
| dies on `initialize` | exits with code 1 before any model request: "Error: thread/start: thread/start failed: error creating thread: Fatal error: Failed to initialize session: required MCP servers failed to initialize: browserai: handshaking with MCP server failed: connection closed: initialize response", 6 of 6 | `thread/start` returns that error and no thread is created, 6 of 6 |
| answers after 35 s | exits with code 1 at 30 s: "timed out handshaking with MCP server after 29.9999955s", 6 of 6 | fails the same way, 6 of 6 |
| answers at once, the control | normal, 6 of 6 | normal, 6 of 6 |

`required = true` trades a first turn without the server for a Codex that opens no
conversation at all while the server is broken, or while an update ends it during its
start.

### Read, and not run, on 2026-10-04

- **Claude Code 2.1.288's own text for `alwaysLoad`**, found by a text search of the
  client binary: "When true, all tools from this server are always included in the
  prompt and never deferred behind tool search ... As a side effect, true also blocks
  startup until the server is connected (capped at the standard 5s connect
  timeout)". The per-tool `_meta` form of the key is described only in its `false`
  direction.
- **`codex mcp add` writes `required: false`** at `rust-v0.155.0-alpha.9.2`, and its
  arguments offer no flag for it (`codex-rs/cli/src/mcp_cmd.rs`). The 0.160.0 copy
  read had no `cli` folder, so 0.160 was not read.
- **Codex 0.160's `startup_readiness = "catalog"`** (`config/src/mcp_types.rs:219-226`
  and `:248-256`) uses a cache that lives in one process
  (`tool_catalog_cache.rs:33-38`), so it cannot help `codex exec`'s first turn; 0.155
  has no such key, and whether 0.155 accepts it was not checked.

**What it does not establish.** Claude Code's interactive terminal with a slow server,
the real VS Code window and the Codex TUI and desktop app; what a real model does with
the failure sentences; and the server half of a lazy start, which was not built.

**Re-establish it** with the batch's `rig/` (`lazysrv.js.txt` is the stand-in,
`gen-cc.js.txt`, `ccmodel.js.txt`, `cx-run.js.txt` and `cxmodel.js.txt` the drivers and
model stubs, `ccsum.py.txt` and `cxsum.py.txt` the tables), one batch at a time with
each client under a scratch home; compare against each batch's `table.tsv` under
`runs/`.

### The first turn and a held call at Claude Code 2.1.358 and codex-cli 0.180.0-alpha.5.1 -- measured 2026-12-25

The same questions, against a stand-in of the same shape and local stand-ins for the
models, on a machine that other work kept busy, so a time below is an upper reading.

**Claude Code now tells the model that a server is still connecting, and waits for it when
it is called.** At user scope the first request still goes out without the tools of a
server that has not answered: 1.4 to 3.4 s after the server's start, 18 of 18 with a
server that needed 2.5, 3 or 10 s, through `claude -p` and the stream-json transport. The
conversation then carries this text, which the runs of October did not record: *"The
following MCP servers are still connecting -- their tools (typically named
mcp__<server>__*) are not yet available but will appear shortly: ... If the user's request
might be served by one of these servers (even if they didn't name it explicitly), call
ToolSearch with a relevant keyword -- ToolSearch will wait for connecting servers and
search their tools once available. Do not report a capability as unavailable without first
searching."* And a call that the scripted model made for the missing tool right away was
not refused: it was held until the server had answered and was then served, 18 of 18, for
up to 10 s. So a slow start of BrowserAI under Claude Code costs the model a wait and no
longer the tool.

| Registered through | The server needed | First request, and the tool in it |
|---|---|---|
| `~/.claude.json` | 1.5 s | 1.7 to 3.6 s, with the tool 5 of 6 |
| `~/.claude.json` | 2.5, 3 or 10 s | 1.4 to 3.4 s, without it 18 of 18 |
| `--mcp-config` | 3 or 10 s | right after the answer, with it 12 of 12 |
| `--mcp-config` | 35 s | 27.3 s, without it 6 of 6; a call for it then answers "No such tool available"; the client's log says "Starting connection with timeout of 30000ms" and "Connection failed after 27236ms", and up to 27348ms in the six runs |

**A stdio call that never answers is still abandoned after 30 minutes**, now run to its
end: an error result at 1,800.6 s, *"sent no response or progress for 1800s; aborting"*,
with a heartbeat every 30 s before it and no `notifications/cancelled` to the server.

**Codex is unchanged.** `exec` and `app-server`, three runs of each: a server that needed
0.5 s was in the first request 6 of 6; one that needed 1.5 or 3 s was left out 9 of 12,
and the three that had it were first requests that went out 5.6, 6.2 and 10.0 s after the
start on the busy machine. `DEFAULT_OPTIONAL_MCP_STARTUP_GRACE` is still one second
(`codex-mcp/src/mcp/mod.rs:238` at 0.180.0-alpha.5.1). `required = true` waited for a 3 s
start 6 of 6, and with a server that died on `initialize` no conversation opened 6 of 6,
after a second start 0.2 to 2.0 s later. A call was given up at 300.002 s, and with
`tool_timeout_sec = 700` answered at 330.003 s.

**Held calls** of 1, 30 and 90 s were waited for and delivered 12 of 12 in each client,
none cancelled.

### Codex's own setting for the first turn, and what it does -- measured 2026-12-28

`[FLOATS]` Codex has a setting for the second it gives a server before a turn goes out,
`mcp_optional_startup_grace_ms`, at the top level of `config.toml`. It arrived with 0.151.0: the tag
before it has none. Tried at codex-cli 0.180.0-alpha.5.1 with a stand-in server and a scripted model
([the runs](../../docs/evidence/2026-12-28-codex-first-turn/README.md)); three runs of each kind through
`codex exec` and three through `codex app-server`, six of the second without the setting:

| The server | Left out | `5000` | `0` |
|---|---|---|---|
| needs 3 s | its tool in the first request 1 of 9 | 6 of 6 | 6 of 6 |
| needs 0.3 s | 6 of 6 | 6 of 6 | not run |
| needs 8 s | not run | 0 of 6 | not run |
| one that never answers beside a quick one | the first request goes out after the one second, 2.1 to 4.9 s after the start | after 5 s, 6.8 to 8.2 s after the start | after 61 s, when Codex gives the dead one up |

- **It holds for Codex as a whole**, for every server at once: under `[mcp_servers.<name>]` it did
  nothing, and the source reads it at the top level alone (`config_toml.rs:339`): two of four first requests
  went out without the tool, one with a wait of 1.006 s in the log, and the other two after the server was
  ready. `-c` on the command line and a trusted project's own file take it too, by one and three runs.
- **So a server that is broken costs every conversation the whole of it**, and at `0` the 60 s a start has.
- **A second conversation in the same process has the tools at once, from memory**, if the server had
  answered in the first, 6 of 6; a new process asks again, 3 of 3.
- **A turn that goes out without the tools gets them at its next request**, behind the first tool it calls,
  3 of 3.

**BrowserAI does not use it**, by the maintainer's answer to 246
([decided](../../DECISIONS.md#browserai-and-everything-around-its-browsers-run-at-low-priority-decided-2026-12-25)):
it changes every server a person has, and BrowserAI's own answers in time since it gives way only behind it.
**Not measured**: the desktop app's own window and the terminal interface.
### How long each app waits for one call -- measured 2026-12-28

DeepSeek Harness **0.4.0-rc.1**, Claude Code **2.1.358** and codex-cli **0.180.0-alpha.5.1**, Windows 11
Pro 10.0.26300, from 23:51Z to 23:55Z on 2026-12-27. Each app's own program ran without a window in a
home of its own and called the one tool of a stand-in stdio server, which takes a set time to answer. In
DeepSeek Harness and Claude Code a script played the model; Codex was asked through `codex app-server`
and `mcpServer/tool/call`. No login, no real model and no BrowserAI, and one run for each value. `[FLOATS]`

| App | The limit in its settings | The tool took | What came back |
|---|---|---|---|
| DeepSeek Harness | none | 67 s | *"Error: MCP tool "ping" failed: REQUEST_TIMEOUT: Request timed out"* at **60.06 s**; the server was sent `notifications/cancelled` at 60.01 s |
| | `toolCallTimeoutMs` 1,800,000 | 67 s | the answer, at 67.07 s |
| | 86,400,000 and 2,147,483,647 | 3 s | the answer |
| | 2,147,483,648 | 3 s | the time-out, 0.08 s after the call |
| | 1800000 written as text | 3 s | *"unknown tool"*: none of the server's tools are there |
| Claude Code | none | 8 s | the answer |
| | `timeout` 1,800,000 | 67 s | the answer, at 67.07 s |
| | 5,000 | 8 s | *"MCP server "sv" tool "ping" timed out after 5s"* at 5.04 s; the server was sent `notifications/cancelled` |
| | 500 | 3 s | the answer, at 3.06 s, so a limit this small did nothing |
| | 2,147,483,647, 2,147,483,648 and 3,000,000,000 | 3 s | the answer |
| Codex | `tool_timeout_sec` 1800, 86400 and 1e18 | 3 s | the answer |
| | 0 | 3 s | *"timed out awaiting tools/call after 0ns"*, at once |
| | -1 and 1e20 | | no thread: *"cannot convert float seconds to Duration"* |

**DeepSeek Harness has the shortest limit of the three, 60 s**, beside Codex's 300 s and Claude Code's 30
minutes, both run to their end [on 2026-12-25](#the-first-turn-and-a-held-call-at-claude-code-21358-and-codex-cli-01800-alpha51----measured-2026-12-25).
It is `DEFAULT_TOOL_CALL_TIMEOUT_MS` in its `dsh-mcp-client`, and a server's entry can carry a
`toolCallTimeoutMs` of its own. BrowserAI's 45 s for every call is made of it
([the decision](../../DECISIONS.md#a-call-that-takes-longer-than-45-seconds-decided-2026-12-28)).

**An open Codex thread keeps the limit it started with.** One that started with 1 s still failed at 1.01 s
after the file said 10 s, while a new thread in the same Codex was given a 3 s call's answer. After
`config/mcpServer/reload` the old thread was given it as well.

**RegisterAI 1.0.1 writes a limit when it is asked to, 1 to 86,400 s, and in two of the three apps.**
`register --tool-timeout 1800` wrote `tool_timeout_sec = 1800` for Codex and `toolCallTimeoutMs` 1,800,000
for DeepSeek Harness, and answered `settings-not-set` for Claude Code: *"RegisterAI sets no time limit in
Claude Code for one call of a tool."* Without the option it wrote none and left one that was there, and
`--tool-timeout unset` took it out.

**How long real calls take**, counted that day in the records of 39 sessions of BrowserAI's: 13 of 2,837
took longer than 50 s and six longer than 60 s, the longest 165 s, and all six were scripts an AI had
written.

**Read in DeepSeek Harness's client, and not run:** it refuses a tool that says it needs MCP's task
execution (`MCP_UNSUPPORTED_TASK_EXECUTION`), and a text search of its files found nothing that handles
`notifications/progress`. Codex's limit does not move with progress, measured
[on 2026-12-21](#a-start-made-twice-and-a-call-given-up-at-300-s----measured-2026-12-21).

**Not established:** DeepSeek Harness's own window, since its program was started from a command line; a
second run of any value; and what lies between Claude Code's 500 ms, which it did not apply, and 5 s,
which it did.

**Re-establish** with a stand-in stdio server whose tool waits a given number of seconds, such as the one
of [the Codex rig](../../docs/probes/2026-12-21-codex-time-limits/README.md), which these runs used for
Codex; a fresh home for each app and each value, with the limit in its settings; and, for DeepSeek Harness
and Claude Code, a local model endpoint that asks for that one tool. Read when the model gets its answer
and when the server is sent `notifications/cancelled`. The runs take four minutes. Their scripts and output
are not in the repository.

## What a stdio server can see of the client that started it -- measured 2026-10-08

`[FLOATS]` on the clients' releases: Claude Code **2.1.294**, the installed CLI, and
**2.1.292**, the binary the newest installed VS Code extension bundles; codex-cli
**0.161.0**, npm `latest` that day, and **0.159.0-alpha.12.1**, the binary the running
Codex desktop app uses as its app-server. Windows 11 Pro 10.0.26300. Taken 2026-10-08
with a stub server and local API stubs, every client under a scratch configuration,
no window shown: **41 counted runs**, 21 of Claude Code and 20 of Codex, at least three
per client and more on the weak spots. Everything it was read from, with the stub and
the rig: [`docs/evidence/2026-10-08-client-id`](../../docs/evidence/2026-10-08-client-id/README.md).
It answers what H1-T of [the one-binary design](../../docs/design/one-binary/README.md)
needs before an update: **which of a relay's clients will need a person to reconnect
it.** ⚠️ It records what can be told apart and how well; **which test the relay uses
is the maintainer's choice and was not made** when this was written.

| Signal | (1) Claude Code, terminal UI | (2) Claude Code, VS Code transport | (3) `claude -p` | (4) `codex exec` | (5) `codex app-server` |
|---|---|---|---|---|---|
| `clientInfo` name and title | `claude-code`, `Claude Code`, 4 of 4 | the same, 4 of 4 | the same, 10 of 10 | `codex-mcp-client`, `Codex`, 4 of 4 | the same, 8 of 8 |
| `clientInfo` version | 2.1.294 | 2.1.292, the extension's own binary | 2.1.294 | 0.161.0 | 0.161.0 and 0.159.0-alpha.12.1 |
| Protocol revision and capabilities | `2025-11-25`, roots and elicitation, the same in all 21 Claude Code runs | the same | the same | `2025-06-18`, `codex/auth-change` and elicitation, the same in all 20 Codex runs | the same |
| What it sends | a `server/discover` probe, then `initialize` and `tools/list`, 21 of 21; `roots/list` answered with the working directory | the same | the same | `initialize` and `tools/list`, no roots | the same |
| `CLAUDE_CODE_ENTRYPOINT` | `cli`, 4 of 4; a value already set is kept: `claude-vscode`, 3 of 3 | `claude-vscode`, 4 of 4, which the extension sets | `sdk-cli`, 7 of 7; started from inside a VS Code session's shell, `claude-vscode`, 3 of 3 | not set | not set |
| Variables the client adds | `AI_AGENT=claude-code_<version>_harness`, `CLAUDECODE=1`, the session id, a messaging pipe and its token, `CLAUDE_PROJECT_DIR` and `SHELL`, the same in (1), (2) and (3) | the same | the same | none: only an allowlist of 19 passes, and a marker variable was dropped 20 of 20 | the same |
| The environment it was started with | passed through whole, the marker 21 of 21 | the same, with the extension host's own variables | the same | not passed | not passed |
| The parent process and its arguments | `claude.exe` with no argument, 7 of 7 | `claude.exe --output-format stream-json --verbose --input-format stream-json ...`, 4 of 4 | `claude.exe -p ...`, 10 of 10 | `codex.exe exec ...`, 4 of 4 | `codex.exe app-server`, 8 of 8 |
| Console, start flags, job and pipes | no console window in any run, 41 of 41; Claude Code: flags `0x101` with the window hidden, the server in `claude.exe`'s job, named pipes `\uv\N-<pid of claude>`, stdin closed at the end, 21 of 21 | the same | the same | flags `0x100`, a kill-on-close job of its own per server, unnamed pipes, the server terminated with no end of input, 20 of 20 | the same |

**What does not tell them apart.** (1), (2) and (3) are identical on the wire, 21 of 21;
the version differs only because the extension bundles its own binary. (4) and (5) are
identical on the wire and in the environment, 20 of 20, and the host's own
`clientInfo` is not passed to the server, 8 of 8. `CLAUDE_CODE_ENTRYPOINT` tells the
three Claude Code modes apart in the 15 clean runs and reads `claude-vscode` in 6 of 6
runs that inherited it, because Claude Code keeps a value already set and rewrites only
an inherited `cli` to `sdk-cli` (read in the 2.1.294 bundle). For a terminal session
that is the harmful direction: it would say no reconnect is needed where one is. **The
environment alone classifies 15 of the 41 runs correctly.**

**What does, 41 of 41.** `clientInfo`'s name, then the parent process: its pid, kept
only if it was created before the server, and its command line read through
`NtQueryInformationProcess` class 60 with limited-query access, split by Windows'
argument rules. For `claude-code`: none of `-p`, `--print`, `--input-format`,
`--output-format`, `--sdk-url` and `--init-only` is the terminal UI; `-p` or `--print`
is (3); otherwise an entrypoint of `claude-vscode` is (2), and any other is another
host, named by its entrypoint. For `codex-mcp-client`: the first argument that is not
an option, skipping the values of `-c`, `--enable`, `-m`, `-p`, `-C` and the like, is
`exec`, `e` or `review` for (4) and `app-server` for (5), unless `--managed-daemon` is
present, which marks the Codex terminal UI's shared background server; no subcommand
is the Codex terminal UI started with `--no-daemon`. The same test, run against two
live processes on the machine, named the VS Code session's own `claude.exe`
(extension 2.1.288) as (2) and the running Codex desktop app's server as (5); the
latter's real command line is `-c features.code_mode_host=true app-server
--analytics-default-enabled -c ...`, so its subcommand is its third argument.

**Three more findings of the same runs.**

- ⭐ **Codex 0.161.0's terminal UI keeps its servers alive after it closes.** By default
  it runs them inside a shared background server it installs under `CODEX_HOME`; after
  `/quit` the stub stayed alive 30.1 to 30.2 s, until `codex app-server daemon stop`, 3
  of 3. With `--no-daemon` the server ended 0.11 to 0.14 s before the terminal UI did,
  3 of 3. A helper, `codex app-server daemon pid-update-loop`, survived even
  `daemon stop`, 4 of 4. Only 30 s were measured. A long `CODEX_HOME` path breaks the
  background server with "path must be shorter than SUN_LEN", which is the one run not
  counted.
- **Claude Code 2.1.292 and 2.1.294 probe with `server/discover` first**, revision
  `2026-07-28` with `clientInfo` in `_meta`, and fall back to `initialize`, 21 of 21;
  [the protocol pin above](#the-new-opening-request-and-the-one-revision-browserai-offers----measured-2026-10-08)
  is what BrowserAI answers it with.
- ⚠️ **Every Claude Code server is handed a messaging pipe and its token**,
  `CLAUDE_CODE_MESSAGING_SOCKET` and `CLAUDE_CODE_MESSAGING_TOKEN`, so a server that
  logs its environment logs the token.

⚠️ *Added 2026-10-11 by addition*: **every one of those pipes is a synchronous client
end**, read out of the ten relays running that day at Claude Code 2.1.296 and
`codex-mcp-client 0.162.0-alpha.17.2`, and no reopen makes one overlapped:
[kb](../windows/processes.md#both-clients-hand-a-server-synchronous-pipe-ends-and-no-call-makes-them-overlapped----measured-2026-10-11).

*Run again 2026-12-25 @ Claude Code 2.1.358, the CLI and the extension's binary being the
same bytes, and codex-cli 0.180.0-alpha.5.1 by addition, and unchanged in what tells the
clients apart.* The same rig, three runs per arm: the recommended test named 30 of 30
runs, 18 of Claude Code and 12 of Codex, and the environment alone 12 of 30; an inherited
`CLAUDE_CODE_ENTRYPOINT` read `claude-vscode` in 6 of 6. With `/quit` typed in the default
Codex terminal UI its server lived on for the 30 s watched and ended with `codex
app-server daemon stop`, 3 of 3; with `--no-daemon` it ended 0.16 to 0.17 s before the
terminal UI, 3 of 3.

What moved beside it. **Codex opens with `server/discover` at `2026-07-28` as well**, 12
of 12 *(previously "`initialize` and `tools/list`, no roots")*, and its `initialize`
declares `extensions: {"codex/connection-lease": {}}` beside what it declared; [row 198's
section](#the-new-opening-request-and-the-one-revision-browserai-offers----measured-2026-10-08)
has what it does with the answer. The VS Code extension now writes
`--max-thinking-tokens=31999`, `--thinking-display=summarized`,
`--permission-prompt-tool=stdio` and `--permission-mode=bypassPermissions`, which were two
arguments each. No `codex app-server daemon pid-update-loop` process was seen in the three
runs *(previously "survived even `daemon stop`, 4 of 4")*. The background server needs
Codex's whole package: the executable alone, copied out of the desktop app, answered that
"this CLI has no complete local package". Its home was limited to about 64 characters
again by the length of a socket path.

**What it does not establish.** Hosts not run: the Agent SDK, the Claude desktop app,
JetBrains and the Codex IDE extension. (2) was not driven through VS Code, because
nothing could show a window: the extension's own 2.1.292 binary ran with the argument
list read off a live extension session and the environment its `extension.js` sets. The
test assumes the server's parent is the client, which held in 37 of 41: under the
Codex terminal UI the parent is the shared background server, so a server there cannot
tell which terminal session is attached. And the flags it reads are not a contract;
any release can change them.

**Re-establish it** with the batch's `rig/` (`IdRig/IdStub.cs.txt` is the stub,
`gen.trimmed.js.txt` writes the batches, `classify.trimmed.js.txt` is the test run over
every run, and `summarize.js.txt` the tables), every client under a scratch configuration and against
the local API stubs; compare against `runs/all-runs.tsv` and
`runs/all-arms-summary.txt`.

## Which conversation of a client started a server -- measured 2026-10-08

`[FLOATS]` on the clients' releases and on two record layouts neither client
documents: Claude Code **2.1.295**, npm `latest` and `next` that night (`stable`
2.1.286), for the terminal and `claude -p` runs, and **2.1.292**, the binary the VS Code
extension bundles, for the tab runs, with the extension's own `extension.js` and
`webview\index.js` at 2.1.292 read and not changed; codex-cli **0.162.0**, npm `latest`.
Windows 11 Pro 10.0.26300. Taken 2026-10-08 between 22:30Z and 23:00Z with the client-id
stub of the section above, extended to read the clients' own records at its start,
before each answer to a tool call, at its end and whenever a read once a second
changed; every client under a scratch configuration and against local model stubs, no
window shown. **21 emulated VS Code tabs in 2 windows over 3 repetitions (21 servers,
27 tool calls), 18 terminal runs (21 calls), 15 `claude -p` runs and 18 Codex runs
(21 servers, 24 calls).** Everything it was read from, with the rig:
[`docs/evidence/2026-10-08-client-tabs`](../../docs/evidence/2026-10-08-client-tabs/README.md).
It answers the maintainer's ask of 2026-10-08 to tell several Claude Code tabs of one
VS Code window apart, and what was built on it is his answer of 2026-10-10,
[in DECISIONS](../../DECISIONS.md#telling-the-clients-conversations-apart-decided-2026-10-10).

**Claude Code keeps a file per running process that names the live conversation.**
`<config>\sessions\<pid>.json`, `<config>` being `CLAUDE_CONFIG_DIR` or else
`%USERPROFILE%\.claude`, seen from 2.1.288 to 2.1.295, and in a live 2.1.296 on
2026-10-10 with the same members: `pid`, `sessionId`, `cwd`, `startedAt`, `procStart`,
`version`, `kind`, `entrypoint`, `name`, `nameSource`, `nameSince`, `status`,
`updatedAt` and a messaging socket's path. `procStart` is the process's creation time,
a decimal FILETIME written as a string: it matched the parent in 284 of 284 scratch
reads and the live tabs to the millisecond, 15 of 15. Every mode writes the file, `-p`
too, all with `kind: interactive`, 54 of 54, and deletes it at exit, 18 of 18. Its
`sessionId` moved to the new conversation within the one-second poll after `/clear`,
6 of 6, and was the resumed one, 12 of 12; 54 servers reading it once a second never
read it torn. Its `name` is `<folder>-<two hex digits>` unless the person renamed the
session or started it with `-n`, and an AI title never changes it, 21 of 21. ⚠️ A
`.key` file sits beside it, and nothing here read one.

**A session's record names it the way its VS Code tab does.**
`<config>\projects\<slug>\<sessionId>.jsonl`, the slug being the folder Claude Code runs
in with every character that is not a letter or a digit made a hyphen. There is no
record until the first prompt, 24 of 24 new conversations. The AI title is written when
the first prompt is sent, by a model request beside the turn: there at the first tool
call in 12 of 12 tabs and 8 of 12 terminal sessions, within 0.7 s in the other 4, which
with a real model is a race. Title records are written again at the end of the record
every turn, and a rename writes a custom title. `-p` sessions get no AI title, 15 of 15
here and 0 of 38 real ones of the last 14 days. **The extension's session list reads the
first and the last 64 KB of a record** and takes the custom title from the end, then the
start; the AI title the same way; the last prompt; the summary; the first real prompt;
then *Image* or *Document*. A tab shows at most 25 characters, a longer title cut to 24
and an ellipsis; a new panel shows *Claude Code*. Over the maintainer's 138 records of
the last 14 days, 485 MB read for structure only, every one of the 82 with a title had
it within the last 64 KB, the furthest 33,411 bytes from the end of a record of 80 MB,
and the two ends gave the same answer as the whole record in 138 of 138. **Scored at the
end of every run, the file and the rule named 21 of 21 tabs and 18 of 18 terminal runs
as the person saw them**, through `/clear`, renames and restores; the terminal's own
title was the same text in 18 of 18.

**What the other sources do.**

- `CLAUDE_CODE_SESSION_ID` is set for every server, 54 of 54, and tells tabs apart from
  the first instant, but it is fixed at the server's start: after `/clear` the server is
  not restarted and the variable names the conversation before, 6 of 6, so tab A said
  "Apples tab" while it showed "After clear tab", 3 of 3. Two tabs resuming one session
  share it, 3 of 3, and `claude -p --continue` starts with a throwaway id.
- The parent's command line carries `--resume=<id>` for a VS Code tab restored after a
  reload (8 of 8 live tabs, each matching its file) and `--resume` or `--session-id` in
  the terminal; a fresh tab, plain `claude` and `--continue` carry nothing, and a fork's
  id is the old session's. Fixed at launch, it named 9 of 21 tabs and 6 of 18 runs right
  at the end.
- The protocol carries no session id, 0 of 54 servers, against the per-call tool-use
  ids the same search found in 54 of 54; `/clear` and renames send the server nothing.

**Codex is the reverse.** Nothing identifies the thread before the first call, and every
`tools/call`'s `_meta` carries `threadId`, `sessionId` (the same), `windowId`, `callId`,
`itemId` and `x-codex-turn-metadata`, 24 of 24; the thread's name never appears there.
`app-server` runs one server process per thread, 3 of 3, and under the default terminal
UI a server's parent is the background app-server. Naming a thread appends
`{"id":...,"thread_name":...,"updated_at":...}` to `session_index.jsonl` in the home, 3
of 3; the real `~\.codex` of the desktop app at 0.159 alpha has that file and no
`state_5.sqlite`. Only an allowlist of variables reaches a server, so **`CODEX_HOME` never
does**, 21 of 21.

**The VS Code window.** Each window's extension host, a `Code.exe` utility process, is
the parent of every `claude.exe` its tabs start: 12 live tabs under 3 hosts before the
pause, and 21 of 21 by construction in the emulation. `CLAUDE_PROJECT_DIR`, the working
folder and the `roots/list` answer all name the window's folder, 21 of 21. Nothing in
the environment differs per window, and the window's caption names its active editor
and not the tab.

**What it does not establish.** VS Code itself was not driven, because nothing could
show a window: one driver process per window stood in for its extension host, speaking
the extension's control protocol to the extension's own binary with the arguments read
off live tabs, and the real webview asks for a title right after the first prompt
where the driver asked after the turn. A fresh conversation before its first prompt has
no title anywhere, and two processes on one session share its id and its title. Hosts
not run: JetBrains, the Claude desktop app, the Agent SDK and the Codex IDE extension;
remote sessions do not write the file. **None of these files is a contract**, and any
release of either client can change them.

**Re-establish it** with the batch's `rig/`: `TabRig/IdStub.cs.txt` and
`TabRig/Views.cs.txt` are the stub and its view of the records, `vsdrive.js.txt`,
`genvs.js.txt` and `runvs.js.txt` drive the emulated tabs, `gentui.js.txt`,
`genprint.js.txt` and `gencx.js.txt` write the other batches, and `ana-score.js.txt`
scores each source against what the person saw; every client under a scratch
configuration, with the project servers refused in its scratch user settings, and against
the local model stubs. Compare against `runs/score.txt` and the four tables.

*Run again 2026-12-25 @ Claude Code 2.1.358, the CLI and the extension's binary being the
same bytes, and codex-cli 0.180.0-alpha.5.1 by addition.* The same batches with the same
rig: 21 emulated tabs, 18 terminal runs, 15 `claude -p` runs and 18 Codex runs. The score
is that of 2026-10-08 in every count: the file and the rule named 21 of 21 tabs and 18 of
18 terminal runs, and `CLAUDE_CODE_SESSION_ID` 18 of 21 tabs. What moved:

*Corrected (previously "the custom title from the end, then the start; the AI title the
same way").* **A rename now has a file of its own.** The client writes
`<config>\projects\<slug>\<sessionId>\custom-title.json`, `{"customTitle": ..., "by":
"user", "at": ...}`, and the extension's `extension.js` at 2.1.358 reads the custom title
from the last 64 KB, then from that file, then from the first 64 KB, and only then the AI
title; the first that is not empty wins, and each is taken from whole lines whose `type` is
the title's own. In three renamed terminal sessions the title was written into the record
again at the end of each turn, but up to 512,671 bytes apart inside one, so during a long
turn neither end of the record need hold it, and a reader of the record alone falls back to
the AI title or the first prompt. BrowserAI was one until 2026-12-26; since then
`ClaudeCodeTitle` reads that file in the extension's place. It still finds a title by its
field name as text, which differs where another record carries a field of that name. The order
was read in the extension's source and not measured on a screen.

*Corrected (previously "an AI title never changes it").* **The process file's `name`
follows the AI title**, with `nameSource` `auto`, in every tab and terminal run that had
one. In 4 of 15 `claude -p` runs that resumed a session or named its id the file did not
exist yet when the server started, and did by its first call.

**Codex names a terminal thread by itself.** Its terminal UI asks the model for "a
concise, single-line task title of at most 36 characters", and `session_index.jsonl` held
a `thread_name` for 6 of 6 terminal threads that nobody had named, the first message here,
because the stub gave no title; `exec` and `app-server` threads got none until one was
named. `_meta` carries `progressToken` beside the six members named above.

### A Codex thread's first message -- measured 2026-10-10

`[FLOATS]` on Codex's own files, which it documents nowhere: codex-cli **0.162.0**, the
version every rollout of the measurement above records, read on 2026-10-10 from its six
scratch Codex homes, three under `h` and three under `runs/cx`. The databases were read
from copies of each `state_5.sqlite` and its `-wal`, never from the files themselves,
which a SQLite open would have written to. For 1.4 a's middle step, a thread Codex's
index does not name called by its first message
([decision](../../DECISIONS.md#telling-the-clients-conversations-apart-decided-2026-10-10)).

- **The `threads` table's `title` is the thread's first message, 18 of 18.** The table
  also carries `rollout_path`, `first_user_message`, `preview` and `name`, the last set
  for the 3 threads the rig named and for no other.
- **In a rollout, the person's first message is the first `event_msg` record whose
  `item_completed` payload carries an item of type `UserMessage`**, its `text` parts
  equal to the `title` in 18 of 18. Before it, every rollout holds exactly one
  `user`-role `response_item` that Codex wrote itself, with the project's instructions and
  its environment, whose `content_item_kinds` is not `["user.text"]` and which no
  `UserMessage` item follows.
- **That record starts 97,241 to 100,061 bytes in, past the first 64 KB in 18 of 18**,
  behind a `session_meta` record of 22,411 to 22,432 bytes carrying Codex's own
  instructions, the project's instructions in 33,906 to 33,907, and a `world_state`
  record of 36,129 to 36,140.
- **Every rollout lies under `sessions\<year>\<month>\<day>\`**, named
  `rollout-<local time>-<thread>.jsonl`, 18 of 18.
- **In the three homes under `h` the database file is 4,096 bytes and every row is
  still in its log**: an `immutable=1` open, which does not read the log, finds no
  `threads` table. In the three under `runs/cx` the file is 262,144 bytes and holds the
  five threads of each.

*Run again 2026-12-25 @ codex-cli 0.180.0-alpha.5.1 by addition, and unchanged:* over the
four Codex homes of 18 new runs the `threads` table's `title` is the thread's first
message and the first `UserMessage` item carries it, 18 of 18, starting 95,939 to 97,315
bytes into the rollout, past the first 64 KB and inside the first 1 MiB. `name` is set for
the terminal UI's threads too. A thread nobody typed into has a rollout of 22,511 bytes
with no `UserMessage` in it and no row in the table, 3 of 3.

**What a read leaves beside a database in write-ahead-log mode**, measured the same day
with Python's SQLite 3.50.4 in an empty scratch folder: with a writer holding every row in
its log, an `immutable=1` open finds no table and a `mode=ro` open reads the row; with
the writer closed, so that only the database is left, a `mode=ro` open reads the row and
leaves a `-wal` and a `-shm` behind it; and with only the database, an `immutable=1` open
reads the row and leaves nothing. The suite holds the product's three-way open against
SQLite 3.55.0, the version the suite's test host loads since 2026-12-21, in `CodexStateTests`, and the arm planted
with the plain read-only open left `-wal` and `-shm` behind. The binary links the vendored
SQLite, 3.54.0 since the same night, 3.54.1 since 2026-11-17 and 3.55.0 since 2026-12-21, and no arm reads a
Codex database with any of them. *Corrected 2026-12-21 (previously "against SQLite 3.53.4, the version the
suite's test host loads" and "3.54.0 since the same night and 3.54.1 since 2026-11-17, and no arm reads a Codex
database with either")*, when the test project's lock resolved SourceGear.sqlite3 3.55.0 and both arms passed on it.

**Re-establish it** with [the batch](../../docs/evidence/2026-10-10-codex-first-message/README.md):
`measure.py.txt` over the folder that holds the Codex homes and an empty folder for the
copies, and `sqlite-files.py.txt` over an empty folder, each run with `python -I`, then
compare against `measure.out.txt` and `sqlite-files.out.txt`.

## Tooling around the protocol

**`claude mcp list` and `claude mcp get` exit 0 even when the server is dead** --
unusable as a CI gate without grepping stdout for `✘`. **Re-measured 2026-09-23 @
Claude Code 2.1.281** against two synthetic user-scope servers, a command that does
not exist and a node process that starts and never speaks MCP: both commands exit
**0** while printing `✘ Failed to connect`, and every failure the client does
report exits **1** -- a duplicate `add` and a nothing-to-remove `remove` are
indistinguishable by code, which is why BrowserAI read the English until
2026-10-03, and RegisterAI, which registers it since, reads the entry back
instead *(corrected 2026-10-03, previously "which is why `McpClientRegistration`
reads the English")*.
⚠️ **Exit 0 also covers a broken CONFIG and not only a broken server**: a
`.mcp.json` that is not valid JSON exits 0 printing `MCP config diagnostics ✘`.
*This entry carried no client version until today, which is what the hazard row
pointing at it said it owed.* `[FLOATS]` **The official MCP
conformance suite is HTTP-only** (`--url`), so it needs a test-only listener or a
small bridge to reach a stdio server. **The Inspector CLI cannot spawn `.cmd`
shims on Windows** -- same root cause as
[#58510](https://github.com/anthropics/claude-code/issues/58510) -- so address
`cli.js` by absolute path; its **exit code 5 means the tool reported `isError`**,
which is the signal `claude mcp` does not give you. `[FLOATS]`
