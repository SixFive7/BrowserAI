<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# The AI apps, and the protocol they speak

This page holds what BrowserAI relies on about MCP, its .NET library, Claude Code, Codex, DeepSeek Harness and RegisterAI. [The page about this folder](README.md) says how a fact is written. The limits of the apps are also rows in [the numbers index](numbers.md).

Three words are used throughout:

- **The relay** is the BrowserAI process an app starts for one conversation. It speaks to the app over standard input and output.
- **The background** is the one BrowserAI process for each user that owns the sessions. The relay passes calls on to it.
- **The child** is Playwright's MCP server, one for each session, started by the background.

## How to check a fact about an app

Most checks below need the same four things. None of them may touch a person's own settings.

1. **A stand-in server**: a small stdio MCP server that writes every message it gets, with the time, to a file, and that can answer late, answer with an error, or end itself.
2. **A folder for the app's settings**: `CLAUDE_CONFIG_DIR`, `CODEX_HOME` or `DSH_HOME` pointing at an empty folder, with `USERPROFILE`, `HOME`, `APPDATA`, `LOCALAPPDATA`, `TEMP` and `TMP` pointing into it as well.
3. **A stand-in for the model**: a local web server that answers the app's requests with a fixed reply and writes each request to a file. For Claude Code, `ANTHROPIC_BASE_URL` names it, with an invented key. For Codex it is a table under `model_providers` in `config.toml`.
4. **The app itself**: `claude -p`, or `codex exec` and `codex app-server`.

What the app did stands in the file of the stand-in server. What the model was given stands in the file of the stand-in for the model.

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

## Claude Code

### Its command for servers has no second chance

`claude mcp add --scope user` writes `mcpServers.<name>` into `.claude.json`, in the folder `CLAUDE_CONFIG_DIR` names or in the user's profile. Adding a name that is there and removing one that is not both end with exit code 1. When `.claude.json` cannot be read as JSON, every verb ends with exit code 1 and changes nothing. `mcp list` and `mcp get` start the servers they name.

- **Holds for:** Claude Code 2.1.358
- **Relied on by:** RegisterAI, and through it `McpRegistrar` and `RegistrationTests.ThePayloadsRegisterAiRegistersBrowserAiWithEveryRealAppItFinds`
- **Check again:** run each verb twice with an empty settings folder and read the exit codes and the file.

### The model gets names and instructions first, and a description later

With its own settings Claude Code gives the model the names of the tools and the server's `instructions`, and a tool's description and schema only when the model looks that tool up. So what the model has to know before its first call stands in the instructions.

- **Holds for:** Claude Code 2.1.358
- **Relied on by:** `ServerInstructions`, `ModelSurfaceTests`
- **Check again:** connect the stand-in server and read the first request to the model: names without descriptions, and the instructions whole.

### It cuts a long description without a word to the server

It counts the characters of each string on its own. A description that it sends up front and the `instructions` are cut after 4,096 characters, and a description that the model looks up after 16,384. Descriptions of parameters are not cut, and there is no limit for the whole list. Versions up to 2.1.295 cut at 2,048 characters. BrowserAI stays within 2,048, so that an older version loses nothing.

- **Holds for:** Claude Code 2.1.358
- **Relied on by:** `ClientTruncationBudget.Characters`, `ModelSurfaceTests.EveryModelFacingStringFitsTheClientsSilentTruncationBudget`
- **Check again:** give the stand-in server descriptions just under and just over each limit, once with `ENABLE_TOOL_SEARCH=false`, and read the request to the model. A cut text ends in `... [truncated]`.

### It cuts a long result too, and an error sooner than an answer

An error of 11,000 characters reaches the model whole. One of 12,000 is cut to about 10,040: both ends stay and the middle goes. An ordinary result is whole up to 50,000 characters. A longer one becomes a file, and the model gets its path and about 2,000 characters.

- **Holds for:** Claude Code 2.1.358
- **Relied on by:** `ClientTruncationBudget.ErrorResultCharacters`, `UnrecognisedArgumentTests.EveryDefinitionCarryingRefusalFitsWhatAClientHandsAModelWhole`, `ToolListInRefusalsTests.BothRefusalsThatNameEveryToolFitWhatAClientHandsAModelWhole`
- **Check again:** let the stand-in server answer with 11,000, 12,000, 50,000 and 50,001 characters, once as an error and once not, and read what the model was sent.

### It opens with the newer revision and falls back

Its first message is `server/discover` at `2026-07-28`. It goes on with `initialize` on the same connection after error `-32601`, after a `-32022` that names only older revisions, and after about 3 seconds without an answer. A `-32022` that names `2026-07-28` ends in no connection. At that revision, a tool list without a `resultType` leaves the conversation with no tools. `MCP_PROTOCOL_NEGOTIATION=legacy` makes it open with `initialize`.

- **Holds for:** Claude Code 2.1.358
- **Relied on by:** `RelayEngine`, `ModernResult`, `ClientReconnectTests.ARealClaudeCodeMeetsTheRefusalOnceAndItsRetryGoesThrough`
- **Check again:** let the stand-in server answer the first message in each of these ways and read what follows on the wire.

### In VS Code and with -p it starts an ended server again, and calls before it lists

The next call starts the server again as a child of the same process. The new server gets the opening and then `tools/call`, before any `tools/list`: the model still works from the list of the server that ended. After `notifications/tools/list_changed` the app lists at once. At `2026-07-28` it hears that only on its subscription, which it opens only when the server says `listChanged` for its tools. A start that fails is tried twice, and then never again in that conversation.

So each relay writes down, for the client process that started it, which list it gave. The next relay of that process refuses its first call once when its list differs or nothing was written down, names the tools there are now, and announces the change.

- **Holds for:** Claude Code 2.1.358
- **Relied on by:** `IToolListRecord`, `SessionErrors.ToolListPredatesThisServer`, `StaleToolListTests`, `ClientReconnectTests.ARealClaudeCodeMeetsTheRefusalOnceAndItsRetryGoesThrough`
- **Check again:** let the stand-in server end itself after its first answer and let the model call twice. The second process gets the call before any list.

### In a terminal a person has to reconnect an ended server

The terminal UI does not start it again between turns. A server that ends inside a turn is started again in that turn, and its tools are refused from the next one on. The person runs `/mcp`, picks BrowserAI and chooses Reconnect.

- **Holds for:** Claude Code 2.1.358
- **Relied on by:** `RelayReconnect.McpReconnect`, `RelayErrors`, `UpdateToastContent`
- **Check again:** end the server's process while a terminal conversation is idle, and ask for a call. The model has no such tool.

### A server that cannot list its tools at first stays without tools

Claude Code asks four times within two seconds and then goes on without them. It asks again only after `notifications/tools/list_changed`. So the relay answers the list from its own binary at any time, also when there is no background.

- **Holds for:** Claude Code 2.1.358
- **Relied on by:** `BuiltInToolListTests`, `RelayTests.AClientThatOpensAtTheNewRevisionIsAnsweredAtItWithNoBackgroundAtAll`
- **Check again:** let the stand-in server answer `tools/list` with an error and count the requests.

### A subscription has to be answered before it is ended

When the relay ends for an update, it answers the open `subscriptions/listen` and then sends `notifications/cancelled` for it. The log of the app then says that the subscription closed gracefully. In the other order it is an error.

- **Holds for:** Claude Code 2.1.358
- **Relied on by:** `RelayEngine.CloseTheSubscriptionsAsync`, `RelayTests.AnOpenSubscriptionHoldsNoUpdateUpAndIsAnsweredWhenTheRelayEndsForOne`
- **Check again:** end a subscription in both orders with `claude -p --debug` and read its log.

### It does nothing with the time a list may be kept

A tool list at `2026-07-28` carries `ttlMs`. Claude Code neither keeps nor drops a list by it. The relay sends zero, which promises nothing.

- **Holds for:** Claude Code 2.1.358
- **Relied on by:** `RelayConstants.ToolListTimeToLive`
- **Check again:** send a large value and a small one, and see that the app lists at the same moments.

### A first turn waits about 2 seconds for a server

That is for a server in the user's own settings, which is how BrowserAI is registered. A server that is slower is left out of the first request. The model is told that it is still connecting, and a tool search waits for it. A server named with `--mcp-config` gets up to 30 seconds.

- **Holds for:** Claude Code 2.1.358
- **Relied on by:** `ClientLimits.ClaudeCodeFirstTurnWait`, `ClientLimits.ClaudeCodeStartup`, `RelayConstants.FirstListBound`
- **Check again:** let the stand-in server answer its opening after 1, 3, 10 and 35 seconds, registered in both ways, and read when the first request leaves and what it names.

### It gives a call up after 30 minutes without an answer or progress

It sends the server no cancellation. A `timeout` in the server's entry, in milliseconds, sets another limit.

- **Holds for:** Claude Code 2.1.358
- **Relied on by:** `ClientLimits.ClaudeCodeToolCall`, `NumbersIndexTests.EveryCallHasItsAnswerInsideTheShortestClientsLimit`
- **Check again:** set `timeout` to 5,000 and let a call take 10 seconds: the model reads an error after 5. The default takes a call that never answers, and half an hour.

### At the end of a conversation a server has about a second

Claude Code closes the server's input. About 0.3 seconds later it starts `taskkill /T /F` on the server, which lands 1 to 3 seconds after the input closed. A server that needed one second got away, one that needed three did not. When `claude` itself is killed, its servers die with it within about 10 milliseconds and see no end of input. So nothing that has to be kept lives in the relay, and the sessions belong to the background.

- **Holds for:** Claude Code 2.1.358
- **Relied on by:** `ClientLivenessWatcher`, `RelayEnd`
- **Check again:** let the stand-in server write the time every 50 milliseconds after its input ends, and end the conversation, once by leaving it and once by killing `claude`.

### Its three forms look the same on the wire

The terminal UI, the VS Code extension and `claude -p` all call themselves `claude-code`. The command line of the process that started the relay tells them apart:

| The command line has | It is |
|---|---|
| `-p` or `--print` | `claude -p` |
| none of `-p`, `--print`, `--input-format`, `--output-format`, `--sdk-url`, `--init-only` | the terminal UI |
| one of the others, and `CLAUDE_CODE_ENTRYPOINT` is `claude-vscode` | the VS Code extension |

The variable alone misleads, because a terminal inside VS Code inherits it. All of these are the app's own details and may change with any version.

- **Holds for:** Claude Code 2.1.358
- **Relied on by:** `ClientRecognition`, `ClientKind`, `ClientRecognitionTests`
- **Check again:** start the stand-in server from each form, and once from `claude` in a terminal of VS Code. Let it write its parent's command line and that variable.

### It hands every server a key to its own messages

The environment of a server holds `CLAUDE_CODE_MESSAGING_SOCKET` and `CLAUDE_CODE_MESSAGING_TOKEN`. BrowserAI writes no environment to a log or a report and hands the child only the variables on a list.

- **Holds for:** Claude Code 2.1.358
- **Relied on by:** `ChildEnvironment`, `InheritedEnvironmentTests`
- **Check again:** let the stand-in server write the names of its variables, without the values.

### The name of a conversation stands in its files

None of this is promised by the app, so a name that cannot be read is only a name less on BrowserAI's page.

- `sessions\<pid>.json` in the settings folder holds the `sessionId` of the live conversation, also after `/clear`, and `procStart`, the creation time of the process as a number of 100 nanoseconds. The time tells whether the file belongs to the process that runs now.
- `projects\<folder>\<sessionId>.jsonl` is the record. The folder's name is the working directory with every character that is no letter or digit turned into a hyphen, cut at 200.
- The name is the first of these that is there: the custom title in the last 64 KB of the record; `custom-title.json` in the folder with the session's id; the custom title in the first 64 KB; the title the model gave; the last prompt; the summary; the first prompt, cut at 200 characters. A tab of VS Code shows 25 characters.
- `CLAUDE_CODE_SESSION_ID` is the conversation the process began with, and is wrong after `/clear`. It is read only when the file is not there.

- **Holds for:** Claude Code 2.1.358
- **Relied on by:** `ClaudeCodeRecords`, `ClaudeCodeTitle`, `ConversationReader`, `ConversationName.TabWidth`
- **Check again:** rename a conversation, use `/clear`, and compare the files with what the tab shows after each step.

## Codex

### A server gets twenty variables and no more

They are `APPDATA`, `COMSPEC`, `HOMEDRIVE`, `HOMEPATH`, `LOCALAPPDATA`, `PATH`, `PATHEXT`, `PROGRAMDATA`, `PROGRAMFILES`, `PROGRAMFILES(X86)`, `PROGRAMW6432`, `SHELL`, `SYSTEMDRIVE`, `SYSTEMROOT`, `TEMP`, `TMP`, `USERDOMAIN`, `USERNAME`, `USERPROFILE` and `WINDIR`, and what the server's entry adds. So a setting of BrowserAI is an argument in its entry and never a variable. `CODEX_HOME` does not arrive either: BrowserAI looks for the threads in `.codex` in the user's profile, and finds none when somebody keeps them elsewhere.

- **Holds for:** Codex 0.180.0-alpha.5.1
- **Relied on by:** `InstallerSettings.RelayArguments`, `ConversationFacts`, `HouseRuleTests.NoRunningBrowserAiReadsABrowserAiVariable`
- **Check again:** let the stand-in server write the names of its variables, or read `WINDOWS_CORE_ENV_VARS` in the source of Codex.

### Its command for servers says yes also when nothing changed

`codex mcp add` and `codex mcp remove` end with exit code 0 in every case and leave the rest of `config.toml` alone. Every verb ends with exit code 1 when `CODEX_HOME` names a folder that is not there. Leave to use a server's tools is the line `default_tools_approval_mode = "approve"` in its entry, which no option of `mcp add` writes; RegisterAI has Codex's own app-server write it.

- **Holds for:** Codex 0.180.0-alpha.5.1
- **Relied on by:** RegisterAI, and through it `McpRegistrar`; `HarnessHomes`; `RegistrationTests.ThePayloadsRegisterAiRegistersBrowserAiWithEveryRealAppItFinds`
- **Check again:** run each verb twice in an empty home, and once with `CODEX_HOME` at a folder that does not exist.

### It opens with the newer revision and falls back

Its first message is `server/discover`. After error `-32601` it sends `initialize` on the same connection, and after 8 to 10 seconds of silence too. After a `-32022` that names only older revisions it ends the server and starts a second one. `CODEX_MCP_PROTOCOL_VERSION` in the entry's `env` makes it open with `initialize`.

- **Holds for:** Codex 0.180.0-alpha.5.1
- **Relied on by:** `RelayEngine`, `ClientReconnectTests.ARealCodexThreadListsAtFirstConnectAndIsNeverRefused`
- **Check again:** let the stand-in server answer the first message in each of these ways and count its processes.

### A server has 30 seconds to start, and gets two tries

One that does not answer is started a second time, and fails 60 seconds after the first start. `startup_timeout_sec` in the entry sets another limit.

- **Holds for:** Codex 0.180.0-alpha.5.1
- **Relied on by:** `ClientLimits.CodexStartup`, `RelayConstants.FirstListBound`
- **Check again:** let the stand-in server never answer its opening, and read the times of its two starts and of the failure.

### A first turn waits 1 second for a server

A slower server is left out of that request, and its tools come with the next one. The setting `mcp_optional_startup_grace_ms` changes this for all servers of the person at once, so BrowserAI does not write it.

- **Holds for:** Codex 0.180.0-alpha.5.1
- **Relied on by:** `ClientLimits.CodexFirstTurnGrace`
- **Check again:** let the stand-in server answer after 0.5 and after 3 seconds and read the first request to the model.

### It gives a call up after 300 seconds

It then sends `notifications/cancelled`. Progress does not extend the time. `tool_timeout_sec` in the entry sets another limit.

- **Holds for:** Codex 0.180.0-alpha.5.1
- **Relied on by:** `ClientLimits.CodexToolCall`, `ClientLimits.StricterToolCall`, `RelayConstants.HangBound`
- **Check again:** set `tool_timeout_sec` to 5 and let a call take 12 seconds with progress every second: it fails after 5. Without the setting, a call of 330 seconds fails at 300.

### It does not start an ended server again in the same thread

Every later call answers that the transport is closed. A new thread starts it again. Codex always lists the tools before it calls one, and it ignores `notifications/tools/list_changed`. A server that answers `tools/list` with an error is marked as failed and ended.

- **Holds for:** Codex 0.180.0-alpha.5.1
- **Relied on by:** `RelayReconnect.NewConversation`, `RelayErrors`, `UpdateToastContent`, `ClientReconnectTests.ARealCodexThreadListsAtFirstConnectAndIsNeverRefused`
- **Check again:** let the stand-in server end itself after its first answer and let the model call twice.

### It ends a server at once

Codex closes the server's input and ends its job 3 to 25 milliseconds later. Most servers never see the end of their input. The relay can do nothing at that moment, and does not have to.

- **Holds for:** Codex 0.180.0-alpha.5.1
- **Relied on by:** `ClientLivenessWatcher`, `ClientReconnectTests.ABrowserAiRegisteredInCodexServesACallAndLeavesNothingThatHoldsAnUpdate`
- **Check again:** let the stand-in server write the time after the end of its input, and end `codex exec`.

### Looking at the list of servers starts each of them once more

The desktop app and `/mcp` ask for `mcpServerStatus/list`. Each time, Codex starts one more copy of every server, lists its tools and ends it after some 20 milliseconds. So a relay starts fast, and a start by itself changes nothing: no browser, no session and no file in a project.

- **Holds for:** Codex 0.180.0-alpha.5.1
- **Relied on by:** `RelayEngine`, which answers the opening and the list before it has a background
- **Check again:** send `mcpServerStatus/list` to `codex app-server` and count the processes of the stand-in server.

### It cuts any result at about 12,000 characters

A result of 11,500 characters is whole. One of 12,000 is cut in the middle, whether it is an error or not. Codex puts about 34 characters of its own in front.

- **Holds for:** Codex 0.180.0-alpha.5.1
- **Relied on by:** `SessionManager.PageOneLength`, `CatchUpTests.PageOneStaysWithinWhatCodexPassesOnWhateverTheSessionHolds`, `ClientTruncationBudget.ErrorResultCharacters`
- **Check again:** let the stand-in server answer with 11,500, 11,900 and 12,000 characters and read what the model was sent.

### It names itself, and its terminal shares its servers

Every form of Codex calls itself `codex-mcp-client`. The default terminal UI runs its servers in a process that all terminals share and that lives on after `/quit`, so a relay may outlive the conversation it served. It holds an update only while it is in use.

- **Holds for:** Codex 0.180.0-alpha.5.1
- **Relied on by:** `KnownClients.Codex`, `ClientRecognition`, `RelayConstants.IdleCountdown`
- **Check again:** leave the terminal UI with `/quit` and see that the stand-in server still runs. `codex app-server daemon stop` ends it.

### The name of a thread stands in its files

None of this is promised by the app.

- Each `tools/call` has the thread's id in `_meta.threadId`.
- `session_index.jsonl` in the home of Codex has lines with `id`, `thread_name` and `updated_at`. The last line for an id has its name.
- `state_5.sqlite` has a table `threads` whose `title` is the thread's first message. Opening the database to read only makes the two files of SQLite's log beside it, and opening it as unchangeable passes that log over. So BrowserAI opens it in one of two ways, by which files are there.
- `sessions\<year>\<month>\<day>\rollout-<time>-<id>.jsonl` is the record. The first message is the first `event_msg` of the kind `item_completed` with an item `UserMessage`. It stands about 100,000 bytes into the file.

- **Holds for:** Codex 0.180.0-alpha.5.1
- **Relied on by:** `CodexThreads`, `CodexState`, `ConversationReader`, `CodexStateTests`
- **Check again:** start a thread, rename it, and look its id up in the three places.

## Claude Code and Codex alike

### They start a program without a window as they start any other

A server for the Windows subsystem gets its three pipes, its error output is read, and it is ended like a console program. No window and no console appears. So BrowserAI is one executable for the person and for the apps.

- **Holds for:** Claude Code 2.1.358, Codex 0.180.0-alpha.5.1
- **Relied on by:** the `OutputType` in `BrowserAI.csproj`, `RegistrationTests.AFileAtTheOneExecutablesNameThatIsNotWindowlessIsRefused`
- **Check again:** build the stand-in server once as a console program and once as a windowless one, and compare what each app does with them.

### The pipes they hand a server cannot be read asynchronously

Each end is opened for synchronous use, and Windows refuses to open it again in the other way: `ReOpenFile` answers 231. So one thread waits in the read, and one writes. The day Windows accepts the call, those threads can go.

- **Holds for:** Claude Code 2.1.296 and 2.1.358, Codex 0.162.0-alpha.17.2 and 0.180.0-alpha.5.1, Windows build 26300.10253
- **Relied on by:** `StdioChannel`, `StdioPipeKindsTests.ReOpenFileStillRefusesBothClientsPipeKindsOverlapped`
- **Check again:** the test builds the pipes of both apps. That the apps still make them in this way shows only in a server that asks Windows for the mode of its handles.

### They find a program by its bare name on the PATH they were started with

Codex expands nothing in the `command` of an entry: no `%NAME%`, no `~`. An app that ran before BrowserAI was installed does not find the name until it starts again. RegisterAI writes the full path. The bare name is for a file in a project, which is why the installer puts BrowserAI's folder on the user's `PATH`.

- **Holds for:** Claude Code 2.1.358, Codex 0.180.0-alpha.5.1
- **Relied on by:** `UserPath`, and what [the page for users](../../docs/guide/ai-apps.md) says about project files
- **Check again:** name the stand-in server without a folder in `.mcp.json` and in a trusted project's `.codex\config.toml`, once with its folder on the `PATH` and once without.

## DeepSeek Harness

### It gives a call up after 60 seconds

This is the shortest limit of the three apps, and the reason why BrowserAI answers every call within 45 seconds: with the result, or with a value by which the result can be fetched. The app then sends `notifications/cancelled`. `toolCallTimeoutMs` in the server's entry sets another limit.

- **Holds for:** DeepSeek Harness 0.4.0-rc.1
- **Relied on by:** `ClientLimits.DeepSeekHarnessToolCall`, `RelayConstants.AnswerWithin`, `NumbersIndexTests.EveryCallHasItsAnswerInsideTheShortestClientsLimit`
- **Check again:** let a call of the stand-in server take 67 seconds and read when the model gets an error.

### One connection serves the whole app

It calls itself `dsh-mcp-client` and names no conversation, and its button that tests a server calls itself `dsh-mcp-probe`. So BrowserAI's page shows the app and not a conversation.

- **Holds for:** DeepSeek Harness 0.4.0-rc.1. The name of the button was read in its code and not seen on the wire.
- **Relied on by:** `KnownClients.ServesTheWholeApp`
- **Check again:** read `clientInfo` in the file of the stand-in server while two conversations use it.

### It tries for two and a half minutes to start an ended server again

It makes ten tries, first half a second apart and at last 30 seconds, over 2 minutes and 37 seconds. After that only a restart of the app brings the server back.

- **Holds for:** DeepSeek Harness 0.4.0-rc.1
- **Relied on by:** `RelayErrors`, which tells the model how long to wait
- **Check again:** let the stand-in server end itself at each start and read the times of its starts.

## RegisterAI

RegisterAI is a program in BrowserAI's payload that writes the entry for BrowserAI into the settings of each AI app and takes it out again. `McpRegistrar` calls it; [third-party.md](../third-party.md) says whose it is.

### Its answer is a document, and its exit code sums it up

It writes one JSON document with a result for each app. `McpRegistrar` reads the state and the action of each, and shows an advice it does not know as it is.

| Exit code | Meaning |
|---|---|
| 0 | done, or nothing to do |
| 1 | something failed |
| 2 | wrong use |
| 3 | an entry of that name is not ours |
| 4 | an entry could not be read |
| 6 | a settings file could not be read or written |

- **States of an entry:** `absent`, `ours`, `ours-stale`, `foreign`, `unreadable`.
- **Actions:** `none`, `added`, `updated`, `replaced`, `removed`, `excepted`, `harness-not-found`, `refused-foreign`, `refused-unreadable`, `failed`.
- **An app switched off by the person** is named with `--except-harness`. RegisterAI then reads it and never writes it.
- **What a person has to do by hand** stands in `manual`.

- **Holds for:** RegisterAI 1.0.1
- **Relied on by:** `McpRegistrar`, `RegisterAiTool`, `ToolDocument`, `RegisterAiTests`, `RegistrationTests.ThePayloadsRegisterAiRegistersBrowserAiWithEveryRealAppItFinds`
- **Check again:** the tests hold the stand-in for RegisterAI and the real one in the payload to the same schema, and run the real one against the apps on the machine with scratch settings.

### A registration takes seconds, and under load most of its half minute

With three apps, a run that finds nothing to change takes about 1 second, a first registration 3 to 4 and a removal 2 to 3. On a machine at full load, registering in Codex alone took up to 19.8 seconds, because RegisterAI starts Codex six times. Its own default limit is 30 seconds.

- **Holds for:** RegisterAI 1.0.1 on a quiet machine; the time under load was taken with 0.4.0
- **Relied on by:** `ProcessBounds.RegisterAiTimeout`, `ProcessBounds.RegisterAiInstallTimeout`, `ProcessBounds.RegisterAiUninstallTimeout`
- **Check again:** time `register` and `unregister` ten times with scratch settings, once on a quiet machine and once under load.

### A run that is stopped can cost the next one ten seconds

When the limit ends `claude.exe` in the middle of its write, the folder `.claude.json.lock` stays behind, and the next run waits for it: 9 to 10 seconds where one takes 1. BrowserAI's limit has room for that.

- **Holds for:** RegisterAI 1.0.1 with Claude Code 2.1.358
- **Relied on by:** `ProcessBounds.RegisterAiTimeout`
- **Check again:** suspend `claude.exe` the moment its write shows in `.claude.json`, let RegisterAI's limit run out over it, and time the next `register`, once with that folder and once without it.

## Not known

- **What the real VS Code extension does with its servers when a chat or VS Code closes, and what the Codex desktop app does when a thread or the app closes.** The facts above come from `claude`, `codex exec` and `codex app-server`. The relay does not count on either: it ends when its app closes the pipe or is gone.
- **What happens when RegisterAI writes `~/.claude.json` while a Claude Code conversation runs.** Claude Code writes that file for itself as well, so the last one to write may undo the other. To find out, let both write at once in an empty home.
