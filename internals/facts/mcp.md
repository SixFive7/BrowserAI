<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# MCP, and the .NET library for it

This page holds what BrowserAI relies on about MCP, the protocol it speaks with an AI app on one side and with Playwright's server on the other, and about `ModelContextProtocol`, the .NET library it does that with. What each app makes of the protocol is on [the page about the AI apps](ai-apps.md). [The page about this folder](README.md) says how a fact is written.

## MCP

### There are two ways to open, and the revision goes with it

Up to `2025-11-25` a client opens with `initialize` and names the newest revision it knows. The server answers with that one or with another, and a client that does not know the other ends the connection. At `2026-07-28` there is no `initialize` and no `ping`: a client opens with `server/discover`, every request carries the revision, the client and its capabilities in `_meta`, every result needs a `resultType`, and a server may announce a change only on a subscription the client opened with `subscriptions/listen`. The relay serves both ways, one for each connection, and answers `initialize` at `2024-11-05`, `2025-03-26`, `2025-06-18` or `2025-11-25`. The background and the child stay at `2025-11-25`.

A server that does not know the revision in a request answers with error `-32022` and the revisions it does know in `data.supported`.

- **Holds for:** Claude Code 2.1.358, Codex 0.180.0-alpha.5.1, ModelContextProtocol 2.5.0
- **Relied on by:** `RelayEngine`, `RequestEnvelope`, `ModernResult`, `BrowserProxy.HandshakeProtocolVersions`, `ProtocolSplitTests.BothOpeningsAreServedAndEachListsEveryToolAndHasACallAnswered`, `ProtocolSplitTests.ACallerThatAsksForAnOlderRevisionIsServedAtThatRevision`
- **Check again:** connect a client of the .NET library to BrowserAI once with each revision, list the tools and make a call. The test does this in every run.

### Playwright's server speaks 2025-11-25 and never refuses another revision

Offered a revision it does not know, it answers `2025-11-25`; offered an older one it knows, it echoes that. So a wrong revision shows only in what it answered, and BrowserAI compares that with the one it asked for. The child answers `server/discover` with error `-32601`.

- **Holds for:** @playwright/mcp 0.0.88
- **Relied on by:** `ChildConnection.ChildProtocolVersion`, `ProtocolSplitTests.TheChildNegotiatesItsCeilingAndTheProductRecordsWhichVersionThatWas`, `ProtocolSplitTests.TheServerKnowsTheNewOpeningMethodAndTheChildDoesNot`
- **Check again:** send the child an `initialize` with `2999-01-01` and one with `1999-01-01`. Both answers name `2025-11-25`.

## The .NET library for MCP

`ModelContextProtocol` is written for programs that own their tools. BrowserAI passes on the tools of another server and may lose nothing on the way, so it uses the library for the handshake and the sessions, and its own code for the transports and the payload.

### Its client starts every server through cmd.exe

That is one process more, it expands `%NAME%` in an argument, and a path with a space and an `&` breaks. BrowserAI starts the child itself.

- **Holds for:** ModelContextProtocol 2.5.0
- **Relied on by:** `DirectStdioClientTransport`, `SdkStdioClientTransportTests.TheSdkTransportStillPutsCmdExeBetweenUsAndTheChild`
- **Check again:** start any program through `StdioClientTransport` and let it print its parent. It is `cmd.exe`.

### Its server writes every answer again, with other escapes

A result that the child wrote in 127 bytes leaves as 190. Backticks, quotation marks and every letter outside ASCII are escaped, and no option changes that. The model pays for each character.

- **Holds for:** ModelContextProtocol 2.5.0
- **Relied on by:** `DirectStdioServerTransport`, `JsonLines`, `DirectStdioServerTransportTests.TheSdkServerTransportStillEscapesTheSameResult`
- **Check again:** send one text with a backtick and an accented letter through both transports and compare the bytes.

### Its typed results lose what they do not know

A content block drops a member it does not know and throws on a kind of content it does not know. A tool drops unknown members too. So the answer of the child is passed on as the bytes the child wrote.

- **Holds for:** ModelContextProtocol 2.5.0
- **Relied on by:** `VerbatimPayload`, `LosslessPassthroughTests.AResultArrivesAtTheCallerAsTheExactBytesTheChildWrote`, `LosslessPassthroughTests.ThereIsNoTypedToolHandlerLeftToFallBackTo`
- **Check again:** read a result with an unknown member into `CallToolResult` and write it out again. The member is gone.

### Its server offers one revision or all of them

`McpServerOptions.ProtocolVersion` names one, and the server then answers every `initialize` with that one. Without it the server answers with the revision the client asked for, and serves every other one the library knows as well, `2026-07-28` among them and any that a later library adds. So the relay keeps a server for each revision it offers.

- **Holds for:** ModelContextProtocol 2.5.0
- **Relied on by:** `SdkHandshake`, `BrowserProxy.CallerProtocolVersion`, `RelayTests.InitializeIsAnsweredAtTheRevisionTheClientAskedFor`
- **Check again:** start a server without `ProtocolVersion`, send it an `initialize` at `2025-06-18` and at `2025-11-25`, and compare the revisions in the answers. Then set one and send the other.

### Its list of tools leaves tools out without an error

`ListToolsAsync` with options drops each tool whose `x-mcp-header` annotation it finds invalid, and says so only in a warning of its log. The overload that takes the raw parameters returns every tool.

- **Holds for:** ModelContextProtocol 2.5.0
- **Relied on by:** `LosslessPassthroughTests.TheProductNeverCallsTheOverloadThatDropsToolsSilently`
- **Check again:** let a server list six tools of which four have a header name that is empty, holds a space or is no text. One overload returns two, the other six.

### A message filter may answer a request itself

A filter in `McpServerOptions.Filters.Message.IncomingFilters` sees a request with its raw JSON and may answer it without calling the next one. The cancellation of that request is already in place when the filter runs. This is where BrowserAI answers `tools/list` and `tools/call`.

- **Holds for:** ModelContextProtocol 2.5.0
- **Relied on by:** `BrowserProxy`, `LosslessPassthroughTests.AResultArrivesAtTheCallerAsTheExactBytesTheChildWrote`
- **Check again:** the test fails when the filter no longer gets the raw request, or when a call can no longer be cancelled in it.

### An exception out of a typed tool handler looks like an answer

The client gets a success frame with `isError: true` and a text that names no cause. This is one more reason why BrowserAI has no typed handlers.

- **Holds for:** ModelContextProtocol 2.5.0
- **Relied on by:** `BrowserProxy`, `ErrorCatalogueTests.TheBrowserServerEndedDuringTheCallRowIsEmittedByAChildThatDiesUnderACall`
- **Check again:** throw from a `CallToolHandler` and read the frame that arrives.

### It tells the child about a cancelled call itself

It sends `notifications/cancelled` once. BrowserAI chooses the id of the request, so that the child knows which call is meant, and sends no notification of its own.

- **Holds for:** ModelContextProtocol 2.5.0
- **Relied on by:** `ChildConnection`, `LosslessPassthroughTests.CancellingACallIsObservedAtTheFakeChild`
- **Check again:** cancel a call that a fake child holds open, and count the notifications the child gets. There is one.

### It does not keep the order of notifications

Each message is handled without waiting for the one before, so a burst of progress messages arrives shuffled. BrowserAI puts the child's notifications in a row of its own.

- **Holds for:** ModelContextProtocol 2.5.0
- **Relied on by:** `JsonLinesTransport.RelayInArrivalOrderAsync`, `LosslessPassthroughTests.ABurstOfChildNotificationsReachesTheCallerInTheOrderTheChildWroteIt`
- **Check again:** let a child write sixteen numbered notifications at once and register an ordinary handler for them. They come out of order.

### It ends the open requests once, when the connection closes

The requests that are open when the child's output ends fail with `IOException`. A request made after that waits for ever. So BrowserAI watches for the end of the child and refuses a later call itself.

- **Holds for:** ModelContextProtocol 2.5.0
- **Relied on by:** `ChildConnection.ChildHasGone`, `SessionErrors.BrowserServerHasGone`, `DeadChildTests`
- **Check again:** open the library's DLL in a decompiler and read `SendRequestAsync` and `ProcessMessagesCoreAsync` in `McpSessionHandler`. The `finally` walks the open requests one time.

### Its client gives a server 60 seconds to open, and 5 seconds to a question it asks first

Both are too short on a machine that starts for the first time under load. BrowserAI sets the first to `SessionTimes.ChildInitializationHang`. The second belongs to a `server/discover` that the client sends first, and it sends none when `ProtocolVersion` is set.

- **Holds for:** ModelContextProtocol 2.5.0
- **Relied on by:** `ChildConnection`, `FakeChildHarnessTests.TheClientPinIsWhatSkipsTheDiscoverProbe`
- **Check again:** read `InitializationTimeout` and `DiscoverProbeTimeout` of a new `McpClientOptions`.

### A client that names a revision accepts no other

It throws when the server answers with a higher or a lower one. Its documentation promises only that a lower one is refused, so BrowserAI keeps a check of its own.

- **Holds for:** ModelContextProtocol 2.5.0
- **Relied on by:** `ChildConnection`
- **Check again:** let a stand-in answer `initialize` with a later revision than the one the client was given. `McpException` says that the versions do not match.

### A server offers tools only when its options say so

Without `Capabilities.Tools`, `initialize` announces no tools, whatever handler or filter there is, and a client never asks for them.

- **Holds for:** ModelContextProtocol 2.5.0
- **Relied on by:** `BrowserProxy`, `VerticalSliceTests.ToolsListReturnsTheChildsToolsWithUpstreamsOwnNames`
- **Check again:** leave the capability out and read the answer to `initialize`.

### A server offers one revision or every one it knows

`McpServerOptions.ProtocolVersion` names one. Without it the server offers all, also a revision that BrowserAI does not write its answers for, and an app then refuses the tool list. So the relay keeps a server for each of the two revisions it speaks.

- **Holds for:** ModelContextProtocol 2.5.0
- **Relied on by:** `BrowserProxy.CallerProtocolVersion`, `SdkHandshake`
- **Check again:** read where the library uses `ProtocolVersion` of its server options: it is one text and no list.

### An error of the child keeps its code and its data, and gets words in front

The message of the exception starts with `Request failed (remote): `. BrowserAI takes those words off, so that the caller reads what the child wrote.

- **Holds for:** ModelContextProtocol 2.5.0
- **Relied on by:** `BrowserProxy`, `SdkErrorShapeTests.TheSdkStillPrefixesARemoteErrorMessageAndStillKeepsItsData`
- **Check again:** let a fake child answer a call with an error and print the exception's message.

### A server in the test process ends only after its last call

Cancelling ends `RunAsync`, but the connection closes only when both writers are completed, and both `RunAsync` and `DisposeAsync` wait for a call that is still in its handler. A test that leaves a call open hangs in its cleanup.

- **Holds for:** ModelContextProtocol 2.5.0
- **Relied on by:** `McpTestHarness.DisposeAsync`
- **Check again:** hold one call open in a filter and dispose the harness. It returns when the call does.
