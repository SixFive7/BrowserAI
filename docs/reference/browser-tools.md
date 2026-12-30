<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../../README.md) / [Documentation](../README.md) / Reference

# The browser tools

This page lists the 63 tools of Playwright that BrowserAI passes on to an AI agent, by what they are for, and the nine it leaves out.

They keep the names and the behaviour Playwright's own MCP server gives them. BrowserAI refuses a few calls itself and says why. A call that takes longer than 45 seconds, also one that waits for a browser's download, answers [`still_running`](../guide/slow-calls.md), and the result is fetched later. BrowserAI adds two arguments to each, both required: `session`, the folder of the session, and `why`, the reason for the call. They are not repeated below. An argument in **bold** is one that Playwright requires. The agent reads the full description of each tool in its app.

`target` is an element: a ref from `browser_snapshot`, or a selector that fits one element. `element` is a description of it in words. `filename` saves the answer as a file in the session's `output` folder, but for `browser_run_code_unsafe`, where it is a script to run.

## Go to a page and read it

| Tool | What it does | Arguments |
|---|---|---|
| `browser_navigate` | Opens an address | **`url`** |
| `browser_navigate_back` | Goes one page back | |
| `browser_snapshot` | Gives the page as text, with a ref for each element. The usual way to read a page | `target`, `depth`, `boxes`, `filename` |
| `browser_find` | Finds a text or a pattern in that text, with the lines around it. Give `text` or `regex`, not both | `text`, `regex`, `maxResults`, `filename` |
| `browser_take_screenshot` | Takes a picture of the window, of one element (`target`) or of the whole page (`fullPage`), not both. `scale` is `"css"` or `"device"`. `omitBackground` is for `png` and `webp` in Chromium | **`scale`**, `target`, `element`, `fullPage`, `type`, `filename`, `omitBackground` |
| `browser_wait_for` | Waits for a text to come or go, or for `time` in seconds, at most 30 | `text`, `textGone`, `time` |
| `browser_tabs` | Lists, opens, closes or chooses tabs. `isolatedContext` is a name for `action: "new"`: tabs under one name share their logins with each other and not with the session, and none of their cookies, storage and logins is kept in the session's profile. A trace that you make meanwhile does record them, with their traffic, and stays in the session's folder. Without it, or with `"default"`, the tab is an ordinary one of the session. Any other name is refused while `captureNetwork` is on | **`action`**, `index`, `url`, `isolatedContext` |
| `browser_evaluate` | Runs JavaScript in the page and gives its result | **`function`**, `target`, `element`, `format`, `filename` |

## Act on a page

| Tool | What it does | Arguments |
|---|---|---|
| `browser_click` | Clicks an element | **`target`**, `element`, `doubleClick`, `button`, `modifiers` |
| `browser_type` | Types into a field | **`target`**, **`text`**, `element`, `submit`, `slowly` |
| `browser_fill_form` | Fills several fields at once | **`fields`** |
| `browser_select_option` | Chooses in a list | **`target`**, **`values`**, `element` |
| `browser_press_key` | Presses a key | **`key`** |
| `browser_hover` | Moves the mouse over an element | **`target`**, `element` |
| `browser_drag` | Drags one element to another | **`startTarget`**, **`endTarget`**, `startElement`, `endElement` |
| `browser_drop` | Drops files or data on an element, as if from outside the page. Give `paths` or `data` | **`target`**, `element`, `paths`, `data` |
| `browser_file_upload` | Gives the page the files it asked for, after a click on its button. `paths` is a list of absolute paths in the session's `output` folder. Without it the question is cancelled | `paths` |
| `browser_handle_dialog` | Answers a box that the page opened | **`accept`**, `promptText` |

## Use the mouse by coordinates

For what the snapshot does not show, such as a drawing. `browser_snapshot` with `boxes: true` gives the coordinates of what it does show.

| Tool | What it does | Arguments |
|---|---|---|
| `browser_mouse_move_xy` | Moves the mouse | **`x`**, **`y`** |
| `browser_mouse_click_xy` | Clicks at a place | **`x`**, **`y`**, `button`, `clickCount`, `delay` |
| `browser_mouse_drag_xy` | Drags from one place to another | **`startX`**, **`startY`**, **`endX`**, **`endY`** |
| `browser_mouse_down` | Presses a mouse button | `button` |
| `browser_mouse_up` | Lets it go | `button` |
| `browser_mouse_wheel` | Scrolls | **`deltaX`**, **`deltaY`** |

## Change what the page gets

| Tool | What it does | Arguments |
|---|---|---|
| `browser_resize` | Changes the size of the page | **`width`**, **`height`** |
| `browser_emulate_media` | Light or dark, print, less motion, more contrast, for this tab | `colorScheme`, `media`, `reducedMotion`, `contrast`, `forcedColors` |
| `browser_route` | Answers, changes or fails requests that fit a pattern. **The page can then show what no server sent** | **`pattern`**, `resourceType`, `abort`, `status`, `body`, `bodyFile`, `contentType`, `headers`, `removeHeaders`, `allowOrigin`, `upstream` |
| `browser_route_list` | Lists these rules | |
| `browser_unroute` | Removes one, or all | `pattern` |
| `browser_network_state_set` | Takes the browser offline or online again | **`state`** |

## Cookies and site data

| Tool | What it does | Arguments |
|---|---|---|
| `browser_cookie_list` | Lists cookies | `domain`, `path` |
| `browser_cookie_get` | Reads one | **`name`** |
| `browser_cookie_set` | Sets one | **`name`**, **`value`**, `domain`, `path`, `expires`, `httpOnly`, `secure`, `sameSite` |
| `browser_cookie_delete` | Deletes one | **`name`**, `domain`, `path` |
| `browser_cookie_clear` | Deletes all | |
| `browser_localstorage_list` | Lists the site's `localStorage` | |
| `browser_localstorage_get` | Reads one item of it | **`key`** |
| `browser_localstorage_set` | Sets one item | **`key`**, **`value`** |
| `browser_localstorage_delete` | Deletes one item | **`key`** |
| `browser_localstorage_clear` | Deletes all | |
| `browser_sessionstorage_list` | Lists the tab's `sessionStorage` | |
| `browser_sessionstorage_get` | Reads one item of it | **`key`** |
| `browser_sessionstorage_set` | Sets one item | **`key`**, **`value`** |
| `browser_sessionstorage_delete` | Deletes one item | **`key`** |
| `browser_sessionstorage_clear` | Deletes all | |
| `browser_storage_state` | Saves cookies and `localStorage` to a file, without a site's IndexedDB. **That file is a login in plain text** | `filename` |

## Look under the page

| Tool | What it does | Arguments |
|---|---|---|
| `browser_console_messages` | Gives what the page wrote to its console | **`level`**, `all`, `filename` |
| `browser_network_requests` | Lists the page's requests | **`static`**, `filter`, `all`, `filename` |
| `browser_network_request` | Gives one request with its headers and body | **`index`**, `part`, `filename` |
| `browser_get_config` | Gives the settings Playwright runs with | |
| `browser_run_code_unsafe` | Runs Playwright code beside the browser, from `code` or from the script `filename`, which wins when both are given. **It can do on your PC what any program of yours can**, so BrowserAI refuses it until you [switch it on](settings.md#settings-on-browserais-page) | `code`, `filename` |

## Record and show

| Tool | What it does | Arguments |
|---|---|---|
| `browser_pdf_save` | Saves the page as a PDF | `filename` |
| `browser_start_video` | Records a video. Without a `filename` it is `.mp4` in Chromium and `.webm` in Firefox. Chromium can make both | `filename`, `size`, `fps`, `cursor` |
| `browser_stop_video` | Ends the video and names its file | |
| `browser_video_chapter` | Puts a title card in the video | **`title`**, `description`, `duration` |
| `browser_video_show_actions` | Names each action on the screen from now on | `duration`, `position`, `cursor`, `style` |
| `browser_video_hide_actions` | Stops that | |
| `browser_start_tracing` | Records a trace, which BrowserAI's page opens in Playwright's trace viewer | |
| `browser_stop_tracing` | Ends the trace | |
| `browser_start_recording` | Writes down what **you** do in the window | |
| `browser_stop_recording` | Ends that, and gives what you did as Playwright code | |
| `browser_highlight` | Draws a frame round an element | **`target`**, `element`, `style` |
| `browser_hide_highlight` | Removes that frame, or every one when no `target` is given | `target`, `element` |

## Tools that are left out

A call to one of these is answered as a name BrowserAI does not have.

| Tool | Why |
|---|---|
| `browser_close` | [`browserai_close`](session-tools.md#browserai_close) takes its place |
| `browser_annotate` | It waits for a person to draw in a second browser, without an end |
| `browser_resume` | It can wait without an end, and has nothing to do with a BrowserAI session |
| `browser_set_storage_state` | It wipes the session's cookies and site data first, so an old file would replace a newer login |
| `browser_generate_locator`, `browser_verify_element_visible`, `browser_verify_list_visible`, `browser_verify_text_visible`, `browser_verify_value` | They are for writing Playwright tests |

The list is the same in Chromium and in Firefox.

---

Previous: [The ten tools of BrowserAI](session-tools.md) | Next: [Tools that a web page offers](page-tools.md) | [All pages](../README.md)
