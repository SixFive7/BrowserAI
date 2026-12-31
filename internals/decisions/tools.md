<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# Decisions on the tools

[The page on the decisions](README.md) says how to read this, and what stands on the other pages.

## The tools and their texts

### Playwright's tools pass through

- **Names, descriptions, schemas and answers are Playwright's, byte for byte.** A tool is never renamed: people have rules and hooks that name a tool, and a table of renames would have to be reviewed at every new Playwright. BrowserAI's own tools carry the prefix `browserai_`. When a tool of ours gets a better name, the old name is not kept as an alias.
- **The tool list is compiled into the program**, from `upstream/snapshots/tools-list.json`, which the build takes from the Playwright it ships. So the relay answers the list at once, before any browser server runs, and no web page can change it. After its handshake each session's browser server is asked for its list, and one byte that differs makes the open fail as a broken install (`UpstreamToolList`). The person hears of it in one notification for each run of the background, and on the page.
- **Every tool has a verdict in `tool-verdicts.json`, and a tool without one is refused.** `allow` passes it on, `deny` keeps it out of the list and refuses it, `answer` is a tool of ours. A missing or damaged file stops the start. A verdict is a judgement about usefulness and safety for honest use, and not a wall against a hostile caller.
- **A denied tool is answered like a tool BrowserAI does not have**: that there is no such tool, and the name of every tool there is with one line each. The whole list is not sent along, because the apps cut an error that long. No denied tool gets an answer of its own.
- **Nine of Playwright's tools are denied:**

| Tool | Why |
|---|---|
| `browser_close` | `browserai_close` replaces it. Its text speaks of a page, and in a session it ends the whole browser. |
| `browser_resume` | It waits for Playwright's debugger, which in a session may never come, and its name is almost that of `browserai_resume`. |
| `browser_annotate` | It opens a second, visible browser outside the session and waits without limit until a person draws. |
| `browser_set_storage_state` | It wipes the session's newer logins before it loads a saved file. |
| `browser_generate_locator` and the four `browser_verify_` tools | They help to write tests, and BrowserAI drives a browser for a task. |

- **Every session gets every capability Playwright has**, and there are no kinds of sessions with fewer tools. An agent can open the files of a session itself, so a missing tool protects nothing and only stands in the way. `browser_run_code_unsafe` is the one that waits for the person.
- **`browser_run_code_unsafe` is refused until the person switches it on, on BrowserAI's page.** Its code runs in the browser server as a program of the person, with their files and the network. The AI apps approve every BrowserAI tool without a question, so the tool is a way around an app that keeps its AI in a closed space or asks before each command, and a web page can mislead an AI into it. The tool stays in the list, and the refusal says where the switch is and that the person decides. The switch is a file of its own, read for each call, so that a click counts at once in every open session; whatever is not the word `on` is off. Only the click on the page writes it (`OwnCodeSwitch`). An AI that may run commands on the PC can write the file itself, and nothing of BrowserAI can stop that. When its app keeps those commands in a closed space, [a link in `output`](sessions.md#sessions-their-folders-and-logins) does not get it there either. *Not taken:* leaving the tool open, because the approval in the apps was never meant for a program with all the person's files; a switch that is on at first, because who does not know the risk would not look for it; and a line in `settings.json`, where a change waits for a run of RegisterAI.
- **A default of Playwright's is changed only by a decision about that one default.** There is no rule for all of them. Element boxes in snapshots are off, because they cost much and are asked for with `boxes: true`. The wait after an action is Playwright's own.
- **An answer passes unchanged**, with the few exceptions that [the architecture](../architecture.md#in-the-background) lists. Text of BrowserAI's own that has to go with an answer is a block of its own at the end.

### What BrowserAI adds

- **An advice about one tool is a note on that tool**, behind `BrowserAI note:` after Playwright's own text, and a row in `tool-verdicts.json`. The server's instructions hold only what goes for all tools, because a model may read a tool's text at the moment it uses it and the instructions long before.
- **A row can refuse one argument while a setting is on.** There is one such refusal: a tab in an isolated context while `captureNetwork` is on. Playwright leaves that tab out of the network archive, says nothing, and does not mean to change it. The answer names tracing, which does record it.
- **An argument that a tool does not have is a mistake that is told**, with the tool's whole definition. Nothing is translated or dropped, because a dropped argument is a call that did something else than was asked.
- **Every text a model reads fits in 2,048 characters**, each description by itself (`ClientTruncationBudget`), and an error in 10,000. An app cuts a longer one and tells nobody.
- **Every call on a session gives its reason in `why`**, `browserai_catch_up` too, and `browserai_init` gives the session's `purpose`. The reason is what the next agent reads, and the call itself cannot tell it. Three tools ask for none, because they change no session: `browserai_list`, `browserai_reinstall_browser` and `browserai_wait_for_result`.
- **The tools that a web page offers are reached through `browserai_page_tool`**, and never put in the list. Their names and texts are written by the page, so no verdict can be given on them beforehand. The name is looked up again on the page at every call, so that a page that has gone on cannot answer for the one the model saw. The call is given up after 20 seconds, before Playwright's own 30, so that the answer is ours and says what happened. *Not taken:* letting every name with Playwright's prefix through, and telling the app that the list changed.
- **`debug` is described as something to leave out** unless the person asks for it. It finds faults in BrowserAI, and a model takes a switch with that name for a good idea.

### How the protocol is spoken

- **The app chooses the MCP revision.** An `initialize` is answered at the revision it asks for: `2024-11-05`, `2025-03-26`, `2025-06-18` or `2025-11-25`, and any other gets the last of these. An app whose library knows only an older one closes the connection when it is answered with a newer one, and what the later ones added is only members that an older app ignores. A request that names `2026-07-28` is answered at that, and a refusal of another revision names all five. The background and the browser servers speak only `2025-11-25`, and the relay adds what `2026-07-28` asks for. *Not taken:* the batch of requests, which only `2025-03-26` has, because all of the relay counts on one message in a line.
- **The calls of one session reach its browser in the order the app sent them.** A click that overtakes the navigation before it lands on the wrong page. A call of another session never waits for that.
- **A change of the tool list is offered only at `2026-07-28`**, where an app subscribes to it and an update answers the subscription. At `2025-11-25` it is not offered, because the list cannot change while a relay runs, and an app remembers what it was offered. It is sent there all the same in one case: together with the refusal of a first call that came without a list.
- **A list may be kept by the app for no time at all**, because the next relay it starts can be another version.
- **The first call on a connection that never asked for the list is held back once**, when the list that app process was last given is another one, or when nothing says which it was given (`ToolListRecordFile`). After an update an app can go on with a list of the version before, and the call would then fail in ways it cannot explain.

## Slow calls and calls held back

These two rules are shared word for word with another program that serves the same AI apps, so that a model meets one behaviour. The sentences are in the code (`SlowCalls`, `SettingsHoldBack`), and they and their numbers change only for both programs together, which only the owner can arrange.

### A slow call

- **Every call has an answer within 45 seconds.** The strictest AI app gives up after 60, and an app that gives up tells the model nothing. No app's own limit is changed: some cannot be, and it is the person's setting.
- **A call that takes longer answers `still_running` with a value for `call`**, and goes on. `browserai_wait_for_result` fetches the answer with that value, once. The result counts as fetched when the relay has written it to the app, and not when the background has written it to the relay: the relay may have answered that call itself by then. What BrowserAI can wait for itself, a close that is under way or a download, it waits for inside the call.
- **The result is held in memory for an hour, and never on disk**, because an answer can hold a login. The value is 128 random bits and is in no log.
- **The same call sent again on the same connection joins the first one**, while that runs, and afterwards as long as nobody fetched its result and the caller made no other call after the first one. A wait and a repeat that joined a call count for nothing there, because neither does anything in the browser. An app can send several calls in one turn, and what the later ones did is not in the first one's result. A model that saw `still_running` often repeats the call, and a second click on "Pay" is not what it meant. Two equal calls that do not follow a `still_running` both run. What comes first is the order on the wire, because a navigation sent just before the repeat changes what the repeat would show. When the session is destroyed while a repeat waits, the repeat is told so and does not run: an `init` would make that session anew.
- **The work belongs to BrowserAI and not to the conversation.** It holds its session as long as its app is there, or for an hour after somebody last asked for it, and its row in the record gets its end when the work ends.
- **When the background itself does not answer, the relay does**, a few seconds later, and says whether the call was carried out.
- *Not taken:* MCP's progress messages, which do not extend the limit of every app, and MCP's tasks, which the apps do not speak.

### Which limit ends first

- **The one that can say why.** When something takes too long, several programs are counting. The innermost knows the reason, and an app knows nothing. So each limit ends with room to spare before the one around it.
- **A limit is long enough for a PC that is very busy**, because then everything takes many times as long while nothing is wrong. It is as long as the one around it allows, and no longer than an agent can use: a button that something covers is reported only when the time is over.

| From the inside out | Ends after | So that |
|---|---|---|
| Playwright tries an action, `SessionTimes.ActionLimit` | 30 s | its reason is the call's first answer |
| Playwright opens a page, `SessionTimes.NavigationLimit` | 75 s | its reason is the second answer |
| BrowserAI waits for a page's own tool, `SessionTimes.PageToolBudget` | 20 s | it can explain what Playwright's own 30 s would not |
| A call is answered, `RelayConstants.AnswerWithin` | 45 s | the agent gets `still_running` and no app gives up |
| The relay answers for a background that does not, with `RelayConstants.AnswerGrace` | 55 s | the agent hears whether the call was carried out |
| The strictest app gives up, `ClientLimits.DeepSeekHarnessToolCall` | 60 s | |

`NumbersIndexTests` holds this order. Playwright's limits count from the moment it has the call. A call that first waited for something, such as a download or the calls before it, can answer `still_running` before its reason comes, and the reason is the next answer then.

- **When an action ran out of time and may have been done, the answer says so** (`UnfinishedAction`). A model that repeats a click without a look would press "Pay" twice.
- *Not taken:* no limit at all for an action, because then only `still_running` would come back for a button that never becomes free. And a try of BrowserAI's own after Playwright's limit, because nobody knows what the first one did.

### A call held back

- **Only a valid call that a person could regret is held back**, once, before anything is changed. It steers an agent that did not think of something, and stops nobody.
- **The answer opens and ends with fixed sentences and names every reason at once**, but for one: that a connection never asked for the tool list. The relay asks that before the background sees the call, so the same call can be held back a second time, about the session. To go on, the agent sends exactly the same call again. When it first has to read or ask something, the ending says that instead.
- **The same call is the same tool with the same deciding arguments.** Another wording in `why` makes no difference. When what the call acts on can change, a folder's files for example, its content counts too; of a folder with more than a thousand entries only that it holds more than that.
- **A repeat counts only when it came after the app had the answer**, so two calls sent side by side do not confirm each other, and a warning that the relay had to drop is given again. The relay numbers what it reads from the app, because only there it shows that a call came while the answer was still being written. A connection remembers what it held back for as long as it lives, and forgets it when the call has gone through.
- **A held-back call is no failure in the session's record**, though the app gets it as an error, so that the model stops and reads it.
- **A refusal is something else.** It says what has to change, and never uses the words of a call held back.
