<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-28 - a person's own Firefox and Chrome beside a plain start and a session

**One run of [the rig of 2026-12-25](../../probes/2026-12-25-browser-parity/README.md) on a screen**, from
00:46 to 00:50Z on 2026-12-28, with the go of the person whose browsers they are. The installed Firefox
**162.0.2** and Chrome **159.0.8154.113**, each on that person's own profile, opened the rig's page
once through `own.mjs`, with the window in front. Right after it `visible.py` opened, on the same
screen and one at a time, Chrome for Testing **160.0.8195.19** (`chromium-1259`) and Playwright's
`firefox-1588` plainly with a new profile, and the same two through a BrowserAI published from
`143861bf`, with a window. `@playwright/mcp` **0.0.88**, Windows 10.0.26300.10253.

⚠️ **One reading of each browser.** A reading that varies by itself cannot be told here from one that
differs for a reason. The runs of 2026-12-25 and 26, which had two rounds, say which vary: the digest
of Firefox's PNG, the frame count and the age of the page (`metrics: at`).

Cited by [the kb](../../../kb/chromium/fingerprinting.md#against-a-persons-own-firefox-and-chrome----measured-2026-12-28)
and [re-verification rows 152 and 239](../../../kb/re-verification.md).

## What is here

| File | What it is |
|---|---|
| `own-against-both.txt` | `compare.py --counts-only` over the person's browser and the session's, and over the person's and the plain start's, for both families: per channel how many readings were the same and the name of each that was not |
| `plain-against-session.txt` | The same over the plain start and the session of this run |
| `by-cause.txt` | The two files put together: per reading that differs, which of the three browsers stands alone |
| `row152.json` | Row 152's two arms through BrowserAI on the visible desktop, with and without `--enable-automation`, compared with each other and with those of 2026-10-04 |

## What to know when reading it

- **Of the person's own browsers nothing is here but *the same* or *different***, and no value, font, setting
  or language of theirs was read for this record.
- **Not read of them**: the HTTP/2 opening, a tab that is not in front, and a second start. The 400 address
  changes were not asked, because each can stay behind as a line of their history.
- **The Chrome is one major version older than the session's Chromium** and is Google's build, so a reading
  that names a version or a brand differs for that reason alone.
- **`permissions`: seven of the twenty that differ in Chromium** (`accelerometer`, `background-sync`,
  `clipboard-write`, `gyroscope`, `magnetometer`, `payment-handler` and `screen-wake-lock`) were
  measured before the change of that day that grants them to a session's pages.
- `tls: http2` of the plain Firefox differs from both others because of the rig: only that start was
  given a profile that accepts the rig's certificate, so only it answered the HTTP/2 listener.

## What was left out

- **The readings of the person's browsers**, which stay out of every record.
- **The values of the plain start and of the session.** Beside the list of what was the same they would spell
  out some of the person's.
