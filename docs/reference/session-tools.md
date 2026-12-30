<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../../README.md) / [Documentation](../README.md) / Reference

# The ten tools of BrowserAI

This page describes each tool that BrowserAI itself adds, the ones whose names begin with `browserai_`, with its arguments and what it answers.

An argument in **bold** is required. A path is always an absolute path on a local drive. `why` is a short reason, which goes in the session's log.

| Tool | In a few words |
|---|---|
| [`browserai_init`](#browserai_init) | Make a session |
| [`browserai_resume`](#browserai_resume) | Open a session that exists |
| [`browserai_close`](#browserai_close) | Close its browser and keep the session |
| [`browserai_destroy`](#browserai_destroy) | Delete the session with everything in it |
| [`browserai_catch_up`](#browserai_catch_up) | Read back what was done and what is there |
| [`browserai_list`](#browserai_list) | List the sessions under a folder |
| [`browserai_change_purpose`](#browserai_change_purpose) | Change what a session says it is for |
| [`browserai_page_tool`](#browserai_page_tool) | Call a tool that the open web page offers |
| [`browserai_wait_for_result`](#browserai_wait_for_result) | Get the result of a call that takes long |
| [`browserai_reinstall_browser`](#browserai_reinstall_browser) | Delete a browser and download it again |

## browserai_init

Makes a session in the folder you name, and the folder itself when it is not there.

| Argument | What it is |
|---|---|
| **`directory`** | The session's folder. Take a new or an empty one, named for the work |
| **`purpose`** | One sentence that says what the session is for, for whoever finds it later |
| **`headed`**, **`transcript`**, **`captureNetwork`**, **`idleMinutes`** | [Settings](settings.md) of this run. They are required, because a person notices each |
| `browser` | `chromium`, which is the default, or `firefox`. It stays with the session for good |
| `viewport`, `device`, `locale`, `timezone`, `ignoreHTTPSErrors`, `debug` | [Settings](settings.md) of this run that have a default |

- A folder that is already a session is refused, with the advice to resume it.
- A folder that already holds files is held back once, with their number, because `browserai_destroy` deletes them too. The same call sent again makes the session there.
- A folder that lies in another session, or in which other sessions lie, is held back once as well, with their folders. Sessions side by side can each be destroyed by itself.
- A folder that BrowserAI may not look into is refused every time, with what Windows said, because nobody could tell you what a later delete would take with it.
- A folder inside BrowserAI's own program folder, `%LocalAppData%\BrowserAI.app`, is refused, and so is one in its `browsers` and `instances` in `%LocalAppData%\BrowserAI`. BrowserAI empties these by itself, so a session has no place there.
- It starts the download of the browser when that is not there yet. The first browser call then waits for it, and answers `still_running` when that takes longer than 45 seconds.

## browserai_resume

Opens a session that exists, with its browser, purpose and log. It is also the way back after an idle close, and the way to change a setting.

| Argument | What it is |
|---|---|
| **`directory`**, **`why`** | Which session, and why now |
| **`headed`**, **`transcript`**, **`captureNetwork`**, **`idleMinutes`** | As with `browserai_init` |
| `purpose` | Only when what the session is for has changed. It takes the place of the purpose that is there, so give the whole of it. The earlier one stays in the log |
| `viewport`, `device`, `locale`, `timezone`, `ignoreHTTPSErrors`, `debug` | As with `browserai_init`. One that is left out counts as its default |

- The same settings as last time go through at once.
- Other settings are held back once, and the answer names each difference. The same call sent again closes the browser, when it was open, and opens it with the new settings. Logins and tabs stay.
- A resume that only takes the window away, with `idleMinutes` 10 or less, goes through at once.
- `browser` is not an argument here and is refused.
- A session that was moved to another folder is resumed there, and its record then names the new folder. One that was copied is opened too, and the answer says that it is a copy. When the old folder's drive is not connected, it says that it can be either.
- A session that this BrowserAI never opened, and whose record names another folder, is held back once: somebody else may have prepared its browser. That can be a session the person moved, because at each start BrowserAI forgets the folders that are gone.
- A session in which one of its own folders, such as `profile` or `output`, is a link to another place is refused.

## browserai_close

Closes the session's browser and keeps the session. Arguments: **`session`**, **`why`**.

The browser gets up to a minute to write its logins and tabs to disk. After that every browser call is refused, with who closed it and why, until `browserai_resume` opens it again. `browserai_catch_up`, `browserai_change_purpose`, `browserai_destroy` and `browserai_close` still answer.

- When the browser did not confirm that it closed, the answer says so, and so does the next resume: what was changed last may be lost.
- When the session's log cannot be written, on a full disk for example, the browser is closed all the same, and the answer says that the call is not in the log.

## browserai_destroy

Closes the browser and deletes the whole folder: profile, logins, screenshots, downloads and log. Arguments: **`directory`**, **`why`**.

- It deletes everything in the folder, also files that were there before the session was made. Move out first what has to stay.
- A folder that is not a session is refused, and so is one in which other sessions lie. The answer names them. Destroy those first, or have their folders [moved out](../guide/sessions.md#move-it-but-do-not-copy-it).
- When another program has the session's record open, it waits up to 30 seconds. It deletes all it can and names what is left.
- The answer says whether the session still exists. If it does, call again. If it does not, what is left are plain files: delete them when the program that holds them has closed, but leave the folder as it is when the answer names another session in it. Look through a folder that is left before you delete it, because BrowserAI may not have been able to: a `browserai.data` or a `browserai.json` in it, however deep, belongs to another session.
- When another conversation is using the session, it says who and deletes nothing.
- When BrowserAI or the PC stops half-way, what is left says so to the next agent that opens it. A second `browserai_destroy` finishes it.

## browserai_catch_up

Reads back one session, before you open it or while another conversation is using it. Arguments: **`session`**, **`why`**, `page`.

It answers from two sources that can differ:

- **The log**, 100 entries a page from the oldest on: every call to the session, with its reason, its outcome and its time, and the error of one that failed. Each page names the call for the next one.
- **The folder as it is now**, on page 1, which therefore holds fewer entries when there is much to say: age, last use, size, the kinds of files, and which of them can hold a login or something sensitive.

A session whose log shows no login can still hold one, because cookies come from visiting sites. The answer therefore names the profile's cookie store when there is one. The look itself becomes a line in the log. In a session that is open, it also restarts the idle time.

## browserai_list

Lists the sessions under a folder that BrowserAI knows. Argument: **`directory`**. A drive such as `C:\` lists those on the whole drive. A copy that no agent has opened yet is not known.

For each session it gives the browser, the purpose, when it was made and last used, its size, and whether it is in use: `YES`, `no`, or `UNKNOWN` with the reason. It does not say who uses it. A session whose record cannot be read is named with the reason. The sessions stand by the path of their folder, and those that cannot be read come last.

## browserai_change_purpose

Replaces what a session says it is for. Arguments: **`session`**, **`purpose`**, **`why`**. The earlier purpose stays in the log.

`purpose` is the lasting description, such as *"tracking the checkout redirect loop on staging"*. `why` is the reason of this moment, such as *"the login bug turned out to be a redirect loop"*.

## browserai_page_tool

Calls a tool that the open web page offers. Arguments: **`session`**, **`name`**, **`arguments`**, **`why`**, `page`. [Tools that a page offers](page-tools.md) explains it.

## browserai_wait_for_result

Gets the result of a call that answered `still_running`. Argument: **`call`**, the value from that answer.

It returns the call's own result as soon as it is ready, or `still_running` again after 45 seconds. A result can be fetched once, within an hour after it is ready, by whoever has the value. Use this and do not send the original call again: after the app has connected again, that runs a second time. [Calls that take long](../guide/slow-calls.md) has the other cases.

## browserai_reinstall_browser

Deletes one of the downloaded browsers and downloads the same version again. Argument: **`browser`**.

| Value | What it renews |
|---|---|
| `chromium` | Chromium, 331.1 MB to download |
| `firefox` | Firefox, 136.4 MB |
| `shared` | `ffmpeg`, which records video, and `winldd`, which checks what a browser needs. Both browsers use them |

It is refused while any session is open, whichever browser that session has, and the answer names the sessions. Close them with `browserai_close`; that is enough. There is no way to force it, because that would end browsers other agents are using. What ends by itself it waits for: another reinstall, a download that is running, and the browser of a session that was just closed. While it runs, `browserai_init` and `browserai_resume` wait for it. A browser that was never downloaded does not need it: opening a session starts that download.

When another program holds one of the files, the answer names it. The rest of that browser is mostly gone then, and it no longer counts as installed: call the reinstall again when the file is free, or open a session, which downloads it too.

---

Previous: [For an AI agent](for-agents.md) | Next: [The browser tools](browser-tools.md) | [All pages](../README.md)
