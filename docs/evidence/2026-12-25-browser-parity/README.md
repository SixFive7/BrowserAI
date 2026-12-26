<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-25 - what a server and a page can tell between BrowserAI's browser and a plainly started one

**Runs of [the rig](../../probes/2026-12-25-browser-parity/README.md)** between 2026-12-25 23:15Z and 2026-12-26
07:19Z, against a BrowserAI published from `79f23a48` with `@playwright/mcp` **0.0.88**,
`playwright-core` **1.67.0-alpha-2026-12-17**, Chrome for Testing **160.0.8195.19**
(`chromium-1259`), Playwright's `firefox-1588`, a copy of an installed Firefox **162.0.2** and
node **v26.15.1**, on Windows 11 Pro 10.0.26300. Every browser ran on a desktop that was never on
the screen, with a new profile, one at a time, and the programs ran from copies under a scratch
data root. The machine was busy with other programs during all of them.

Cited by [the kb](../../../kb/chromium/fingerprinting.md#what-a-server-and-a-page-can-tell-between-browserais-browser-and-the-same-browser-started-plainly----measured-2026-12-25), [what `--enable-automation` changes](../../../kb/playwright/configuration.md#what---enable-automation-changes-that-a-page-or-a-server-can-see----measured-2026-09-24)
and [re-verification rows 152 and 239](../../../kb/re-verification.md).

## What is here

One JSON file per browser start: `groups` is what the page read, `requests` the request headers in
the order they came, `hellos` each TLS hello, `http2` the opening frames of an arm that accepted the
rig's certificate, `again` the second start on the same profile, `outcome` how the arm went.

| Folder | What it is |
|---|---|
| `par4/` | Chromium, two rounds: `chromium-plain` and `chromium-window`, and one of `chromium-hidden`. The kb's Chromium table is read from it |
| `par3/` | Chromium, one cause taken out at a time: `chromium-plain-no-trials` is a plain start with `--disable-field-trial-config`; `chromium-window-child` the payload's own child with a session's config, `-no-context` that config without `contextOptions`, `-no-automation` without `--enable-automation`; and the two arms that read HTTP/2 |
| `par2/` | Firefox: Playwright's build plainly and through sessions with a window and without, two rounds each, and the copy of the installed one plainly |
| `par5/` | HTTP/2 of a Firefox session, and twenty-one pages of one session of each family for the language |
| `par6/` | Chromium from the timed run of `visible.py`, a third round, taken with 6.7 GB of memory left for the machine to hand out: the same differences. In `chromium-window-1` `identity` holds the browser's own language and zone and `later` the session's: `identity` is of the tab the resume brought back, as said below |
| `par7/` | Sessions and the tabs a resume brings back, kept apart: two rounds of a session with a window and one of a hidden one per family, a plain start of each, and `chromium-window-resumes`, `chromium-window-resumes-lang` and `firefox-window-resumes`, one session closed and resumed or one profile restarted again and again. `atStart` is what the page's first script read, `restored` what each page brought back read, and `times` how old a page was, in milliseconds, when it sent each group |
| `par8/` | The same session and profile over a page the browser may not keep, `chromium-window-resumes-asked`, and with `--accept-lang` alone, `chromium-window-resumes-accept`. `outcome.asked` is the `Accept-Language` of each request, the first page's and then one per tab brought back |
| `par9/` | After the change of 2026-12-26, a BrowserAI that gives Chromium the session's language with `--accept-lang` and converts the machine's zone with its region: two rounds of a Chromium session with a window, a hidden one and a Firefox one, and `chromium-window-resumes` and `chromium-window-resumes-asked` again |
| `par1/` | Two files of the first run, for two readings alone: the other Chromium session whose `identity` holds another language than its request carried, and the plain Firefox's canvas. ⚠️ **Its Chromium JA4 is not to be used**: the rig still counted a reserved value Chromium puts among its signature algorithms, which is new for every connection |
| `row152/` | `compared.json`: the arms of row 152 pair by pair, and against those of 2026-10-04. The two that start Chrome with nothing driving it were not read within their 45 s |

`names.json` holds the lists of global names, keyed by the digest that stands for each in the runs.

## What to know when reading it

- ⚠️ **In `par1/` to `par6/` the first groups of a session are those of the tab the resume brought back**,
  `identity` and `surface` at least and in Firefox as far as `storage` at times: the rig still wrote
  them over what the first page had sent. `par7/` keeps the two apart, and against it no reading of the kb's tables changed.
- In `par7/` the list of names on `window` is one longer than in the others: the rig's own `atStart`.
- One emoji of the canvas drawing was changed between `par5/` and `par6/`, so their canvas digests
  are not compared with each other.
- `chromium-plain-1` of `par4` never answered the reading of a tab that is not in front, and
  `chromium-plain-2` has no second start, because its first did not close in time; every other
  reading of the two is complete.
- `chromium-plain-no-trials-1` read its page while its window was not shown yet, so its window
  sizes and frame count say nothing, and its Back reading did not arrive.
- `firefox-window-1` of `par2` counts one visit in its storage, because that group too is of the tab
  brought back. `firefox-hidden-1` ran out of the 5 s its third-party frame was given.
- `audio.channels` is the sound device of the moment: 8 in `par2/` and `par4/`, 2 in `par3/` and `par5/`.

## What was changed and what was left out

- `%USERPROFILE%` stands for the home folder, `<tree>`, `<scratch>` and `<repository>` for the
  folders the run worked in, and `<region locale>`, `<region language>`, `<zone, world>`, `<zone, region>`,
  `<interface language list>`, `<GPU>` and `<this network>` for what the machine gave.
- The list of fonts found is a count and a digest, and a date and a number in the machine's own
  form are named by the locale they are in.
- `originals.sha256` holds the digest of each file as the run wrote it, and `left-out.sha256` those
  of the process, event and window logs that are not here, and of row 152's single arms.
