<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-28 - a step back from 2.1.0's browsers to 2.0.0's, and what a profile keeps

**60 runs of [the rig](../../probes/2026-12-28-step-back/README.md), 272 browser starts, one browser at a
time**, between 06:53 and 08:47Z on 2026-12-28, on a desktop without a screen. Windows 11 Pro
**10.0.26300**. In each run one new profile is opened by the browser of 2.0.0, then by the one of 2.1.0,
then by the one of 2.0.0 again and by the one of 2.1.0 again, and every start reads what the starts before
it had stored. BrowserAI, Playwright and Node were not in these runs: the browsers were started with
the arguments BrowserAI and Playwright give them.

| | Old, of 2.0.0 | New, of 2.1.0 |
|---|---|---|
| Firefox | 156.0, build 20260927184314 (`firefox-1553`) | 162.0, build 20261215195003 (`firefox-1588`) |
| Chrome for Testing | 155.0.8059.12 (`chromium-1247`) | 160.0.8195.19 (`chromium-1259`) |
| Playwright whose switches were used | 1.64.0-alpha-1790635538000 | 1.67.0-alpha-2026-12-17 |

⚠️ **The measuring PC counts as managed in Chromium's eyes, because a work account is added to Windows.**
What Chromium does on a PC that does not count as managed was not measured there; the switch of arm 7c leads
to the same branch in the source.

Cited by
[the kb on a step back](../../../kb/chromium/profiles.md#what-a-step-back-to-an-older-browser-does-to-a-profile----measured-2026-12-28)
and two rows of [the hazard index](../../../HAZARDS.md#hazard-index).

## What is here

| File | What it is |
|---|---|
| `outcomes.txt` | One line for each of the 256 starts of the 56 runs with four sites |
| `outcomes-first-setup.txt` | The same for the 16 starts of the first four runs, which had two sites |
| `originals.sha256` | The digest of each run's own file, one line of JSON per event, 4.3 MB in 61 files. They were too large to keep; `read.py` of the rig made both lists from them. The 61st, `raw-first-setup/F3again-1.jsonl`, is a run that was stopped in its first start, when the two sites made way for four |

**How to read a line.** The run, the number of the start, which browser, and how it ended; then for each
site what came back at that start. `last` is a lasting cookie, `sess` a session cookie, `ls` local storage,
`idb` IndexedDB and `cache` the Cache API, and the numbers are the starts whose data are there. `-` is nothing and
`ERROR` an error from the browser. A site that is not named was left alone in that start. `exit 33` with
`RELAUNCHED ITSELF` is the first process ending with that code; over the pipe nothing took its place.
`BOX` is Firefox's message box and `DIALOG` its dialog.

| Site | Uses the Cache API | Opened when the new browser runs first |
|---|---|---|
| A, `127.0.0.1` | no | yes |
| B, `localhost` | no | no |
| C, `c.localhost` | yes | yes |
| D, `d.localhost` | yes | no |

## The arms

"Everything" is both kinds of cookies, local storage, IndexedDB and the Cache API.

| Arm | Runs | In the old browser after the step back | In the new browser again |
|---|---|---|---|
| 1. Firefox, nothing changed (`F1`, `F1h`) | 3 hidden, 1 with a window | Does not open. Hidden: a message box, "This profile was last used with a newer version of this application. Please create a new profile.", until it was closed. With a window: the dialog "You've launched an older version of Firefox", still up when the run ended it after 90 s. No page was asked for | Everything there |
| 2. Firefox, `MOZ_ALLOW_DOWNGRADE=1` for the old one (`F2`) | 3, and 2 in the first set-up | Opens, with all cookies. A site that uses the Cache API has lost its local storage, IndexedDB and cache, also when the new browser never opened it. Of the other sites local storage is there, and IndexedDB gives an error where the new browser opened the site | What was deleted stays gone; the IndexedDB that gave an error is whole |
| 3. Firefox, `compatibility.ini` removed after the new one (`F3`, `F3quiet`) | 3, 2 with site D left closed, 1 in the first set-up | As arm 2 | As arm 2 |
| 3a. As 3, and the new one opens it once more after the removal (`F3again`) | 2 | As arm 2 | The new one had everything before that step back, and was not started after it |
| 3b. As 3, and each site's `cache` folder removed too (`F3cache`) | 2 | Opens, with all cookies and all local storage. IndexedDB gives an error where the new browser opened the site | Only the caches are gone |
| 3c. As 3, with the new one killed and not closed (`F3up`, `F3up2`, `F3late`) | 7 | Opens, with its cookies. A site that uses the Cache API gives an error for local storage, IndexedDB and cache, also at a second start | Nothing deleted |
| 5. Chromium as it is (`C5`, `C5pipe`, `C5h`, `C8none`) | 3 over a port, 2 over the pipe, 1 with a window, 2 with an older copy in the profile | Everything gone, for every site. The first start ends after 1 to 2 s with exit code 33 | The old data stay gone |
| 7a. `Last Version` removed before the new one starts (`C7before`) | 2 | Everything there | Everything there |
| 7b. `Last Version` removed after the new one ended (`C7after`) | 2 | Everything there | Everything there |
| 7. Both (`C7both`, `C7h`) | 2 hidden, 1 with a window | Everything there | Everything there |
| 7c. `--user-data-migrated` for the new one (`C7switch`, `C9pipe`, `C9h`, `C9kill`) | 2 over a port, 2 over the pipe, 1 with a window, 2 killed | Everything there | Everything there |
| 7d. `Last Version` removed while the new one is up, which is then killed (`C7up`) | 2 | Everything there but the cookies of the last seconds, which the kill lost | The same |
| 8. An older copy (154) in the profile, and 7a or 7c alone (`C8before`, `C8switch`) | 2 and 2 | Everything gone, as in 5 | The old data stay gone |
| 8a. The same with 7a and 7b together (`C8both`) | 2 | Everything there | Everything there |
| 8b. The same with 7a or 7c, and the folder `Snapshots` removed before the new one starts (`C8snap`, `C9snap`) | 2 and 2 | Everything there | Everything there |

In every arm in which Chromium kept the profile (7, 7a to 7d, 8a, 8b) the typed form data were emptied: one row
was put into `Web Data`, and none was there after the step back. The lists do not show that; it was read
from the profile's own files at each end.

## What to know when reading it

- **The sites went before anything asked for them.** In all ten runs of arms 2, 3 and 3a with four sites the
  folders of C and D were gone 1.7 to 5.0 s after the old Firefox started, before its first page was
  asked for. In `F3quiet` nobody opened D, and it reads nothing at the last start.
- **The first set-up had two sites and both used the Cache API**, so everything but the cookies looked lost.
  The four sites came after it, to tell the causes apart.
- **The older copy of arm 8 was made by Chromium 155 itself**, after `Last Version` had been set to 154.0.0.0 by hand.
  No Chromium 154 was run.
- **A killed browser loses its last seconds.** In `C7up`, `F3up` and `F3up2` part of what the killed start had
  stored is missing for that reason and not because of the step back; `F3late` and `C9kill` waited 25 and
  35 s first and kept it.
- **Two starts of the old browser at the most** were made on the newer profile.
- **No window of a measured browser was on the visible desktop** at any of the 272 starts, by the watch
  that looked for one.
- Why Firefox 156 answers with errors after a killed 162, and deletes after a closed one, was not found.

## What was changed and what was left out

- The user's name and the paths of the PC stand in none of the files.
- Not kept: the profiles, the browsers' error output, the lists of windows and processes, and the four copies of
  the browsers.
