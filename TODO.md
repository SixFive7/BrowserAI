<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# TODO

Central work list for BrowserAI. One file, so nothing survives only as a comment
somewhere.

**What belongs here:** work settled in intent but not yet done.

**What does not:** open design questions and known hazards. Those live in
[`DECISIONS.md`](internals/DECISIONS.md) under [Open design decisions](internals/DECISIONS.md#open-design-decisions), and in the
[hazard index](internals/HAZARDS.md#hazard-index). An item moves here once the decision
behind it is made, and is **deleted** when it is done -- `git log` is the record of
what was done; this file is the record of what is not.

**Format:** `- [ ] **Title.** Why it matters, then what to actually do.` A claim
about an external source needs the date and version it was true at.

---

## The zoom-out, and the work waiting on it

Written 2026-09-25 as the tree the maintainer asked for before a compaction --
*"Before you do give me the durably saved todo tree."* -- and rewritten
2026-10-03 once he had answered it. Every question the zoom-out raised is
settled in [`DECISIONS.md`](internals/DECISIONS.md#the-zoom-out-of-2026-09-25-and-what-followed-it)
and the three sections after it, each row with his words; this is the work
those decisions set, and the little that is still his to choose. The session's
record is its [ledger](internals/ledger/2026-09-24-development-session.md).

### Decided, and the work that follows

- [x] **What a client's exit costs a session, Q356: the arm that proves it.** Built
      2026-10-03 in `9a1b921`: Chromium's
      `--enable-aggressive-domstorage-flushing` on every launch, and at the end
      of the server's input a `browser_close` on every live session at once,
      bounded at 1 s, before the rest of the shutdown (*a minute since
      2026-10-04, D4.2, which the client's own kill still cuts short*). Not built: an arm that
      kills the server the way Claude Code does and reads the profile back,
      which the build judged a timing test. **What to do:** decide
      whether a kill-and-read-back arm can be written as a hang detector, and
      build it if it can; the process outside the client's tree, direction (c),
      is not built by decision. *Corrected 2026-10-03 by addition (previously
      "is not built by decision"): the maintainer reversed it the same day,
      Q366 b, and (c) is built, see the next item. In an install the client's
      kill reaches no browser now, so the arm is owed for a server that serves
      its client itself, which is every build that is not installed.*
      **Closed 2026-12-26: the arm can be a hang detector, and it is built.** The half the
      sentence above left owed has no subject since 2026-10-08, because a build that is not
      installed serves nothing itself
      ([D11](internals/design/one-binary/README.md#d11-how-a-build-that-is-not-installed-gets-a-background)):
      every client ends a relay, which holds no session, and the browser is the background's
      ([S](internals/design/one-binary/README.md#s-the-background-is-resident)). So no close races
      the kill any more, and the arm waits for events and asserts no speed.
      `BackgroundProcessTests.HoweverAClientEndsItsServerTheSessionsBrowserPageAndProfileAreAsTheyWere`
      ends the relay in three ways: a tree kill with its input still open, the end of its
      input, and its job's termination. Each time it finds the same browser process, the
      value the first client left in the page's own memory and one load of the page, and then,
      through a close and a reopen, the cookie and the `localStorage` entry written in the
      last call before the end, and a cookie the next client set in the call before the close,
      which only a clean close has on disk. It was watched red four times: against a
      background that closes the browser of a client that went, against one that loads
      the page again in the same browser, which the arms before it could not see, against
      one that loads it once more in a second tab, and against a close that kills the
      browser it should close.
- [x] **Option c, Q366 b and Q364: what the build of 2026-10-03 leaves.** Built
      by option c: the coordinator starts a session host in a kill-on-close job of
      its own, and the server a client starts relays its stdio to it, so a
      session outlives its client; see
      [the design](internals/design/coordinator-owned-browsers/README.md). **What to
      do:** an arm through a real logon task and a real client, which installs
      a test pack, lets an installed server reach its host through the task,
      ends that server the way each client does and finds the session as it was
      left, once it is decided whether the real-installer arms may start a
      coordinator through the scheduler; a measurement of that cold path and of
      the first request a Codex thread sends, which the hazard row on Codex's
      one-second grace asks for; and the launch levers the durability
      research recommends, once the maintainer has answered Q376 to Q378, in
      `BrowserConfiguration`, which every session child the host starts is
      launched with. The coordinator stays while a tab is open or its host runs,
      whichever is longer. *Corrected 2026-10-04 by addition: the levers are
      answered and done, Q376 a built, Q377 e and Q378 a needing no code, see
      [DECISIONS](internals/DECISIONS.md#the-zoom-out-of-2026-09-25-and-what-followed-it).*
      **Closed 2026-12-26: the arm is built and the measurement is taken.** Three demands
      of the text above lost their subject on 2026-10-08: the server a client starts is a relay, which starts nothing and never asks for the task, and the
      background is resident, so neither a tab nor a session decides how long it stays
      ([S](internals/design/one-binary/README.md#s-the-background-is-resident)); and the
      real-installer arms may start a background through the scheduler, by D14 b
      ([D14](internals/design/one-binary/README.md#d14-the-real-scheduler-test-inside-the-suite-or-a-rig)).
      `RealInstallerTests.ASessionGoesFromOneRealClientToTheNextWithItsPageStillLoaded`
      installs the suite's pack, runs its sign-in task and hands one session from a real
      Claude Code that finishes to a real Codex that is closed, to a Claude Code killed in
      the middle of a turn and to a Codex that is killed, each through the server the install
      registered, and each finds in the page's own memory the value the one before it left.
      The first call of a client that starts at the same moment as the background was
      answered 189 to 209 ms after the sign-in task was asked for (*corrected 2026-12-27,
      previously 601 to 611 ms, which was the first run of that day, before the relay looked
      every 100 ms*), and a Codex thread's first
      request carried BrowserAI's tools 24 of 24 times, by
      [the measurement](internals/kb/playwright/provisioning-and-timings.md#from-the-sign-in-task-to-the-first-answered-call----measured-2026-12-26);
      what the figures mean is in the hazard row. The machine was in use while they were
      taken, which stands beside each of them.
- [x] **The browser tab, Q315 a: what is left.** Built on 2026-10-03, in
      `src/BrowserAI.App/Page/`: the listener, its gate and its token, the
      coordinator's minute, the newest tab winning, the status page with its
      update and registration sections, the sessions page, the `--sessions` entry
      point, and registration for both clients through RegisterAI;
      the configuration window is deleted, which closed the link-hole row in
      [the hazard index](internals/HAZARDS.md#hazard-index) and is what Q319 b held a
      release for. **What is left**: whether Chromium closes the tab a real Start
      Menu click opened, once a newer one replaces it, which no run here can
      open. ✅ **Measured 2026-12-26 through the same hand-over a Start Menu click
      ends in: it does, as long as no link in that tab was followed, and nothing
      of this item is left**; the last paragraph of this item says how.
      *Corrected 2026-12-26 (previously also "and the trace viewer link on
      the sessions page (Q317 c)"), when the link was built.* *Corrected
      2026-12-25 (previously also "a look at the folder picker's focus on the
      real desktop"), when the picker went with the setup in one project,
      [235](internals/DECISIONS.md#the-setup-in-one-project-removed-decided-2026-12-25).* *Added 2026-10-04:
      a close for one session the host keeps, from the sessions page, for which
      the host has no verb; the page offers none for the host itself.*
      ✅ *Closed 2026-12-25, this part: no close is built. The maintainer's
      *"17 a"* of 2026-10-10 took every close off the page, and he answered the
      question again on 2026-12-25 the same way, *"243\*"*
      ([DECISIONS](internals/DECISIONS.md#the-update-lane-the-sessions-that-hold-it-and-the-second-client)).*
      ✅ *Built 2026-12-25, this part: the trace viewer link. A Chromium trace in
      a session's panel opens in Playwright's own viewer in a new tab, served by
      `TraceViewers` in `src/BrowserAI.App/Page/` from the payload's files and
      from the trace's own folder alone. `TraceViewerTests` holds it, in Chromium
      and in Firefox, and
      [the kb](internals/kb/playwright/tools-and-artifacts.md) says what was measured
      first.*
      **The check as it was prepared on 2026-12-26: three clicks by a person.**
      *Corrected later that day (previously "The one check left, prepared
      2026-12-26: three clicks by a person."): the measurement in the last
      paragraph took its place, and nobody has to make it.* The page asks to
      close and says a sentence when the browser refuses, and `v2.0.0` does the
      same, so an installed 2.0.0 can answer it. In Firefox a replaced tab closed
      both ways the suite opens one
      ([kb](internals/kb/windows/loopback-page.md#the-page-in-two-real-browsers----measured-2026-10-03)).
      1. *Before*: Chrome, Edge or another Chromium browser is Windows' default
         browser, and no BrowserAI tab is open.
      2. *First click*: open **BrowserAI** from the Start Menu, and touch nothing
         in the tab.
      3. *Second click*: open **BrowserAI** from the Start Menu again. **One
         BrowserAI tab left** means Chromium closes the tab a real start opened.
         **Two tabs**, the older one saying *A newer BrowserAI tab replaced this
         one, and this one has stopped. You can close it.*, means it refuses,
         which Q337 a accepts. No code changes either way.
      4. *Third click*: in the newest tab open one card, such as the
         conversations, then open **BrowserAI** from the Start Menu once more.
         The tab whose card was opened is expected to stay, with that sentence.
         If the maintainer wants that tab to close as well, the page's own links
         would have to replace the tab's history entry (`location.replace`) and
         not add one, which takes away the browser's Back button on BrowserAI's
         page: a choice for him, and the only change the check can lead to.

      *Read beforehand on 2026-12-26, without a window, in both provisioned
      Chromiums*: a tab that the browser's own command line opened closed in all
      six rounds that left it alone, and stayed in all six that had followed one
      of its links ([kb](internals/kb/windows/loopback-page.md#the-page-in-two-real-browsers----measured-2026-10-03),
      [rig](internals/probes/2026-12-25-replaced-tab/README.md)). So one tab after the
      second click and two after the third are what is expected. What only the
      clicks show is a tab that a start hands to a browser already running.

      ✅ **Closed 2026-12-26, measured 2026-12-26 through the same hand-over a
      Start Menu click ends in.** Windows ends the click in the default browser's
      registered command, and a browser that is already running takes the address
      over from that second start. Made on scratch profiles, with windows on a
      desktop nobody sees: the older tab closed every time it had been left alone,
      14 of 14 in each provisioned Chromium and 8 of 8 in the provisioned Firefox,
      and stayed every time one of its links had been followed, 14 of 14, 14 of 14
      and 8 of 8 ([kb](internals/kb/windows/loopback-page.md#the-page-in-two-real-browsers----measured-2026-10-03),
      [evidence](internals/evidence/2026-12-26-replaced-tab/README.md)). So one tab
      after the second click and two after the third are still what is expected.
      **What was not seen**: Windows' own step from the click to that command, and
      a Chrome, Edge or Firefox a person installed.
- [x] **Phase 3, the toast, Q254 with Q339.** Its *Review* opens a new tab the
      way a Start Menu click does, through the COM activator of the toast's
      design. **What to do:** build it after the tab, against
      [`internals/design/toast-2026-09-24`](internals/design/toast-2026-09-24/README.md).
      The entry point exists since 2026-10-03: `BrowserAI.exe --sessions` is a
      person's start that opens a tab on the sessions page.
      ✅ **Done 2026-12-25 by a reading of each requirement against the code: the
      toasts are in the tree since 2026-10-08, and nothing of this item was
      left.** They are the four of the maintainer's T, which replaced *Review*
      and *Ask me later*
      ([DECISIONS](internals/DECISIONS.md#the-update-lane-the-sessions-that-hold-it-and-the-second-client)):
      `UpdateToastContent`, `UpdateToasts` and `ToastActivation` in
      `src/BrowserAI.Core/Updates/`, over the COM activator this item names. What
      Q339 asked of *Review*, a new tab the way a Start Menu click opens one,
      holds for the two buttons that open a page, **Install now** with `--update`
      and **Changelog** with `--changelog`, which
      `ToastPageStartTests.EachToastPageIsAPersonsStartForAPageOfItsOwn` and
      `ToastActivationTests.AClickOpensItsPageOrRemembersTheWaitAndNothingElse`
      hold.

- [x] **BrowserAI and everything around the browsers it drives runs at low priority**, the
      maintainer's requirement of 2026-12-25, quoted in
      [the decision](internals/DECISIONS.md#browserai-and-everything-around-its-browsers-run-at-low-priority-decided-2026-12-25).
      ✅ **Done 2026-12-26**: Below Normal processor priority on every machine, by BrowserAI's own
      doing, whatever the program that starts it has, and Low disk priority as well for the
      browsers with their Node and for the downloads; and what it only opens for the person stays
      at Normal, as do the installer's hooks, an update's included. `LowPriorityTests` reads every
      process of a background and of two clients' servers, with Chromium and Firefox open, and was
      seen red against the build before it. **For his review**, the build's choices: the level,
      with the disk's half for the browsers and the downloads alone, the hooks that keep Normal, a
      person's start that ends a background only after 150 s, says after 10 s that it waits and
      says so when no page came, the sign-in task that keeps priority 5, and a job that is made
      without the limit, with a warning, where a Windows refuses it. **Not measured**: how much
      longer a start takes on a machine that is full, which only a machine under load can show, and
      a browser's whole first start at Low.
      ✅ *Added 2026-12-28 by addition:* the level is his now, 246 b, in his words verbatim: *"246 b -
      the risks is not there right? As it is already async not?"* BrowserAI's own processes have Low
      disk priority as well, and what it opens for the person has Normal in both. The risk he asked
      about was there while other programs use the disk
      ([kb](internals/kb/windows/processes.md#what-low-disk-priority-does-to-the-start-of-a-clients-server----measured-2026-12-28)),
      so a client's server goes to Low once it has answered its first tool list, or 30 s after its
      start. **He was asked again** with the measurement, and answered the same day, in his words
      verbatim: *"246\*"*, which takes that with the server's processor priority behind the list as
      well: a client's server lowers nothing until it has shown its tools, and everything else is low
      from its first moment ([decided](internals/DECISIONS.md#browserai-and-everything-around-its-browsers-run-at-low-priority-decided-2026-12-25)). On a machine whose processors are all taken a server passes a client's first wait at
      either disk priority, 4 of 12 starts as it is built, and none of 12 did with its processor
      priority left alone until the list.

### Still open, and the maintainer's to choose

- [x] **The Q371 work's choices inside his rules, for his review.** *Closed 2026-12-28: he
      decided all of them as 239.1 to 239.4
      ([decided](internals/DECISIONS.md#the-builds-older-choices-put-to-him-decided-2026-12-28)), and what
      239.2 and 239.3 changed is built. What follows is the box as it stood.* A bare resume
      with no browser up is now the no-op; a `purpose` passed with a no-op resume
      is still appended; a catch_up `why` on a session another BrowserAI holds
      goes to this BrowserAI's own log; catch_up names ten files of a kind by
      path and counts the rest; and which kinds catch_up labels PLAINTEXT
      CREDENTIALS, the ones that hold what the session typed or sent, and which
      SENSITIVE, the ones that hold what a page showed, logged or served.
      *Narrowed 2026-10-04 by his answers of that day: the texts are approved
      (1 a), a refusal names every tool (2 b), settings are applied when no
      browser has started (3 a), and catch_up names every sensitive file (4 a).*
      **What to do:** put each to him with its texts
      and record the answer in `DECISIONS.md`.
- [x] **The two reports to the Microsoft Security Response Center (Q358).**
      One for the dashboard WebSocket's missing `Origin` check, one for
      `--host` switching its `Host` check off; prepared and not sent. **What to
      do:** his review, then sending is his act.
      ✅ **Both were sent on 2026-10-03**, which this box did not say until 2026-12-25; two
      [WATCH items](#upstream-asks) wait for the answers.
- [x] **The three reports Q356 drafted**, to Claude Code, Codex and
      `@playwright/mcp`, none posted. **What to do:** his review; posting under
      his name needs his word, as Q357 did.
      ✅ **All three were posted on 2026-10-03**, which this box did not say until 2026-12-25:
      [anthropics/claude-code#99238](https://github.com/anthropics/claude-code/issues/99238),
      [a comment on openai/codex#48524](https://github.com/openai/codex/issues/48524#issuecomment-5969839400) and
      [microsoft/playwright#43098](https://github.com/microsoft/playwright/issues/43098). The first and
      the third were closed as fixed upstream and their [watches](#upstream-asks) ended on
      2026-11-17; the comment is still watched.
- [x] **The night's own decisions, for his review.** ✅ **Decided 2026-12-28**, 240
      ([row](internals/DECISIONS.md#the-builds-older-choices-put-to-him-decided-2026-12-28)). Q356's second half --
      (c) not built, and whether the 30-second Chromium cookie window under a
      hard kill matters enough to revisit it -- and the choices the coordinator
      core's writer made inside the design, which its rows in `DECISIONS.md`
      name. **What to do:** walk him through them and record each answer.
      *Corrected 2026-10-03 by addition: (c) is built since Q366 b, and its own
      choices are the next item.*
- [x] **Option c's decisions taken for review.** ✅ **Decided 2026-12-28**, 240
      ([row](internals/DECISIONS.md#the-builds-older-choices-put-to-him-decided-2026-12-28)). The ones
      [the design](internals/design/coordinator-owned-browsers/README.md#decisions-taken-for-review)
      numbers, and one question the build left open: whether a
      session the host kept for a client that went should hold an update the way
      a connected client's does, where today the update closes its browser.
      **What to do:** walk him through them and record each answer.
- [x] **The build's choices on slow calls, for his review.** *Added 2026-12-28.* What he decided, 250
      and 269, is built; what the build chose inside it stands in the rows of
      [the decision](internals/DECISIONS.md#a-call-that-takes-longer-than-45-seconds-decided-2026-12-28) that say so:
      what BrowserAI does its own way beside OutlookAI, a connection's first message that keeps its
      150 s, an answer that can come at 50 s, and a browser's reinstall that answers `still_running`
      like any other call. **What to do:** put them to him and record each answer.
      *Done 2026-12-28:* they were put to him as 260.15 to 260.20, he answered those he wanted otherwise
      and agreed to the rest, and what BrowserAI and OutlookAI do alike is
      [the agreement of his 267](internals/DECISIONS.md#a-call-that-takes-longer-than-45-seconds-decided-2026-12-28).

### Paused work

### Small fixes, ready once decided or scheduled

- [x] **Clearance reading 8 matches two task-name patterns only**,
      `BrowserAI.app sign-in *` and `BrowserAI.app.test *`, so a leftover
      `BrowserAI.app.test.planted` task passes unseen. *Done 2026-12-25: every task
      whose name begins `BrowserAI.app.` must be absent, and the snapshot also names a
      process left running from the suite's scratch folder and the suite's own Start
      Menu shortcut ([Testing](internals/TESTING.md#how-the-suite-is-run-detached-teed-and-the-log-polled)).*
- [x] **`SignInStepTests`' stand-ins lack the scan-visible wait** that
      `PlantedProcess` has. *Done by deletion 2026-10-08: the sign-in step and
      `SignInStepTests` are deleted with the one-binary build (S a), and the task
      starts the resident background itself.*
- [x] **The stuck Firefox launch is explained (safe mode), and four records
      predate the explanation**: re-verification row 34, the stuck-launch
      paragraph in `internals/kb/playwright/provisioning-and-timings.md`, README's sentence
      about it and the HAZARDS six-run-gate row. Each is corrected by addition.
      *Done 2026-12-25:* row 34 and the paragraph carried it since 2026-10-03, and README's
      sentence and [the gate's row](internals/HAZARDS.md#hazard-index) carry it since this day. The
      gate's row says that its own reds cannot be told apart from it any more.
- [x] **Two remarks say `firefoxUserPrefs` are written to `user.js`**, at
      `BrowserConfiguration.cs:725-731` and `FirefoxProfile.cs:87-90`; upstream
      sends them at runtime, in `Browser.enable`. *Done 2026-10-13 by the
      maintainer's 162 b, in his words verbatim: "162 b". Both remarks, and the same
      sentence in `FirefoxTests`, say now that Playwright hands the preferences over in
      `Browser.enable` once the browser has started, so one Firefox reads only as it
      starts takes effect from a profile's second launch
      ([`DECISIONS.md`](internals/DECISIONS.md#a-resumed-firefox-sessions-browser-started-by-its-resume-decided-2026-10-13)).*
- [x] **The "Residue outside the app root" item further down may already be
      answered.** T7 c built the reap on 2026-09-24 (`ad4537b`, on `master`).
      Check what the item still leaves open, then retire it with a pointer to
      what implements it.
      ✅ **Done 2026-12-21**: the item is closed where it stands, with what ended it.
- [x] **Delete the two superseded `worktree-agent-*` branches.**
      `worktree-agent-a2253a433fdfeb5ea` (`2ff706b`) and
      `worktree-agent-a3b63ac364740c938` (`6460917`) each hold one commit of
      2026-08-24 that `master` carries reworded, as `1838823` and `0d4c4fb`.
      Neither has a worktree or a remote, and both still hold the instruction
      files under their old names, so merging either would conflict. Compare
      each with its reworded twin, then `git branch -D` both.
      ✅ **Both are gone**, read 2026-12-25 with `git branch -a --list`, which names neither;
      when they went is in no record. `1838823` and `0d4c4fb` are on `master`.
      Added in 2.1.277: https://code.claude.com/docs/en/changelog#2-1-277
      Extended in 2.1.281: https://code.claude.com/docs/en/changelog#2-1-281
      Remaining differences: https://github.com/anthropics/claude-code/tree/main/mods/agents-md#where-it-still-differs-from-claudemd
- [x] **Decide whether the two hook scripts keep their UTF-8 BOM.**
      `.claude/hooks/process-identity-reminder.ps1` and
      `.claude/hooks/upstream-review-gate.ps1` are the only 2 of the 81 tracked
      `.ps1` files saved with a BOM. Their headers require it, because Windows
      PowerShell 5.x reads a BOM-less script as Windows-1252, which changes
      only bytes above 0x7F. The same headers also require an ASCII-only body,
      and both bodies are ASCII (checked 2026-09-29), so the BOM changes
      nothing today. Dropping it means rewording that header paragraph to
      require ASCII alone.
      *Done 2026-12-25: the BOM is gone, the build's choice, for his review.* Both
      headers ask for ASCII alone, and `HouseRuleTests.EveryHookScriptIsAsciiWithNoByteOrderMark`
      holds every hook script to that. Run as `.claude/settings.json` starts them, under
      Windows PowerShell 5.1.26100, both hooks print byte for byte what they printed with
      the BOM and exit 0, and stay silent for a file they ignore.
      Added in 2.1.277: https://code.claude.com/docs/en/changelog#2-1-277
      Extended in 2.1.281: https://code.claude.com/docs/en/changelog#2-1-281
      Remaining differences: https://github.com/anthropics/claude-code/tree/main/mods/agents-md#where-it-still-differs-from-claudemd
- [x] **Clean up old `.work` folders** (`.work/codex-eof-probe`, `.work/p1b`,
      `.work/q261-2026-09-24`, `.work/q295`, `.work/zoomout`): their copies and
      clones carry CLAUDE.md/AGENTS.md files. `.claude/settings.json` keeps them
      out of Claude's context (`claudeMdExcludes`), but delete what is no longer
      needed.
      *Looked through on 2026-12-25, nothing deleted:* none holds a link to another folder,
      and each of the nine git clones holds one commit of its public upstream and no change
      to it. What was worth keeping and not in the tree yet is there now: [the logs of how Codex ends a server](internals/evidence/2026-09-24-codex-eof/README.md)
      and one experiment on [the stuck Firefox launch](internals/kb/playwright/provisioning-and-timings.md).
      ✅ **Done, 2026-12-26**: all five are deleted, on the maintainer's word of 2026-12-25 and after
      a last look: no link, no process that used one, and the six reports of `zoomout` in
      `internals/evidence/`, each by its digest.
      Added in 2.1.277: https://code.claude.com/docs/en/changelog#2-1-277
      Extended in 2.1.281: https://code.claude.com/docs/en/changelog#2-1-281
      Remaining differences: https://github.com/anthropics/claude-code/tree/main/mods/agents-md#where-it-still-differs-from-claudemd
- [x] **Move the global `vpk` tool to 1.2.161.** Velopack 1.2.161 was
      adopted on 2026-10-03 and `build/New-Release.ps1` refuses a `vpk` whose
      version is not the library's. The review that night packed with a copy
      installed into `.work/rv-scratch/vpk-1.2.161`, first on PATH for its own
      processes only, because the night's rules forbade a global install. Every
      gate needs a `vpk` 1.2.161 until this is done:
      `dotnet tool update -g vpk --version 1.2.161`, then delete the copy.
      ✅ **Done, read 2026-11-17**: `dotnet tool list -g` reads `vpk` 1.2.161, the
      library's version, and the gate of that day packed its test installer with it. The scratch copy
      is still under `.work/rv-scratch/`, which is untracked and outside every build.
- [x] **Re-take the headed half of row 152**, the one part of the rows the 0.0.83
      roll left `[STALE]` in [the re-verification index](internals/kb/re-verification.md)
      that is still owed: what `--enable-automation` changes that a page or a
      server can see, through the product funnel with a window. It puts a browser
      on the screen and needs a person at the desk. *Narrowed 2026-10-03
      (previously "rows 6, 22, 32, 34, 38, 95, 103, 109, 115, 121's Chromium half,
      122, 127's window time, 140, 141, 152 and 163 to 166"):* every other row is
      re-taken, and rows 5 and 66 are stamped with it, from
      [`internals/evidence/2026-10-03-reverify-0.0.83`](internals/evidence/2026-10-03-reverify-0.0.83/README.md).
      ✅ **Done, on 2026-10-04 and again on 2026-12-26.** The headed half was taken on
      2026-10-04 at chromium 1247, on a desktop that was never on the screen, the
      maintainer's Q382 b, and this box was left open; it showed the page what the visible
      desktop had shown it on 2026-09-24
      ([evidence](internals/evidence/2026-10-04-lifetime/README.md)). Taken once more at chromium
      1259 and `@playwright/mcp` 0.0.88, with a window and without: with and without the switch
      43 of 43 properties and 13 of 14 headers are identical, the fourteenth the ephemeral port
      ([row 152](internals/kb/re-verification.md),
      [evidence](internals/evidence/2026-12-25-browser-parity/README.md)). So it needs nobody at the
      desk.
- [x] **Re-sync the upstream half of `.gitignore`, the part copied from github/gitignore's
      `VisualStudio.gitignore`.** Added 2026-11-17 by the maintainer's 175 a, in his words
      verbatim: *"175 a"*, which asked for this item and left the re-sync itself for later
      (option b was to do it that day). The note at `.gitignore`'s BrowserAI marker says the
      half above it is upstream's file as of commit `61268c1e` of 2026-04-17, and the note in
      its section on certificates, keys and signing material points here for re-fetching it
      wholesale. Upstream has moved six times
      since, read 2026-11-17 at its HEAD `b71db924`:
      [#4839](https://github.com/github/gitignore/pull/4839) adds a commented `*.lscache`
      (2026-09-04), [#4777](https://github.com/github/gitignore/pull/4777) reverts the
      `*.snk` lines that cite #2483 (2026-10-02),
      [#4806](https://github.com/github/gitignore/pull/4806) adds `*_i.h` (2026-10-30),
      [#4938](https://github.com/github/gitignore/pull/4938) rewords the `.vs/` comment
      (2026-11-04), [#4912](https://github.com/github/gitignore/pull/4912) removes a
      duplicated `*.ncb` and `*.aps` block (2026-11-07) and
      [#4941](https://github.com/github/gitignore/pull/4941) adds `*.msixbundle`
      (2026-11-13). **What to do:** paste upstream's file over the half above the marker,
      anchor `artifacts/` and `.artifacts/` at the root again with their comment, and run
      `git check-ignore -v` over `src/` and `tests/` by hand, as the note at the marker
      says; then correct that note's *"as of"* sentence with a dated previously clause. The
      project half's `*.snk` and `*.pfx` rules stay whatever upstream does, and so does its
      `!.vscode/mcp.json` while [github/gitignore#4735](https://github.com/github/gitignore/pull/4735)
      is open.
      *Done 2026-12-25 against upstream's HEAD `2dd7806f` of 2026-12-11, whose file has not
      moved since the six changes above.* The two `artifacts` rules are anchored again with
      their comment, `git check-ignore -v` names none of the tracked files under `src/` and
      `tests/`, and it names a path under `src/BrowserAI/Artifacts/` once the anchor is
      dropped, which is the control. The note at the marker says so. #4735 was closed unmerged
      by the stale bot on 2026-11-21, so `!.vscode/mcp.json` stays.
- [x] **RegisterAI 1.0.0 into the payload, which the code already calls.** 231 b and 232 b
      ask for every BrowserAI tool to be usable without asking in every app, and the maintainer's
      words of 2026-12-26 for [every AI app RegisterAI knows, and none named](internals/DECISIONS.md#every-ai-app-registerai-knows-and-none-named-decided-2026-12-26).
      BrowserAI calls 1.0.0 that way, reads its answer and shows it, and refuses an answer without
      the keys 1.0.0 added. Its documents carry schema 1, as 0.4.0's do. *Corrected 2026-12-26
      (previously "Since 2026-12-25 BrowserAI reads schema 2 and no other", written against a
      draft).* That release was not out that day: the calls were built against previews,
      `1.0.0-alpha.0.97` and then `1.0.0-alpha.0.98`, which are never shipped, and whose stamps
      are in no commit. **The main branch carries 0.4.0 until 1.0.0 is taken in, and no release is
      cut before that.**
      **Until 1.0.0 is in the payload every run of the suite is red**: with 0.4.0 there the suite
      learns from no `describe` which variables keep it away from a person's own settings, starts no
      app and fails at the session's end, and with the preview there two arms stay red, seen in the
      full runs of 2026-12-26:
      `RegisterAiPayloadTests.TheCommittedStampNamesTheRegisterAiThePayloadCarries`, because the
      stamp stays 0.4.0's, and
      `UpstreamReviewTests.EveryManualReVerificationRowIsAnsweredByNameAtTheReviewedVersions`,
      because [rows 249 and 250](internals/kb/re-verification.md) were measured with 1.0.0 and the review
      stands at 0.4.0. **What to do**, once it is
      released: compare its contract, changelog and `describe` with what is built here, take it
      through [the review](internals/UPSTREAM-REVIEW.md) like any upstream and answer rows 249 and 250 in it,
      build the payload with it, run the whole suite from both shells, and take
      [the measured runs](internals/kb/mcp/protocol.md#what-one-run-of-registerai-100-costs-with-three-apps----measured-2026-12-26)
      again with it. *Corrected 2026-12-27 (previously with a last sentence about an option that
      leaves one app out of the default call, which RegisterAI might get)*: it has one,
      `register --except-harness`, and `RegistrationRuns` uses it. *Added later that day*: RegisterAI's
      own review changed no option, key, word, code or exit code, and its guide for installers has
      three points more, which the preview `1.0.0-alpha.0.115` was read and run for and BrowserAI
      follows: when its line to run by hand helps, one `unregister` for every switch that goes off,
      and an exit code 6 of that run made good at a later start.
      *Done 2026-12-27*: 1.0.0 was released that day at 16:20:37Z and is in the payload. Its `describe`
      and its help print what the last preview printed but for the version, the review of the day has
      the comparison and what was declined, and the rows of the re-verification index that rest on
      RegisterAI are answered at 1.0.0. *Added that evening*: 1.0.1 was released at 18:30:44Z and is in
      the payload in its place. It repairs one fault and changes no call: a removal whose Claude Code was
      stopped after its write takes the approval out as well.
- [x] **Two passes in two processes at once: the install hook's and a background's.** The gate
      that keeps one pass at a time, `SettingsFollower`, is the background's own, so the install
      hook's pass and the pass of a background that runs while the hook does are not held apart.
      A reading of the code on 2026-12-21, not a run: only the setup page writes BrowserAI's
      settings, through that gate, so no setting is lost. What such a pair can do is leave an
      app's entry against the settings until the next start or the next change on the page,
      where the hook read the settings before the page changed them and wrote after the page's
      pass; and both write the registration record, the last write standing, so a remembered
      approval that an app did not keep can be dropped and the next start asks for it once more.
      Whether an install ever has a background's pass running beside its hook's was not
      established. **What to do:** find when the two overlap, and where they do, hold them apart
      across processes, with a lock of the user's taken around each pass. *Done 2026-12-25:
      an install over an existing one keeps its logon task, so a background can start while
      the hook runs, and an uninstall whose stop did not end the background meets its pass
      ([kb](internals/kb/packaging/velopack.md#a-background-can-start-while-the-install-hook-runs----read-and-run-2026-12-25)).
      Each pass now holds `RegistrationPassLock`
      ([the decision](internals/DECISIONS.md#the-registration-follows-browserais-settings-decided-2026-12-15-and-2026-12-21)).
      Since 2026-12-26 an update's hook holds it too, no pass begins within 10 s of a hook's
      end, and whoever takes the lock waits for a RegisterAI that a pass before it left
      running.*

- [x] **A session whose browser is closed still stops a browser from being reinstalled.** Every
      open session holds a claim on the installed browsers, `LiveSession.BrowsersClaim`, and lets it
      go in its teardown alone: when `browserai_destroy` deletes it, or when its browser is closed
      and the conversation that has it open has ended. `browserai_close` ends the browser and keeps
      the session, so a person whose browser is damaged has to end conversations, or delete a
      session that holds a login, to repair it. Since 2026-12-28 the refusal and the tool's
      description say so; before that they advised a close, which never helped. **What to do:** let a
      session give its claim up once its browser is closed, by the tool, by its idle time or by the
      person, and take it again at the resume that opens it, which a reinstall that runs then refuses
      the way it refuses one today. The refusal, the descriptions of `browserai_reinstall_browser` and
      the text for a damaged browser (`ProvisioningRemediation`) then go back to *close them*, and
      `ReinstallBrowserTests.TheStepsARefusedReinstallNamesFreeTheBrowsers` holds the new step.
      *Done 2026-12-28:* every close ends the browser server first and then gives the claim up, in
      `LiveSession.EndTheChildAndLetTheBrowsersGoAsync`, and the resume that opens the session again
      takes one of its own before it does anything else. The refusal names only the sessions of this
      BrowserAI that still hold a claim, and it, the tool's description, the text for a damaged browser
      and README say that a close is enough. `ReinstallBrowserTests` follows the steps, and holds that a
      resume is refused while a reinstall runs; `BrowserIdleTimerTests` and `CloseReasonTests` hold the
      idle close and the person's. **What stays:** a session that another BrowserAI process holds is
      named whether or not its browser is closed, because its record alone says that somebody has it.

### Research that exists only under `.work`, owed to `internals/evidence/` and `internals/kb/` before the session closes

- [x] **`.work/firefox-launch/`**, behind Q302 and Q312.
      *Done since 2026-10-03, which this list did not say (checked 2026-12-25 file by file,
      by digest):* [the evidence](internals/evidence/2026-09-25-firefox-safe-mode/README.md),
      [the rig](internals/probes/2026-09-25-firefox-safe-mode/README.md) and
      [the kb entry](internals/kb/playwright/provisioning-and-timings.md#a-headless-firefox-that-starts-while-shift-is-held-never-finishes-launching----measured-2026-09-25).
- [x] **`.work/client-behaviour/`**, behind Q296 and Q304, never its 127 MB
      server copy or its 62 MB installer copy.
      *Done since 2026-10-03, which this list did not say (checked 2026-12-25 file by file,
      by digest; twelve small files the record did not name are named in it since):*
      [the evidence](internals/evidence/2026-09-25-client-behaviour/README.md),
      [the rig](internals/probes/2026-09-25-client-behaviour/README.md) and
      [the kb entry](internals/kb/mcp/protocol.md#what-each-client-does-when-toolslist-fails-at-the-first-connection----measured-2026-09-25).
- [x] **`.work/window-render/`**, behind Q303 and Q307 to Q310, never images
      19a and 19b, which show the maintainer's Desktop folder names, and never
      the binary copies.
      *Done 2026-12-25:* [the evidence](internals/evidence/2026-09-25-window-render/README.md),
      [the rig](internals/probes/2026-09-25-window-render/README.md) and
      [the kb entry](internals/kb/windows/detection.md#a-window-on-a-desktop-nobody-sees-is-drawn-in-full-and-a-task-dialog-too-tall-for-its-screen-scrolls-its-buttons-away----measured-2026-09-25).
- [x] **The Q308 downgrade facts**, which only the ledger holds.
      *Done 2026-12-25, measured again at Velopack 1.2.161:*
      [the kb entry](internals/kb/packaging/velopack.md#what-a-check-offers-one-feed-at-a-time----measured-2026-12-25),
      with [a rig](internals/probes/2026-12-25-feed-offer/README.md) and re-verification row 235.

### Standing and unchanged

- **T1, [fingerprint parity](#fingerprinting)**, and **T11,
  [bringing CI back](#continuous-integration)**, both kept on this list by the
  maintainer on 2026-09-23. ✅ *Narrowed 2026-12-28 to T11:* parity is measured,
  against his own browsers too, and its box is closed.
- **The [feature-catalogue candidates](#the-next-version)**: picked and declined on 2026-12-28, and
  `--device`, the one picked, built that day.
- **No 1.1.1 was cut: 2.0.0 followed 1.1.0**, published 2026-10-13T05:37:44Z and named
  Latest by `gh release list` on 2026-12-25. Only the maintainer drives a release.
  *Corrected 2026-12-25 (previously "**Release 1.1.1 is not cut.** Only the maintainer
  drives a release.").* The browser
  tab replaced the configuration window on 2026-10-03, which is what Q319 b held a
  release for. RegisterAI is no longer ahead of one: it is public since 2026-10-04 and
  the payload carries its stable release 0.4.0 (*corrected 2026-12-26, previously
  0.3.0*). *Corrected 2026-10-04 (previously
  "RegisterAI going public is still ahead of one, in its own item above"), after that
  item left as done.* *Changed 2026-10-03 (previously "and none is cut until the
  browser tab has replaced the configuration window (Q319 b)").*

---

## The next version

The work the 2026-09-23 session settled in intent and deliberately did not build.
Every item here has a decision behind it in
[`DECISIONS.md`](internals/DECISIONS.md#open-design-decisions); the one group that does not
is named as candidates and says so.

- [x] **Implement MCP revision `2026-07-28`, and only then offer it again.** ✅ **Done
      2026-12-25**: BrowserAI serves both revisions, and a client chooses by how it opens.
      `ProtocolSplitTests.BothOpeningsAreServedAndEachListsEveryToolAndHasACallAnswered` sends
      both openings to the published binary, and a real Claude Code and a real Codex list every
      tool and have a call answered at each, a server started again included
      ([kb](internals/kb/mcp/protocol.md#both-revisions-served----measured-2026-12-25),
      [the decision](internals/DECISIONS.md#the-mcp-revision-2026-07-28-served-2026-12-25)).
      What follows is the item as it stood. Since
      2026-10-08 the caller-facing server offers exactly `2025-11-25`
      (`BrowserProxy.CallerProtocolVersion`). From 2026-09-30 Claude Code opened
      with `server/discover` at `2026-07-28`, and the installed 1.1.0, which offered
      every revision the SDK implements, then answered `tools/list` with a result
      that revision rejects: 145 of 153 connections listed no tool
      ([kb](internals/kb/mcp/protocol.md#the-new-opening-request-and-the-one-revision-browserai-offers----measured-2026-10-08),
      [the hazard row](internals/HAZARDS.md#hazard-index)). Decided for a later build in the
      resolutions of 2026-10-08, after the pin was put to the maintainer three
      times and he left the stopgap carrying it in place
      ([`DECISIONS.md`](internals/DECISIONS.md#the-next-build-decided-2026-10-07-and-2026-10-08)).
      **What the revision asks that BrowserAI does not do:** a `resultType` on
      every result, which Claude Code's check names; `ttlMs` and `cacheScope`,
      which the SDK's own `server/discover` result carried when BrowserAI still
      answered one; no `initialize` and no `ping`
      ([kb](internals/kb/mcp/protocol.md#the-protocol-split)). BrowserAI answers
      `tools/list` and every `tools/call` from bytes a child wrote at
      `2025-11-25`, and keys a client's name, the count since the handshake and
      Q261 b's stale-list refusal on `initialize`, so each of those needs its
      counterpart first. **Done when** a build answers every method it serves at
      both revisions, a test sends both openings to the published binary, and
      the pin offers both.

- [x] **A row of the coverage block naming the cut each release run gated, the maintainer's 146.**
      His words of 2026-10-13 verbatim: *"146 your recommendation"*, which was
      `ReleaseCutTests.AReleaseRunGatesTheStampedTaggedCommitAndTheProgramThatShips` now and
      this row later. The arm fails a release run that is not at the cut and says nothing in
      a green one, so six green logs do not say which tag, version and commit they gated.
      **What to do:** a `release cut` row on every run, with the tag exactly at HEAD, the
      version the test host was built as and the commit, and `NOT A CUT` in a run that is
      not one, rendered from the reading the arm judges, the way the `publish freshness`
      row and `PublishedSlice.EnsureFresh` render one reading. **Done when** each of a cut's
      six logs names its tag, version and commit, and an arm ties the row to the arm's
      reading. *Built 2026-12-25: the `release cut` row on every run, `THE CUT`, `NOT A CUT`
      or `NOT ESTABLISHED`, with the tag, the version, the commit and what the working tree
      holds beside it
      ([Testing](internals/TESTING.md#the-run-states-the-cut-it-gated)), tied to the arm's reading by
      `SuiteCoverageTests.TheRunStatesTheCutItGated`. The next release's six logs are the
      first to print it at a cut.*

- [x] **The update toast, and the sessions page it opens.** The decision is
      [Q254](internals/DECISIONS.md#the-update-lane-the-sessions-that-hold-it-and-the-second-client)
      and the alternatives are at
      [`internals/design/toast-2026-09-24`](internals/design/toast-2026-09-24/README.md).
      **A staged update that the census says is blocked raises a toast** naming how
      many sessions hold it and how many of those are Codex-hosted, with two buttons
      and a selection input whose default the X takes. ⚠️ **Six hours is the
      default, and the three renderings say ten minutes** -- they are demos and the
      decision is the specification.

      **The page it opens lists every live session** with its client, its purpose,
      when it was last used and whether a browser is open on it, closes the ones the
      person selects and nothing else, and **warns for two kinds**: Codex-hosted,
      which does not get its server back, and recently active, which may be mid-task
      and takes its browser with it.

      **What is already there to build on**: `LiveInstances` is the census,
      `UpdateService` already distinguishes *Alone* from *StagedButNotAlone*, and
      the configuration window is a `TaskDialog` today -- a page of sessions is a
      new surface in it, not a new application. ⚠️ *Changed 2026-10-03: the page belongs to the
      browser tab, which replaces the window (Q315 a, Q317 c), and the toast's
      Review opens a new tab (Q339); both are items in
      [the zoom-out section](#decided-and-the-work-that-follows).* *Changed again the same day: the window is
      deleted, and the page this item describes is built in the tab, with the
      `--sessions` start the toast's Review will make (Q339); what is left of this
      item is the toast.* The Windows toast properties that
      decide the layout are measured in
      [kb](internals/kb/windows/notifications.md).
      ✅ **Done 2026-12-25 by a reading of each requirement against the code and
      the decisions after it.** One thing had never been built and is since that
      day: *when it was last used*. The rest, one by one:
      - **A toast for a staged update that is held**, naming what holds it:
        built 2026-10-08. It goes up only for an update that has to wait (49 b),
        with the holders counted by kind, sessions and conversations, and a
        countdown: `UpdateToastContentTests.TheCountdownIsTheLongestStillRunningAndTheHoldersAreCountedByKind`,
        `UpdateToastsTests.AnUpdateThatInstallsAtOnceRaisesNoToastBeforeTheInstalledOneAndOneThatWaitsRaisesTheReadyOne`.
      - **How many are Codex-hosted**: the toast names the Codex conversations
        and the terminals that need something from the person after the update
        (H1-T a): `UpdateToastContentTests.EachReconnectNamesItsConversationAsItsTabShowsIt`.
      - **Two buttons, a selection input and its default of six hours**: replaced
        by the maintainer's T of 2026-10-08, **Install now** and **Wait for
        inactivity** on a toast with no timeout:
        `UpdateToastContentTests.TheReadyToastIsAReminderWithInstallNowAndWaitForInactivity`
        ([DECISIONS](internals/DECISIONS.md#the-update-lane-the-sessions-that-hold-it-and-the-second-client)).
      - **The page lists every live session with its client, its purpose and
        whether a browser is open on it**: built 2026-10-03, the conversations
        page since 2026-10-11:
        `PageServiceTests.TheConversationsPageListsEachSessionOnceUnderItsConversationAndOffersNoClose`.
      - **When a session was last used**: built 2026-12-25, in the session's
        panel and in its row of the list:
        `ConversationsMapTests.EachSessionSaysWhenItWasLastUsed`,
        `SessionHostTests.TheHostSaysWhenEachSessionWasLastUsed`.
      - **A close of the sessions a person selects, and its two warnings**: taken
        off the page by the maintainer's *"17 a"* of 2026-10-10, the warnings
        with it, because they said what a close would end; asked again on
        2026-12-25 and answered the same way.

- [x] **Candidates from the feature catalogue, and none of them is a commitment.** *Answered
      2026-12-28, 241: `--device` is to be built and the others are declined
      ([decided](internals/DECISIONS.md#the-builds-older-choices-put-to-him-decided-2026-12-28)). **Done when**
      a session can be started as a phone or a tablet; `attach`, one of the 102 commands, was a
      question of its own and is not built, 254.* ✅ **Done 2026-12-28**: the setting `device`, on
      `browserai_init` and `browserai_resume`, held by `DeviceTests`.
      The catalogue is [kb](internals/kb/playwright/tools-and-artifacts.md#the-surface-browserai-does-not-use----read-2026-09-24)
      and the dumps are
      [here](internals/evidence/2026-09-24-playwright-surface/README.md). These five are
      the ones a reader stopped on; they are listed so they can be picked, and this
      item is **done when the maintainer has picked or declined each one**, not when
      they are built.

      | Candidate | What it would give, and what it would cost |
      |---|---|
      | **`--secrets`** | A file of values the child substitutes without the model seeing them. It is the one option here that changes what a caller can do and not merely how a browser behaves, and [`DECISIONS.md`](internals/DECISIONS.md#browser_get_config-redacts-and-that-is-not-a-reason-to-set-secrets) already has a row saying redaction is not a reason to set it |
      | **The `cli-client` command surface** | 102 commands that map onto the same tools, shipped in the package and not run by this product. A trace or replay lane would be built out of it |
      | **`--allowed-origins` and `--blocked-origins`** | A per-session boundary on where a browser may go. Today there is none, and a session's reach is whatever the caller navigates to |
      | **`--device`** | 207 device descriptors, of which this product uses none; a session is 1920x1080 desktop Chromium or Firefox and nothing else |
      | **`--timeout-settle`** | 500 ms by default, and it is the knob behind *the snapshot came back before the page finished*. The cheapest of the five to try and the hardest to judge without a case ⚠️ *Declined 2026-10-03 by Q323, verbatim: "Q323 leave it to upstream. they have thought about it and I want to drift with their defaults."* |

- [x] **Measure the Firefox start that waited out Playwright's 180 s, after the release.**
      Twice on 2026-10-12 a headless Firefox 156.0 session of the installed BrowserAI,
      resumed after its idle close, failed its first browser call with
      `initializeServer`'s 180 s timeout, and each call log ended on a favicon fetch for
      the session's last page, on a `127.0.0.1` port whose server had ended; two fresh
      sessions started at once. The cause is not established
      ([the hazard index](internals/HAZARDS.md), its open row of that day, and
      [the evidence](internals/evidence/2026-10-12-firefox-restore-stall/README.md)). The
      maintainer's 125 b of 2026-10-12, in his words verbatim, *"125 your
      recommendation"*. **What to do:** a rig, under the suite's lock, that makes a Firefox
      session, opens a page a scratch server on a loopback port serves, lets the session
      close on its idle time, ends the server, and resumes the session, timing the first
      call's start; beside it the same with the server still answering, and the same with
      Chromium, enough times each to tell a stall from a slow start. Then the row in the
      hazard index gains the result, and a fix or a stated reason.
      ⚠️ *Added 2026-10-13 by addition:* the rig is written and has not run,
      [`internals/probes/2026-10-13-restore-stall`](internals/probes/2026-10-13-restore-stall/README.md).
      Its first batch is five resumes of each of four arms, the three above and one more,
      Firefox on a page whose answers carry none of the dashboard's headers, with the rule
      for what follows written beside the counts; and a replay of every stalled profile with
      Playwright's protocol log and Firefox's own logs on, which BrowserAI's child cannot
      have, is what says where a stalled start waits.
      ⚠️ *Added 2026-10-13 by addition, a second time:* measured, in
      [the kb](internals/kb/playwright/provisioning-and-timings.md#a-firefox-session-resumed-onto-a-page-that-can-neither-load-nor-come-back-from-the-cache-waits-out-the-180-s-launch----measured-2026-10-13):
      a Firefox session resumed onto a restored page served with `Cache-Control: no-store`,
      whose server has ended, waits out the 180 s, 14 of 14, and no other resume did, 0 of 20;
      the hazard row has the result. **What is left is the second half, a fix or a stated
      reason**, and the replays bound it: keeping Playwright's blank page for Firefox, or
      switching Firefox's restore off in the profile's `user.js` before the launch, started the
      stalled profile; switching it off or making it lazy through `firefoxUserPrefs`, and making
      it lazy in a `user.js`, did not. Which to take is the decision this item waits on.
      ⚠️ *Added 2026-10-13 by addition, a third time:* decided, the maintainer's 161, in his
      words verbatim: *"161 your recommendation"*. A Firefox launch keeps Playwright's blank
      page, and a resumed Firefox session's browser is started by its resume, which closes the
      page once a reopened tab is up and says what came back; the stall is reported to
      Playwright, and a watch item under *Upstream asks* below undoes the change when Playwright
      fixes it
      ([`DECISIONS.md`](internals/DECISIONS.md#a-resumed-firefox-sessions-browser-started-by-its-resume-decided-2026-10-13)).
      The item closes once the change has passed its gate.
      ⚠️ *Closed 2026-10-13 by addition*, with the change and the ordinary two-shell gate it
      passed: the rig of 161 measured the blank page's close before it went in, 30 resumes,
      and the hazard row closed with it
      ([kb](internals/kb/playwright/provisioning-and-timings.md#a-firefox-sessions-restore-with-playwrights-blank-page-kept-starts-in-about-a-second-and-closing-the-blank-page-once-a-reopened-tab-is-up-breaks-nothing----measured-2026-10-13)).
- [x] **Check whether Chromium sends anywhere the minidump a crash leaves in a session's
      profile, after the release.** The maintainer's 133 a of 2026-10-13, in his words
      verbatim, *"133 a"*. A Chrome for Testing that crashes writes a minidump of the
      browser process into the session's profile, `Crashpad\reports`, although Playwright
      passes `--disable-breakpad`: 2,805,056 bytes for the release run's red at `44368995`,
      and it stays until `browserai_destroy` deletes the session
      ([the hazard index](internals/HAZARDS.md), its open row of that day, and
      [the kb](internals/kb/playwright/configuration.md#chrome-for-testing-samples-its-own-stacks-and-the-sampler-can-crash-the-browser----measured-2026-10-13)).
      **What to do:** with [the rig of 129 a](internals/probes/2026-10-13-stack-profiler/README.md),
      under the suite's lock and without the switch, crash a browser on purpose and read what
      Crashpad does with the dump: its database's state for the report after the crash and
      after the browser's next start in the same profile, the handler's command line, and
      every connection the handler and the browser open, read off the machine and never
      inferred from Chromium's source. Then the row in the hazard index gains the result,
      and either a measured answer that nothing leaves the machine or a question for the
      maintainer about the dumps a profile keeps.
      ⚠️ *Added 2026-11-17 by addition:* the payload's Chrome for Testing 158 starts no stack
      sampling profiler, with Playwright's switch, without it or with `--browser-test`, read
      from the browser process's threads that day, so the rig cannot crash it the way it
      crashed 155. The crash this item needs is now one on `chromium-1247`, Chrome for
      Testing 155.0.8059.12, which the shared browsers root holds while the installed 2.0.0
      uses it, launched without the switch
      ([evidence](internals/evidence/2026-11-17-adopted-playwright/README.md)).
      ⚠️ *Closed 2026-12-25 by addition:* **nothing sends it anywhere.** Crashed on the
      payload's own Chrome for Testing 160.0.8195.19 instead, through the protocol's
      `Browser.crash` and `Page.crash`, which need no profiler, in a hidden session and on
      2026-12-26 in one with a window. Crashpad kept both dumps as
      `pending` with no upload tried, after the crash and for the minute after the next start,
      and the session's crash handlers opened no connection; given an address of the rig's own
      and the database's consent, the same browser did send its dump
      ([kb](internals/kb/chromium/profiles.md#a-crashs-minidump-stays-in-the-profile-and-nothing-sends-it-anywhere----measured-2026-12-25)).
      The hazard row is closed with it, and `CrashUploadTests` holds the cause.

---

## Fingerprinting

- [x] **Measure fingerprint parity against a normal user browser.** The
      maintainer's requirement, verbatim: *"I would like the web servers to not
      see the difference."* Nobody has established what the difference currently
      is, so there is nothing yet to decide about -- this item is the measurement,
      not the fix.

      **What is already measured**, 2026-08-19, and it is a narrow slice:
      Chromium's user agent differs by headedness --
      `Chrome/152.0.0.0` headed against `HeadlessChrome/152.0.0.0` headless --
      while `navigator.webdriver` is `false` in both; Firefox's user agent is
      **byte-identical** across headedness and `navigator.webdriver` is `true` in
      both. So the two families fail parity in opposite places, and neither is
      covered by fixing the other.

      **What is NOT measured and belongs in this item.** Each of these is a
      channel a server can read, and none of them has been looked at even once:

      - **TLS, and JA3/JA4 in particular.** The ClientHello a Playwright-launched
        browser sends, against the one the same build sends when a human starts
        it. This is the channel a user-agent string cannot influence at all.
      - **The automation command-line flags.** Playwright launches with a large
        argv of its own; what matters is which of those flags are *observable
        from the page* -- through feature detection, through an absent or present
        API, or through behaviour -- not the argv itself.
      - **Screen and window metrics.** `screen.*`, `window.outer*`, the
        device pixel ratio, and what a headless browser reports for a screen it
        does not have.
      - **Canvas, WebGL and font fingerprints.** Whether the provisioned build's
        rendering path produces the same hashes as an installed browser on the
        same machine, headed and headless.
      - **Absent extensions.** A normal profile has some; a provisioned one has
        none, and upstream additionally launches with `--disable-extensions`.
      - **Empty history and a fresh profile.** Zero visited links, no
        autofill, no service workers, and a `localStorage` a site has never
        written to. **BrowserAI's profiles do persist** across a resume -- that
        was corrected on 2026-08-19 -- so this is a *first-run* difference,
        not a permanent one, and its shape over a session's life is part of the
        measurement.

      **How to do it:** run one page against a real installed browser and against
      each of BrowserAI's four combinations (two families × headed and headless)
      on the same machine, capture every channel above, and diff. **The control is
      the installed browser** -- a difference between two BrowserAI configurations
      says nothing about what a server sees. Results go in
      [`internals/kb/chromium/fingerprinting.md`](internals/kb/chromium/fingerprinting.md), which
      already holds the call-site inventory and the 486-field differ result and is
      where the rest of this belongs.

      **Decide nothing until it is measured.** The low-hanging half -- whether the
      user agent and `navigator.webdriver` can be set through the generated child
      config -- was researched separately on 2026-08-19 and is a question for the
      maintainer, not an item here.

      ⚠️ *Added 2026-12-26 by addition:* **everything but the control is measured, and this box stays
      open until the control is.** Each channel above was read out of a session of either family,
      with a window and without, on a desktop that was never on the screen, beside the same build
      started plainly, and out of a copy of an installed Firefox
      ([kb](internals/kb/chromium/fingerprinting.md#what-a-server-and-a-page-can-tell-between-browserais-browser-and-the-same-browser-started-plainly----measured-2026-12-25)).
      What differs on Chromium is one TLS extension, the language and its place among the headers,
      the zone's name, the readings of `permissions.query`, the screen and window sizes, WebMCP and
      six behaviours; canvas, WebGL, fonts, the user agent and `navigator.webdriver` are the same.
      On Firefox it is language, zone, autoplay, the window's size and WebMCP, and TLS is the same.
      Upstream's `--disable-extensions` does not reach the browser: `@playwright/mcp` takes it out of
      Playwright's list. **What is left**: the page of
      [the rig](internals/probes/2026-12-25-browser-parity/README.md), opened once by the maintainer in
      their own Firefox and Chrome, because the installed Chrome is not started by anything here;
      and WebGL in a Firefox with a window, which needs a real screen.

      ✅ **Done 2026-12-28.** Both were read on that day, the maintainer's own Firefox 162.0.2 and
      Chrome 159.0.8154.113 with his go, and of them only which readings were the same and which were
      not is written down
      ([kb](internals/kb/chromium/fingerprinting.md#against-a-persons-own-firefox-and-chrome----measured-2026-12-28),
      [evidence](internals/evidence/2026-12-28-own-browsers/README.md)). What BrowserAI causes is 45 of 275
      readings against his Chrome and 14 of 262 against his Firefox, and each was known from
      2026-12-25; eleven more against his Firefox are Playwright's build. The TLS hello is his
      Chrome's, canvas, WebGL and fonts too, and a Firefox with a window has WebGL. ⚠️ **One reading of
      each browser**, and four things were not read of his own: the HTTP/2 opening, a tab that is not
      in front, a second start, and the address changes, which would stay in his history.

      **The box was the measurement and not the fix, so it is closed.** The servers still see a
      difference. What could be done about each part of it stands beside the measurement
      [as candidates](internals/kb/chromium/fingerprinting.md#what-could-still-be-done-about-it-candidates-read-and-not-tried),
      none of them decided; which of them gets a box here is his choice.
      ✅ *Added 2026-12-28 by addition:* three of them are, 253 a, in his words verbatim *"253\*"*, and built the
      same day: the screen, the theme and the pop-ups
      ([decided](internals/DECISIONS.md#what-a-site-sees-of-the-persons-windows-decided-2026-12-28)).

## Adversarial review, 2026-08-18 -- what is left of it

Two adversarial readers were asked to **break** the design by reasoning,
not by load, on the maintainer's argument that *"just running 100 concurrent
browsers is not enough of a test to find all concurrency bugs."* He was right:
reading found ~18 findings in about half an hour each, against seven from a night
of load testing. Full reasoning, with every interleaving spelled out, in
[`internals/reviews/`](internals/reviews/README.md), whose index carries **the status of
every finding** -- fixed, narrowed, or open.

**The seven wrong-answer defects are fixed**, each with a regression test that
was watched red first, and each is in `git log`, not here. Two of them
could not be reproduced as interleavings at all and are tested as invariants
instead, which the tests say out loud. What remains below is what the same review
found and this pass did **not** do; the bounded ones also have rows in the
[hazard index](internals/HAZARDS.md#hazard-index), because a thing that is open needs to be
findable from more than one direction.

⚠️ **The last twelve were triaged on 2026-08-23, and this is what came out of
it.** `locking B3, B4, B5` and `processes 4, 6-14` had sat unread since the day
they were written. Reading them produced **two fixes** -- B3's shared mutex
namespace and processes 8's title guard, both cheap only *because* the tree had
moved underneath them -- **three declines with reasons**, **one finding closed by
work that had landed since**, and **seven hazard rows**. Two of those seven were
below, because their remedy was a decision somebody had to take, not a
change somebody had to make; **both have since been taken, and neither is below
any more**. The other five are hazards and nothing else; they are in the
[index](internals/HAZARDS.md#hazard-index) and not here, because this file is work settled
in intent and they are not settled.

⚠️ ***Corrected 2026-08-24 (previously "Two of those seven are below ... The other
five are hazards and nothing else").*** The second item was *"decide whether
`SessionLock` gets a per-session lock"*, and it is decided: the maintainer took
direction 1 -- a per-session lock every mutating path and both disposal paths take
-- and it shipped the same day with a **deterministic** same-process interleaving
behind it, which is the thing that item recorded as the reason to doubt direction
1 at all. **Five of the seven have now closed** *(previously "Three")*, the last
two of them in the change the note below records; the row is `closed` in the
[index](internals/HAZARDS.md#hazard-index) and the reasoning is in
[`internals/reviews/`](internals/reviews/README.md).

⚠️ **The other is gone too, taken 2026-08-24, and for that one it is worth
saying how and not only that.** *Previously "**Decide what a torn log record
should do**", with four directions and a recommendation of the first --
throw on a partial write.* **None of the four was chosen.** All four repaired a
completion loop whose premise was that the shared log is written lock-free; the
maintainer replaced the premise. Every write to that file now takes a
cross-process byte-range claim, so there is no per-call size bound to exceed and
nothing that can interleave -- the torn record is dissolved, not made loud,
and neither the truncation nor the new record-length limit any of the four
directions cost was needed. [Hazard row](internals/HAZARDS.md#hazard-index), closed;
[review](internals/reviews/2026-08-18-adversarial-processes.md) finding 9. The
`FILE_SHARE_DELETE` row beside it closed in the same change.

- [x] **The justification sweep's residue: 0 assumed justifications named and
      not settled.** ⚠️ ***The predicate changed on 2026-09-23 and the number did
      not: it is now ONE PER `[ASSUMED]` MARKER IN THE TREE, counted by a scan,
      and it was 27 before and after.*** *Previously the predicate was one per
      italicised or named claim in the three lists below, counted by hand
      2026-08-26 after the ones settled since; the lists hold 29 named claims,
      two of which the notes below mark done, which is 27. Before that: **"28
      assumed justifications ... counted 2026-08-19"**, and what left the list is
      named where it left it -- the filename refusals, in the `src/` list.*

      ⚠️ **THE MAINTAINER'S INSTRUCTION, 2026-09-23, VERBATIM:** *"tag everything
      ASSUMED now and then start measuring and researching to get the number to 0.
      I want the rule to be that this number needs to remain zero. Add a test to
      check if it is zero."*

      ✅ **Closed 2026-12-25: the scan finds none**, and
      `RecordedCountTests.NoClaimInTheTreeIsStillMarkedAssumed` holds the tree to that on
      every run, so a new marker is a red build and no box is needed to remember it.

      **All 27 are tagged in place**, each marker naming what is assumed, why it is
      load-bearing and what would settle it, in the shape `internals/kb/` uses for `[STALE]`:
      a stamp beside the claim and never a separate file. **The test is
      `RecordedCountTests.NoClaimInTheTreeIsStillMarkedAssumed`**, and it is
      **RED ON PURPOSE UNTIL THE LAST ONE IS SETTLED** -- planted red by the
      twenty-seven themselves. A red there is the backlog, not a regression. It
      also holds the number above against the scan, so this sentence cannot go
      stale: **the count is re-derived and never decremented**, and it falls only
      when a claim is measured, cited to a source, or deleted, never when somebody
      rewrites the sentence so the marker looks unnecessary.

      **The three lists below stay** -- they are what each marker points back at,
      and they carry the history the markers do not.
      *The item said **24** when it was written on 2026-08-18 and did not state
      what it was counting, so this is a **different question over the same
      list**, not a correction of it -- which is the trap this repository
      has already fallen into once and now has a rule against. The list is the
      artefact; the number is derived from it and must be re-derived, never
      decremented.* The sweep ran 2026-08-18; what it *settled* is in `git log`,
      not here, and what it did not is below. Three read-only inventories
      plus a first-hand pass over [`Interop/`](src/BrowserAI/Interop), the build
      files and [`build/`](build) examined **598 load-bearing justifications**:
      **309 measured here**, **226 cited to a source**, **63 assumed**. Of the
      63, **13 were settled by measurement and 11 relabelled** in the same pass,
      **and two more were measured later the same day -- 15 settled in all**. The
      rest, each stated as fact, load-bearing, undated and uncited, and each
      cheap:

      ***Corrected 2026-08-18 (previously "the four highest-value remainders
      have their own items above")*** -- **two of the four are now measured and
      their items are deleted**, which is what this file's own rule asks for.
      `browser_annotate`'s window and its unbounded wait went to
      [kb](internals/kb/playwright/tools-and-artifacts.md#what-browser_annotate-actually-does----measured-2026-08-18),
      cited from `browser_annotate`'s own `deny` row in `tool-verdicts.json`
      ***(corrected 2026-08-26, previously "cited from
      `SessionToolPolicy.IsWithheldFromTheSurface` -- the citation moved there when
      the refusal became a withholding")*** -- and covered by re-verification
      row 94; the DPAPI claim that removed the permission layer went to
      [kb](internals/kb/chromium/profiles.md#chromiums-cookie-store-and-what-it-takes-to-read-one----measured-2026-08-18),
      cited from all six documents that used to cite each other, and covered by
      row 95. **Both confirmed the decision they had been holding up**, which is
      the outcome that makes an unmeasured justification easiest to leave
      standing and is exactly why they were the two worth taking first. ⚠️ *The
      sentence that followed is corrected 2026-08-26 (previously "The two
      remainders with items above are the browser-reinstall rename and
      headless-with-storage").* **Neither has an item above any more.** The
      browser-reinstall rename shipped, and headless-with-storage was settled by
      [the charter](internals/DECISIONS.md#what-browserai-does-not-defend-against): the
      reason it was refused on was a security reason of exactly the class that is
      now a stated non-goal, and there is no session mode left to refuse in any
      case.

      ***A third is done, 2026-08-19.*** `LongPathsEnabled` is now recorded where
      the long-path guarantee is claimed -- read off the reference machine as `1`
      (`REG_DWORD`) on Windows 10.0.26200 and stamped `[MACHINE]`
      ([kb](internals/kb/toolchain.md#what-a-nativeaot-publish-emits)) -- with the half that
      is still unknown named and not implied: **nothing has run against
      `LongPathsEnabled = 0`**, and the product makes no check and emits no
      diagnostic that would name it.

      **In [`internals/kb/`](internals/kb/README.md)** -- a measurement store, so an assumed entry
      there is a category violation. *"The damage is a lost session rather than corruption"* is why nothing
      defends against Velopack's `force_stop_package`, while another article
      asserts concurrent profile writers cause *"silent corruption"* -- neither
      was run. *"The 156 denials do not matter"* infers the denied set is all
      SYSTEM from the denial itself, and leans on a claim marked `[UNVERIFIED]`
      elsewhere. *"Schemas are deferred"* is the whole reason `ServerInstructions`
      exists, and the 2026-08-18 capture that could have retired it was performed
      and the sentence left standing beside it. Then: `spawn EFTYPE` forever ·
      screenshots not byte-stable · the stale-browser GC blast radius · *"39
      binaries"*, which is Firefox's measured count asserted of Chromium ·
      *"768 MB"*, a derived sum with no date, the same construction this
      repository has already retracted twice · and `Console.ReadKey`'s
      console-attached arm, the redirected arm now being measured.

      ***Two of those are done, 2026-08-19.*** The *"39 binaries"* sentence no
      longer asserts Firefox's measured count of Chromium -- Chromium's is
      unmeasurable while the check does not run at all, and saying so is the
      honest form; it gained a [hazard row](internals/HAZARDS.md#hazard-index), because
      offering `browser: "firefox"` moved the measured half onto a shipped path.
      And the Firefox provisioning pair was **re-measured, not adjusted**:
      it had been the Firefox archive and directory alone beside Chromium's
      whole-run figures, which is a different predicate wearing the same units.

      **In [`src/`](src/BrowserAI)** -- the update stall budget is sized off
      Playwright's socket timeout, a different downloader in a different runtime ·
      the crash tripwire's *"nothing that is working can reach it"* covers the
      download and not the unbounded `CheckAsync` · *"the SDK refuses to negotiate
      BELOW a pinned version"* decides how much the explicit check is doing ·
      *"durable"* is used four times meaning *survives this process* against a kb
      entry that reserves the word for *survives the machine* · *"an unhandled
      exception is not guaranteed to unwind the stack"* is the entire crash-log
      design · *"a shim cannot be started without `cmd.exe`"* cites two kb entries
      about other subjects · *"nothing a child writes to stderr can be lost"* is
      broader than both the measurement and the code, which abandons the pump
      after 2 s · `win` as Velopack's default channel · and *"a rollback always
      reports zero"*.

      ***A fourth is off the list, 2026-08-26, and it left in two pieces.*** The
      entry was *"the `NUL.png` and trailing-dot filename refusals"*, in
      `ArtifactFilename`. **That refusal is deleted** with the whole `filename`
      gate, and what it protected against is now an
      [open hazard row](internals/HAZARDS.md#hazard-index), not an assumed
      justification. **The same claim about a session DIRECTORY is now measured**,
      not assumed: `CanonicalPath` refuses a trailing dot, a trailing
      space, a reserved device name, an alternate data stream and a wildcard
      before `Path.GetFullPath` can rewrite them, and `C:\work\NUL` was measured
      coming back as `\\.\NUL`. So the justification did not survive by being
      re-argued; the question it stood on was answered on one path and deleted on
      the other.

      **In the top-level documents** -- SmartScreen *"instant reputation"* for
      ~$10/mo is the basis on which somebody will one day spend money, and
      *instant* is the historically EV-only property · `claude mcp list` exit
      codes carry **no client version**, in a repository that stamps every other
      client fact · *"upstream renamed one of its own tools inside four months"*
      is labelled *the deciding argument* for never renaming and names no version
      pair · the flat-namespace reason for the `browserai_` prefix, when the one
      client that matters delivers tools as `mcp__<server>__<tool>` · Chrome's
      `ProcessSingleton` forwarding · MTP IDE discovery for two vendors with no
      versions · two [`STACK.md`](internals/STACK.md) rows justifying components **nothing
      in the tree references** · *"a one-step locked build passes while resolving
      nothing"*, where the cited NU1512 describes a loud failure and the
      conclusion drawn is a silent one · Node v26's `node.exe` being *"10 MB
      larger"* · and the single 2023 statement by an unnamed Google engineer that
      is the entire basis for *Chrome for Testing may not be redistributed*, and
      therefore for first-run provisioning existing at all.

      **What the sweep could not cover.** [`tests/`](tests) was read only where a
      claim pointed into it, [`internals/reviews/`](internals/reviews/README.md) was not
      swept, and the three inventories judged a citation sound on the
      *specificity* of the pointer without opening most upstream sources -- so
      **the cited-to-a-source count is an upper bound and the assumed count a
      lower one**. Two of the three found exactly that whenever they did follow a
      chain to its end.

- [x] **Make the marker entry answer every MANUAL re-verification row by name.**
      [The gate](internals/TESTING.md#what-the-marker-records) requires each
      [`upstream-review.json`](upstream-review.json) entry to gain two fields.
      **`snapshots` is built as of 2026-09-23** and this item is the other one.

      ⚠️ ***Narrowed 2026-09-23 (previously "Make the marker entry adjudicate
      what moved -- at the first real bump, not before", covering both fields).***
      The premise the old item rested on expired: it said that at a baseline there
      is nothing to adjudicate, so the fields could only be satisfied by typing a
      review that did not happen. **That has not been true since 2026-09-15.**
      Three real bumps have landed -- `@playwright/mcp` twice, `playwright-core`
      three times, `Velopack` 1.2.0 to 1.2.158 -- and every one of them adjudicated
      what moved, in prose, in `notes`. So the `snapshots` block was not written to
      make a suite green; it was **reduced from the notes those reviews already
      carried**, one line per golden snapshot per entry, with
      `UpstreamReviewTests.EveryEntryAdjudicatesEveryGoldenSnapshotByName` holding
      the file list in both directions.

      **What is left is `reverification`, and its premise has NOT expired.** An
      outcome for every manual row, by name, is around forty answers per entry, and
      the reviews that have happened answer a named handful each -- rows 10, 17, 19,
      21 and a few more -- and not all of them. Writing the rest today means
      typing forty outcomes nobody measured, which is
      [the one act the procedure exists to forbid](internals/UPSTREAM-REVIEW.md). **The gap
      is not the field; it is that a full manual pass has never been run**, and the
      field is what would make that visible.

      **What to do:** at the next review, answer every manual row or say in the
      entry which ones were not reached and why, then add the field and the test.
      The test is the easy half and is written in outline already -- the same
      both-directions shape as the snapshots arm, over
      [the manual rows](internals/kb/re-verification.md) instead of over four files.

      **Done 2026-12-26.** The full manual pass was run on 2026-12-25 and
      2026-12-26, and `reverification` in
      [`upstream-review.json`](upstream-review.json) answers 181 manual rows by
      name, nine of which the same round added: 179 run, four of them taken on to
      the version reviewed by one proof, and 2 not reached, 115 and 218, each with
      what it needs. *Corrected that day (previously "around forty answers per
      entry"): the number was never counted. The word* manual *stood in 167 of the
      244 rows; ten more rows left a half to a person without saying so and say it
      now, and five that say it are a test's by now.* The answers stand in one block
      for the file and not in each entry, because a row can rest on several
      upstreams.
      `UpstreamReviewTests.EveryManualReVerificationRowIsAnsweredByNameAtTheReviewedVersions`
      holds them, [the procedure](internals/UPSTREAM-REVIEW.md#the-manual-re-verification-rows)
      says how the next bump answers them, and
      [the evidence](internals/evidence/2026-12-25-reverify/README.md) is kept.
      ✅ *Added 2026-12-28 by addition:* 115 and 218 were run that day on the maintainer's desktop with
      his go, and 114 again with them; all three held
      ([evidence](internals/evidence/2026-12-28-desktop-rows/README.md)). No row is left that was not
      reached.

## Residue outside the app root

- [x] **Find out whether BrowserAI can reap the browser descriptors Playwright
      leaves in `%LOCALAPPDATA%\ms-playwright\b\`, and whether reaping them is
      safe.** Every browser this product launches leaves one JSON file there
      naming the `playwrightLib` path, the window title and the whole
      `launchOptions`, and **nothing BrowserAI runs ever removes one**. Measured
      2026-09-16 on the maintainer's machine: **26,891 files, 44,652,496 bytes
      (42.6 MiB)**, oldest 2026-08-14, growing by roughly a thousand a day of
      running the suite. Every record names this repository's own payload and a
      `downloadsPath` under `.work\test-scratch`, so today it is the **suite's**
      residue, not any install's -- but the same code runs in the shipped
      product, so a heavy user accumulates the same thing with their own paths in
      it. [Hazard row](internals/HAZARDS.md#hazard-index) ·
      [kb](internals/kb/playwright/tools-and-artifacts.md#every-launched-browser-leaves-a-descriptor-in-localappdatams-playwrightb-and-nothing-reaps-it----measured-2026-09-16).

      ⚠️ **The cheap answer has already been checked for and is not
      there.** The directory is `defaultCacheDirectory()` + `ms-playwright\b`,
      and `computeDefaultCacheDirectory()` on Windows reads **`LOCALAPPDATA` and
      nothing else** -- read in `coreBundle.js` at `playwright-core`
      1.64.0-alpha-2026-09-14. `PLAYWRIGHT_BROWSERS_PATH` does not move it and no
      other variable does, so the suite cannot point it at scratch and this is
      not a one-line fix.

      **What to actually do.** (1) Establish whether `ServerRegistry.list()` --
      which unlinks every descriptor it cannot connect to -- is reachable from
      anything BrowserAI already calls, or whether the MCP child could be asked
      to run it at a point where it is about to exit anyway. (2) Establish what
      it would reap: the unlink is keyed on *cannot connect*, which is a
      machine-wide judgement, not a session-scoped one, so a peer's live
      descriptors are the thing to prove safe before anything is called. (3) If
      neither is safe, decide whether BrowserAI removes **only the guids it
      launched itself**, which it knows, and where that would hook -- the same
      place the session's browser is closed. **Never a wildcard sweep of somebody
      else's cache directory**: this product's rule about never acting on a path
      it does not own applies to a directory as much as to a process.

      **A plantable test exists for the outcome, whatever it is**: a product run
      that leaves nothing new under that directory, with the count taken before
      and after.

      ✅ **CLOSED 2026-12-21, and the outcome is that Playwright stopped writing them.**
      `@playwright/mcp` 0.0.88 writes a descriptor only for a browser its configuration
      asks it to bind, by `--bind`, `PLAYWRIGHT_MCP_BIND` or `browser.bind`, and
      BrowserAI asks for none. That is the plantable test above, as
      `PlaywrightRegistryTests.ABrowserASessionOpensIsNotListedInPlaywrightsRegistry`,
      one Chromium and one Firefox session through the published server: on the 0.0.85
      payload, the control, each found one descriptor naming its session's profile, and
      on 0.0.88 none. So the reap T7 c built went, `ServerRegistryReap` and its calls with
      it, and what older versions left is removed by `ServerRegistryResidue` at each
      start of the background, inside the stray sweep's gate: a descriptor whose title is
      BrowserAI's, whose library is a BrowserAI payload's `playwright-core` and whose
      pipe is no longer there, and no other file. It opens no pipe, so it never connects
      to anybody's browser. The hazard row about other programs attaching to a session's
      browser closed with it ([`HAZARDS.md`](internals/HAZARDS.md#hazard-index)).

## Upstream asks

- [x] **Ask `@playwright/mcp` for an option that emits absolute paths in tool
      results.** ✅ **CLOSED 2026-09-21. The exit fired and the fix now arrives by
      the wrapper's own pin.** `@playwright/mcp` **0.0.82**, published
      2026-09-18T23:38Z, declares `playwright-core`
      **1.64.0-alpha-1789764292000**, whose own bundle carries
      [#42673](https://github.com/microsoft/playwright/pull/42673) -- measured on
      the rebuilt payload by the grep the override was taken on, with its
      negative control: `PLAYWRIGHT_MCP_FILE_PATHS` **2**, `file-paths` **3**,
      `filePaths` **8**, identical to the override's own bundle against 0 and 2
      in the build the wrapper used to pin. The `overrides` block is deleted, the
      payload was rebuilt through the build's own resolver, and
      [the review](internals/UPSTREAM-REVIEW.md) was run end to end against the roll.
      **`config-schema.d.ts` was the snapshot to read first and it said what step
      3 of the watch item predicted**: `filePaths?: 'relative' | 'absolute'` is
      declared now, which is a confirmation, not a change -- BrowserAI had
      been writing the key for four days against typings that did not carry it,
      survivable only because `loadConfig` validates nothing.

      *Corrected 2026-09-21 (previously "✅ **ADOPTED 2026-09-17 -- the fix is in
      the build, the ask is answered, and THE ROW STAYS OPEN FOR ITS EXIT rather
      than for its outcome.**"). Nothing below is retracted: the adoption was
      real on 2026-09-17 and what was outstanding was the exception it rested
      on.*

      **What is done.** `filePaths: "absolute"` is written in every generated
      child config (`BrowserConfiguration.FilePaths`, required by
      `RequiredSessionOpinions`, with `PLAYWRIGHT_MCP_FILE_PATHS` refused so
      nothing inherited can redirect it), and `ConfigRoundTripTests` makes a
      running child hand the key back. **Every pointer shape was measured, before
      and after and end to end, and all of them are absolute** -- the screenshot,
      PDF and storage-state links, the snapshot link, both console log pointers,
      the download line, the binary response body line, the network-requests
      link and the four trace links, including the two the pull request's own
      body did not name.
      [kb](internals/kb/playwright/tools-and-artifacts.md#every-artifact-pointer-a-tool-result-carries-is-absolute----measured-2026-09-17)
      carries the table, [`internals/probes/2026-09-17-file-paths`](internals/probes/2026-09-17-file-paths/README.md)
      the rig.

      ⚠️ **One shape named in the PR body was NOT driven: the paused-debugger
      location.** It is the fourth `Response._printablePath` call site and so is
      covered by construction -- which is a reading of the bundle, not a
      measurement, and it is recorded as owed, not claimed. Provoking it
      needs a paused session, which is a different rig.

      ✅ **What the row WAS still open for, and is not any more: the exit.**
      *Kept in the past tense and not deleted, because it is the record of an
      adoption that rested on an exception and of how that ended -- four days.*
      The version carrying the fix
      was reached through a **dated `playwright-core` override**
      ([DECISIONS](internals/DECISIONS.md#the-two-exceptions-to-the-versioning-policy)),
      because `@playwright/mcp` `latest` is still 0.0.81 and still pins
      1.64.0-alpha-2026-09-14 exactly. **The exit condition is: `@playwright/mcp`
      `latest` pins a `playwright-core` at or above 1.64.0-alpha-2026-09-17.** On
      that day the `overrides` block and its `//overrides` note are deleted from
      [`build/payload/package.json`](build/payload/package.json), the payload is
      rebuilt, and the deletion is recorded in `upstream-review.json` and
      `DECISIONS.md`. **Nobody has to remember it**:
      `PayloadTests.TheDatedPlaywrightCoreOverrideIsStillNeeded` goes red off the
      committed lock and [`build/Build-Payload.ps1`](build/Build-Payload.ps1)
      refuses the build off the live resolution, each naming the file and the key.
      **This row was closed when the exit fired and not before** -- an adoption
      that rests on an exception is not finished while the exception stands -- and
      it fired on **2026-09-21**. **The standing watch item that carried the
      deletion, step by step, is
      [WATCH for the `@playwright/mcp` release that carries #42497](#upstream-asks)
      further down this section**; this row and that one closed together, as they
      were written to.

      ⚠️ **What the instruments actually did is worth the sentence, because it
      is not what the paragraph above expected.** Neither went red. Both
      **refused to answer**: the exit compared versions through a regex matching
      `<major>.<minor>.<patch>[-alpha-YYYY-MM-DD]`, and 0.0.82 pins a 13-digit
      epoch-milliseconds alpha from a different shape family, so each threw and
      said to adjudicate by hand. That was the designed behaviour -- silently
      calling an unorderable shape *lower* is what keeps an override alive past
      its own exit -- and it is what put the decision in front of a human on the
      right day. **The daily drift check is what noticed**, on 2026-09-21,
      before anything was rebuilt.

      Every file the child produces is named in the answer with a path
      relative to the child's working directory, and the six shapes all come from
      two call sites in `Response`. A client that is not a process with a working
      directory cannot resolve those, which is every LLM reading a tool result.
      There is no configuration key for it today; verified against the shipped
      bundle at `@playwright/mcp` 0.0.79 / `playwright-core`
      1.63.0-alpha-2026-08-05, 2026-08-25.

      ⚠️ **BrowserAI no longer works around it at all, 2026-08-26** *(previously
      "BrowserAI works around it by naming every artifact absolutely in its own
      result note and saying so in one sentence, which is a workaround rather
      than a fix")*. The result note is deleted with artifact routing: every
      answer is the child's own bytes, so those six relative pointers now reach a
      model unaccompanied. **That makes the ask stronger, not weaker** --
      there is no workaround left to weigh against it -- and it is the one thing
      an upstream option would fix that nothing on this side can.

      **File this text, unchanged:**

      > **Title:** Option for absolute paths in tool result links
      >
      > Tool results name generated files with paths relative to the server's
      > working directory, for example `- [Snapshot](./page-2026-08-25T09-14-22-104Z.yml)`.
      >
      > A client that is not a process with a working directory cannot resolve
      > these. This is the normal case when the consumer is a model rather than
      > a shell.
      >
      > Request: a config option such as `pointerPaths: "absolute" | "relative"`,
      > default `relative`, that makes the path returned by
      > `Response._computeRelativeTo` absolute.
      >
      > It would cover the screenshot, PDF and storage-state links, the snapshot
      > link, the console log link, the download line, binary response body
      > lines, and the trace links. They all resolve through the same two call
      > sites.

      Filed: https://github.com/microsoft/playwright-mcp/issues/1725 (2026-08-27)

      ⚠️ **TRANSFERRED BY UPSTREAM, and the watch item below fired on it.**
      *Added 2026-09-14; the line above is left standing because it is where the
      trail starts.* It is now
      [microsoft/playwright#42497](https://github.com/microsoft/playwright/issues/42497),
      retitled *"[MCP] Option for absolute paths in tool result links"* -- **the
      move was upstream's own doing, not ours**, which is the one outcome
      the watch item's options did not name.

      ✅ **GRANTED AND MERGED -- *corrected 2026-09-17 (previously "**OPEN and
      TRIAGED**: `dgozman` asked for a repro on 2026-09-02 and again on
      2026-09-03, a second reporter joined the same day, and
      [PR #42673](https://github.com/microsoft/playwright/pull/42673) --
      *\"feat(mcp): add `--file-paths=absolute` for absolute paths in tool
      results\"*, by `pavelfeldman`, +67/-6 over 7 files -- is **open and
      configured to close it**. Read 2026-09-15: still open, `mergeable_state`
      unstable, last touched 2026-09-14")*.**
      [PR #42673](https://github.com/microsoft/playwright/pull/42673) was merged
      by `pavelfeldman` at **2026-09-16T15:38:22Z**, and
      [#42497](https://github.com/microsoft/playwright/issues/42497) closed
      `completed` one second later, by the merge, not by a reply --
      **nobody from this side ever answered `dgozman`'s request for a repro**,
      which is worth recording because it is not why it was granted. Read
      2026-09-17 from the API: `merged: true`, `merged_by: pavelfeldman`,
      `closed_by_pull_requests` naming #42673 as `MERGED`.

      ⚠️ **IT IS NOT REACHABLE BY THIS BUILD, AND THAT IS THE WHOLE STATE OF
      THIS ROW.** The flag, the `filePaths` config key and
      `PLAYWRIGHT_MCP_FILE_PATHS` are carried by `playwright-core`
      **1.64.0-alpha-2026-09-17**, which is that package's `next` dist-tag; and
      `@playwright/mcp` `latest` is **0.0.81**, which pins `playwright-core`
      **1.64.0-alpha-2026-09-14 exactly**. Both read 2026-09-17. So there is
      **no drift by the build rule** -- the resolver takes the pin out of
      `@playwright/mcp`'s own dependencies, never npm `latest` -- and nothing is
      owed until the next `@playwright/mcp` roll.

      **THE ADOPTION PLAN, written now so the roll is a review, not a
      design**, and [the review procedure](internals/UPSTREAM-REVIEW.md) is what executes
      it:

      1. **Write `filePaths: "absolute"` explicitly in the generated config.**
         Upstream's default is `relative`, and this project's doctrine is
         written-rather-than-omitted: a stance taken by silence is a stance
         nobody can find.
      2. **Put `PLAYWRIGHT_MCP_FILE_PATHS` in `ChildEnvironment`'s refused
         list.** The generator writes the key, so an inherited environment
         variable would be a second, invisible answer to a question the config
         already answers -- which is the same argument every other
         `PLAYWRIGHT_MCP_*` refusal rests on.
      3. **`RequiredSessionOpinions`** gains it, so a config that stops carrying
         the key is a red build, not a silent revert to `relative`.
      4. **Both snapshots move**: `cli-help.txt` for the flag and
         `config-schema.d.ts` for the key, and both are adjudicated under
         [`UPSTREAM-REVIEW.md`](internals/UPSTREAM-REVIEW.md) and not regenerated.

      **This row stays open until the roll**, because a resolved ask whose fix
      nobody can install is not a closed item -- it is a scheduled one.

      ✅ **THE REPLY IS POSTED, AND THE ADOPTION IS NO LONGER WAITING FOR THE
      ROLL.** *Added 2026-09-17; nothing above is retracted.* Two things moved on
      the same day.

      1. **`dgozman`'s request for a repro was finally answered**, under the
         maintainer's own account, at
         [#42497 (comment)](https://github.com/microsoft/playwright/issues/42497#issuecomment-5713988873):
         an apology for the delay, how the server is started, why a relative
         link does not resolve for either the model or the human reading it, and
         a thank-you. 1,187 bytes, plain ASCII, LF only; the posted body was
         fetched back and compared against the approved text. The sentence above
         -- *nobody from this side ever answered* -- was true when it was written
         and is now history, not state.
      2. **The pin is being overridden instead of waited out (Q210 = a).** The
         maintainer's instruction was to adopt the fix and re-release `v1.0.0`
         and not wait for `@playwright/mcp` to roll, so `playwright-core` is
         to be overridden to **1.64.0-alpha-2026-09-17** underneath
         `@playwright/mcp` 0.0.81, as a **dated exception with a written exit**:
         it is deleted the day `@playwright/mcp` `latest` pins that alpha or
         later. That conflicts with *everything floats, never pin*, so it is
         recorded as an exception, not absorbed, and it is taken through
         [the review procedure](internals/UPSTREAM-REVIEW.md) with the four steps above
         unchanged. **The same roll brings a new tool, `browser_emulate_media`**,
         which needs a verdict before deny-by-default reddens the suite; the
         maintainer answered `allow` (Q209 = a).

      **The row still stays open**, and what it is waiting for has changed: the
      review, not the roll.

- [x] **Ask `@playwright/mcp` to stop returning an empty image when a WebP
      screenshot exceeds WebP's own dimension limit.** `browser_take_screenshot`
      with `type: "webp"` and `fullPage: true` over a document taller than
      **16,383 px** returns a zero-length inline image **and** writes a
      zero-byte file, with `isError: false` -- a silent success that produces
      nothing. The bracket is exact: **16,383 px gives a valid 12,284-byte
      VP8X at 1280x16383, and 16,384 px gives 0 bytes**, with `png` (137,816 B)
      and `jpeg` (768,991 B) both fine at the same height. Measured 2026-09-14
      **on the raw child with no BrowserAI process on the path**, and reproduced
      on both binaries the child will drive -- the provisioned `chromium-1243`
      153.0.8010.12 and the machine's own Google Chrome 153.0.8010.37 -- with a
      live pid-tree walk recording which one each run actually drove. Evidence:
      [`internals/evidence/2026-09-14-webp-ask/`](internals/evidence/2026-09-14-webp-ask/README.md);
      the measurement is in
      [kb](internals/kb/playwright/tools-and-artifacts.md#a-webp-screenshot-past-16383-px-comes-back-as-zero-bytes-with-iserror-false----measured-2026-09-14)
      and the consequence in [HAZARDS](internals/HAZARDS.md#hazard-index). A duplicate
      search was run over both trackers with the term-AND REST API after a
      phrase-matching flaw in the first pass was exposed by its own controls;
      the nearest neighbour is
      [microsoft/playwright#13496](https://github.com/microsoft/playwright/issues/13496)
      (2022, closed), which is PNG tiling above 16,384 px in **headed** mode and
      a different defect.

      **File this text, unchanged:**

      > **Title:** [MCP] WebP screenshot above 16383 px returns an empty image
      >
      > browser_take_screenshot with type webp and fullPage on a document taller
      > than 16383 px returns an empty image and writes a zero-byte file, with no
      > error. 16383 px works, 16384 px does not. png and jpeg are fine at the
      > same heights.
      >
      > This looks like the WebP dimension limit surfacing as success. An error,
      > or a fallback to png above the limit, would make the result honest.
      >
      > Seen with @playwright/mcp 0.0.80, playwright-core
      > 1.63.0-alpha-2026-08-31, Chromium 153.0.8010.12, Windows 11.

      Filed: https://github.com/microsoft/playwright/issues/42717 (2026-09-14)

      **Filed in the monorepo with an `[MCP]` title prefix**, which is where the
      watch item below had already decided asks go -- and by the time this one was
      posted the watch item's signal had fired for a second reason, so it was
      never a judgement call. The posted body is byte-identical to the draft
      above (sha256 `9011ed28b20db5e0...`, re-read from the live issue 2026-09-15),
      and the ask text carries **zero non-ASCII bytes**, checked with a control
      that planted U+2014 and U+00A0 and found them.

      ⚠️ **THAT FIX WAS CLOSED UNMERGED, AND THE SETTLEMENT CONDITION IS
      UNCHANGED -- *corrected 2026-09-17 (previously "⚠️ **Somebody has already
      opened a fix, 2026-09-15.**
      [PR #42721](https://github.com/microsoft/playwright/pull/42721) --
      *\"fix(screenshot): error when webp dimensions exceed 16383px limit\"*, by
      `mohanram-dev`, who commented that it *\"validat[es] WebP's 16,383px
      specification limit across render scales and guard[s] against silent
      0-byte screenshot buffers\"* -- is open and configured to close #42717. It
      is **not** by a Playwright maintainer, so it is a proposal rather than an
      outcome")*.* Read 2026-09-17 from the API: `state: closed`,
      **`merged: false`**, closed **2026-09-16T00:15:20Z** -- and the reason is
      the single comment on it, by `dcrousso`, verbatim:

      > this is really an upstream issue and should be fixed there instead (and
      > also i dont think it's really all that likely/common for a screenshot to
      > be that large in the first place)

      **So the path moved and the destination did not.** The fix is now expected
      in **Chromium**, not in Playwright -- CL 8416650, *"DevTools: report
      screenshot encoding failures"*, status **NEW** as of 2026-09-16 -- which
      means it arrives through a browser revision bump, not through a
      `playwright-core` change, and there is no PR on this side to watch any
      more. **What settles this item is exactly what settled it before**: a
      released build in which a 16,384 px webp screenshot errors instead of
      returning empty, which the drift check surfaces and the review measures.
      The proposal being closed is not evidence that the behaviour is
      acceptable; the two hazard rows stand.

      ⚠️ **The second half of `dcrousso`'s comment is a judgement about
      likelihood and is recorded and not accepted.** This project met it on
      an ordinary full-page screenshot of a long document, which is what the ask
      says.

      ⚠️ **RE-STAMPED 2026-09-23. NOTHING HAS MOVED ON EITHER SIDE, AND THAT
      IS THE FINDING.** A watch whose last reading is nine days old reads the same
      as one nobody has looked at, so the readings are written down with their
      date:

      - [**#42717**](https://github.com/microsoft/playwright/issues/42717) is
        still **open**, labelled **`v1.64`** and assigned to **`dcrousso`** --
        so it is triaged and owned, not ignored.
      - [**PR #42721**](https://github.com/microsoft/playwright/pull/42721) is
        still **closed and unmerged**. Nothing has replaced it.
      - **Chromium CL 8416650** -- *DevTools: report screenshot encoding
        failures* -- is still status **NEW**, with **Code-Owners unsatisfied** as
        of **2026-09-21**. An unsatisfied owner review is what stands between it
        and landing; it is not waiting on anything this side does.
      - **No `playwright`-side change of any kind** has appeared for this.
      - **`@playwright/mcp` 0.0.82 is what the payload runs**, and today's
        `playwright-core` next alpha carries **the same chromium 1246** -- so the
        revision that would carry a fix has not moved either.

      ⚠️ **THE TRIGGER MOVED AND THE INSTRUMENT FOLLOWED IT.** Because the fix
      is expected in Chromium, what settles this arrives on a **browser
      revision** and not on a wrapper bump, which
      [re-verification row 122](internals/kb/re-verification.md) was keyed on.
      **Row 138 is the browser-revision half**, added 2026-09-23, and its
      re-check is exactly row 122's measurement re-run at the new revision.
      Both rows stay: either route would settle the fact, and deleting the one
      that now looks unlikely is how a route nobody is watching gets taken. So
      the drift check surfaces this item the moment a revision moves, which is
      the one thing that was missing -- this item was watching a tracker nobody
      on this side controls, with nothing scheduled to make anybody look.

      **The settlement condition is unchanged:** a released build in which a
      16,384 px `webp` screenshot errors instead of returning empty. **This item
      stays open as a watch**, not as work.
      ✅ **CLOSED 2026-11-17: the settlement condition is met.** Chrome for Testing
      158.0.8127.18 (`chromium-1254`), which `@playwright/mcp` 0.0.85 provisions, answers a
      16,384 px `webp` with `isError` and *"Protocol error (Page.captureScreenshot): Unable to
      encode screenshot"*, measured on the raw child by
      [re-verification rows 122 and 138](internals/kb/re-verification.md) that day
      ([kb](internals/kb/playwright/tools-and-artifacts.md#a-webp-screenshot-past-16383-px-comes-back-as-zero-bytes-with-iserror-false----measured-2026-09-14)).
      #42717 was closed as completed on 2026-10-19. The hazard row is closed with it.

- [x] **WATCH for the `@playwright/mcp` release that carries #42497, and delete
      the override when it lands.** ✅ **CLOSED 2026-09-21. Condition met
      2026-09-18, acted on 2026-09-21, override removed at commit `37abb9a`.**
      *Added 2026-09-17 at the maintainer's
      instruction, in his words: "Do not forget to add monitoring when
      microsoft/playwright#42497 enters a release and removing our pin".* This
      was the standing half of the
      [dated exception](internals/DECISIONS.md#the-two-exceptions-to-the-versioning-policy);
      the adoption itself is [ask #1](#upstream-asks) above, and the two closed
      together as they were written to.

      **HOW IT WENT, against the five steps below.** The condition was met by
      `@playwright/mcp` **0.0.82**, published 2026-09-18T23:38Z, pinning
      `playwright-core` **1.64.0-alpha-1789764292000** -- which is **at or above**
      `1.64.0-alpha-2026-09-17` in substance and **unorderable against it** as a
      string, and that distinction is the one thing this item did not anticipate.
      Steps 1, 2 and 3 ran as written: the `overrides` block and its note are
      gone, the rebuild printed
      `playwright-core: 1.64.0-alpha-1789764292000 (@playwright/mcp's own exact
      dependency, not npm latest)`, and the review found `filePaths` in
      `config-schema.d.ts` exactly as step 3 predicted. **Step 4 was recorded
      differently from how it is written here**: the DECISIONS section records
      the exception as **ENDED** and still counts **two**, because an exception
      that ran its course is a worked example of how one is allowed to work,
      not a slot that reopens -- the correction is stamped there.
      **Step 5 is this.**

      ⚠️ **The monitoring worked and not in the shape paragraph (2) below
      predicts.** Neither instrument went red on the day: both **refused to
      order** the epoch-stamped version and said a human must adjudicate, which
      is their designed behaviour. So the exit was *unreadable*, not
      *unfired*, the **drift check** is what reported it, and the two instruments
      made ignoring it impossible in the way that actually matters -- by making
      the payload unbuildable until somebody decided. All three are retired with
      the override; the ordering was **not** widened to accept the new shape, and
      [DECISIONS](internals/DECISIONS.md#the-two-exceptions-to-the-versioning-policy) says
      why.

      **THE CONDITION.** `@playwright/mcp` `latest` publishes a version whose own
      `dependencies.playwright-core` is **at or above
      `1.64.0-alpha-2026-09-17`** -- the build carrying
      [#42673](https://github.com/microsoft/playwright/pull/42673), which closed
      [#42497](https://github.com/microsoft/playwright/issues/42497). Read it out
      of that version's own dependencies and never from npm `latest` for
      `playwright-core`, which is [the trap the drift table exists
      for](drift-check.json). As of 2026-09-17 `latest` is **0.0.81** and pins
      **1.64.0-alpha-2026-09-14**, so the condition is not met.

      **WHAT TO DO WHEN IT IS**, in order:

      1. **Delete the override.** In
         [`build/payload/package.json`](build/payload/package.json), remove the
         whole `"overrides"` object -- its only member is
         `"playwright-core": "1.64.0-alpha-2026-09-17"` -- and the `"//overrides"`
         note above it that explains why it was there. Nothing else in that file
         changes: `dependencies` stays `{"@playwright/mcp": "latest"}`.
      2. **Rebuild the payload** with `pwsh -File build/Build-Payload.ps1` and
         confirm it prints `playwright-core: <version> (@playwright/mcp's own
         exact dependency, not npm latest)` and not the override line. The
         wrapper's pin floats again from that moment, which is the whole point.
      3. **Run [the review](internals/UPSTREAM-REVIEW.md) against the roll**, because a
         roll is a version bump like any other and brings whatever else upstream
         changed with it. `config-schema.d.ts` is the snapshot to read first: it
         did **not** move on adoption, because the typings ship with the wrapper,
         so the roll is when `filePaths` finally appears in it -- a confirmation,
         not a change.
      4. **Record the deletion** in [`upstream-review.json`](upstream-review.json)
         and in the [DECISIONS exception
         section](internals/DECISIONS.md#the-two-exceptions-to-the-versioning-policy),
         which then describes **one** exception, not two and says so in
         its own heading.
      5. **Close this item and close [ask #1](#upstream-asks)**, which stays open
         for this and nothing else.

      **WHAT MONITORS IT, so it cannot be forgotten silently.** Two things, and
      neither is a person remembering. **(1)** The
      [daily drift check](AGENTS.md#the-daily-drift-check) resolves
      `@playwright/mcp` `latest` and its exact `playwright-core` dependency on
      every day of work, which is the read the condition above is stated in --
      `drift-check.json`'s `_how_to_resolve` now says where to take that number
      from and names this exit. **(2)** `PayloadTests.TheDatedPlaywrightCoreOverrideIsStillNeeded`
      **goes red on the day the condition is met**, off the committed lock, so it
      fires from a clean clone with no payload assembled; and
      [`build/Build-Payload.ps1`](build/Build-Payload.ps1) refuses to assemble a
      payload past the exit, off the live resolution. Both name the file and the
      key. The drift check is what notices *early*; the tests are what make
      ignoring it impossible.

- [x] **Watch both asks together, and be ready to move them to the monorepo.**
      ⚠️ **THE SIGNAL FIRED, 2026-09-14, and upstream took the decision this
      item was reserving.** *Everything below this paragraph is left exactly as
      it was written on 2026-08-27, because the reasoning is what makes the
      outcome readable -- what follows here is the answer arriving, not a
      correction of the question.* **Both issues were TRANSFERRED to
      `microsoft/playwright` by upstream itself**, which is neither of the two
      shapes the "What moves them" paragraph below anticipated: not a close with
      a redirect, and not silence. So the move happened and nothing on this side
      had to do it -- no re-filing, and nothing to close behind us, because a
      transfer carries the thread and redirects the old URL. **#1725 →
      [#42497](https://github.com/microsoft/playwright/issues/42497)**, open,
      triaged, with [PR #42673](https://github.com/microsoft/playwright/pull/42673)
      open and set to close it. **#1726 →
      [#42496](https://github.com/microsoft/playwright/issues/42496)**, closed
      `not_planned` 2026-09-08. Each ask's own entry above carries its tracking
      line.

      **What the answer settles, beyond these two.** The tracker question is
      decided by upstream's own action, not by the balance of evidence
      below: **asks go to `microsoft/playwright` with an `[MCP]` title prefix**,
      which is how the third ask was filed on the same day without this item
      having to be re-read. The "one signal decides for both" premise held
      exactly as written -- one transfer event answered both -- while the
      *outcomes* diverged, which is the distinction that premise was actually
      making: it was about where a report belongs, never about whether a report
      is accepted.

      **What is left to watch, and it is a different question.**
      [PR #42673](https://github.com/microsoft/playwright/pull/42673) shipping.
      When it lands in a released `@playwright/mcp`, the
      [daily drift check](AGENTS.md#the-daily-drift-check) surfaces the version,
      [the review](internals/UPSTREAM-REVIEW.md) adopts `--file-paths=absolute` -- a CLI
      flag, a `filePaths` config key and `PLAYWRIGHT_MCP_FILE_PATHS`, so the
      `cli-help.txt` and `config-schema.d.ts` snapshots both move and the
      environment allowlist gets a name to judge -- and the first ask resolves.
      Until then nothing here is owed: the ask is being implemented by upstream
      and advocacy would only repeat it.

      ✅ **HALF OF THAT HAPPENED -- *added 2026-09-17 by addition; the paragraph
      above is left standing because it is the prediction this is the outcome
      of*.** #42673 **merged** 2026-09-16T15:38:22Z and #42497 closed
      `completed`. What has **not** happened is the second clause: it is in
      `playwright-core` 1.64.0-alpha-2026-09-17 (`next`) and **not in any
      released `@playwright/mcp`** -- `latest` is 0.0.81, pinning
      1.64.0-alpha-2026-09-14 exactly -- so the drift check has nothing to
      surface and the adoption is still owed. The plan for it is written out in
      full under ask #1 above.

      ⚠️ **AND THE NEXT ROLL BRINGS A TOOL WITH IT, WHICH IS A SEPARATE
      DECISION AND A RED BUILD UNTIL IT IS TAKEN.** `playwright-core`
      1.64.0-alpha-2026-09-17 adds **`browser_emulate_media`** -- *"Emulate CSS
      media features for the page, for example switch between the light and dark
      color scheme"* -- declared `capability: 'core'`, so it is in upstream's
      **default** surface and arrives in `tools/list` the moment the payload
      rolls. That takes `browser_*` from **83 to 84 names with none removed or
      renamed**. [`tool-verdicts.json`](tool-verdicts.json) is **deny by
      default** and refuses a name it has no row for at startup, so the suite is
      red on exactly this until a human judges it -- which is the mechanism
      working, not a defect. A verdict is a judgement about this product and
      belongs to the maintainer; it is named here so the roll is not the first
      time anybody hears about it. *(Read 2026-09-17 from upstream's own source
      and from `tests/mcp/capabilities.spec.ts`, which lists it among the core
      tools.)*

      ✅ **IT WAS JUDGED `allow` THE SAME DAY, AND THE PREDICTED COUNT WAS
      WRONG BY ONE IN EVERY PREDICATE IT COULD HAVE MEANT.** *Corrected
      2026-09-17 (previously "That takes `browser_*` from **83 to 84** names with
      none removed or renamed"), re-counted off the regenerated snapshot and
      not from upstream's source.* **None removed and none renamed held
      exactly**, and the count did not: quoting each predicate before its number,
      the **internal registry** went 82 → 83, the **maximum exposed over MCP**
      73 → 74, the **default surface** 26 → 27, and **what BrowserAI advertises**
      71 → 72. Every name in the registry starts with `browser_`, so *"`browser_*`
      names"* is the registry figure and 83 → 84 matches none of them. The
      earlier number was read from upstream's source before the payload rolled,
      which is exactly the reading the snapshot exists to replace.

      **And what the declined one costs.** #42496 was the recorded closure path
      for the two Q128 hazard rows -- reused-filename overwrite, and Windows
      names stored under a different effective name. **That path is gone.** The
      rows stay `open`, the steering stands, and both now say in their own
      evidence that upstream declined and not that upstream has not answered
      yet. Nothing is re-filed.

      *The record as it stood on 2026-08-27 follows, unchanged.*

      They were filed into a tracker whose owner has asked people not to use it,
      and the call taken on 2026-08-27 was to leave them there and watch and
      not re-file. **One signal decides for both** -- they are two instances of
      the same judgment about the same tracker, filed four seconds apart, so
      whatever happens to either answers the question for the other, and
      watching them apart would only mean taking one decision twice.

      **What moves them.** Either issue closed with a redirect to the monorepo;
      or **both** left untriaged while `microsoft/playwright`'s `[MCP]:` issues
      go on being answered and closed around them. Silence in one tracker while
      the other moves is the same answer as a redirect, given slower.

      **Where they go.** [`microsoft/playwright`](https://github.com/microsoft/playwright/issues),
      one issue each, the ask bodies above unchanged, with **`[MCP]` as a title
      prefix** -- that is the convention there, and it is a *title* prefix,
      not a label:
      [#42363](https://github.com/microsoft/playwright/issues/42363) and
      [#42384](https://github.com/microsoft/playwright/issues/42384) both carry
      it in the title and both carry **no labels at all**, read 2026-08-27. Then
      close [#1725](https://github.com/microsoft/playwright-mcp/issues/1725) and
      [#1726](https://github.com/microsoft/playwright-mcp/issues/1726) with
      links to the new issues, so the trail leads forwards instead of stopping.

      **The evidence, both ways, because it does not point one way.** For
      moving:
      [playwright-mcp#1664](https://github.com/microsoft/playwright-mcp/issues/1664)
      is pinned and open -- *"⚠️ Please file issues at
      https://github.com/microsoft/playwright"*, opened 2026-06-29 by a
      Playwright maintainer -- and on 2026-08-27 that tracker held **three** open
      issues in total: the notice and these two. And the code both asks name is
      monorepo code already: `_computeRelativeTo` and `_writeFile` appear
      nowhere in the shipped payload except
      `playwright-core/lib/coreBundle.js`, which is where the MCP server's
      `Response` module now ships -- the `@playwright/mcp` package beside it is
      `cli.js` and `index.js` over that bundle (`@playwright/mcp` 0.0.79 /
      `playwright-core` 1.63.0-alpha-2026-08-05, read 2026-08-27). **Against
      moving, and this is why they were filed where they were:**
      [playwright-mcp#1716](https://github.com/microsoft/playwright-mcp/issues/1716)
      is ours, filed there on 2026-08-17 -- seven weeks *after* that notice -- and
      closed as fixed **9 h 52 min later** by a Playwright maintainer. A tracker
      nobody reads does not do that, so the notice is a preference, not a
      wall, and a first-hand exception ten days old outweighs it until something
      newer says otherwise. ⚠️ **Note which way #1716 cuts:** its fix landed in
      the monorepo, as
      [microsoft/playwright#42288](https://github.com/microsoft/playwright/pull/42288),
      so it is evidence for where the *code* lives and against where the
      *report* has to go.

      **One more to watch beside them.**
      [microsoft/playwright#42384](https://github.com/microsoft/playwright/issues/42384)
      -- *`[MCP]:` run-test-mcp-server writes `.playwright-mcp/` artifacts to the
      workspace root instead of the project's configured `outputDir`* -- open,
      filed 2026-08-24. It is **adjacent to the first ask and not a duplicate of
      it**: that one is about which directory artifacts land in, ours is about
      the form of the path a tool result names them by. It is worth watching
      because it is the same class of report in the other tracker, so how it is
      handled is the triage signal this item is waiting for.

      ⚠️ *Corrected 2026-11-17 by addition, read through GitHub's API on 2026-10-14
      and again on 2026-11-17, with the record above left as it stood.* Three of
      the issues it cites closed after it was written, and none has moved since
      2026-10-14. [#42363](https://github.com/microsoft/playwright/issues/42363) was
      closed as completed on 2026-08-28, when
      [PR #42365](https://github.com/microsoft/playwright/pull/42365) merged, and
      still carries the `[MCP]:` title prefix and no labels.
      [#42384](https://github.com/microsoft/playwright/issues/42384) was closed as not
      planned on 2026-08-31 by a Playwright collaborator, *"Closing because we lack
      the information to act on this issue"*, after a Playwright maintainer's
      question of 2026-08-25 went unanswered *(previously "open, filed
      2026-08-24")*. And
      [playwright-mcp#1664](https://github.com/microsoft/playwright-mcp/issues/1664),
      the notice, was closed and unpinned on 2026-10-03 *(previously "pinned and
      open")*.

- [x] **WATCH [microsoft/playwright#43089](https://github.com/microsoft/playwright/issues/43089),
      the Firefox safe-mode hang.** Posted 2026-10-03 under SixFive7 on the
      maintainer's word (Q313 and Q357), with the reproduction in a public
      [gist](https://gist.github.com/SixFive7/a80adceb13f39d360713dad9ff57b102).
      Measured against Playwright 1.63.0 and `playwright-core`
      1.64.0-alpha-1790635538000: a Shift key held while Firefox starts sends it
      into safe mode, whose dialog is invisible in headless mode, so a persistent
      launch hangs until its timeout. The issue asks for
      `MOZ_DISABLE_SAFE_MODE_KEY=1` in `Firefox.amendEnvironment`, the line Q312
      adds to BrowserAI's own `ChildEnvironment.Forced`. The comment drafted for
      [#40882](https://github.com/microsoft/playwright/issues/40882) was not
      posted. **What to do:** check the issue at least once a week until it
      closes, and bring any question from the Playwright team to the maintainer,
      because a reply goes out under his name and needs his word. When a release
      carries the fix, the upstream review decides whether BrowserAI's own line
      stays. If the issue is closed without a fix, record the reason here and
      keep the line.
      ⚠️ *Added 2026-10-13 by addition, read that day with the repository's issue
      search:* the issue was closed as fixed on 2026-10-08 at 17:59:31Z by
      [microsoft/playwright#43178](https://github.com/microsoft/playwright/pull/43178),
      *"fix(firefox): disable safe mode keyboard shortcut in environment"*, merged and
      labelled `v1.65`, so Playwright 1.65 sets the variable itself. **What to do now:**
      once the `playwright-core` the payload pins carries that pull request, run
      [the safe-mode probe](internals/probes/2026-09-25-firefox-safe-mode/README.md) as
      [re-verification row 168](internals/kb/re-verification.md) says, without BrowserAI's own
      variable; if the forced launch completes, take `MOZ_DISABLE_SAFE_MODE_KEY` out of
      `ChildEnvironment.Forced`, which is Q312 b's workaround, turn
      `ChildEnvironmentTests.EveryChildIsStartedWithFirefoxsSafeModeKeySwitchedOff` round
      or retire it with a remark, record it in the kb entry and row 168 with dated
      previously clauses, and close this item. Until then the line stays.
      ⚠️ *Added 2026-11-17 by addition:* the payload carries #43178 since `@playwright/mcp`
      0.0.85 (`playwright-core` 1.66.0-alpha-2026-11-09), adopted that day, and the variable
      is in the Firefox browser process's environment with nothing set in node's own,
      measured from the process's environment block
      ([kb](internals/kb/playwright/provisioning-and-timings.md#a-headless-firefox-that-starts-while-shift-is-held-never-finishes-launching----measured-2026-09-25)).
      The probe this item names was not run. **Taking `MOZ_DISABLE_SAFE_MODE_KEY` out of
      `ChildEnvironment.Forced` is put to the maintainer and not done**, because the line is
      the second exception `AGENTS.md` names and only he changes that rule. Until he decides,
      the line stays.
      ✅ **CLOSED 2026-11-17 by the maintainer's 197 b**, in his words verbatim: *"197 b"*.
      `MOZ_DISABLE_SAFE_MODE_KEY` left `ChildEnvironment.Forced`, the arm that held it is
      deleted, `SafeModeKeyTests.AgainstARealFirefoxASessionsBrowserStartsWithItsSafeModeKeySwitchedOff` reads the started Firefox's own
      environment and is planted red, with BrowserAI forcing the variable empty (*corrected 2026-11-18, previously "against the payload of 0.0.83": a binary built for 0.0.85 refuses a session child with the tool list of 0.0.83*), and `AGENTS.md`'s second
      exception is retired. The forced-restart probe was not run: the decision rests on the
      variable in the browser's environment, not on a stall.
- [x] **WATCH our comment on
      [microsoft/playwright#23047](https://github.com/microsoft/playwright/issues/23047),
      closed shadow roots.** Posted 2026-10-03 under SixFive7 on the maintainer's
      word (Q313 and Q357) as
      [this comment](https://github.com/microsoft/playwright/issues/23047#issuecomment-5964078825).
      Measured with `playwright-core` 1.63.0 and `@playwright/mcp` 0.0.83:
      content inside a closed shadow root is missing from `ariaSnapshot()` and
      from `browser_snapshot`, although the browser's own accessibility tree has
      it, so an agent can neither see it nor get a ref for it. The issue is a
      feature request, open since 2023 and labelled `P3-collecting-feedback`.
      **What to do:** check it at least once a week for replies, and bring any
      question to the maintainer. A fix would change what `browser_snapshot`
      returns, so the upstream review that adopts one re-runs the page from the
      comment.
      ⚠️ *Corrected 2026-11-17 by addition (previously "open since 2023 and
      labelled `P3-collecting-feedback`"), read through GitHub's API:* a Playwright
      maintainer closed the issue as not planned on 2026-10-31, in a sweep that
      closed every issue labelled `P3-collecting-feedback`, about a hundred, and
      retired the label; it carries `archive` now.
      [#43813](https://github.com/microsoft/playwright/issues/43813) says why, and
      asks anyone the request still matters to for a new issue against the latest
      Playwright with the concrete use case, linking back. Nobody answered our
      comment and no fix was made. A contributor's
      [#43820](https://github.com/microsoft/playwright/issues/43820), *"`Locator`
      support closed shadow root"*, was closed the same day with a Playwright
      member's answer that a snippet like its own is a reasonable workaround where
      a page has no open root mode for testing. **So no reply is left to watch for
      here.** Whether a new issue goes out is the maintainer's to decide, because
      it goes out under his name; the item stays open until he does.
      ✅ **CLOSED 2026-11-18 by the maintainer's 194 a**, in his words verbatim: *"194 I'd
      like to say option a. But is there any code or assumption that does anything with
      this?"* Nothing in `src` or `tests` names #23047 or a closed shadow root, read that
      day, which was his condition for a. No new issue goes out, and re-verification row
      174 still re-checks the snapshot at a roll, because the gap is upstream's.
- [x] **WATCH [microsoft/playwright#44199](https://github.com/microsoft/playwright/issues/44199),
      a tab in an isolated context missing from the HTTP Archive.** Posted
      2026-11-18T03:21:32Z under SixFive7 on the maintainer's 209 a. With
      `contextOptions.recordHar` set, `playwright-core` 1.66 records every isolated context
      into the one path and the default context's write at the close erases them
      ([kb](internals/kb/playwright/tools-and-artifacts.md#a-tab-in-an-isolated-context-is-missing-from-the-sessions-http-archive----measured-2026-11-18)).
      Until upstream fixes it BrowserAI refuses `browser_tabs` with `isolatedContext` in a
      session with `captureNetwork` on, by the maintainer's 208 a and b, in his words
      verbatim: *"208 a + b (until the upstream fix comes in)"*.
      **What to do:** check it at least once a week for replies, and bring any question to
      the maintainer. **It ends** with a Playwright release that gives each isolated
      context an archive of its own, or documents that `recordHar` covers the default
      context alone, measured with the issue's own reproduction, kept as
      `runs/U2-upstream-final/repro.mjs.txt` in
      [the evidence](internals/evidence/2026-11-18-isolated-context/README.md). On a fix, the
      `refuse` member of `browser_tabs`' row in `tool-verdicts.json` goes, with the note's
      first sentence, the sentence in `captureNetwork`'s description and the hazard row's
      refusal; on documentation alone, the question goes back to the maintainer.
      ✅ **CLOSED 2026-12-21.** Upstream closed #44199 as not planned on
      2026-11-20T21:45:08Z, read with `gh` that day: its comment says an explicit
      `recordHar.path` is honoured as given and recommends `browser_start_tracing` and
      `browser_stop_tracing` for network capture across isolated contexts, and the fix the
      Playwright bot had prepared, microsoft/playwright#44212, was closed unmerged after
      Playwright's lead asked for that in his review of 2026-11-19: *"I don't think we
      should change the config here. We should suggest that user starts / stops tracing
      instead, trace contains HAR. We can also implement start / stop har feature."* By the
      maintainer's 228 b, in his words verbatim: *"228\*"*, the refusal stands for good, and
      its words and `browser_tabs`' note send the model to `browser_start_tracing`, which
      gives each isolated context a trace and a network log of its own, measured through
      the published server in both families
      (`IsolatedContextTracingTests.ATabInAnIsolatedContextIsTracedOnItsOwn`). The start
      and stop of HAR recording he named is the item below.
- [ ] **WATCH for a way to start and stop HAR recording in `@playwright/mcp`.** Playwright's
      lead named it in his review of microsoft/playwright#44212 on 2026-11-19, quoted in the
      item above, as a feature upstream could add; no issue or change for it was found on
      2026-12-21. `captureNetwork` records through `contextOptions.recordHar`, which gives
      every context the one path, so a session that captures cannot hold a tab in an
      isolated context. **What to do:** at every roll, read the new tool list and config
      schema for a tool or option that starts and stops an HTTP Archive, and search
      upstream's issues for one. **It ends** with a release that has one: then whether
      `captureNetwork` moves onto it, and whether the refusal of `isolatedContext` in
      `browser_tabs`' row of `tool-verdicts.json` can go with it, is the maintainer's to
      decide, with the reproduction in
      [the evidence of 2026-11-18](internals/evidence/2026-11-18-isolated-context/README.md) run
      against the new payload.
- [x] **WATCH https://github.com/anthropics/claude-code/issues/99238, the
      Windows stdio MCP tree-kill.** On Windows, Claude Code tree-kills a stdio
      MCP server before its stdin is closed. Posted 2026-10-03. Watch for a
      maintainer reply.
      ✅ **CLOSED 2026-11-17.** A Claude Code collaborator closed #99238 as completed on
      2026-10-12, read through GitHub's API: as of 2.1.296 a stdio server's stdin is
      closed first, and `taskkill /T /F` runs only as a backstop for a server still
      running after 300 ms. Measured on 2.1.326 with the 2026-10-03 rig the kb names,
      and not with the posted `slow-exit-server.js`: end of file reached the server in
      42 of 42 graceful exits, and no `taskkill` started before it, 302 to 635 ms after
      it in 23 of the 24 runs that started one. The fix holds, so nothing was reopened
      and nothing was posted;
      [the kb entry](internals/kb/mcp/protocol.md#what-each-client-does-to-a-stdio-server-when-the-session-ends----measured-2026-10-03)
      and re-verification row 169 carry it.
- [ ] **WATCH https://github.com/openai/codex/issues/48524#issuecomment-5969839400,
      our Windows comment on Codex server-shutdown issue #48524.** Posted
      2026-10-03. Watch for a reply.
      ⚠️ *Verified 2026-11-17 by addition, read through GitHub's API:* no reply to
      it, and no OpenAI member has commented on the issue, which is open with the
      labels `bug`, `mcp` and `app-server`. Two other people added measurements of
      the same ordering on other systems: `codex exec` 0.162.1 on macOS sent
      SIGTERM 41 ms before it closed the server's stdin (2026-10-17), and an
      app-server 0.163.0 on Linux, traced with `strace`, sent SIGTERM, closed stdin
      0.6 ms later and sent SIGKILL 8.5 ms after the SIGTERM (2026-10-18).
- [x] **WATCH https://github.com/microsoft/playwright/issues/43098, the Windows
      Playwright MCP browser kill.** On Windows, the stdio server force-kills
      its own browser 1 ms after the graceful close begins. Posted 2026-10-03.
      Watch for a reply.
      ✅ **CLOSED 2026-11-17.** #43098 was closed as completed on 2026-10-06 by
      [microsoft/playwright#43174](https://github.com/microsoft/playwright/pull/43174), which
      `playwright-core` 1.66.0-alpha-2026-11-09 carries and `@playwright/mcp` 0.0.85 pins,
      adopted that day. Measured then: an end of input with no close in flight closes the
      browser gracefully, 6 of 6, and one during a close still kills, 6 of 6, so BrowserAI
      keeps its close before the input ends; the [hazard row](internals/HAZARDS.md#hazard-index) and
      [the kb entry](internals/kb/playwright/provisioning-and-timings.md#how-old-a-write-must-be-before-a-hard-kill-keeps-it----measured-2026-10-03)
      carry it.
- [ ] **WATCH the Microsoft response to report 1, sent 2026-10-03 to
      secure@microsoft.com.** The Playwright dashboard control WebSocket
      performs no Origin check. Watch for a response.
- [ ] **WATCH the Microsoft response to report 2, sent 2026-10-03 to
      secure@microsoft.com.** A non-loopback --host silently disables the
      dashboard Host-header allowlist. Watch for a response.
- [ ] **WATCH Chromium's [41347676](https://issues.chromium.org/issues/41347676)
      and [microsoft/playwright#32373](https://github.com/microsoft/playwright/issues/32373),
      and delete BrowserAI's screenshot check when a fixed Chromium ships.** The
      maintainer's 9 d, 2026-10-04, in his words verbatim: *"9 d - and add a todo to
      the repo to track the progress of the bug for when to remove our checks. Also,
      the refusal should mention the chromium bug link."* Chromium captures at most
      16,384 px in either direction and repeats the image past that line while
      Playwright reports success ([kb](internals/kb/playwright/tools-and-artifacts.md#the-exact-line-the-other-direction-an-element-a-jpeg-and-browserais-refusal----measured-2026-10-04)),
      so `ScreenshotLimit` reads every Chromium screenshot's size and
      `SessionErrors.ScreenshotPastChromiumsLimit` refuses one past the line.
      41347676 has been open since 2017-10-02; #32373 was closed as not planned on
      2026-05-07 as *"a known Chromium limitation"*. **What to do:** check both at
      least once a week, and at every upstream review that moves Chromium run
      [re-verification row 190](internals/kb/re-verification.md). **When a Chromium revision
      takes a page past 16,384 px whole**, measured by that row and never inferred
      from an issue's state, delete `ScreenshotLimit`, its call in `BrowserProxy`,
      the refusal and `ScreenshotLimitTests`' arms, and record it in
      [`DECISIONS.md`](internals/DECISIONS.md#the-zoom-out-of-2026-09-25-and-what-followed-it).
      If Chromium fails such a capture with an error instead, the check is no
      longer needed either, because the error reaches the caller as it is.
      ⚠️ *Added 2026-11-17 by addition:* row 190 at `chromium-1254`, Chrome for Testing
      158.0.8127.18, read by a raw-child rig: still repeated, 16 rows past the line of a
      16,400 px page with `isError: false` ([evidence](internals/evidence/2026-11-17-adopted-playwright/README.md)). The check stays.
- [ ] **WATCH [openai/codex#11489](https://github.com/openai/codex/issues/11489)
      and [#16899](https://github.com/openai/codex/issues/16899), a Codex thread
      that never starts a dead stdio server again.** The maintainer decided on
      2026-10-08 that BrowserAI ends an idle relay process to let an update
      install. Claude Code gets the server back in the same conversation: on
      the next call under `claude -p` and the stream-json transport the VS Code
      extension drives, and through `/mcp` Reconnect in its terminal UI. A Codex
      thread does not. Every later BrowserAI call in it answers
      *"Transport closed"* until an app-server host sends a reload, the
      thread's directory or permissions change, or the user opens a new thread
      ([kb](internals/kb/mcp/protocol.md#codex-never-re-launches-on-the-failure-path-and-does-on-the-next-refresh),
      measured at codex-cli 0.155.0-alpha.9.2 and 0.160.0). **Nothing has
      changed upstream, read 2026-10-08** at `rust-v0.161.0`, the newest stable
      release (2026-10-07), at `rust-v0.162.0-alpha.20` and on `main` at
      `2fdf047`: `reusable_client` in
      `codex-rs/codex-mcp/src/connection_manager.rs` still replaces a closed
      client only during a refresh, `Op::RefreshMcpServers` still has no caller
      outside Codex's own tests, and the 0.160.1 and 0.161.0 release notes say
      nothing about it. #11489 asks for an automatic reconnect and #16899
      reports the CLI case. Both are open, and no maintainer has replied to
      either. Two more belong to the same question:
      [#4955](https://github.com/openai/codex/issues/4955), a restart command,
      assigned to `gpeal` on 2025-10-09 with no word from the assignee since,
      and [PR #30083](https://github.com/openai/codex/pull/30083), a refresh of
      one server by `viyatb-oai`, whose changes do ship in Codex releases, open
      with merge conflicts and untouched since 2026-07-07. Codex
      [takes no outside pull requests](https://github.com/openai/codex/blob/rust-v0.161.0/docs/contributing.md),
      so a fix has to come from its own team. **What to do:** check the four at
      least once a week and read the notes of every Codex release. **When a
      released Codex brings a dead stdio server back inside the same thread**,
      on its own at the next call or turn or through a command the user types,
      measured with that kb section's rig and never inferred from an issue's
      state, correct the section and its row in `HAZARDS.md` with dated
      previously clauses. Tell the maintainer which of the two it is, because
      it changes what the 2026-10-08 decision costs a Codex user, and close
      this item. If #11489 and #16899 both close without a fix, record the
      reason in the kb section and close this item.
      ⚠️ *Verified 2026-11-17 by addition, read through GitHub's API and in Codex's
      source; nothing was run.* All four are open, and no maintainer has replied on
      any of them. #11489 gained a cross-reference from
      [#54301](https://github.com/openai/codex/issues/54301), a recovered server
      whose tools stay missing in an existing chat; #4955 two users' comments, its
      assignee still silent; #30083 nothing, its merge conflicts unresolved. On
      #16899 a third party measured the case on Windows at 0.165.0-alpha.1.2 on
      2026-10-28: after the server exited, the same thread's calls failed with
      *"Transport closed"* in about 1 ms and no new server started, while a fresh
      app-server worked. That is their reading and not this repository's rig. The
      newest stable release is `rust-v0.169.0`, of 2026-11-13 *(previously
      "`rust-v0.161.0`, the newest stable release (2026-10-07)", read 2026-10-08)*,
      and the notes of every stable release from 0.162.0 to 0.169.0 name no change
      that starts a closed stdio server again inside a thread. They do change the
      code around it: 0.166.0 shares eligible local stdio connections across chats,
      0.167.0 gives each chat a lease on a shared connection, and 0.169.0 adds an
      opt-in lazy start for cached stdio servers. Read at the tag `rust-v0.169.0`,
      `reusable_client` still returns nothing for a closed client, so a refresh
      replaces it, and the reconnect path added since, `client_for_call`, starts a
      server again only after its start failed; GitHub's code search over `main`
      finds `Op::RefreshMcpServers` in its definition, its handler and seven test
      files and nowhere else. **The kb section's rig has not been run against a
      release this new**, and only that run can say the condition above is still
      unmet.
      ⚠️ *Measured 2026-11-17 @ codex-cli 0.169.1 by addition, the maintainer's 195 a
      (previously "The kb section's rig has not been run against a release this new")*: the
      rig ran against 0.169.1, the newest stable release, published 2026-11-17T22:21Z. A dead
      stdio server, after a clean exit or a crash, was not started again inside the same
      thread, 3 of 3 in each of three shapes, and a reload still started one, 3 of 3
      ([evidence](internals/evidence/2026-11-17-codex-dead-server/README.md)). The condition
      above is still unmet, and this item stays open.
- [ ] **WATCH [velopack/velopack#1086](https://github.com/velopack/velopack/issues/1086)
      and [PR #1087](https://github.com/velopack/velopack/pull/1087), an update that leaves
      no program when its last rename fails.** Both were filed on 2026-10-10
      under `SixFive7`, on the maintainer's "6 your recommendation" of that day:
      measure the failure, then report it upstream with a fix. With the stock
      Velopack 1.2.161 and one file of the new version held open by another
      process, an apply with a restart, the one BrowserAI makes, left no
      `current\` in 4 of 4 runs of the Velopack rig, logged *"Apply error: Unable
      to find executable to start"*, could not be uninstalled, and came back only
      when the installer was run again, which kept the data outside the install
      folder ([hazard row](internals/HAZARDS.md#hazard-index),
      [kb](internals/kb/packaging/velopack.md#a-failed-apply-restarts-the-old-version-as-though-it-had-been-updated)).
      The pull request, from `SixFive7:fix-windows-apply-rollback`, does on
      Windows what [PR #972](https://github.com/velopack/velopack/pull/972) did
      on macOS: when the new version cannot be renamed into `current`, the backup
      is renamed back, and the cleanup keeps the backup while `current` is
      missing. A build of it put the old version back 7 of 7 times in the same
      rig. **Nothing has shipped, read 2026-10-10**: both are open, and 1.2.161,
      of 2026-09-29, is still the newest Velopack release on GitHub and NuGet.
      **What to do:** check the two at least once a week, and read the notes of
      every Velopack release the daily drift check finds. **When either is
      answered, merged or released**, read what changed and write it into this
      item with its date. **When a Velopack release carries the fix**, adopt it
      through [`UPSTREAM-REVIEW.md`](internals/UPSTREAM-REVIEW.md), the tool and the
      library together, and re-run the held-file case of the rig in
      `.work\velopack-fix\rig-myapp` against the released `Update.exe`, a file of
      the new version held open with no sharing and with read, write and delete
      sharing, measured and never inferred from the pull request's state. When
      the old version is back in `current\` each time, close the row in
      `HAZARDS.md` that begins *"An apply whose last rename fails leaves no
      BrowserAI at all"*, correct its kb section with dated previously clauses,
      and close this item. If #1086 closes without a fix, record the reason in
      the kb section and close this item. *Added 2026-10-10:* the rig's text and
      its run reports are kept in
      [the evidence batch](internals/evidence/2026-10-10-velopack-swap/README.md),
      `myapp/` holding the held-file case, for the day `.work` is gone, and the
      measurement has
      [a kb section of its own](internals/kb/packaging/velopack.md#an-apply-whose-last-rename-fails-leaves-no-program-and-the-installer-puts-it-back----measured-2026-10-10).
      ⚠️ *Read 2026-11-17 by addition, through GitHub's API and both registries*: #1086 is closed as
      completed by #1087, merged into `develop` on 2026-10-11 as `afa30e56` with the Velopack
      maintainer's second commit `a69dc7b9`, *"Keep the Windows apply backup whenever the update
      failed"*, which changes the cleanup rule the build of 2026-10-10 measured. **No stable release
      carries it**: the first build that does is the pre-release `1.3.39-g8d2844f` of 2026-10-17, 83
      commits ahead of 1.2.161 and none behind, and 1.2.161 is still the newest stable version on
      NuGet and GitHub. GA is a hard floor, so nothing is adopted and the held-file rig waits for the
      first stable release that contains `a69dc7b9`. The same pre-release is the first to carry
      [#1089](https://github.com/velopack/velopack/pull/1089), the xdialog v4 dialogs (`9c006364`),
      so the installer BrowserAI ships shows what it showed; what the new one shows is read the day a
      stable release carries it, without starting it on this screen.
      ⚠️ *Checked again 2026-11-17 by addition, the maintainer's 199 a, in his words verbatim:
      "199 a + a todo.md entry for it - check now again".* Read through GitHub's API and
      NuGet's version index that evening, the reading above holds: #1086 closed as completed and
      PR #1087 merged on 2026-10-11 at 05:43Z *(previously "both are open", read 2026-10-10)*;
      `1.3.39-g8d2844f`, a pre-release, is still the only release carrying `a69dc7b9`, on GitHub
      and as the `Velopack` and `vpk` packages on NuGet; 1.2.161 is still the newest stable
      release; and the newest commit on Velopack's default branch is of 2026-11-16. **Only a
      stable Velopack release that carries the fix is adopted**; the pre-release is not. When one
      ships, adopt it as this item already says, the tool and the library together, and re-run
      the held-file case before the row closes.
- [ ] **WATCH [velopack/velopack#38](https://github.com/velopack/velopack/issues/38),
      better support for console applications, where our ask for a start with no
      console window after an install went.** Added 2026-10-11, on the maintainer's
      "37 swtich to watching #38". Our
      [velopack/velopack#1056](https://github.com/velopack/velopack/issues/1056),
      filed on 2026-09-15 under `SixFive7`, asked for a way to start the installed app
      without a console window after a non-silent install: `Setup.exe` starts it without
      `CREATE_NO_WINDOW`, so a console-subsystem app gets a terminal on the person's
      screen ([kb](internals/kb/packaging/velopack.md#a-non-silent-install-starts-the-app-in-a-console-window-and-nobody-is-on-the-other-end-of-it----measured-2026-09-14),
      [re-verification row 124](internals/kb/re-verification.md)). `caesay`, a member of the
      velopack organisation, closed it on 2026-10-10 at 20:02 UTC with *"I am going to
      close this in favor of #38 but I have noted your request there"*, and GitHub
      records the close as completed with no linked pull request. #38, *"Better support
      for Console / CLI Applications"*, opened 2024-02-26 and labelled `enhancement` and
      `os:windows`, is open with no linked pull request, and its body now ends with a
      line naming #1056's request. **Read 2026-10-11** through GitHub's API. No pack this
      repository builds can show that window, because its `--mainExe` is `BrowserAI.exe`,
      a Windows-subsystem program, so nothing in BrowserAI waits on this. **What to
      do:** check #38 at least once a week, and read the notes of every Velopack release
      the daily drift check finds. **When #38 is answered, gains a pull request or
      closes**, read what changed and write it into this item with its date. **When a
      Velopack release carries a way to start the app with no console window, or to skip
      the start**, re-run row 124 against that release, measured and never inferred from
      the issue's state, correct the kb section with dated previously clauses, and close
      this item; adopting the option is a question for the maintainer through
      [`UPSTREAM-REVIEW.md`](internals/UPSTREAM-REVIEW.md). If #38 closes without either, record
      the reason in the kb section and close this item.
      ⚠️ *Read 2026-11-17 by addition, through GitHub's API*: #38 is still open, labelled
      `enhancement` and `os:windows`, with no answer from a maintainer and no linked pull request.
      What moved since 2026-10-14 is a contributor's comment of support on 2026-11-03 and a
      cross-reference from PR #1144, *"Add UpdateManager.DownloadLatestUpdateAndApplyOnExit"*,
      opened 2026-11-03 and closed unmerged the next day. No Velopack release offers a start with
      no console window.
- [x] **WATCH the reports to Chromium and to Playwright on Chrome for Testing's stack sampling
      profiler, whose stack walk crashes the browser, and take `--disable-stack-profiler` out
      again when a fix ships.** ✅ **CLOSED 2026-11-17 by the maintainer's 178 b**, in his words
      verbatim: *"178 b - update the project now to the latest playwright and re-check all
      workarounds we have"*. Both reports were answered by fixes: Playwright's #43327 closed as
      completed on 2026-10-14 by [#43364](https://github.com/microsoft/playwright/pull/43364),
      which passes the switch in `chromiumSwitches` and which `playwright-core`
      1.66.0-alpha-2026-11-09 carries, and Chromium answered 572877174 with
      [CL 8573923](https://chromium-review.googlesource.com/c/chromium/src/+/8573923), merged
      2026-10-14 and first in 158.0.8106.0, which the payload's Chrome for Testing 158.0.8127.18
      carries. Playwright passed the switch itself first, so by 178 b BrowserAI's copy came out
      with the update that brought Playwright's: `BrowserConfiguration.StackProfilerSwitch` is
      deleted, `StackProfilerTests` keeps reading the effect, and the kb section and
      re-verification row 220 carry dated clauses. Read on 2026-11-17 through the payload's own `playwright-core`, headless, one launch each, from the thread names Windows reports for the browser process: Chrome for Testing 158.0.8127.18 ran no `StackSamplingProfiler` thread with Playwright's switch, none with the switch taken out through `ignoreDefaultArgs`, and none with it taken out and `--browser-test` added; the earlier payload's Chrome for Testing 155.0.8059.12 ran one with no switch and none with BrowserAI's. The rig's twenty
      launches were not run: with no profiler thread there is no walk to crash in, and 178 b does
      not rest on them. The maintainer's 129 d of 2026-10-13, in his words verbatim:
      *"129 a - but also d and add monitoring d to the long term todo. If it gets fixed we
      reverse a."* Chrome for Testing runs Chromium's own profiler in every browser, and a
      sample that stops the main thread on a `vzeroupper` between an epilogue's `pop rbp` and
      its `ret` ends the browser with 0xC0000005 in Windows' unwinder; a rig lost the browser in
      5 of 10 launches, and in 0 of 10 with the switch
      ([kb](internals/kb/playwright/configuration.md#chrome-for-testing-samples-its-own-stacks-and-the-sampler-can-crash-the-browser----measured-2026-10-13),
      [the hazard index](internals/HAZARDS.md)). BrowserAI passes the switch on every Chromium launch
      since 129 a (`BrowserConfiguration.StackProfilerSwitch`). The reports are the
      maintainer's 131 a. [microsoft/playwright#43327](https://github.com/microsoft/playwright/issues/43327), opened under `SixFive7` on
      2026-10-13 at 00:40:38Z, asks Playwright to pass the switch among its default Chromium
      arguments on Windows. A comment for [Chromium issue 473587142](https://issues.chromium.org/issues/473587142),
      the open P1 on the same crash path, is drafted for the maintainer to post
      ([the draft](internals/evidence/2026-10-13-stack-profiler/reports/chromium-comment-draft.md.txt)):
      that issue's fix, CL 8482885, does not cover this case, since Chrome for Testing
      157.0.8101.0, which carries it, still lost the browser in 4 of 10 launches. Over
      155.0.8059.12, 156.0.8078.4 and 157.0.8101.0 the reports' rigs lost 14 of 40 launches
      and 0 of 40 with the switch. Playwright's own default for `headless: true`,
      `chromium-headless-shell`, runs no stack sampling profiler; only the full Chrome for
      Testing, which BrowserAI launches, does. Write the comment's link here once it is
      posted. ⚠️ *Corrected 2026-10-13 by addition (previously the two sentences
      about the comment, "is drafted for the maintainer to post" and "Write the comment's
      link here once it is posted", with nothing after them)*: no comment was posted. By the
      maintainer's 134 b the report went out as a new issue that links 473587142,
      [Chromium issue 572877174](https://issues.chromium.org/issues/572877174), on 2026-10-13 at
      01:26:48Z, public, and the Playwright issue links it
      [since 01:29:06Z](https://github.com/microsoft/playwright/issues/43327#issuecomment-6136092097).
      What was posted is in [the evidence](internals/evidence/2026-10-13-stack-profiler/README.md),
      and the two to check are #43327 and 572877174. **What to do:** check both at least once a week, and read the Chromium revision
      of every Playwright roll the daily drift check finds. **When either is answered,
      merged or released**, write what changed into this item with its date. **When a Chrome
      for Testing that a Playwright release ships may carry a fix**, run
      [the rig](internals/probes/2026-10-13-stack-profiler/README.md) against it as its README
      says, twenty launches alternating with and without the switch. If the launches without
      it lose no browser and leave no dump at `ntdll!RtlpUnwindPrologue` over at least the
      287 captures of 2026-10-13, measured and never inferred from an issue's state, take
      `BrowserConfiguration.StackProfilerSwitch` out of `BrowserConfiguration.ChromiumArguments`,
      turn `StackProfilerTests`' arm round or retire it with a remark, correct the kb section
      and re-verification row 220 with dated previously clauses, and close this item. If
      Playwright passes the switch itself first, BrowserAI's copy is a duplicate: say so to the
      maintainer and leave it until he decides. If both reports close without a fix, record the
      reason in the kb section and close this item.
      ⚠️ *Added 2026-10-13 by addition, the maintainer's "Update our tracking todo item with
      the Chromium bug updates.", read at about 08:30Z from the issue's public record and the
      tracker's two notifications*: at 04:11:07Z
      [572877174](https://issues.chromium.org/issues/572877174) was moved from the component
      Chromium (1363614) to Chromium > Internals > Metrics > SamplingProfiler (1456427), the
      team that owns the stack sampling profiler. It stands at status New, priority P2,
      severity S2, on the hotlist Unconfirmed (5437934), with no assignee and no comment beyond
      the report. At 07:02:40Z a Google account updated it again: the public record lists two
      more hotlists since, 7218816, which the tracker does not show to the public (it answers
      403), and 5432799, and the change itself is not public, nor did a notification come for
      it. [microsoft/playwright#43327](https://github.com/microsoft/playwright/issues/43327) is
      open, with no labels and no reply beyond the cross-link of 01:29:06Z. **Read both again**
      with an anonymous GET of `https://issues.chromium.org/action/issues/572877174` and
      `gh issue view 43327 --repo microsoft/playwright`.
- [x] **WATCH [microsoft/playwright#43341](https://github.com/microsoft/playwright/issues/43341),
      the report to Playwright on a Firefox persistent launch that waits out its
      timeout on a restored tab Firefox's error page holds, and put Playwright's blank page
      back out of a Firefox launch when it is fixed.** The maintainer's 161 of 2026-10-13, in
      his words verbatim: *"161 your recommendation"*, which took direction d beside the change
      it undoes. Playwright's persistent launch waits for its first page's `load`, and juggler
      sends `Page.ready` and `DOMContentLoaded` for Firefox's error page and never `load`, so a
      launch whose first page was a restored tab whose page could neither load nor come back
      from the cache waited out its 180 s, 14 of 14
      ([kb](internals/kb/playwright/provisioning-and-timings.md#a-firefox-session-resumed-onto-a-page-that-can-neither-load-nor-come-back-from-the-cache-waits-out-the-180-s-launch----measured-2026-10-13),
      [the hazard index](internals/HAZARDS.md)). Since 161 a Firefox launch keeps the blank page
      (`BrowserConfiguration.DefaultPageArgument` is left out of Chromium's alone) and a
      resumed Firefox session's browser is started by its resume (`FirefoxRestore`). The report
      is drafted for the maintainer's account, with the rig's replay as its reproduction; write
      its link here once it is posted. **What to do:** check it at least once a week, and bring
      any question from the Playwright team to the maintainer, because a reply goes out under
      his name. **When a `playwright-core` or a Firefox build that a Playwright release ships
      may carry a fix**, either juggler reporting `load` for an error page or the persistent
      launch no longer waiting for the full load of a tab it did not open, run
      [the replay](internals/probes/2026-10-13-restore-stall/README.md) of a stalled profile with
      the blank page left out, `run.ps1 -Stage replay` as its README says. If it starts, measured
      and never inferred from the issue's state, put `DefaultPageArgument` back into both
      families' `ignoreDefaultArgs`, give a Firefox session's start back to its first browser
      call, turn `FirefoxRestoreTests` round or retire it with a remark, correct the kb entry
      and [re-verification row 222](internals/kb/re-verification.md) with dated previously clauses, and
      close this item. If the issue closes without a fix, record the reason in the kb entry and
      close this item.
      ⚠️ *Added 2026-10-13 by addition:* posted that day at 16:11:51Z under SixFive7, on the
      maintainer's 161 d, as #43341, and read back the same day at 16:26Z: open, with one
      comment, of 16:25:00Z, from a contributor who reproduced it and opened
      [microsoft/playwright#43345](https://github.com/microsoft/playwright/pull/43345), which
      makes juggler's `PageAgent.onWindowEvent` send `load` once `DOMContentLoaded` fires for
      an `about:neterror` document, with a test that waits for `load` after such a
      navigation; open and not reviewed when read. Juggler is built into Playwright's Firefox,
      so a fix there reaches the payload with a Firefox build a `playwright-core` release pins.
      The report's reproduction is not the replay but the two scripts of
      [the blank-page rig](internals/probes/2026-10-13-blank-page/README.md)'s `issue` stage, the
      first of which changes no launch option
      ([kb](internals/kb/playwright/provisioning-and-timings.md#firefox-reports-no-load-for-its-network-error-page-with-every-launch-option-at-its-default----measured-2026-10-13)).
      **So when a fix may have landed, run that rig first**: `run.ps1 -Stage issue` and
      `-Stage navigate` under the suite's lock, with the payload of the `playwright-core`
      that may carry it. `restore.mjs` launching and `repro.mjs` printing a `load` time say
      Firefox reports `load` for its error page; the replay above then says it through the
      payload's own child, and only both together put the blank page back out. This item is
      to 161 what the watch item of 129 d, on #43327, is to 129 a.
      ✅ **CLOSED 2026-11-17, as this item says to when the issue closes without a fix.**
      #43341 was closed as not planned on 2026-10-13 at 20:50:01Z by `yury-s`, whose reason is
      quoted in
      [the kb entry](internals/kb/playwright/provisioning-and-timings.md#firefox-reports-no-load-for-its-network-error-page-with-every-launch-option-at-its-default----measured-2026-10-13):
      a failed navigation can be detected without `load`, and the launch hang needs session
      restore with `about:blank` removed through `ignoreDefaultArgs`, launch options Playwright
      does not support (#42093). #43345 was closed unmerged. The rig's `issue`, `navigate` and
      `repro` stages, run on 2026-11-17 against `@playwright/mcp` 0.0.85 with Firefox 159.0,
      gave what they gave on 2026-10-13 ([evidence](internals/evidence/2026-11-17-adopted-playwright/README.md)), so 161's blank page
      stays in a Firefox launch and `FirefoxRestore` stays as it is.

---

## Continuous integration

- [ ] **Bring CI back -- but not on GitHub Actions by default, and not before the
      infrastructure exists.** Removed 2026-08-20. **The maintainer's decision,
      verbatim:** *"Remove CI completely. Let all the tests run on my machine
      only. I want no CI and no github runner. Add to the todo that we will add CI
      back in later. But that requires me adding infrastructure for self-hosted
      runners and I am considering leaving github before we do so. Double check we
      do not lose anything unique only build in the CI before removing it."*

      **Two preconditions, and the second is why this item must not assume a
      provider.** It needs **self-hosted runner infrastructure** that does not
      exist yet, and the maintainer is **considering leaving GitHub before that
      happens** -- so whatever is written must be portable, and a `.github/`
      directory is a guess about the answer, not a step towards it. What
      was deleted is recoverable in full from
      `git show 7f296b2:.github/workflows/build.yml` if the answer does turn out
      to be Actions; it is a good specification of the steps whatever ends up
      running them.

      **What is unverified anywhere while CI is gone.** This is the item's real
      content -- the audit taken on the day of removal, split by whether the thing
      dies, is preservable locally, or was already covered locally.

      | What CI did that a local `dotnet test` does not | Verdict |
      |---|---|
      | **A different machine -- four cores, cold caches, a service window station with no interactive desktop, and a volume with 8.3 generation off.** It found four defects a developer machine structurally could not: the `browserai_destroy` survivor arm (nine local greens against three consecutive CI reds, Firefox still holding mapped files); the `SessionLock` re-open sharing violation (run `32203064556` attempt 1), whose fix is specified and deliberately not yet made; a `RenameWindow` `ERROR_SHARING_VIOLATION`; and the console-logger queue drain, which cost two red runs and is invisible on a machine fast enough to drain the queue before the kill | **Dies.** Not preservable. This row is the whole of the loss and the rest of the table is bookkeeping |
      | **A contributor's pull request, built before merge.** For a public repository this was the workflow's founding reason: 54% of this project's enforcement is a test or a release-phase check, and a pull request could break any of it with nothing to say so | **Dies.** No local substitute exists -- a maintainer running the suite on his own machine cannot run it on a change he has not pulled |
      | **`BROWSERAI_EXPECTED_ABSENT`, the capability pin.** The workflow's test step was its only consumer anywhere in the repository | **Dies as a declaration; the mechanism is kept, correct and inert.** Unset means *declares nothing*, which is already the developer-machine behaviour, so `SuiteEnvironment.ReconcileDeclaredAbsenceAsync` stays right and `SuiteCoverageTests.EveryAbsentCapabilityIsOneThisRunsEnvironmentDeclared` now asserts nothing on every run. **Restoring the third arm is part of this item:** `TheWorkflowStillDeclaresWhatItExpectsToBeAbsent` read `build.yml` and was deleted and not re-pointed, because a version aimed at a file that does not exist can have no positive control |
      | **The `CanonicalPathTests` branch for a volume with 8.3 generation *off*.** CI's checkout volume had it off; this machine's system volume has it on | **Preservable locally, and nothing routine does it.** Three of this machine's four volumes do not shorten, so running the suite from one exercises the other branch. Until something does, [re-verification row 98](internals/kb/re-verification.md) is verified on one branch per run, not both |
      | **The cold CDN download on every push** -- Chromium ~203.8 MB and Firefox ~125.7 MB, uncached on purpose | **Already covered locally, at a lower cadence.** `FirstRunProvisioningTests` runs against an empty root, `FirstRunCache` asks the CDN at most once an hour, and a release run always asks it. What dies is the per-push frequency and a second, independent network path to the CDN |
      | **`dotnet restore --force-evaluate` then `--locked-mode`, and the lock-file drift report** | **Already covered locally, and more strictly.** [Release checklist item 1](internals/RELEASING.md#1-everything-re-resolved-to-latest-and-green) runs both commands and takes both diffs with `--exit-code`, which the workflow's bare `git diff` did not |
      | **`fetch-depth: 0`, so MinVer derives a real version from tags** | **Already covered locally.** A developer clone carries its tags; `New-Release.ps1` refuses a derived `0.0.0` and names this exact fix in its own error text |
      | **The suite-coverage block, published to the job summary** | **Already covered locally.** `SuiteCoverage.ReportWhatThisRunExercised` writes it to the real stdout handle and to `.work/suite-coverage.txt` on every run; only the rendering died |
      | **`upload-artifact` keeping `TestResults/`** | **Already covered locally** -- they are on disk |
      | **`dotnet --info`, core count and OS recorded per run** | **Dies, and it is worth nothing without the different machine above** |
      | **Every step under `pwsh`** | **Not a loss -- it was a weakness.** A single-shell run bakes in the drive-letter casing that happens to agree, which is why that defect was reported twice from a machine and never once from a build. The gate that replaced CI runs the suite from **both** PowerShell and Git Bash, which is strictly stronger |
