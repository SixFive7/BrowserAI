<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# Decisions on the code and its tests

[The page on the decisions](README.md) says how to read this, and what stands on the other pages.

## The code and its tests

- **No thread waits.** Every wait is asynchronous, for processes, pipes, locks and files. The few places where Windows offers nothing else have a thread of their own, and are listed with their reason in `build/BannedSymbols.txt`. A new one needs the owner's yes.
- **Whatever lists, creates, deletes or renames files runs on one thread made for it** (`FileSystemThread`), and every statement on a session's record on a thread of that record (`SessionStore`). Windows and SQLite offer these only as calls that wait, and a slow disk would otherwise stop everything else. The lock of a session is never held during a statement.
- **What must survive a crash is written through to the disk**, without flushing the disk itself. A power cut can cost the last rows, and that is accepted, because the conversation is gone then too.
- **A file that is replaced is written beside it and moved over it, and the move waits for a reader to let go.** Windows refuses the move while anyone has the old file open.
- **A folder is deleted through `TreeDelete` only**, which does not follow a link out of the folder and names what it could not remove.
- **Nothing that BrowserAI cleans up by itself takes a session along, and `TreeDelete` sees to that, not its callers.** A look before a delete misses a session that is moved in after it, and each new clean-up could forget the look. A look stays where a session has to stop more than the delete, such as a download or a reinstall. The two exceptions are asked for by name: `browserai_destroy`, and an uninstall whose question says that the sessions go too.
- **A rule that a test or an analyzer can hold is held by one.** The other rules are in [AGENTS.md](../../AGENTS.md).
- **TUnit, with a test bench of our own.** The MCP library's test classes know a client and a server, and not a program in between.
- **A switch that only a test or a builder uses is an exception, and is named here**: the other desktop of `JobLauncher.Start`, which keeps the tests' windows off the person's screen, and the arguments `--pipe`, `--write-address`, `--app-home`, `--report` and `--sweep`. The installed BrowserAI ignores `--app-home`.
- **The tests install the real installer under another name**, `BrowserAI.app.test`, so that the installed BrowserAI of whoever runs them stays as it is. They show no notification.
- **Every number that somebody chose has a line in [the numbers](../facts/numbers.md)**, with its reason and how to check it. A number without one cannot be judged again. Every time stands in one of six classes; a size or a count stays where it is used.
- **The way to the browser server and to the app is our own code** and not the MCP library's. The library starts a server through `cmd.exe`, which spoils arguments and stands between BrowserAI and the process it has to own, and its typed answers drop what they do not know.
- **The newest .NET that is released, also one with short support.** The program carries its .NET with it, so its support ends with our next release and not with Microsoft's date.
- **`docs/` is for whoever uses BrowserAI, and `internals/` for whoever builds it.** A page for users says what is so and links to nothing in `internals/`.
