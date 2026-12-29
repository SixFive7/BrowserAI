<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../README.md) / [Internals](README.md)

# What comes with BrowserAI

This page names what others made that BrowserAI ships or downloads, with its licence and what we owe for it, for anybody who adds, updates or removes such a part.

It also says how BrowserAI's own licence is written in the source files.

## Third-party components

The licence of BrowserAI covers our own code and documentation. What is listed here keeps its own terms.

We owe something only for what we hand out ourselves. That is why no browser is in the installer: each user's machine downloads it from Playwright's own server, and we give out no copy.

**What BrowserAI ships.** The versions of the payload are in `upstream/payload/package-lock.json` and `payload/payload.json`, those of the libraries in `src/BrowserAI/packages.lock.json`.

| Part | Licence | How it reaches the user | What we do for its licence |
|---|---|---|---|
| `@playwright/mcp` | Apache-2.0 | `payload\mcp\node_modules` | Ship the folder as npm lays it down, with the package's `LICENSE` in it. Change nothing in it |
| `playwright`, `playwright-core` | Apache-2.0 | The same folder | The same. Each also brings a `NOTICE` and a `ThirdPartyNotices.txt`, which have to stay |
| Node.js | MIT, and the licences of OpenSSL, ICU, V8, zlib, c-ares and others | `payload\node\node.exe` | Ship Node's whole `LICENSE` beside it |
| RegisterAI | `LicenseRef-RegisterAI-FSL-1.1-MIT-5yr`, by the author of BrowserAI | `payload\registerai\RegisterAI.exe` | Nothing more: the program prints its licence with `RegisterAI.exe license` |
| Velopack | MIT | Compiled into `BrowserAI.exe`, and `Update.exe` | Its text is in `THIRD-PARTY-NOTICES.txt` |
| `ModelContextProtocol`, `ModelContextProtocol.Core` | Apache-2.0; MIT for what its authors have not relicensed, CC-BY-4.0 for its documentation | Compiled into `BrowserAI.exe` | The library's whole licence file is in `THIRD-PARTY-NOTICES.txt` |
| .NET and ASP.NET Core, with the `Microsoft.Extensions` libraries | MIT, and the licences of what they hold of others: zlib-ng, Brotli, zstd and more | Compiled into `BrowserAI.exe`, and `aspnetcorev2_inprocess.dll` beside it | A publish copies `LICENSE.txt` and `THIRD-PARTY-NOTICES.txt` of the two packages it compiles into `notices\Microsoft.NETCore.App` and `notices\Microsoft.AspNetCore.App`, so a new version brings its own. The `Microsoft.Extensions` package from NuGet is in our `THIRD-PARTY-NOTICES.txt` |
| SQLite | Public domain | Its source is in `third-party/sqlite` and is compiled into `BrowserAI.exe` | Nothing is owed. The files keep their own heads |

A library that is compiled in leaves no file of its own in the install, so its licence reaches nobody unless we put it in [`THIRD-PARTY-NOTICES.txt`](../THIRD-PARTY-NOTICES.txt). That file ships beside the program. It also says that BrowserAI is not tied to or backed by the owners of the names Playwright, Chrome, Chromium, Firefox and Node.js. This is needed because the names of Playwright's tools are part of what BrowserAI offers.

**What the user's machine downloads.** We owe nothing for these as long as they are not in the installer. They land in the folder `browsers` of the data root.

| Part | Licence | Where its terms are |
|---|---|---|
| `chromium` 1259 (160.0.8195.19) | Google's terms for Chrome: this is Chrome for Testing, not the open-source Chromium | No licence file. `ABOUT` in the browser's folder names the terms |
| `firefox` 1588 (162.0) | MPL-2.0, and others for parts of it | No licence file on the disk. They are inside `omni.ja`, and `about:license` shows them |
| `ffmpeg` 1013 | LGPL-2.1 | `COPYING.LGPLv2.1` in its folder. It runs as a program of its own |
| `winldd` 1007 | None stated | No licence file |

Do not put a browser into the installer without settling these first: Google gives no open licence for its build, `winldd` has none at all, and `ffmpeg` would ask us to offer its source.

**What holds this page to the truth** is `ThirdPartyNoticeTests`. It fails when:

- a package of the payload is not named here, or a browser's number here is not the one that is downloaded;
- the notices file misses a `Microsoft.Extensions` package, or gives another version of Velopack or the MCP library than the one compiled in;
- a package in a lock file under `src/` is neither a library with its licence in the notices file nor in the test's list of build tools;
- the payload holds an npm package that its lock file does not name, or one without a licence file;
- a licence file is not in the published folder or in the packed release.

It does not read whether a licence named here is the one in the package. Whoever adds a library or takes a new version looks at that: [the upstream review](upstream-review.md).

## Our own licence in the source files

The terms are in [`LICENSE`](../LICENSE). They differ from the standard FSL, so the identifier is always `LicenseRef-BrowserAI-FSL-1.1-MIT-5yr` and never `FSL-1.1-MIT`.

Each source file starts with two lines, `SPDX-FileCopyrightText` and `SPDX-License-Identifier`, so that a file copied out of the repository still says under what licence it is. `HouseRuleTests.EverySourceFileCarriesTheTwoLineSpdxHeader` holds this.

- A JSON file has no comments, so it carries the same as data where a key can be added, such as `_license` in `upstream/upstream-review.json`.
- A file of others keeps its own head and does not get ours.

---

[All of internals](README.md)
