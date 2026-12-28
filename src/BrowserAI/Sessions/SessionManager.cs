// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.App.Page;
using BrowserAI.Background;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Logging;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using BrowserAI.Storage;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Sessions;

/// <summary>
/// The five authored session tools, and the live sessions they create.
/// </summary>
/// <remarks>
/// <para>
/// <b>The directory is the identity.</b> There is no registry, no mint and no
/// bearer token: a session is a directory, and the caller names it on every call.
/// A token's entire value was guaranteeing the <c>resume</c> warning was
/// displayed, and it is precisely the state that evaporates when a model is
/// compacted -- whereas a path is always reconstructible.
/// </para>
/// <para>
/// <b>Every refusal names a recovery that is not the call that just failed.</b>
/// A retry that repeats the failed call is not a recovery, and offering one to a
/// model is how a caller ends up in a loop that never terminates and never
/// explains itself. The wording of every refusal belongs to
/// <see cref="SessionErrors"/>; what this type fixes is that a cause and a route
/// out reach the caller at all.
/// </para>
/// </remarks>
internal sealed class SessionManager : IAsyncDisposable
{
    /// <summary>The family <c>browserai_init</c> uses when the caller names none.</summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Corrected 2026-08-19 (previously <c>SupportedBrowser</c>, "the only
    /// browser family this build can create a session for").</b> Both families
    /// in <see cref="ProvisionedBrowsers.Families"/> are now offered on
    /// <c>init</c>; what survives is a <i>default</i>, which is a different
    /// claim. The two things that were owed before Firefox could be offered are
    /// done: <see cref="BrowserProvisioner.FirstRunDownloadSizes"/> carries a
    /// measured figure per family, and
    /// <c>browserai_reinstall_browser</c> now names the family it reinstalls.
    /// </para>
    /// <para>
    /// <b>Chromium and not Firefox, on the maintainer's stated reason of
    /// 2026-09-17: <i>"the reason for the default is that chrome is the most
    /// widely used"</i>.</b> A decision and not a measurement, and written
    /// down as one -- the four Firefox-against-Chromium cost ratios that used to
    /// be the only ground on offer were re-measured on 2026-09-16 and three of
    /// them collapsed by between 1.7× and 7×, so that argument no longer carries
    /// this choice. See <c>internals/DECISIONS.md</c>.
    /// <i>Corrected 2026-09-18 (previously "...collapsed by between 1.7× and 7×
    /// while idle CPU reversed sign, so that argument...")</i> -- the fourth axis
    /// reversed sign <b>twice</b>, the second time inside a single day against a
    /// Chromium binary identical to the byte, and it is
    /// <b>retired as not established</b> and not counted in either
    /// direction. Nothing here changes with it: the conclusion rested on the
    /// three that are measured.
    /// </para>
    /// <para>
    /// <b>A default at all, where <c>browserai_reinstall_browser</c>'s
    /// <c>browser</c> has none, and the asymmetry is the point.</b> A browser
    /// chosen by omission at <c>init</c> is a rendering engine, and every session
    /// in this product's history has been Chromium; a browser chosen by omission
    /// at a <i>reinstall</i> deletes a working tree and reports success.
    /// <i>Corrected 2026-08-20 (previously the comparison was with
    /// <c>mode</c>, which "has none" because "a mode chosen by omission is a
    /// security posture nobody decided on").</i> Session modes are gone, so that
    /// precedent no longer exists to point at.
    /// </para>
    /// <para>
    /// <b>The rest of the product was already family-parameterised.</b>
    /// Provisioning, the config generator, the launch preflight and the stray
    /// sweep all take the family from the session's own <c>browserai.data</c>, so a
    /// record that names Firefox is honoured on <c>resume</c> and not
    /// silently run as Chromium against a Firefox profile.
    /// </para>
    /// </remarks>
    public const string DefaultBrowser = ProvisionedBrowsers.Chromium;

    /// <summary>
    /// The sentence <c>browserai_destroy</c> says when it removed the session's
    /// record but could not remove everything under it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A constant because the promise it carries is the one a test has to
    /// hold destroy to, and prose copied into an assertion drifts silently in
    /// the direction that passes.</b> <c>browserai_destroy</c> does not promise
    /// the tree is gone -- Windows will not unlink a file a browser is still
    /// mapping, and the release lags the process by however long the kernel
    /// takes -- it promises that <b>what survived is named</b>. A test that
    /// re-typed this heading and then watched it be reworded would stop
    /// recognising the survivor arm, and would go green by never reaching the
    /// assertions that matter.
    /// </para>
    /// <para>
    /// ⚠️ <b>Extracted 2026-08-19, after <c>FirefoxSessionTests</c> asserted the
    /// stronger property instead.</b> That test required the directory to be
    /// gone, which is a guarantee this tool has never made: it passed nine local
    /// runs and failed three consecutive CI runs on a four-core runner, where
    /// Firefox -- the family slowest to release its profile -- was still holding
    /// mapped files when the answer was composed. The assertion was not merely
    /// strict, it was wrong, and the honest version of it needs this string.
    /// </para>
    /// </remarks>
    public const string SurvivorsHeading = "item(s) could not be removed, because something still has them open:";

    /// <summary>
    /// How many survivors the answer lists by name before it stops.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A cap on the <i>listing</i> and never on the <i>count</i>: the number in
    /// <see cref="SurvivorsHeading"/>'s sentence is always the whole tally, so a
    /// caller can tell a truncated list from a complete one by comparing the two.
    /// </para>
    /// <para>
    /// ⚠️ <b>And since 2026-08-19 the answer says which of the two it is, and
    /// does not leave the comparison to be noticed.</b> Previously the tally and
    /// the listing were both there and <b>nothing anywhere said the list had been
    /// cut</b>: at 25 survivors a reader saw the number 25 and twenty lines, and
    /// the only evidence of the other five was arithmetic nobody was asked to do.
    /// A model reading twenty lines under a heading has been given a complete
    /// list unless the text says otherwise, and this one is written for a model.
    /// See <see cref="Listing"/>.
    /// </para>
    /// </remarks>
    public const int SurvivorsNamed = 20;

    /// <summary>
    /// What a resume says when it found this session's browser server dead and
    /// started a new one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Resume stopped being a pure no-op on 2026-09-17, and this sentence
    /// is how a caller finds out.</b> Measured 2026-09-17: with a session's
    /// <c>node</c> child killed under a live BrowserAI, <c>browserai_resume</c>
    /// answered <i>"already open in this BrowserAI; nothing was changed"</i> in
    /// 7.68 ms while the session was unusable -- the resume path asked <i>do I
    /// already own this directory</i>, which is a different question from
    /// <i>is the child behind it still there</i>.
    /// </para>
    /// <para>
    /// <b>It names what did not survive, because a repair that reads as a
    /// restore is worse than no repair.</b> The profile on disk is the profile
    /// the new child opens, so the session directory, the profile and the log
    /// are all still there; what is gone is everything that lived in the dead
    /// process -- the pages that were open, the tabs, and anything a script left
    /// in memory.
    /// </para>
    /// <para>
    /// ⚠️ <b>Corrected 2026-09-22, and the sentence it replaces was measurably
    /// false</b> <i>(previously "...The session's directory, profile and log are
    /// unchanged, so cookies and stored state are still there -- but nothing that
    /// lived in the old process survived it...")</i>. The profile really is intact
    /// on disk; <b>what is on disk is not what was written</b>. Measured
    /// 2026-09-22 at chromium 1246 and firefox 1549: a relaunch loses persistent
    /// stores a clean handover keeps, and <b>every single run lost at least one
    /// store beyond <c>sessionStorage</c></b> -- Chromium the cookie and
    /// <c>localStorage</c>, Firefox <c>localStorage</c> with the cookie
    /// surviving. <c>IndexedDB</c> and <c>CacheStorage</c>, which commit on
    /// transaction, survived everywhere.
    /// </para>
    /// <para>
    /// <b>It does not say "killed", and that is the half Q223 c settled and
    /// not assumed.</b> The obvious narrowing was measured and refused: eight
    /// runs in which the browser server ended <i>itself</i> -- four by
    /// <c>process.exit(0)</c> and four by <c>process.abort()</c>, deaths nobody
    /// caused -- lost exactly the same stores as the four in which it was
    /// terminated, per family, with no arm distinguishable from the control. So
    /// the note is true of any death that was not a clean shutdown, and a
    /// wording scoped to a kill would be false on a crash, which is the case a
    /// caller is likelier to meet. The rig is
    /// <c>internals/probes/2026-09-16-resume/selfdeath-probe.js</c>.
    /// </para>
    /// <para>
    /// <b>The instruction matters as much as the warning.</b> Which store is
    /// lost varies by family and could not be predicted in advance, so a caller
    /// has nothing to act on unless it is told to read back and not assume.
    /// <c>DeadChildTests.TheRelaunchNoteDoesNotPromiseThatStoredStateSurvived</c>
    /// is the guard, and it exists because every other arm in that file asserts
    /// against this constant and would stay green through any rewrite of it.
    /// </para>
    /// <para>
    /// ⚠️ <b>Corrected 2026-10-03 (previously "...Nothing that lived in the old
    /// process survived it either: no page is open, there are no tabs, and
    /// anything a previous call left on a page is gone. Navigate again before you
    /// act on what you see.").</b> Since that day every launch carries the
    /// browser's own session restore, so the next browser reopens the tabs its
    /// profile last recorded and "there are no tabs" is not promised either way;
    /// <see cref="WhatTheFirstBrowserCallReopens"/> follows this note and says
    /// what to do about it. And the resume that writes this now opens the session
    /// again at the settings it was asked for, instead of relaunching the old
    /// launch.
    /// </para>
    /// </remarks>
    public const string ChildWasRelaunched =
        "the browser server for this session had died, and this resume started a new one with the per-run settings it asked for. The session's directory, profile and log are on disk and "
        + "unchanged -- but what is on disk is not everything that was written: a browser that did not shut down cleanly had no chance "
        + "to write it to disk, and measurement says recent cookie and localStorage writes may be gone, while IndexedDB and CacheStorage survive. "
        + "Read any stored value back before you rely on it. Nothing that lived only in the old process survived it: anything a previous call left on a page is gone.";

    /// <summary>
    /// What every resume that starts a child says about the browser that child
    /// will start.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>P1, the maintainer's words of 2026-10-03, verbatim:</b> <i>"Restore as
    /// much as possible without adding lot's of complexity. So basically, use
    /// whatever playwright offers in capabilities. For the rest make sure we
    /// communicate clearly to the llm what has happenend when redirecting to the
    /// resume call."</i> The restore is the browser's own and starts with the
    /// browser, at the first browser call; this is the half that is said.
    /// </para>
    /// <para>
    /// <b>What it warns of is what the restore measured as not bringing back</b>,
    /// 2026-10-03: refs from earlier snapshots were invalid in every run, and the
    /// selected tab was not reliably the one that had been.
    /// </para>
    /// <para>
    /// ⚠️ <b>A Chromium session's since 2026-10-13, the maintainer's 161</b>, in his words
    /// verbatim: <i>"161 your recommendation"</i>. A resumed Firefox session's browser is
    /// started by the resume, whose answer says what came back in
    /// <see cref="FirefoxRestore.Note"/>'s words, and this note is a Firefox session's only
    /// when its browser is not installed yet and the first browser call still starts it.
    /// </para>
    /// </remarks>
    public const string WhatTheFirstBrowserCallReopens =
        "the first browser call after this starts the browser, and its own session restore reopens the tabs this profile last recorded, if any. "
        + "Refs from earlier snapshots do not carry over: call browser_tabs and browser_snapshot before you act, because the selected tab may not be the one you left.";

    /// <summary>
    /// What a resume of a session this BrowserAI already has live answers, when
    /// nothing it passed conflicts with what the session runs with: the first
    /// line of the answer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The maintainer's rule of 2026-10-03, in his words:</b> <i>"A resume on
    /// an active session is fine and a noop and returns "the session is already
    /// live" if and only if there are no conflicting settings. So the same
    /// settings or no settings given or a mix."</i> So the answer leads with his
    /// words and says nothing changed. ⚠️ <i>Corrected 2026-10-08 (previously "A
    /// setting that does conflict is <c>SessionErrors.ResumeCannotApplyWhileTheBrowserIsUp</c>.")</i>:
    /// since F2 d the call is compared with every setting of the last run, a left-out one
    /// at its default, and a call that differs is held back once with
    /// <see cref="SessionErrors.SettingsHeldBack"/>, so this answer is for a call that
    /// asks for exactly what the session runs with.
    /// </para>
    /// <para>
    /// <b>A purpose is the one thing such a resume still changes</b>, because
    /// <c>purpose</c> is a statement in the record and no setting of the run, and
    /// the answer says so instead of claiming nothing changed. A decision taken
    /// 2026-10-04 for the maintainer's review.
    /// </para>
    /// <para>
    /// ⚠️ <b>It says the countdown started again, and names no time, since
    /// 2026-10-08.</b> F2, the maintainer's words verbatim: <i>"f2 resuming an already
    /// live session with the same settings should reset the idle timer for that
    /// session and respond back to the calling agent that the session is "already
    /// live". Just accepting it and not returning the call "already live" signal
    /// prevents us from teaching the calling agent how the timeout works."</i>, and of
    /// the first draft, which named ten minutes and an hour: <i>"Either remove the
    /// specific amount of timeout in these responses. Or make sure these values are
    /// correct based on the possible overrided values set on init or resume. But given
    /// the possible values and different wording I'd opt for not communicating the
    /// specific values. Just generic "the timeout has been reset" or something alike.
    /// Think of your own text."</i> A session set to never has no countdown to start,
    /// and the answer says that instead.
    /// </para>
    /// </remarks>
    /// <param name="browserUp">Whether the session's browser is up.</param>
    /// <param name="purposeChanged">Whether the call passed a purpose, which was recorded.</param>
    /// <param name="never">Whether the session's idle setting is never.</param>
    /// <returns>The line, without a <c>NOTE: </c> prefix.</returns>
    public static string AlreadyLive(bool browserUp, bool purposeChanged, bool never = false) =>
        $"The session is already live, so nothing changed{(purposeChanged ? " but its recorded purpose, which is now the one you passed" : string.Empty)}: "
        + (browserUp
            ? "its browser, its tabs and its settings are as they were."
            : "its browser has not started yet, and the first browser call starts it with the settings the session already has.")
        + (never
            ? " It has no idle countdown, because its idle setting is never."
            : " This call started its idle countdown again, as every call that names the session does.");

    /// <summary>
    /// What <c>browserai_close</c> answers once the session's browser has closed
    /// itself.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>F1 a, decided 2026-10-08 by the maintainer</b>: one tool ends a session's
    /// browser and keeps the session. What it says was kept is what was measured after
    /// a clean close on 2026-10-03 at <c>@playwright/mcp</c> 0.0.82 and 0.0.83: the
    /// reopened tabs kept their history, <c>sessionStorage</c>, typed text and session
    /// cookies, 24 of 24, and the profile kept persistent cookies,
    /// <c>localStorage</c> and IndexedDB (<see cref="ResumedAfterAClose"/>).
    /// </para>
    /// <para>
    /// <b>An answer and not a refusal</b>, so it lives here and not in
    /// <c>SessionErrors</c>.
    /// </para>
    /// <para>
    /// ⚠️ <i>Corrected 2026-10-13 by the maintainer's 161 (previously "Every browser call that
    /// names this session is refused until browserai_resume opens it again, and the first
    /// browser call after that reopens the tabs.")</i>: a Firefox session's resume starts its
    /// browser and reopens the tabs itself since that day, and a Chromium session's first
    /// browser call after the resume still does.
    /// </para>
    /// </remarks>
    public const string ClosedByTheAgent =
        "Closed. The browser closed itself, so what it held is written to disk, and the session is kept: its profile with the logins and cookies, its site storage, and its tabs with their history. "
        + "Every browser call that names this session is refused until browserai_resume opens it again. "
        + "The tabs reopen when the browser starts again: at that resume in a Firefox session, at the first browser call after it in a Chromium one.";

    /// <summary>
    /// What <c>browserai_close</c> answers when the session had no browser up.
    /// </summary>
    /// <remarks>
    /// <b>No close is sent</b>: with no browser up, upstream starts one in order to
    /// close it, measured 2026-10-03 at 8 to 9 browser processes, a capture rewritten
    /// empty and a registry descriptor nothing reaps. The session is closed all the
    /// same, a decision taken 2026-10-08 for the maintainer's review, so that after
    /// this tool a session is closed whatever it held.
    /// </remarks>
    /// <remarks>
    /// ⚠️ <i>Corrected 2026-10-10, the texts polish, page #22 (previously "so none was
    /// started in order to close it and nothing was lost")</i>: why no close is sent is
    /// this remark's; a model needs that nothing was lost.
    /// </remarks>
    public const string ClosedWithNoBrowserUp =
        "Closed. No browser had started in this session, so nothing was lost. "
        + "Every browser call that names this session is refused until browserai_resume opens it again.";

    /// <summary>
    /// What <c>browserai_close</c> answers when the browser did not finish closing
    /// within the one close cap.
    /// </summary>
    /// <remarks>
    /// <b>The cap is <see cref="SessionTimes.BrowserCloseCap"/>, one minute</b>, D4.1
    /// and D4.2 of 2026-10-04. Past it the child is ended through its stdin, on which
    /// <c>@playwright/mcp</c> force-kills the browser, and a hard kill keeps a write
    /// only once the browser's own commit timer has run: the longest measured is
    /// Chromium's cookie store at 30 s, so recent cookie and <c>localStorage</c>
    /// writes are what the answer names.
    /// </remarks>
    public const string ClosedWhenTheCapRanOut =
        "Closed, but the browser did not finish closing within a minute, so BrowserAI ended it: what it had not yet written to disk may be lost, recent cookie and localStorage writes first. "
        + "The session is kept with everything that reached the disk. Every browser call that names this session is refused until browserai_resume opens it again.";

    /// <summary>
    /// What <c>browserai_close</c> answers when the session's browser server ended before it
    /// had answered the close.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> A browser server that dies while its browser closes leaves
    /// nobody to say that the browser finished, so what may be lost is what
    /// <see cref="ClosedWhenTheCapRanOut"/> names. Until that day such a close was answered
    /// with <see cref="ClosedByTheAgent"/>.
    /// </remarks>
    public const string ClosedWhenTheServerEnded =
        "Closed, but the session's browser server ended before the browser had finished closing: what the browser had not yet written to disk may be lost, recent cookie and localStorage writes first. "
        + "The session is kept with everything that reached the disk. Every browser call that names this session is refused until browserai_resume opens it again.";

    /// <summary>What an answer or a log line about a browser that did not close properly says of the run's network capture.</summary>
    /// <remarks>
    /// <b>Added 2026-12-28</b>, for a run with <c>captureNetwork</c> alone: the browser writes
    /// the HTTP Archive as it closes, so one that was ended leaves none, and until that day
    /// no answer said so.
    /// </remarks>
    public const string TheCaptureIsLost =
        "This run's network capture is written only when the browser closes properly, so it is lost.";

    /// <summary>The same as a clause behind an answer, or nothing for a run that captures nothing.</summary>
    /// <param name="live">The session whose browser was ended.</param>
    /// <returns>The sentence with a space before it, or an empty string.</returns>
    private static string AboutTheCapture(LiveSession live) =>
        live.Settings.Run.CaptureNetwork ? $" {TheCaptureIsLost}" : string.Empty;

    /// <summary>
    /// What <c>browserai_close</c> answers when the session was closed already.
    /// </summary>
    /// <param name="reason">Why it was closed, from <see cref="CloseReasons"/>.</param>
    /// <returns>The answer.</returns>
    /// <remarks>
    /// ⚠️ <i>Corrected 2026-10-10, the texts polish, page #24 (previously "this
    /// session's browser was already closed")</i>: a <c>browserai_close</c> that found no
    /// browser started records its close too, and the session is what is closed in every
    /// case.
    /// </remarks>
    public static string AlreadyClosed(string reason) =>
        $"Nothing was done: this session was already closed. {reason} {SessionToolSurface.Resume} opens it again.";

    /// <summary>
    /// What <c>browserai_close</c> answers when the session's browser server had ended
    /// on its own.
    /// </summary>
    public const string ServerHadAlreadyEnded =
        "Nothing was done: this session's browser server had already ended, so there was no browser to close. "
        + "browserai_resume starts a new one. A browser that ends without a clean close keeps only what it had already written to disk.";

    /// <summary>
    /// What <c>browserai_close</c> answers for a session that exists and that no
    /// BrowserAI holds.
    /// </summary>
    /// <param name="path">The session directory.</param>
    /// <param name="lastClose">Why it was last closed, or <see langword="null"/> when the record knows of no close.</param>
    /// <returns>The answer.</returns>
    public static string NotOpenSoNothingToClose(string path, string? lastClose) =>
        $"Nothing was done: '{path}' is not open, so it has no browser to close. "
        + (lastClose is null ? string.Empty : $"Its last close: {lastClose} ")
        + $"{SessionToolSurface.Resume} opens it again.";

    // ⚠️ DELETED 2026-10-04: `BrowserIsUpSoNothingWasApplied` and
    // `NothingNeededApplying`, the two notes a resume of a live session answered
    // with since Q324 a -- "this session is open in this BrowserAI and its browser
    // is up, so no per-run setting was applied: they take effect only when a
    // browser starts. To change one, call browser_close on this session and then
    // browserai_resume again with it." and "this session is open in this BrowserAI
    // and its browser has not started yet; the per-run settings this call asked
    // for are the ones it will start with, so nothing needed applying." Both are
    // `AlreadyLive` above now, which leads with the maintainer's own words.

    /// <summary>
    /// What a resume says when the close it made to change the settings ran out of time.
    /// </summary>
    /// <remarks>
    /// <b>F1 a, 2026-10-08</b>: a resume sent again unchanged after its settings were held
    /// back closes the browser itself, with the one close cap, and a close that ran out
    /// ended the browser the way <see cref="ClosedWhenTheCapRanOut"/> says.
    /// </remarks>
    public const string SwitchedWhenTheCapRanOut =
        "the browser did not finish closing within a minute, so BrowserAI ended it before opening it with the new settings: what it had not yet written to disk may be lost, recent cookie and localStorage writes first.";

    /// <summary>
    /// What a resume says when the browser server ended during the close it made to change
    /// the settings.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28</b>, the switch's half of <see cref="ClosedWhenTheServerEnded"/>.
    /// </remarks>
    public const string SwitchedWhenTheServerEnded =
        "the session's browser server ended before the browser had finished closing for the new settings: what the browser had not yet written to disk may be lost, recent cookie and localStorage writes first.";

    /// <summary>
    /// What a resume says when it applied its settings to a session that had no
    /// browser up, by starting a new child.
    /// </summary>
    /// <remarks>
    /// Q324 c: with no browser up there is nothing a new child can take away.
    /// </remarks>
    public const string AppliedWithNoBrowserUp =
        "no browser was up in this session, so this resume applied the per-run settings it was asked for by starting a new browser server. No page was open to lose.";

    /// <summary>
    /// What a resume says when it took over a session whose client had gone and
    /// whose browser the session host kept.
    /// </summary>
    /// <remarks>
    /// <b>Q366 b, the maintainer's words of 2026-10-03, verbatim:</b> <i>"This allows
    /// restarting vscode, the claude code plugin or soemthing without losing the
    /// state."</i> Nothing was closed, so nothing was restored, and a caller that has
    /// read the restore notes elsewhere is told that none of them applies.
    /// </remarks>
    public const string KeptWhileItsClientWasAway =
        "the client that was driving this session went away, and BrowserAI kept its browser running, so nothing was closed and nothing needed restoring: "
        + "the pages, tabs and everything in them are as they were left. Refs from snapshots taken before are still valid only while those pages are unchanged; take a new snapshot if you are unsure.";

    /// <summary>
    /// What a resume says when it opened a session whose browser had been closed
    /// by the idle timer or by the caller.
    /// </summary>
    /// <remarks>
    /// <b>What it says was kept is what was measured after these two closes</b>,
    /// 2026-10-03 at <c>@playwright/mcp</c> 0.0.82 and 0.0.83: the reopened tabs
    /// kept their history, <c>sessionStorage</c>, typed text and session cookies,
    /// 24 of 24, and the profile kept persistent cookies, <c>localStorage</c> and
    /// IndexedDB. A form POST came back as an error page in Chromium and was
    /// fetched again without its data in Firefox.
    /// </remarks>
    /// <param name="closure">How and when the browser was closed.</param>
    /// <param name="asking">The connection resuming, so a close it made itself reads as its own.</param>
    /// <returns>The note, without its <c>NOTE: </c> prefix.</returns>
    /// <remarks>
    /// ⚠️ <b>Every cause since 2026-10-04, 8 b</b> (previously the idle close's and a
    /// <c>browser_close</c> call's only, written here as "BrowserAI closed this
    /// session's browser at T after P with no call" and "this session's browser was
    /// closed at T by a browser_close call"). The reason is <see cref="CloseReasons"/>'s,
    /// the same sentence the refusal before this resume gave, and what follows it is
    /// what was measured for that kind of close.
    /// </remarks>
    public static string ResumedAfterAClose(SessionClosure closure, CallerConnection? asking = null)
    {
        ArgumentNullException.ThrowIfNull(closure);

        var kept = CloseReasons.WasACleanClose(closure.Cause)
            ? "Measured after this kind of close, the reopened tabs keep their history, sessionStorage, typed text and session cookies, and the profile keeps persistent cookies, localStorage and IndexedDB. "
                + "A page that was the answer to a form POST does not come back as it was: Chromium shows an error page and Firefox fetches it again without its form data."
            : closure.Cause is SessionCloseCause.WindowClosed
                ? "Measured after a person closed the window, Chromium reopens its tabs with their typed text but without the session cookies or sessionStorage, and Firefox reopens only the first of its tabs, with the session cookies."
                : closure.Cause is SessionCloseCause.LastTabClosed or SessionCloseCause.BrowserEnded
                    ? "No tab was open when it ended, so none is reopened."
                    : "A browser that ends without a clean close keeps only what it had already written to disk, so read any stored value back before you rely on it.";

        return $"{CloseReasons.Of(closure, asking)} This resume started a new browser server with the per-run settings it asked for. {kept}";
    }

    /// <summary>
    /// What a resume that starts the browser itself answers when the session was closed again
    /// while it did: a person closed the window while the tabs were coming back, or the browser
    /// ended.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> An answer about what happened and no refusal, so it is here and
    /// not in <c>SessionErrors</c>. What the resume had to say before that stands under it.
    /// </remarks>
    /// <param name="path">The session directory.</param>
    /// <param name="reason">Why it was closed, from <see cref="CloseReasons"/>.</param>
    /// <param name="notes">The resume's own notes, each without its <c>NOTE: </c> prefix.</param>
    /// <returns>The answer.</returns>
    public static string ClosedWhileItsBrowserStarted(string path, string reason, IReadOnlyList<string> notes) =>
        $"The session at '{path}' was opened, and it was closed again while this resume was still starting its browser, so no browser is open in it. {reason} "
        + $"Call {SessionToolSurface.Resume} with directory='{path}' again to open it."
        + string.Concat(notes.Select(static note => $"\nNOTE: {note}"));

    /// <summary>
    /// What a resume says about a session this process did not hold: why its browser
    /// was last closed, read from its record.
    /// </summary>
    /// <remarks>
    /// <b>8 b, decided 2026-10-04 by the maintainer, in his words verbatim:</b>
    /// <i>"8 b - log in our catchup resume that it was the user who closed it."</i>
    /// </remarks>
    /// <param name="close">The last close the record knows of.</param>
    /// <returns>The note, without its <c>NOTE: </c> prefix.</returns>
    public static string LastClosed(Statement<RecordedClose> close) =>
        $"why this session was last closed: {CloseReasons.Of(close)}";

    /// <summary>
    /// The courtesy line a session gets when the BrowserAI serving it now is not
    /// the one that last wrote its record.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Q261 (b), settled 2026-09-24, and it is a NOTE and never a
    /// refusal.</b> Nothing about a session written by an older build is wrong:
    /// the directory, the profile and the log are the same files, every one of
    /// them is forward-compatible by construction, and the session resumes and
    /// answers exactly as it would have. What has changed is the thing a model
    /// cannot see -- the tool surface it is calling from may have been read from
    /// the older build -- so this says which two versions are in play and leaves
    /// the decision where it belongs.
    /// </para>
    /// <para>
    /// <b>Spelled once and used twice</b>, by <c>browserai_resume</c> and by
    /// <c>browserai_catch_up</c>, which are the two tools an agent arriving at a
    /// session it did not open calls. It is deliberately NOT on a forwarded
    /// browser call: a note on every call is a note nobody reads, and by then the
    /// session is this process's and the record carries this build.
    /// </para>
    /// <para>
    /// <b>The stamp it compares against is the record's own</b>
    /// <c>browserAiVersion</c> statement, which <c>SessionLock.Compose</c> writes
    /// at every acquisition and dedups, so a directory carries one row per build
    /// that has ever held it and <see cref="HowItGotHere"/> prints the whole chain
    /// beneath this line once there is more than one.
    /// </para>
    /// </remarks>
    /// <param name="recorded">The version the record's newest statement names.</param>
    /// <returns>The note, without its <c>NOTE: </c> prefix.</returns>
    public static string ServedByADifferentVersion(string recorded) =>
        $"this session's record was last written by BrowserAI {recorded} and the BrowserAI serving you now is {BuildVersion.Current}. "
        + "Nothing is wrong and nothing needs repairing -- the directory, the profile and the log are unchanged and this session works normally. "
        + "What may be stale is the tool list you are calling from, because a tool name can have been added, removed or renamed between those two versions, and a call to a name that has gone reads as your mistake and not as a moved surface. "
        + "Your client keeps the list it fetched, so only a reconnect of BrowserAI or a new conversation brings the new one.";

    /// <summary>
    /// One line per item up to <see cref="SurvivorsNamed"/>, and a sentence
    /// saying so when the cap cut the list.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>One routine for all three capped listings in this file</b> -- the
    /// survivors of a destroy, the survivors of a reinstall's delete, and the
    /// sessions a reinstall refusal names. All three used to take
    /// <c>Take(20)</c> inline against a tally printed above them, and all three
    /// were silent about the cut; a fix applied to one of them would have left
    /// the same defect standing twice.
    /// </para>
    /// <para>
    /// <b>The note is deliberately not indented.</b> Every line
    /// <c>TreeDelete</c> names is indented by two spaces, and that indent is what
    /// a reader -- and <c>DestroyAnswer</c> in the suite -- uses to find where the
    /// listing ends. A note that lined up with the items would be read as one.
    /// </para>
    /// </remarks>
    /// <param name="items">Everything there is to name, in the order it should be named.</param>
    /// <returns>The listing, with a truncation note when there is one to make.</returns>
    internal static string Listing(IReadOnlyList<string> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var listing = string.Join("\n", items.Take(SurvivorsNamed));

        return items.Count <= SurvivorsNamed ? listing : $"{listing}\n{TruncationNote(items.Count)}";
    }

    /// <summary>
    /// The sentence a cut listing ends with, written once so that a test can
    /// require it instead of re-typing it.
    /// </summary>
    /// <remarks>
    /// <b>It restates the tally and not only the remainder.</b> The number
    /// above the listing and the number of lines under it are what a reader is
    /// being asked to reconcile, so the sentence that explains the gap names both
    /// sides of it and does the subtraction itself.
    /// </remarks>
    /// <param name="total">The whole tally, which is always larger than the cap when this is used.</param>
    /// <returns>The note.</returns>
    internal static string TruncationNote(int total) =>
        $"Only the first {SurvivorsNamed.ToString(CultureInfo.InvariantCulture)} are listed; the "
        + $"{total.ToString(CultureInfo.InvariantCulture)} above is the whole tally, so "
        + $"{(total - SurvivorsNamed).ToString(CultureInfo.InvariantCulture)} more are not named here.";

    private readonly ConcurrentDictionary<string, LiveSession> _live = new(StringComparer.Ordinal);

    /// <summary>The sessions a <c>browserai_destroy</c> of this process is deleting right now, by their key.</summary>
    private readonly ConcurrentDictionary<string, DestroyMark> _destroying = new(StringComparer.Ordinal);
    private readonly SessionEnvironment _environment;
    private readonly SessionIndex _index;
    private readonly ILogger _logger;
    private readonly BackgroundPageFolders _folders;
    private int _disposed;
    /// <summary>What <see cref="_shutdownCause"/> holds before anything was declared.</summary>
    private const int Undeclared = -1;

    private int _shutdownCause = Undeclared;

    /// <summary>What <see cref="WhenDestroyed"/> was given.</summary>
    private Action<SessionPath>? _destroyed;

    /// <summary>Whether this manager made the input check, and disposes it.</summary>
    private readonly bool _ownsTheInputWatch;

    /// <summary>Creates the manager over one process's environment.</summary>
    /// <remarks>
    /// ⚠️ <b>A session child's notifications go to the connection the session is
    /// attached to, since 2026-10-03</b> (previously to one relay handed in here,
    /// which was the process's one caller). The session host serves several
    /// connections over one set of sessions (Q366 b), so the caller a progress
    /// notification belongs to is a fact about the session and not about the
    /// process.
    /// </remarks>
    /// <param name="environment">Where the index, the payload and the browsers are.</param>
    /// <param name="loggerFactory">The process-wide factory. Each session also gets its own.</param>
    public SessionManager(
        SessionEnvironment environment,
        ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        // F4, 2026-10-08: one check of the person's input in visible windows for the
        // whole process, the product's own when the environment brings none. It starts
        // nothing until a visible session joins it.
        _ownsTheInputWatch = environment.InputWatch is null;
        _environment = _ownsTheInputWatch
            ? environment with { InputWatch = VisibleInputWatch.ForThisDesktop(loggerFactory.CreateLogger<VisibleInputWatch>()) }
            : environment;
        _logger = loggerFactory.CreateLogger<SessionManager>();
        _index = new SessionIndex(environment.Paths, _logger);

        // 80 c, 2026-10-12: the one measurement of the session folders, which the page and
        // browserai_list both read.
        _folders = new BackgroundPageFolders(_index, () => Held().Select(static session => session.Directory), _environment.Clock);
    }

    /// <summary>
    /// The measurement of every session folder, which <c>browserai_list</c> answers from and
    /// the page shows: one measurement, decided by the maintainer, 80 c, 2026-10-12.
    /// </summary>
    public IPageFolders Folders => _folders;

    /// <summary>
    /// The browsers root, so a refusal can name the directory a human would
    /// actually delete.
    /// </summary>
    public string BrowsersDirectory => _environment.Paths.BrowsersDirectory;

    /// <summary>The session driving a directory in this process, if there is one.</summary>
    /// <remarks>
    /// ⚠️ <b>THE HOT PATH, and it reads and does not resolve.</b> Every forwarded
    /// browser call carries a <c>session</c> argument and arrives here. The value
    /// came out of BrowserAI's own answer, so it is canonical already; asking the
    /// volume question about it would add the object-manager call and a directory
    /// open to a <c>browser_snapshot</c> measured at <b>4.2 ms</b>
    /// ([kb](../../../internals/kb/playwright/provisioning-and-timings.md)), for a question
    /// whose answer cannot change what the dictionary lookup below returns. A
    /// spelling that is not canonical misses the dictionary either way, because
    /// the key was stored canonical -- and when it does,
    /// <see cref="ExplainUnknownSessionAsync"/> runs the whole sequence and is what
    /// names the spelling to use.
    /// </remarks>
    /// <param name="directory">The <c>session</c> argument, as it arrived.</param>
    /// <returns>The live session, or <see langword="null"/>.</returns>
    public LiveSession? Find(string? directory) =>
        Located(directory) is { } location && _live.TryGetValue(location.Key, out var session) ? session : null;

    /// <summary>The session directory a call named, or <see langword="null"/> when what it named is no path of one.</summary>
    /// <param name="directory">The path, as the call gave it.</param>
    /// <returns>Where it is.</returns>
    public static SessionPath? Located(string? directory)
    {
        if (CanonicalPath.Of(directory, PathOrigin.Read, SessionToolSurface.SessionParameter).Canonical is not { } canonical)
        {
            return null;
        }

        try
        {
            return SessionPath.For(canonical);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// What to do when a session has been deleted: the results of its calls go with it. Set
    /// once, by the store that keeps them (<see cref="Proxy.SlowCalls"/>).
    /// </summary>
    /// <param name="destroyed">The callback.</param>
    public void WhenDestroyed(Action<SessionPath> destroyed) => Volatile.Write(ref _destroyed, destroyed);

    /// <summary>
    /// Every session this process holds right now: its directory, what its
    /// record says it is for, whether its browser is open, and who drives it or
    /// that it is kept and until when.
    /// </summary>
    /// <remarks>
    /// <b>Read from memory for the server's pipe, and it takes no lock.</b> The
    /// dictionary's enumeration is a moment-in-time walk that a concurrent open or
    /// close cannot break, and the purpose is the record the session's lock
    /// already holds -- so a description never waits on a session and never
    /// opens its store.
    /// </remarks>
    /// <returns>One entry per held session, in no particular order.</returns>
    public IReadOnlyList<Coordination.HeldSession> Held() =>
        [.. _live.Values.Select(static live =>
        {
            var driving = live.AttachedTo;

            return new Coordination.HeldSession(
                live.Location.FullPath,
                live.Lock.Record.Purpose,
                live.BrowserIsOpen,
                Headed: live.Settings.Headed,
                Kept: live.IsDetached,
                DrivenBy: driving?.ClientName,
                DrivenThrough: driving?.ClientProcessId,
                IdleCloseAt: live.Idle?.ClosesAt,
                LastUsedAt: live.LastActivity,
                NeverCloses: live.Idle is null);
        })];

    /// <summary>
    /// Every session this process holds, with its child's job, for the page's CPU and memory
    /// reading: what one session uses is what its job holds (59 b, 62 a).
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-12.</b> Read from memory, as <see cref="Held"/> is, and taking no
    /// lock; a session that closes while the reading uses its job has its job closed under
    /// the reading, which then leaves that session out.
    /// </remarks>
    /// <returns>One directory and its job per held session, the job <see langword="null"/> where the child is not a process.</returns>
    public IReadOnlyList<(string Directory, Interop.JobObject? Job)> Jobs() =>
        [.. _live.Values.Select(static live => (live.Location.FullPath, live.Child.Job))];

    /// <summary>
    /// Every open session's idle countdown, read from memory: the seam the background's
    /// update holds and the dashboard read.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-08 for the background and the toasts.</b> A closed session is not listed: it
    /// holds no browser until a resume opens it again. The read takes no lock a session
    /// holds and opens no store, so it can be asked once a second.
    /// </remarks>
    /// <returns>One countdown per open session, in no particular order.</returns>
    public IReadOnlyList<SessionCountdown> Countdowns() =>
        [.. _live.Values.Select(static live => live.Countdown()).OfType<SessionCountdown>()];

    /// <summary>
    /// A call named a session: if this process has it open, its countdown starts again,
    /// whatever the call is answered with.
    /// </summary>
    /// <remarks>
    /// <b>F2, the maintainer's words of 2026-10-08 verbatim:</b> <i>"Also, any type of
    /// call, even if refused once because the settings are different should reset the
    /// countdown timer on live sessions."</i> The proxy calls this for every call that
    /// carries a session or a session directory, before anything can refuse it.
    /// </remarks>
    /// <param name="directory">The <c>session</c> or <c>directory</c> argument, as it arrived.</param>
    public void NoteActivity(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        Find(directory)?.NoteActivity();
    }

    /// <summary>
    /// Whether a session this caller drives has its window on the person's screen.
    /// </summary>
    /// <param name="directory">The session's directory as the call spelled it, or <see langword="null"/> when it named none.</param>
    /// <param name="connection">The caller.</param>
    /// <returns>Whether the answer carries <see cref="Proxy.VisibleWindowReminder"/>'s line.</returns>
    public bool HasAVisibleWindow(string? directory, CallerConnection connection) =>
        !string.IsNullOrWhiteSpace(directory) && Find(directory) is { WindowIsVisible: true } session && session.IsDrivenBy(connection);

    /// <summary>
    /// Why a <c>session</c> argument resolved to nothing, in terms the caller can
    /// act on in one turn.
    /// </summary>
    /// <remarks>
    /// <b>Three distinguishable causes, three different recoveries.</b> A path
    /// that is not absolute is <see cref="SessionErrors.DirectoryNotAbsolute"/>;
    /// a path with no <c>browserai.data</c> is
    /// <see cref="SessionErrors.SessionNamesNoSession"/> and wants <c>init</c>; a
    /// path that <i>is</i> a session this process is not driving wants
    /// <c>resume</c>. Collapsing the last two -- as this once did -- sends half the
    /// callers to a tool that will refuse them on the next turn with
    /// <see cref="SessionErrors.SessionAlreadyExists"/>.
    /// </remarks>
    /// <param name="tool">The tool that was called.</param>
    /// <param name="session">The <c>session</c> argument, as it arrived.</param>
    /// <returns>The refusal to answer with.</returns>
    public static async Task<string> ExplainUnknownSessionAsync(string tool, string session)
    {
        SessionPath location;

        try
        {
            location = Resolve(session, SessionToolSurface.SessionParameter);
        }
        catch (SessionToolException failure)
        {
            return failure.Message;
        }

        try
        {
            if (await SessionLock.ReadRecordAsync(location).ConfigureAwait(false) is not { } record)
            {
                return SessionErrors.SessionNamesNoSession(tool, location.FullPath);
            }

            // 8 b: why it was last closed, which only a session nobody holds has.
            var lastClose = SessionLock.ProbeLiveness(location).State is SessionLiveness.NotHeld && record.LastClose is { } close
                ? CloseReasons.Of(close)
                : null;

            return SessionErrors.SessionNotOpen(tool, location.FullPath, lastClose);
        }
        catch (SessionRecordException failure)
        {
            // A record that cannot be read is still a session, and saying so is
            // more useful than reporting it as absent: the recovery is to fix or
            // destroy the directory, never to init over it. The old format
            // arrives here too, with its own sentence.
            return $"'{location.FullPath}' holds a record this build cannot read, so '{tool}' was not run and nothing was changed. {failure.Message}";
        }
    }

    /// <summary>
    /// Whether a browser-needing call can run, has to wait for its browser, or is refused
    /// because the browser could not be installed. Starts the download when nothing has.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Every upstream tool, with no exception -- and the exception is what the
    /// measurement removed.</b> This was written to let
    /// <c>browser_get_config</c> through, on the strength of a design
    /// claim that <c>browser_get_config</c> keeps working while the download runs
    /// ([kb](../../../internals/kb/playwright/configuration.md#browser-provisioning)). Measured
    /// 2026-08-16 @ <c>@playwright/mcp</c> 0.0.79, twice, against the child
    /// directly with an empty browsers root: it does <b>not</b>. The tool
    /// resolves the browser before it answers and fails
    /// <c>throwIfExecutableMissing</c> -- it does not <i>launch</i> anything,
    /// which is why it is cheap on a provisioned machine, but the executable has
    /// to exist.
    /// </para>
    /// <para>
    /// So letting it through bought a worse answer and not a working one: a
    /// caller would get upstream's "not installed" error, whose advice is to
    /// provision -- which is already happening. What
    /// keeps a downloading session inspectable is BrowserAI's <b>own</b> tools:
    /// <c>browserai_list</c>, <c>browserai_catch_up</c> and
    /// <c>browserai_change_purpose</c> answer throughout, because none of them needs
    /// a browser.
    /// </para>
    /// <para>
    /// ⚠️ <b>A browser on its way is waited for, since 2026-12-28</b>, the maintainer's 260.15
    /// and 260.16: see <see cref="WaitForTheBrowserAsync"/>. <i>Previously the call was refused
    /// at once, and the recovery was "call this again".</i>
    /// </para>
    /// </remarks>
    /// <param name="tool">The tool being called.</param>
    /// <param name="session">The session it named.</param>
    /// <returns>What the call has to wait for first, as its caller reads it, and the refusal when it cannot run at all.</returns>
    public async Task<(string? WaitsFor, string? Refusal)> LookForTheBrowserAsync(string tool, LiveSession session)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(session);

        var browser = session.Lock.Record.Browser;

        ProvisioningStatus status;

        try
        {
            status = _environment.ProvisioningProbe?.Invoke(browser) ?? await _environment.Provisioner.EnsureAsync(browser).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A probe that throws must not refuse the call: the browser may well be there, and the launch failure below names its own cause.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            SessionToolLog.ProvisioningUnreadable(_logger, browser, failure);
            return (null, null);
        }

        if (status.State is not ProvisioningState.Failed)
        {
            return (status.State is ProvisioningState.Provisioning ? SessionErrors.WaitsForTheDownload(tool, status) : null, null);
        }

        SessionToolLog.CallRefusedWithoutItsBrowser(_logger, tool, browser);

        return (null, SessionErrors.BrowserNotInstalled(tool, session.Location.FullPath, status.Detail, status.NextAttemptIn));
    }

    /// <summary>
    /// Waits, for a call that is about to be forwarded, until its session's browser is there.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The maintainer's 260.15 and 260.16, 2026-12-28</b>, in his words: <i>"I have the
    /// feeling that the 'fail but retry to do anyway' and the 'slow response ask later with
    /// number' pattern is now implemented differently on multiple places. Can we get these all
    /// aligned."</i> So a call that needs a browser on its way is an ordinary slow call: its row
    /// is open, it holds its session's countdown, and its caller has <c>still_running</c> within
    /// 45 seconds.
    /// </para>
    /// <para>
    /// <b>It always ends</b>: with the download, which ends by itself (<see cref="BrowserProvisioner.WaitUntilUsableAsync"/>);
    /// with the session, which a close, a destroy, a resume with other settings and the
    /// going of its client all end; and with <paramref name="cancellationToken"/>. The last two
    /// end the wait and leave the download running.
    /// </para>
    /// </remarks>
    /// <param name="tool">The tool that waits.</param>
    /// <param name="session">The session it named.</param>
    /// <param name="caller">The connection it came on.</param>
    /// <param name="waits">Told what the call waits for, and nothing once it waits no more.</param>
    /// <param name="cancellationToken">The call's own token.</param>
    /// <returns>Why the call cannot run after all, or <see langword="null"/> when it goes on.</returns>
    public async Task<string?> WaitForTheBrowserAsync(string tool, LiveSession session, CallerConnection caller, Action<string?> waits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(caller);

        var browser = session.Lock.Record.Browser;
        var path = session.Location.FullPath;

        SessionToolLog.WaitsForItsBrowser(session.Logger, tool, path, browser);

        var status = await WaitForTheDownloadAsync(tool, browser, session.Over, waits, cancellationToken).ConfigureAwait(false);

        if (session.Closed is { } closure)
        {
            return SessionErrors.SessionWasClosed(tool, path, closure, caller);
        }

        // Every other end writes a close first: a client that went, an update and a shutdown.
        if (session.Over.IsCompleted)
        {
            return SessionErrors.SessionWentWhileTheCallWaited(tool, path, session.IsBeingDestroyed);
        }

        if (status is { State: ProvisioningState.Failed })
        {
            return SessionErrors.BrowserNotInstalled(tool, path, status.Detail, status.NextAttemptIn);
        }

        // The browser server was asked about before the wait, which can be long.
        if (session.Child.ChildHasGone)
        {
            await session.RecordTheServerEndedAsync().ConfigureAwait(false);
            return SessionErrors.BrowserServerHasGone(tool, path);
        }

        return null;
    }

    /// <summary>Waits until a browser can be started or cannot be installed, or until something else is over first.</summary>
    /// <param name="tool">The tool that waits, for the sentence its caller reads.</param>
    /// <param name="browser">The family.</param>
    /// <param name="over">Ends the wait and not the download.</param>
    /// <param name="waits">Told what the call waits for, and nothing once it waits no more.</param>
    /// <param name="cancellationToken">Ends the wait too, and is thrown.</param>
    /// <returns>Where the install ended, or <see langword="null"/> when <paramref name="over"/> was first.</returns>
    private async Task<ProvisioningStatus?> WaitForTheDownloadAsync(string tool, string browser, Task over, Action<string?> waits, CancellationToken cancellationToken)
    {
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        var download = TheDownloadsEndAsync(browser, status => waits(SessionErrors.WaitsForTheDownload(tool, status)), ended.Token);

        if (await Task.WhenAny(download, over).ConfigureAwait(false) == over)
        {
            await ended.CancelAsync().ConfigureAwait(false);
        }

        try
        {
            return await download.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            waits(null);
        }
    }

    private async Task<ProvisioningStatus> TheDownloadsEndAsync(string browser, Action<ProvisioningStatus> standing, CancellationToken cancellationToken)
    {
        if (_environment.ProvisioningProbe is not { } probe)
        {
            return await _environment.Provisioner.WaitUntilUsableAsync(browser, standing, cancellationToken).ConfigureAwait(false);
        }

        while (true)
        {
            var status = probe(browser);

            if (status.State is not ProvisioningState.Provisioning)
            {
                return status;
            }

            standing(status);
            await Task.Delay(SessionTimes.ProvisioningPoll, _environment.Clock, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Turns a <c>browserai_page_tool</c> call into the <c>tools/call</c> the
    /// session's child answers to, or into the refusal that says why it cannot.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Every question here is asked of the LIVE tab, on every call.</b> The
    /// child's tool list carries the current tab's page tools and nothing else,
    /// and the same wire name is a different page's code after a navigation -- so
    /// there is nothing here worth caching and a cache would be the hazard.
    /// </para>
    /// <para>
    /// <b>The order is: read the arguments, list the child's tools, check the
    /// page if one was named, then match.</b> The page check comes before the
    /// match on purpose: a caller whose tab has moved wants to hear that it
    /// moved, not that the tool it asked for is missing -- the second sentence is
    /// true and sends it looking in the wrong place.
    /// </para>
    /// <para>
    /// <b>It never reads the caller's argument object.</b> Whatever
    /// <c>arguments</c> holds is handed to the child unexamined, because the
    /// schema it has to satisfy is the page's and BrowserAI has no opinion about
    /// it. What BrowserAI does guarantee is what is NOT in it: <c>session</c> and
    /// <c>why</c> are its own and are never part of that object, because the
    /// object is built here and not stripped out of the caller's.
    /// </para>
    /// </remarks>
    /// <param name="live">The session whose tab is being reached into.</param>
    /// <param name="arguments">The caller's arguments, as they arrived.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>The call to forward, or a refusal.</returns>
    public static async Task<PageToolResolution> ResolvePageToolAsync(
        LiveSession live,
        JsonObject? arguments,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(live);

        string name;
        string? page;
        JsonNode? sending;

        try
        {
            name = Required(arguments, SessionToolSurface.NameParameter);
            page = Optional(arguments, SessionToolSurface.PageParameter);
            sending = ArgumentObject(arguments);
        }
        catch (SessionToolException wrongShape)
        {
            return PageToolResolution.Refused(wrongShape.Message);
        }

        var listed = await live.Child.AskAsync(ToolsListMethod, new JsonObject(), cancellationToken).ConfigureAwait(false);

        if (listed.Response?.Result is not JsonObject list)
        {
            return PageToolResolution.Refused(
                SessionErrors.PageToolIsNotOnThePage(name, []));
        }

        var present = PageTools.In(list);

        if (page is { Length: > 0 } expected)
        {
            var tabs = await live.Child.AskAsync(
                ToolsCallMethod,
                new JsonObject
                {
                    ["name"] = TabsTool,
                    ["arguments"] = new JsonObject { ["action"] = TabsList },
                },
                cancellationToken).ConfigureAwait(false);

            var listing = WireJson.TextOf(tabs.Response?.Result);

            if (PageTools.CurrentTabUrl(listing) is not { } actual)
            {
                return PageToolResolution.Refused(
                    SessionErrors.PageToolCurrentPageIsUnknown(
                        name,
                        expected,
                        listing is { Length: > 0 } said ? $"\"{said}\"" : "it said nothing this build could read"));
            }

            if (!string.Equals(actual, expected, StringComparison.Ordinal))
            {
                return PageToolResolution.Refused(SessionErrors.PageToolPageHasMoved(name, expected, actual));
            }
        }

        var wanted = PageTools.WireNameFor(name);
        var matches = present.Where(tool => PageTools.WireNameMatches(tool.WireName, wanted)).ToList();

        if (matches.Count is 0)
        {
            // ⚠️ THE CROSS-CHECK, AND IT RUNS ONLY WHEN THE RULE FOUND NOTHING.
            // An entry whose `annotations.title` is the name the caller typed,
            // carrying a wire name the rule does not build, is either a page that
            // set its own display title -- upstream writes
            // `title: tool.title || tool.name` -- or upstream having changed how
            // it builds the name, which is a re-verification trigger. BrowserAI
            // cannot tell those apart from here and the refusal says both.
            var titled = present.Where(tool => string.Equals(tool.Title, name, StringComparison.Ordinal)).ToList();

            return PageToolResolution.Refused(
                titled is [var only]
                    ? SessionErrors.PageToolNameDoesNotFollowTheRule(name, wanted, only.WireName)
                    : SessionErrors.PageToolIsNotOnThePage(name, present));
        }

        if (matches.Count > 1)
        {
            return PageToolResolution.Refused(SessionErrors.PageToolIsAmbiguous(name, matches));
        }

        return PageToolResolution.Forwarding(
            name,
            matches[0].WireName,
            new JsonObject
            {
                ["name"] = matches[0].WireName,
                ["arguments"] = sending,
            });
    }

    /// <summary>Runs one of the authored tools.</summary>
    /// <param name="call">The call, with the connection it arrived on, which a session it opens or takes over is attached to.</param>
    /// <param name="tool">The tool name, <c>browserai_</c> prefixed.</param>
    /// <param name="arguments">Its arguments, as they arrived.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>What to tell the caller, and whether it is a refusal.</returns>
    public async Task<ToolOutcome> InvokeAsync(CallInHand call, string tool, JsonObject? arguments, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);

        var connection = call.Connection;

        try
        {
            return tool switch
            {
                SessionToolSurface.Init => await InitAsync(call, arguments, cancellationToken).ConfigureAwait(false),
                SessionToolSurface.Resume => await ResumeAsync(call, arguments, cancellationToken).ConfigureAwait(false),
                SessionToolSurface.Close => await CloseAsync(connection, arguments, cancellationToken).ConfigureAwait(false),
                SessionToolSurface.CatchUp => await CatchUpAsync(connection, arguments).ConfigureAwait(false),
                SessionToolSurface.List => await ListAsync(arguments).ConfigureAwait(false),
                SessionToolSurface.Destroy => await DestroyAsync(connection, arguments).ConfigureAwait(false),
                SessionToolSurface.ChangePurpose => await ChangePurposeAsync(connection, arguments).ConfigureAwait(false),
                SessionToolSurface.ReinstallBrowser => await ReinstallBrowserAsync(call, arguments, cancellationToken).ConfigureAwait(false),
                _ => new ToolOutcome(SessionToolSurface.NotOneOfOurs(tool), IsError: true),
            };
        }
        catch (SessionToolException failure)
        {
            return new ToolOutcome(failure.Message, IsError: true);
        }
        catch (SessionRecordException failure)
        {
            return new ToolOutcome(failure.Message, IsError: true);
        }
        catch (SqliteException failure) when ((Optional(arguments, "session") ?? Optional(arguments, "directory")) is { } named)
        {
            // Added 2026-12-28. A resume of an open session and a change of purpose write a row
            // before they change anything, and a row the record refused reached the MCP library,
            // which answered "An error occurred." The sentence is the one a browser call and
            // browserai_close give for the same refusal.
            return new ToolOutcome(
                SessionErrors.SessionLogCouldNotBeWritten(tool, Resolve(named, "session").DataFile, failure.Message),
                IsError: true);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Every session at once, each one's browser asked to close first --
    /// e2 of P7, 2026-10-03.</b> <i>Corrected 2026-10-03 (previously one session
    /// after another, each closed through its child's stdin with up to 5 s to
    /// exit).</i> Measured that day in 491 runs: Claude Code 2.1.288 kills the
    /// server's tree 0.53 to 1.15 s after it closes the server's input, so the
    /// second session in a sequence was never reached, and the first was ended
    /// through its stdin -- on which <c>@playwright/mcp</c> force-kills its own
    /// browser about 0.1 s later. A browser closed by its own tool flushes what
    /// it holds, so each session first gets a <c>browser_close</c>, capped, and the
    /// teardown after it is the one there always was.
    /// </para>
    /// <para>
    /// ⚠️ <b>One cap since 2026-10-04, D4.2</b>, the maintainer's words verbatim:
    /// <i>"Same 1 min. under option d (lane c)"</i>. <i>Corrected 2026-10-04
    /// (previously "The bound is the environment's since 2026-10-03: one second in a
    /// server a client started, as above, and thirty in the session host").</i> Every
    /// close takes <see cref="SessionTimes.BrowserCloseCap"/>, the session host's and a
    /// client's server's alike. A client that kills the server it started still lands
    /// its kill first, 0.53 to 1.15 s after the end of input for Claude Code and at once
    /// for Codex; that is recorded beside the cap and not worked around.
    /// </para>
    /// <para>
    /// <b>The cap is what keeps a wedged browser from holding a shutdown.</b>
    /// A close that meets an armed debugger pause never answers; past the cap
    /// the child is ended through its stdin, which a paused child obeys.
    /// </para>
    /// <para>
    /// ⚠️ <b>A close already in flight is waited for, since 2026-10-04</b>
    /// (previously the teardown cut it short). A session the idle timer or its caller
    /// was closing gets no second close; its teardown waits for the first, bounded by
    /// the same cap.
    /// </para>
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        await CloseEverySessionAsync(Declared ?? SessionCloseCause.ServerShutDown).ConfigureAwait(false);

        // After every session has left it.
        if (_ownsTheInputWatch)
        {
            _environment.InputWatch?.Dispose();
        }
    }

    /// <summary>
    /// Closes every session this process holds, at once, each as a shutdown closes it, and
    /// goes on serving: a session opened after it is one like any other.
    /// </summary>
    /// <remarks>
    /// <b>Its own member since 2026-12-28</b> (previously the first half of
    /// <see cref="DisposeAsync"/>, which the update called): an update whose hand-over fails
    /// leaves the background running, and its sessions were then opened over a disposed
    /// manager.
    /// </remarks>
    /// <param name="cause">Why, which each session records and every later answer about it quotes.</param>
    /// <returns>A task that completes once every one of them has closed.</returns>
    public async Task CloseEverySessionAsync(SessionCloseCause cause)
    {
        var sessions = new List<LiveSession>();

        foreach (var key in _live.Keys)
        {
            if (_live.TryRemove(key, out var session))
            {
                sessions.Add(session);
            }
        }

        await Task.WhenAll(sessions.Select(session => shutDownAsync(session, cause))).ConfigureAwait(false);

        static async Task shutDownAsync(LiveSession session, SessionCloseCause cause)
        {
            await session.CloseTheBrowserForShutdownAsync(cause).ConfigureAwait(false);
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Says why this process's shutdown closes every session, which each session records
    /// and every later answer about it quotes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>The background says it before every end that closes its sessions, since
    /// 2026-10-10</b>: <see cref="SessionCloseCause.Updating"/> for an update,
    /// <see cref="SessionCloseCause.Stopped"/> for a stop through its pipe and
    /// <see cref="SessionCloseCause.Failed"/> for a failure. <i>Corrected 2026-10-10
    /// (previously <c>StoppingThroughThePipe</c>, which nothing in the product called,
    /// so every session an update or a stop closed was recorded as shut down when its
    /// client went away)</i>, found by the texts review's #24.
    /// </para>
    /// <para>
    /// <b>Unsaid, it is <see cref="SessionCloseCause.ServerShutDown"/></b>, the end of a
    /// host a client's own server owns, which since 2026-10-08 is only the suite's
    /// in-process rig.
    /// </para>
    /// </remarks>
    /// <param name="cause">The cause: one of the four above.</param>
    /// <exception cref="ArgumentOutOfRangeException">A cause that is not a shutdown's.</exception>
    public void ShuttingDownBecause(SessionCloseCause cause)
    {
        if (cause is not (SessionCloseCause.Updating or SessionCloseCause.Stopped or SessionCloseCause.Failed or SessionCloseCause.ServerShutDown))
        {
            throw new ArgumentOutOfRangeException(nameof(cause), cause, "A shutdown closes its sessions for an update, a stop, a failure or a client that went away.");
        }

        Volatile.Write(ref _shutdownCause, (int)cause);
    }

    /// <summary>The cause <see cref="ShuttingDownBecause"/> was told, or <see langword="null"/> before it was.</summary>
    private SessionCloseCause? Declared =>
        Volatile.Read(ref _shutdownCause) is var declared and not Undeclared ? (SessionCloseCause)declared : null;

    /// <summary>How many sessions this process holds right now.</summary>
    public int HeldCount => _live.Count;

    /// <summary>
    /// Detaches every session a connection drove, once that connection has ended,
    /// and judges each one: kept, or let go.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Q366 b, the maintainer's words of 2026-10-03, verbatim:</b> <i>"If the
    /// server crashes and the coordinator loses the pipe, keep the browser around
    /// with the already running activity timeout timer active. This allows restarting
    /// vscode, the claude code plugin or soemthing without losing the state. And the
    /// timer logic for cleaning up inactive sessions already exsits."</i> And his
    /// standing words from P7: <i>"it all needs to be done in a super safe way so we
    /// don't permanently leak stuff."</i>
    /// </para>
    /// <para>
    /// <b>Only the session host calls this.</b> A server a client started has one
    /// connection, and when it ends the whole process ends with it, as it always did.
    /// </para>
    /// </remarks>
    /// <param name="connection">The connection that ended.</param>
    /// <returns>A task that completes once every session it drove has been judged.</returns>
    public async Task DetachAsync(CallerConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        _ = connection.End();

        foreach (var live in _live.Values)
        {
            if (live.DetachFrom(connection))
            {
                await JudgeDetachedAsync(live, connection).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// What happens to one session whose client went: let go at once when there is
    /// nothing to keep, and otherwise kept with what will end it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Released at once</b> when its browser was closed, by the idle timer or by a
    /// <c>browser_close</c>; when its browser server has ended; and when no browser is
    /// up. None of the three holds state a restart would lose, and a node child
    /// with nothing to drive is about 50 MB held for nobody.
    /// </para>
    /// <para>
    /// ⚠️ <b>At once, after any close still in flight</b>, since 2026-10-04: a client
    /// that goes while its session's browser is closing leaves the close to finish,
    /// because the release's teardown waits for it, bounded by
    /// <see cref="SessionTimes.BrowserCloseCap"/>, and a resume that meets the release
    /// meanwhile waits for <see cref="LiveSession.Released"/>.
    /// </para>
    /// <para>
    /// <b>Kept otherwise, and never without a way to end.</b> A headless session's
    /// idle timer is still running from its last call, and the idle close lets it go
    /// once it fires (<see cref="OnIdleFiredAsync"/>). A headed session has no timer
    /// (Q326 a), so its window is looked at every
    /// <see cref="LiveSession.DetachedWindowLook"/> and the session is let go once the
    /// person has closed it.
    /// </para>
    /// </remarks>
    /// <param name="live">The session, detached.</param>
    /// <param name="connection">The connection that ended, for the log.</param>
    /// <returns>The judgement.</returns>
    private async Task JudgeDetachedAsync(LiveSession live, CallerConnection connection)
    {
        var nothingToKeep = live.Closed is not null ? "its browser had already been closed, so there was nothing to keep"
            : live.Child.ChildHasGone ? "its browser server had ended, so there was nothing to keep"
            // ⚠️ But for one whose call still runs, since 2026-12-28: that call may be starting
            // the browser, and it goes on without its client. The idle timer lets the session
            // go once the call has ended or nobody can want it any more.
            : !live.BrowserIsOpen && !live.HasACallRunning ? "no browser was up, so there was nothing to keep"
            : null;

        if (nothingToKeep is not null)
        {
            // 8 b: a server that ended on its own is that close, and a session with
            // nothing up is let go and says so.
            if (live.Child.ChildHasGone)
            {
                await live.RecordTheServerEndedAsync().ConfigureAwait(false);
            }
            else if ((connection.EndedFor ?? Declared) is { } ending)
            {
                // ⚠️ THE BACKGROUND'S OWN END, AND NOT A CLIENT THAT WENT, since
                // 2026-10-10 for the texts review's #24: an update told the relay to end,
                // or the background had already said why it is ending when its pipe
                // closed. (Previously every such session read as let go because its
                // client went away.)
                await live.RecordTheBackgroundsEndAsync(ending, connection.Conversation()).ConfigureAwait(false);
            }
            else
            {
                await live.RecordTheReleaseAsync(connection.Conversation(), "no browser was open").ConfigureAwait(false);
            }

            await ReleaseDetachedAsync(live, nothingToKeep).ConfigureAwait(false);
            return;
        }

        // Guarded because the clauses are composed and not formatted: with the
        // level off, neither is built.
        if (live.Logger.IsEnabled(LogLevel.Information))
        {
            var ended = connection.Describe();
            // ⚠️ Corrected 2026-10-08, E2 (previously "for as long as its window is
            // open: a headed session has no idle timer"): a visible window has a
            // countdown too, and only a session set to never has none.
            var until = live.Idle is { } idle
                ? $"until it has gone {SessionErrors.Duration(idle.Period)} with no call{(live.Settings.Headed ? " and nobody using its window, or until its window is closed" : string.Empty)}, when the session is let go"
                : $"for as long as its browser is up: its idle setting is never, so it is looked at every {SessionErrors.Duration(LiveSession.DetachedWindowLook)} and let go once its browser has gone";

            SessionToolLog.KeptWithoutAClient(live.Logger, live.Location.FullPath, ended, until);
        }

        // ⚠️ A visible window is looked at as well as counted down, since 2026-10-08:
        // the look is what lets a session go once the person has closed its window,
        // when the wait on the browser did not see it.
        if (live.Idle is null || live.Settings.Headed)
        {
            // ⚠️ ALIGNED WITH 8 b, 2026-10-04: a person closing a kept window closes
            // the session as it closes an attached one, recorded as theirs, and the
            // session is then let go, as before. The wait on the browser usually sees
            // it first; this look is what is left for one it did not see.
            live.WatchTheWindowWhileDetached(session =>
            {
                session.TheBrowserEnded(exitCode: null);
                return ReleaseDetachedAsync(session, "its window was closed");
            });
        }
    }

    /// <summary>What the idle timer's firing means for a session nobody drives: it is let go.</summary>
    /// <param name="live">The session whose timer fired.</param>
    /// <returns>The release, or nothing when a client drives it.</returns>
    private async Task OnIdleFiredAsync(LiveSession live)
    {
        if (!live.IsDetached)
        {
            return;
        }

        await ReleaseDetachedAsync(
            live,
            live.Closed is not null
                ? "the idle close ended its browser"
                : "the idle timer fired and found no browser up").ConfigureAwait(false);
    }

    /// <summary>Tears a detached session down and lets its directory go.</summary>
    /// <remarks>
    /// <b>It stays in the dictionary until the teardown has finished</b>, answering
    /// <see cref="SessionClaim.Releasing"/>, so a resume that arrives meanwhile waits
    /// for the lock this process still holds and does not meet it as another holder.
    /// </remarks>
    /// <param name="live">The session.</param>
    /// <param name="why">Why it is let go, for the log.</param>
    /// <returns>The release.</returns>
    private async Task ReleaseDetachedAsync(LiveSession live, string why)
    {
        if (!live.TryBeginRelease())
        {
            return;
        }

        try
        {
            await live.TearDownAsync().ConfigureAwait(false);
            SessionToolLog.ReleasedWithoutAClient(_logger, live.Location.FullPath, why);
        }
#pragma warning disable CA1031 // A release that fails is a log line: the child's job still ends its browser when this process ends.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            SessionToolLog.ReleaseFailed(_logger, live.Location.FullPath, failure);
        }
        finally
        {
            _ = _live.TryRemove(new KeyValuePair<string, LiveSession>(live.Location.Key, live));
            live.ReleaseFinished();
        }
    }

    private async Task<ToolOutcome> InitAsync(CallInHand call, JsonObject? arguments, CancellationToken cancellationToken)
    {
        var connection = call.Connection;

        // ⚠️ FIRST, AND HELD FROM HERE UNTIL THE SESSION'S BROWSER IS CLOSED. This is the
        // reader half of the machine-wide reader/writer claim on the browsers
        // root -- see MaintenanceLock. Nothing below may be made while a reinstall
        // holds it exclusively, and once this handle exists no reinstall can
        // take it away. Since 2026-12-28 a call that meets a reinstall is looked at
        // first, which touches no browser, and then waits for the reinstall's end.
        var shared = await MaintenanceLock.TakeSharedAsync(_environment.Paths.BrowsersDirectory).ConfigureAwait(false);
        var claim = shared.Lock;
        var (denial, denialDetail) = (shared.Denial, shared.Detail);

        // Ownership moves to the session when OpenAsync is reached -- the local
        // is nulled at that moment, which is what makes the finally below cover
        // every path that does NOT get there, including the several that throw
        // SessionToolException out of argument parsing.
        //
        // ⚠️ It is a NULLABLE local and not a bool flag because CA2000 reads
        // this exact shape and nothing else: declare before the try, transfer by
        // assigning null, dispose unconditionally on the null-conditional in the
        // finally.

        try
        {
            if (claim is null && denial is MaintenanceDenial.Unreachable)
            {
                return TheRootCouldNotBeOpened(SessionToolSurface.Init, denialDetail);
            }

            var named = Required(arguments, "directory");
            var location = Resolve(named, "directory", out var verdict);
            var purpose = Required(arguments, "purpose");
            var browser = Browser(arguments, "browser", DefaultBrowser, ProvisionedBrowsers.Families);

            // ⚠️ F2, 2026-10-08: the four settings a person notices are stated on every
            // call, and the other five keep this machine's defaults.
            var asked = Asked(SessionToolSurface.Init, arguments);

            // Being made to say "resume" is the point: it converts an accidental
            // collision into a stated intent. There is deliberately no difference
            // between a lost session, a neatly closed one and one this very process
            // has open -- all three must be resumed, and all three get the same
            // refusal naming the purpose, the browser and the date, because the reason
            // a session ended stops being a thing anyone has to model. An earlier
            // version special-cased "already open in this process" and answered
            // first with a shorter message, which hid the informative one behind an
            // accident of who happened to hold the directory.
            //
            // ⚠️ AND IT IS NOT THE ONLY ASK, since 2026-08-19. This one is UNGATED --
            // it reads the record with no lock held -- so it can land in the instant
            // in which the guard's name is unbound while a peer is acquiring the
            // directory, read null as "free, proceed", and reach a reclaim that rebinds the
            // session's browser family. `RefuseAnExistingRecord` below asks the same
            // question under the per-directory gate, where the record has already
            // been read and a peer replacing one is holding the gate. This look
            // stays because it is what produces the ONE answer described above:
            // moving it inside would let the pre-gate probe answer first for a live
            // session, with a shorter sentence about who holds the file, which is
            // the regression the paragraph above records having already been made
            // once.
            if (await ExistingAsync(location).ConfigureAwait(false) is { } existing)
            {
                return new ToolOutcome(existing, IsError: true);
            }

            // ⚠️ The maintainer's 258 a: a folder that holds anything already is held back
            // once, because the browserai_destroy that ends the work deletes the folder
            // whole. Asked before anything is created, like the idle time below, whose
            // warning is in the same answer when both apply: the same call sent again goes
            // through, and it could not if each had an answer of its own.
            var holds = await FolderContents.OfAsync(location).ConfigureAwait(false);

            // ⚠️ AND ONE WHOSE CONTENTS CANNOT BE LISTED IS REFUSED, EVERY TIME, since
            // 2026-12-28, the maintainer's 260.13 (previously read as an empty one): there is
            // no warning to give and nothing a second try would add.
            if (holds.CannotBeListed is { } said)
            {
                return new ToolOutcome(SessionErrors.FolderCannotBeRead(location.FullPath, said), IsError: true);
            }

            // ⚠️ F2 d and E2, 2026-10-08. At init there is no last run to compare with,
            // so of the settings the one held back is an idle time longer than the mode's default:
            // once, with the warning that updates wait, and the same call sent again on
            // this connection goes through. Asked before anything is created, so a call
            // held back leaves nothing behind.
            var longerIdle = asked.Idle.IsLongerThanTheDefaultFor(asked.Headed) ? asked : null;
            var regretted = holds.IsEmpty && longerIdle is null ? null : HeldBackCall.OfAnInit(location.Key, browser, asked, holds);

            if (regretted is not null && !connection.HeldBack.WasTold(regretted, call.Came))
            {
                return HoldBack(call, regretted, holds.IsEmpty
                    ? SessionErrors.LongerIdleHeldBack(asked)
                    : SessionErrors.FolderWithFilesHeldBack(location.FullPath, holds, longerIdle));
            }

            // ⚠️ A REINSTALL IS WAITED FOR, since 2026-12-28, 267 (previously refused, with
            // "Call the same tool again once it lands"). After everything that can refuse the call
            // or hold it back, which is told at once, and before anything is made; and then from
            // the start, because the folder can hold something else by then.
            if (claim is null)
            {
                return await OnceTheReinstallIsOverAsync(call, SessionToolSurface.Init, () => InitAsync(call, arguments, cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            try
            {
                await SessionLayout.CreateAsync(location).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return new ToolOutcome(
                    $"'{location.FullPath}' could not be created ({failure.Message}). Nothing was changed. Name a directory BrowserAI can write to.",
                    IsError: true);
            }

            // The claim's ownership moves to the session here and nowhere
            // else. Nulling the local is what makes the finally cover every
            // path that did not get this far.
            var held = claim;
            claim = null;

            var opened = await OpenAsync(
                connection,
                location,
                new SessionLockRequest
                {
                    Browser = browser,
                    Purpose = purpose,

                    // ⚠️ THE PURPOSE IS THE FIRST ROW OF THE LOG, and `init`
                    // has no `why` to put there instead. Two mandatory free-text
                    // fields on one call gets one thoughtful answer and one
                    // restatement, so the purpose -- which IS the reason the
                    // session exists -- is what row one says.
                    Entry = new SessionCall(SessionToolSurface.Init, purpose),

                    // `init` means MAKE a session here. A directory that already
                    // carries a record has to be resumed instead, and this is the
                    // half of that refusal the ungated look above cannot guarantee.
                    RefuseAnExistingRecord = true,
                },
                asked,
                createdHere: true,
                SpellingNote(named, location, verdict) is { } note ? [note] : [],
                held,
                cancellationToken).ConfigureAwait(false);

            // One that did not open is not held back again: its caller was told.
            if (!opened.IsError)
            {
                connection.HeldBack.WentThrough(regretted);
            }

            return opened;
        }
        finally
        {
            claim?.Dispose();
        }
    }

    /// <summary>Holds a call back once: what it is answered, and that its connection was told once that answer goes out.</summary>
    /// <param name="call">The call.</param>
    /// <param name="held">What makes a call sent later the same one.</param>
    /// <param name="text">What its caller reads.</param>
    /// <returns>The answer.</returns>
    private ToolOutcome HoldBack(CallInHand call, HeldBackCall held, string text)
    {
        SessionToolLog.CallHeldBack(_logger, held.Tool, held.Session);

        return new(text, IsError: true) { GoesOut = () => call.Connection.HeldBack.Tell(held, call.Connection.NextMoment()) };
    }

    private async Task<ToolOutcome> ResumeAsync(CallInHand call, JsonObject? arguments, CancellationToken cancellationToken)
    {
        var connection = call.Connection;

        // ⚠️ FIRST, exactly as `init` does and for the same reason: a resume
        // opens a browser into an existing profile under the same tree, so it is
        // exactly as unsafe while a reinstall is replacing it.
        var shared = await MaintenanceLock.TakeSharedAsync(_environment.Paths.BrowsersDirectory).ConfigureAwait(false);
        var claim = shared.Lock;
        var (denial, denialDetail) = (shared.Denial, shared.Detail);

        // Ownership moves at the same point `init` moves it, by the same
        // mechanism. See there.

        try
        {
            if (claim is null && denial is MaintenanceDenial.Unreachable)
            {
                return TheRootCouldNotBeOpened(SessionToolSurface.Resume, denialDetail);
            }

            var named = Required(arguments, "directory");
            var location = Resolve(named, "directory", out var verdict);
            var why = Why(arguments, SessionToolSurface.Resume);
            var appended = Optional(arguments, "purpose");

            // ⚠️ F2, 2026-10-08, as on init.
            var requested = Asked(SessionToolSurface.Resume, arguments);

            // A profile is browser-specific and a session cannot change what it is,
            // so a caller asking to resume a Firefox directory as Chromium is
            // stating something impossible. Answering "sure" would be the wrong kind
            // of helpful.
            //
            // MODE WAS REFUSED HERE TOO UNTIL 2026-08-20, for the same reason.
            // It is neither refused nor accepted now: there is no such argument
            // and no such property, so a caller that sends one is answered by the
            // schema and not by a sentence about a thing this build has.
            //
            // ⚠️ AND SO IS `browser`, SINCE 2026-10-04 (previously refused
            // here by `Refuse(arguments, "browser", "the browser is bound at init
            // and the profile on disk belongs to it")`, Row 10). Resume's schema
            // has no `browser`, and an argument a schema does not have is refused
            // as a syntax error before this method runs -- the maintainer's rule of
            // 2026-10-03 -- so the line could not be reached. The refusal carries
            // resume's own definition, whose description says why.

            var notes = new List<string>();
            var createdHere = false;
            var noticeGiven = false;

            // What this call changes, when it is one that is held back once.
            HeldBackCall? regretted = null;

            // ⚠️ WHO DRIVES IT FIRST -- Q366 b, 2026-10-03. In the session host one
            // process holds the sessions of every client, so "this process holds
            // it" is no longer "this caller drives it". A session another open
            // connection drives is refused the way a lock another process holds
            // is; one whose client went is taken over, and its browser never
            // closed, which the answer says. One the host is letting go is waited
            // for and then opened again, because its lock is this process's own
            // until the release has finished.
            LiveSession? already = null;

            while (_live.TryGetValue(location.Key, out var found))
            {
                var driving = found.Claim(connection, out var holder);

                if (driving is SessionClaim.Releasing)
                {
                    await found.Released.ConfigureAwait(false);
                    continue;
                }

                if (driving is SessionClaim.HeldElsewhere)
                {
                    return new ToolOutcome(
                        SessionErrors.SessionDrivenByAnotherClient(SessionToolSurface.Resume, location.FullPath, holder!.Conversation()),
                        IsError: true);
                }

                if (driving is SessionClaim.TakenOver)
                {
                    if (found.Logger.IsEnabled(LogLevel.Information))
                    {
                        var taking = connection.Describe();

                        SessionToolLog.TakenOver(found.Logger, location.FullPath, taking);
                    }

                    // ⚠️ ONLY WHEN THE BROWSER REALLY WAS KEPT, 2026-10-04. A kept
                    // session can be taken over while its idle close is in flight, or
                    // after its browser server died, and then the answer below says
                    // what the reopen did instead; saying both was saying two things
                    // that cannot both be true.
                    if (found.Closed is null && !found.Child.ChildHasGone)
                    {
                        notes.Add(KeptWhileItsClientWasAway);
                    }
                }

                already = found;
                break;
            }

            if (already is not null)
            {
                // ⚠️ THE QUESTION THIS PATH USED TO ASK WAS THE WRONG ONE, AND
                // SINCE 2026-09-17 IT ASKS MORE THAN ONE. `do I already own this
                // directory` is still yes when the child behind it has died --
                // the session is in this process's own index and the live marker
                // is this process's -- so the answer was "nothing was changed",
                // in 7.68 ms, about a session that could no longer do anything
                // at all. Measured 2026-09-17; see internals/HAZARDS.md and
                // internals/evidence/2026-09-17-resume-wedge.
                //
                // ⚠️ AND SINCE 2026-10-03 IT ALSO ASKS WHETHER A BROWSER IS UP,
                // Q324 a then c (its refusal superseded on 2026-10-08 by F2 d, below),
                // the maintainer's words of 2026-10-03, verbatim:
                // "Q324 your recommendation". The per-run settings live in a
                // config a child reads once, so they can be applied only by
                // starting a child, and starting one ends whatever browser is up.
                // So a browser that is up and was not closed keeps everything,
                // and a setting asked for that differs from the one in use is
                // refused by name; with no browser up -- closed by the timer or
                // by the caller, a child that died, or one that never started a
                // browser -- the settings are applied by opening the session
                // again below. A field report of 2026-10-01 had met the old
                // shape: two resumes asking for a window, both answered "nothing
                // was changed" with no error, and a session that stayed headless.
                //
                // ⚠️ AND FROM 2026-10-04 TO 2026-10-08 ONLY THE ARGUMENTS THE CALL
                // PASSED DECIDED ANYTHING, with a browser up or not -- the maintainer's
                // rule of 2026-10-03, in his words: "A resume on an active session
                // is fine and a noop and returns "the session is already live" if
                // and only if there are no conflicting settings. So the same
                // settings or no settings given or a mix. If any of the settings
                // are different the resume is refused with an explicit message
                // that the models needs to call close and then resume with the
                // different settings." Until then a resume with no browser up
                // compared the call's DEFAULTS with the running settings, so a bare
                // resume of a session started at another viewport was opened again
                // at the default one. With no browser up, a setting that does
                // differ is still applied by opening the session again (Q324 c):
                // there is no Playwright browser to close and nothing to lose, which
                // is a decision of 2026-10-04 kept for his review.
                //
                // The liveness question is asked of the transport and the
                // process handle and not of a pid lookup, so a child on its way
                // out counts as alive until one of the two says otherwise. See
                // ChildConnection.ChildHasGone.
                // Asked once: the job is the kernel's, and two readings either
                // side of a browser starting would answer two different questions.
                var browserUp = already.BrowserIsOpen;
                var stillLive = already.Closed is null && !already.Child.ChildHasGone;

                // ⚠️ SINCE 2026-10-08 EVERY SETTING IS COMPARED WITH THE LAST RUN'S, F2 d,
                // the maintainer's words verbatim: "f2 d - so we need to store this in the
                // session. Also, explain in the hold text what parameter is different, what
                // the previous values was and what the newly requested value was." A
                // setting the call left out counts as its default (RESOLUTIONS 4), so a
                // bare resume of a session started at another viewport is held back and
                // says so, where until that day it changed nothing. A call that differs
                // is held back once, and the same call sent again on this connection goes
                // through (RESOLUTIONS 5). Previously Q324 a, the maintainer's rule of
                // 2026-10-03 and 2026-10-04: only the arguments a call passed were
                // compared, a difference with a browser up was refused by name with the
                // instruction to close first, and with no browser up it was applied.
                var differences = SettingsHoldBack.Differences(already.Settings, requested, arguments);

                // ⚠️ GOING BACK TO NO WINDOW IS NOT HELD BACK, since 2026-12-28, 255: every
                // answer of a visible session asks for exactly this call, so refusing its
                // first try would answer the reminder with a refusal.
                var onlyHides = SettingsHoldBack.OnlyHidesTheWindow(already.Settings, requested, differences);

                regretted = differences.Count is 0 || onlyHides ? null : HeldBackCall.OfAResume(location.Key, requested, differences);

                if (regretted is not null && !connection.HeldBack.WasTold(regretted, call.Came))
                {
                    SessionToolLog.Why(already.Logger, SessionToolSurface.Resume, why);

                    var heldRow = await already.Lock.AppendAsync(SessionToolSurface.Resume, why).ConfigureAwait(false);
                    var heldBack = SessionErrors.SettingsHeldBack(
                        differences,
                        already.Settings,
                        requested,
                        !stillLive ? ResumeFinds.NotLive : browserUp ? ResumeFinds.LiveWithItsBrowserUp : ResumeFinds.LiveWithNoBrowserYet);

                    // ⚠️ HELD BACK, NOT FAILED, IN THE SESSION'S OWN RECORD -- the maintainer's
                    // 23.2 c, 2026-10-10. The client is still told it did not go through,
                    // and browserai_catch_up lists the call as held back beside what it was
                    // told. Until that day the row was settled failed.
                    await already.Lock.SettleAsync(heldRow, SessionStore.HeldBack, Encoding.UTF8.GetBytes(heldBack)).ConfigureAwait(false);

                    return HoldBack(call, regretted, heldBack);
                }

                if (stillLive && differences.Count is 0)
                {
                    SessionToolLog.Why(already.Logger, SessionToolSurface.Resume, why);

                    // ⚠️ THE ROW IS WRITTEN `in-flight` AND SETTLED, exactly as a
                    // forwarded call's is, because one outcome vocabulary across
                    // every row is what lets `browserai_catch_up` say "no answer
                    // was recorded" without having to know which tool wrote it.
                    var row = await already.Lock.AppendAsync(SessionToolSurface.Resume, why).ConfigureAwait(false);

                    if (appended is not null && await PurposeRefusedAsync(already, row, RecordText.Sanitise(appended)).ConfigureAwait(false) is { } unchanged)
                    {
                        return new ToolOutcome(unchanged, IsError: true);
                    }

                    await already.Lock.SettleAsync(row, SessionStore.Successful, failure: null).ConfigureAwait(false);

                    return new ToolOutcome(
                        await DescribeAsync(already, notes, lead: AlreadyLive(browserUp, purposeChanged: appended is not null, never: already.Settings.Idle.IsNever)).ConfigureAwait(false),
                        IsError: false);
                }

                // A closed session holds no browsers, so a reinstall can run beside it, and nothing
                // of it is touched before that has ended. As on init.
                if (claim is null)
                {
                    return await OnceTheReinstallIsOverAsync(call, SessionToolSurface.Resume, () => ResumeAsync(call, arguments, cancellationToken), cancellationToken).ConfigureAwait(false);
                }

                // 241 a and 260.12: the session is opened again below, and nothing of it is
                // touched before the browser that keeps its tabs is there.
                if (await TheTabsNeedAMissingBrowserAsync(location, already.Lock.Record.Browser, requested.Run).ConfigureAwait(false))
                {
                    // Let go first: a reinstall asked for meanwhile would meet this claim, find
                    // no session behind it and say that another reinstall is running.
                    claim.Dispose();
                    claim = null;

                    return await ResumeOnceTheBrowserIsThereAsync(call, arguments, location, already.Lock.Record.Browser, cancellationToken).ConfigureAwait(false);
                }

                // ⚠️ THE SWITCH, F1 a, decided 2026-10-08 by the maintainer: a resume held
                // back for its settings and sent again unchanged closes the browser itself,
                // cleanly and with the one close cap, recorded as closed for new settings,
                // and the path below opens the session again with them. The close a caller
                // used to be told to make first, made here, so nothing is lost that the
                // caller's own close would have kept.
                if (stillLive && browserUp)
                {
                    var switched = await already.CloseForTheAgentAsync(connection, why, cancellationToken, SessionCloseCause.SettingsChanged).ConfigureAwait(false);

                    if (switched is AgentClose.CapRanOut or AgentClose.ServerEnded)
                    {
                        notes.Add((switched is AgentClose.CapRanOut ? SwitchedWhenTheCapRanOut : SwitchedWhenTheServerEnded) + AboutTheCapture(already));
                    }
                }

                // Opened again from scratch, and that IS the restart: the whole
                // session is torn down -- its child through its stdin and then
                // its job, which a paused or wedged child obeys -- and the path
                // below takes the directory again, at this call's settings and
                // log level, with a child and a config of its own. Who created
                // the session and whether the notice was given carry across,
                // because the connection did not change.
                //
                // ⚠️ THE DIRECTORY IS UNHELD FOR AN INSTANT, between this
                // teardown and the acquisition below, which is the one cost of
                // reusing the open path instead of swapping a child under a held
                // lock. A peer that takes it in that instant is answered by the
                // acquisition's own refusal naming the holder, and the session is
                // then that peer's, which is the truth.
                //
                // ⚠️ THE REOPEN WAITS FOR THE CLOSE IN FLIGHT, and it is the ordering
                // rule of 2026-10-04. The maintainer's warning of that day, verbatim:
                // "Just thinking about it, if we were to resume within that close
                // window we will need to handle atomicity and orderign correctly.
                // Beware when building lane c." Until then a resume that met the idle
                // close still waiting ended the wait at once and ended the child
                // through its stdin, on which @playwright/mcp force-kills a browser
                // that is in the middle of closing. Waited for here, while the session
                // is still in `_live`, so a call that arrives meanwhile is refused with
                // the closed session's own sentence, and bounded by the cap, which the
                // close itself keeps. The caller's own token still ends the wait.
                if (already.CloseIsInFlight)
                {
                    IdleLog.ReopenWaitsForTheClose(already.Logger, location.FullPath, SessionTimes.BrowserCloseCap);

                    await already.WaitForTheCloseInFlightAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
                }

                notes.Add(already.Closed is { } closure
                    ? ResumedAfterAClose(closure, connection)
                    : already.Child.ChildHasGone ? ChildWasRelaunched : AppliedWithNoBrowserUp);

                // 8 b: a browser server that ended on its own is recorded as the close
                // before this teardown ends what is left of the session.
                if (already.Closed is null && already.Child.ChildHasGone)
                {
                    await already.RecordTheServerEndedAsync().ConfigureAwait(false);
                }

                createdHere = already.CreatedHere;
                noticeGiven = already.NoticeGiven;

                if (_live.TryRemove(new KeyValuePair<string, LiveSession>(location.Key, already)))
                {
                    await already.TearDownAsync().ConfigureAwait(false);
                }
            }

            var record = await SessionLock.ReadRecordAsync(location).ConfigureAwait(false)
                ?? throw new SessionToolException(
                    $"'{location.FullPath}' has no '{SessionLayout.LockFileName}', so it is not a BrowserAI session and there is nothing to resume. "
                    + $"Call {SessionToolSurface.Init} to create one there, or name the directory of a session that exists -- {SessionToolSurface.List} will show what is under a path.");

            // ⚠️ AND THE CONNECTION IS ASKED WHO CREATED IT, since 2026-10-14, the maintainer's
            // 169 c, on the hazard row of his 163. A resume whose open was refused had torn the
            // session down, so the next one found nothing in `_live` and opened the session as
            // one this connection had not created, which the connection that had created it was
            // then told. The background's log of the sighting read "created by this connection:
            // True" at every open on its one relay connection and "False" at the open after the
            // refusal.
            createdHere = createdHere || connection.HasCreated(location.Key, record.Created);

            // ⚠️ F2 d, 2026-10-08, for a session this BrowserAI does not hold: compared
            // with the settings its record says the last run used. A record with none was
            // written before that day, and is treated as an init: only an idle time longer
            // than the default is held back (RESOLUTIONS 6 and 7).
            //
            // ⚠️ AND THE GUARD FIRST, the texts polish of 2026-10-10, page #45: a session
            // another BrowserAI process holds is refused below by its guard, so holding the
            // call back for its settings would promise that the same call opens it.
            if (already is null && SessionLock.ProbeLiveness(location).State is not SessionLiveness.Held)
            {
                if (record.LastRunSettings is { } lastRun)
                {
                    var differences = SettingsHoldBack.Differences(lastRun, requested, arguments);

                    if (differences.Count > 0 && !SettingsHoldBack.OnlyHidesTheWindow(lastRun, requested, differences))
                    {
                        regretted = HeldBackCall.OfAResume(location.Key, requested, differences);

                        if (!connection.HeldBack.WasTold(regretted, call.Came))
                        {
                            return HoldBack(call, regretted, SessionErrors.SettingsHeldBack(differences, lastRun, requested, ResumeFinds.NotLive));
                        }
                    }
                }
                else if (requested.Idle.IsLongerThanTheDefaultFor(requested.Headed))
                {
                    regretted = HeldBackCall.OfAResume(location.Key, requested, []);

                    if (!connection.HeldBack.WasTold(regretted, call.Came))
                    {
                        return HoldBack(call, regretted, SessionErrors.LongerIdleHeldBack(requested));
                    }
                }
            }

            // A reinstall is waited for, as on init. Never with a session of this process's in
            // hand: that one had its claim above.
            if (claim is null)
            {
                return await OnceTheReinstallIsOverAsync(call, SessionToolSurface.Resume, () => ResumeAsync(call, arguments, cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            // 241 a and 260.12, for a session this process does not hold, as above. After the
            // hold-back, which answers at once: a call that waited first would be told after
            // minutes that it did not go through.
            if (already is null
                && await TheTabsNeedAMissingBrowserAsync(location, record.Browser, requested.Run).ConfigureAwait(false))
            {
                claim.Dispose();
                claim = null;

                return await ResumeOnceTheBrowserIsThereAsync(call, arguments, location, record.Browser, cancellationToken).ConfigureAwait(false);
            }

            string? movedFrom = null;

            if (SpellingNote(named, location, verdict) is { } spelling)
            {
                notes.Add(spelling);
            }

            // ⚠️ READ FROM THE RECORD ON DISK AND NOT FROM THE OPENED SESSION,
            // WHICH IS THE WHOLE ORDERING. `OpenAsync` below re-acquires the
            // directory, and acquisition stamps this build's version -- so by the
            // time `Describe` reads `session.Lock.Record` the two agree and there
            // is nothing left to notice. The comparison has to happen here, and
            // the note travels down as a note.
            //
            // A record carrying NO version statement is not this note: the field
            // has been written at every acquisition since it existed, so an empty
            // one means a build that predates the field, and "was last written by
            // BrowserAI " is not a sentence.
            if (record.BrowserAiVersion is { Length: > 0 } stamped
                && !string.Equals(stamped, BuildVersion.Current, StringComparison.Ordinal))
            {
                notes.Add(ServedByADifferentVersion(stamped));
            }

            // The directory is the identity; the path in browserai.data is provenance. A
            // move leaves nothing behind and a copy leaves the original standing, so
            // the recorded path already discriminates and no fingerprint field is
            // needed.
            //
            // ⚠️ A COPY IS NO LONGER REFUSED, and `acknowledgeCopy` is gone with the
            // refusal (2026-08-18). The flag existed because the record was a
            // snapshot: taking the copy over rewrote the only evidence that it WAS a
            // copy, so the caller had to be made to say it knew. Under schema 2 the
            // record is a list of timestamped statements and nothing is overwritten
            // -- resuming appends `location` to a `directory` history that still
            // carries the original -- so the answer below hands the model the
            // provenance instead of demanding a confirmation for it. A confirmation
            // flag whose whole content can be returned as fact is a question that did
            // not need asking. BrowserAI now has none.
            if (!SamePath(record.Directory, location))
            {
                // In plain case and with no double hyphen since 2026-10-10, at the maintainer's
                // ask relayed that day (previously "This directory is a COPY of the session at
                // '...', which still exists -- the two are now separate sessions, ..." and
                // "describe the ORIGINAL, not this copy").
                notes.Add(Directory.Exists(record.Directory)
                    ? $"This directory is a copy of the session at '{record.Directory}', which still exists. The two are now separate sessions, and the process named in the copied record may still be using the original. Its recorded purpose and history describe the original, not this copy: read them below before acting on them, and call {SessionToolSurface.ChangePurpose} to say what this copy is for."
                    : $"This directory was moved or renamed: its record said '{record.Directory}', which no longer exists. The record has been repaired to '{location.FullPath}'.");

                // Recorded, not logged here. The interesting record is the
                // SESSION's own browserai.data, which does not exist until OpenAsync
                // has opened it -- so the note is carried there, where whoever is
                // looking into this directory will find it.
                movedFrom = Directory.Exists(record.Directory) ? null : record.Directory;
            }

            // ⚠️ THE CONCATENATION DIED HERE (2026-08-26, previously
            // `$"{record.Purpose} | {appended}"`). Every field of the record is
            // an ordered list of statements, so a resume that says what the
            // session is now for adds a ROW -- and `Compose`'s dedup means a
            // resume that says nothing adds none. The old shape built value N
            // out of the whole of value N-1, which grew quadratically (57.6 KiB
            // at 50 resumes, 860 KiB at 200) and, at the 2,000-character cap,
            // silently truncated the sentence the caller had just written.
            var purpose = appended is null ? record.Purpose : RecordText.Sanitise(appended);

            // ⚠️ 8 b, 2026-10-04: a session this process did not hold says why it was
            // last closed, read from its record; one whose last opening no close
            // followed is a close nobody recorded, which the open below writes down.
            Statement<RecordedClose>? unrecorded = null;

            // The first thing to know of a session whose destroy was cut off, since 2026-12-28:
            // its profile can be empty while its log speaks of a login.
            if (record.DestroyLeftUnfinished is { } unfinished)
            {
                notes.Add(ADestroyHasNotFinished(unfinished, PageRoom.Widest));
            }

            if (already is null && record.LastClose is { } lastClose)
            {
                notes.Add(LastClosed(lastClose));

                if (lastClose.Value.Cause is SessionCloseCause.Unrecorded)
                {
                    unrecorded = lastClose;
                }
            }

            // Every resume that reaches this line starts a child, and the
            // browser that child starts reopens what its profile last recorded.
            //
            // ⚠️ A FIREFOX SESSION'S BROWSER IS STARTED BY THIS RESUME, since 2026-10-13, the
            // maintainer's 161, in his words verbatim: "161 your recommendation". The open
            // below starts it, closes Playwright's blank page once a reopened tab is up, and
            // says what came back in place of this note, which only a Chromium session, or a
            // Firefox one whose browser could not be started yet, still gets. See
            // FirefoxRestore.
            //
            // ⚠️ AND SO IS THAT OF A CHROMIUM THAT ACTS AS A PHONE OR A TABLET, since 2026-12-28,
            // the maintainer's 241 a: it starts on a blank page of Playwright's with the
            // session's tabs beside it, as a Firefox does. See DeviceTabs.
            var startTheBrowser = BrowserConfiguration.IsFirefox(record.Browser) || DeviceTabs.Concern(record.Browser, requested.Run);

            if (!startTheBrowser)
            {
                notes.Add(WhatTheFirstBrowserCallReopens);
            }

            // Ownership moves here, by the mechanism `init` documents.
            var held = claim;
            claim = null;

            var opened = await OpenAsync(
                connection,
                location,
                new SessionLockRequest
                {
                    Browser = record.Browser,
                    Purpose = purpose,
                    Entry = new SessionCall(SessionToolSurface.Resume, why),
                },
                requested,
                createdHere,
                notes,
                held,
                cancellationToken,
                movedFrom,
                why,
                noticeGiven,
                unrecorded,
                startTheBrowser).ConfigureAwait(false);

            if (!opened.IsError)
            {
                connection.HeldBack.WentThrough(regretted);
            }

            return opened;
        }
        finally
        {
            claim?.Dispose();
        }
    }

    /// <summary>
    /// <c>browserai_close</c>: ends a session's browser and keeps the session, with the
    /// reason recorded, and every later call refused until a resume.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>F1 a, decided 2026-10-08 by the maintainer, in his words verbatim:</b> <i>"1 b
    /// - but think through if browserai_stop and browserai_close could then not just
    /// become a single thing."</i> and <i>"f1 a"</i>. The close itself is
    /// <see cref="LiveSession.CloseForTheAgentAsync"/>; this is who may make it and
    /// what the caller is told.
    /// </para>
    /// <para>
    /// <b>Who may close a session is who may drive it</b>: a session another open
    /// connection drives is refused the way every call naming it is, and one whose
    /// client went is taken over and then closed, so the reason a later call reads
    /// names the client that closed it.
    /// </para>
    /// <para>
    /// <b>Nothing to close is an answer and not a refusal</b>: a session that is
    /// closed already, whose browser server has ended, or that this BrowserAI does not
    /// hold has done what the call asked. A session another BrowserAI process holds is
    /// refused, because only its holder can close its browser.
    /// </para>
    /// </remarks>
    /// <param name="connection">The connection the call arrived on.</param>
    /// <param name="arguments">The call's arguments.</param>
    /// <param name="cancellationToken">The caller's token, which ends its wait and never the close.</param>
    /// <returns>What to tell the caller.</returns>
    private async Task<ToolOutcome> CloseAsync(CallerConnection connection, JsonObject? arguments, CancellationToken cancellationToken)
    {
        var location = Resolve(Required(arguments, SessionToolSurface.SessionParameter), SessionToolSurface.SessionParameter);
        var why = Why(arguments, SessionToolSurface.Close);

        LiveSession? live = null;

        while (_live.TryGetValue(location.Key, out var found))
        {
            var driving = found.Claim(connection, out var holder);

            if (driving is SessionClaim.Releasing)
            {
                await found.Released.WaitAsync(cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (driving is SessionClaim.HeldElsewhere)
            {
                var elsewhere = SessionErrors.SessionDrivenByAnotherClient(SessionToolSurface.Close, location.FullPath, holder!.Conversation());

                await RecordTheRefusalAsync(found, SessionToolSurface.Close, why, elsewhere).ConfigureAwait(false);
                return new ToolOutcome(elsewhere, IsError: true);
            }

            if (driving is SessionClaim.TakenOver && found.Logger.IsEnabled(LogLevel.Information))
            {
                var taking = connection.Describe();

                SessionToolLog.TakenOver(found.Logger, location.FullPath, taking);
            }

            live = found;
            break;
        }

        if (live is null)
        {
            return await NothingHereToCloseAsync(location, why).ConfigureAwait(false);
        }

        SessionToolLog.Why(live.Logger, SessionToolSurface.Close, why);

        long row;

        try
        {
            row = await live.Lock.AppendAsync(SessionToolSurface.Close, why).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is SqliteException or ObjectDisposedException)
        {
            return new ToolOutcome(
                SessionErrors.SessionLogCouldNotBeWritten(SessionToolSurface.Close, live.Lock.Location.DataFile, failure.Message),
                IsError: true);
        }

        var settled = false;

        try
        {
            string answer;

            if (live.Closed is { } closure)
            {
                answer = AlreadyClosed(CloseReasons.Of(closure, connection));
            }
            else if (live.Child.ChildHasGone)
            {
                // 8 b: a browser server that ended on its own is recorded as the close. What is
                // left of its job goes with it, so this session stops no reinstall either.
                await live.RecordTheServerEndedAsync().ConfigureAwait(false);
                await live.EndTheChildAndLetTheBrowsersGoAsync().ConfigureAwait(false);
                answer = ServerHadAlreadyEnded;
            }
            else
            {
                answer = await live.CloseForTheAgentAsync(connection, why, cancellationToken).ConfigureAwait(false) switch
                {
                    AgentClose.Closed => ClosedByTheAgent,
                    AgentClose.NothingWasOpen => ClosedWithNoBrowserUp,
                    AgentClose.CapRanOut => ClosedWhenTheCapRanOut + AboutTheCapture(live),
                    AgentClose.ServerEnded => ClosedWhenTheServerEnded + AboutTheCapture(live),

                    // Another close got there first, and its closure is the one recorded:
                    // AgentClose.AlreadyClosed is returned only when the session's close
                    // was already set, and nothing sets it back. ⚠️ Corrected 2026-10-10,
                    // round 2 of the texts review, #24 (previously "live.Closed is { }
                    // other ? CloseReasons.Of(other, connection) : string.Empty", whose
                    // empty reason could never be reached and would have put two spaces in
                    // the answer).
                    _ => AlreadyClosed(CloseReasons.Of(live.Closed!, connection)),
                };
            }

            await live.Lock.SettleAsync(row, SessionStore.Successful, failure: null).ConfigureAwait(false);
            settled = true;

            return new ToolOutcome(answer, IsError: false);
        }
        finally
        {
            if (!settled)
            {
                await live.Lock.SettleAsync(
                    row,
                    SessionStore.Failed,
                    Encoding.UTF8.GetBytes("The caller stopped waiting before the close was over. The close went on, and the session's browser server was ended once it was.")).ConfigureAwait(false);
            }
        }
    }

    /// <summary>What <c>browserai_close</c> answers for a session this process does not hold.</summary>
    /// <param name="location">The session directory.</param>
    /// <param name="why">What the call gave as its reason, for the process log.</param>
    /// <returns>The answer, or a refusal when there is no session or another process holds it.</returns>
    private async Task<ToolOutcome> NothingHereToCloseAsync(SessionPath location, string why)
    {
        SessionRecord? record;

        try
        {
            record = await SessionLock.ReadRecordAsync(location).ConfigureAwait(false);
        }
        catch (SessionRecordException failure)
        {
            return new ToolOutcome(failure.Message, IsError: true);
        }

        if (record is null)
        {
            return new ToolOutcome(SessionErrors.SessionNamesNoSession(SessionToolSurface.Close, location.FullPath), IsError: true);
        }

        var liveness = SessionLock.ProbeLiveness(location).State;

        if (liveness is SessionLiveness.Held)
        {
            return new ToolOutcome(SessionErrors.SessionHeldByAnotherBrowserAi(location.FullPath), IsError: true);
        }

        SessionToolLog.WhyForClosedSession(_logger, SessionToolSurface.Close, location.FullPath, why);

        // 8 b: why it was last closed, which only a session nobody holds has.
        var last = liveness is SessionLiveness.NotHeld && record.LastClose is { } close ? CloseReasons.Of(close) : null;

        return new ToolOutcome(NotOpenSoNothingToClose(location.FullPath, last), IsError: false);
    }

    /// <summary>
    /// Writes a refusal of an authored call onto the session it named, as the proxy
    /// writes a refused forwarded call.
    /// </summary>
    /// <param name="live">The session.</param>
    /// <param name="tool">The tool.</param>
    /// <param name="why">What the caller said it was for.</param>
    /// <param name="refusal">What the caller is told.</param>
    /// <returns>The record, which never fails.</returns>
    private static async Task RecordTheRefusalAsync(LiveSession live, string tool, string why, string refusal)
    {
        try
        {
            var row = await live.Lock.AppendAsync(tool, why).ConfigureAwait(false);

            await live.Lock.SettleAsync(row, SessionStore.Failed, Encoding.UTF8.GetBytes(refusal)).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is SqliteException or ObjectDisposedException)
        {
            ProxyLog.LogEntryRefused(live.Logger, tool, live.Location.FullPath, failure);
        }
    }

    /// <summary>
    /// The seventh authored tool: what a session was doing, and what is in its
    /// directory now.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Two sources that routinely disagree, and the answer keeps them
    /// apart.</b> The log says what BrowserAI <i>did</i> -- it is written by this
    /// product, one entry per forwarded call, and it knows nothing about what a
    /// page put on disk. The inventory says what is <i>true now</i>. The
    /// load-bearing example is credentials: cookies arrive from navigation
    /// and not from tools, so a log-only answer would say <i>"no credential
    /// tools were used"</i> about a directory holding a live signed-in profile.
    /// </para>
    /// <para>
    /// <b>Read-only, and it takes no lock it can be refused by.</b> A session
    /// another BrowserAI is driving is exactly the case this exists for, so
    /// anything that could be refused by a live holder would refuse when it was
    /// needed. The record is read the way <see cref="ListAsync"/> reads one, and the
    /// directory walk opens no file inside it.
    /// </para>
    /// <para>
    /// ⚠️ <b>Read-only but for one row, since 2026-12-28</b>, the maintainer's 239.2, in his
    /// words verbatim: <i>"239 I would like to retain the reason so we have a full record of
    /// what agent tried to read what when why."</i> Every look at a session that was found,
    /// answered or refused, leaves a row in that session's own log saying who looked, when,
    /// why, what the call read and who had the session open. The row is written after the
    /// answer was read, so no answer lists its own look; it moves neither when the session was
    /// last used nor anything the record says the session is; and a look that cannot be
    /// recorded is answered all the same, with its why in the process log. <i>Corrected that
    /// day by addition (previously the why went into the log of a session this BrowserAI held
    /// and into the process log for every other, and nothing said who had looked).</i>
    /// </para>
    /// <para>
    /// ⚠️ ***Corrected 2026-08-26 (previously "It now takes one, briefly:
    /// `InUse` goes through `SessionLock.ProbeLivenessUnderTheGate`, which
    /// acquires this directory's own gate at a zero timeout").*** It takes
    /// nothing again, and the sentence above is true without a caveat. The gate
    /// was needed because the record was rewritten on every forwarded call, so a
    /// bare probe could catch a busy session mid-rewrite and read it as free.
    /// The guard is written once now and never rewritten, so
    /// <see cref="SessionLock.ProbeLiveness"/> -- one <c>CreateFile</c> -- is
    /// sound on its own.
    /// </para>
    /// <para>
    /// ⚠️ <b>It is NOT quite side-effect-free, and that is the one caveat left.</b>
    /// A read against a crashed holder's uncheckpointed write-ahead log recovers
    /// that log, and building the index leaves a <c>-shm</c> beside the store in
    /// a directory this call only asked to look at. Where it may not create that
    /// file the read is refused instead, which is the right way round: answering
    /// with a session's history as of its last checkpoint would be a confident
    /// wrong answer.
    /// </para>
    /// <para>
    /// ⚠️ ***Corrected 2026-08-26 (previously "The log is printed newest-last
    /// and truncated from the FRONT. A caller arriving at a session wants the
    /// recent story; an elision is stated, not presented as continuity,
    /// and the record's own cap says `may` because it cannot tell whether a trim
    /// has happened").*** Every clause of that was false of the code three lines
    /// below it. <b>The log is printed OLDEST first, nothing is elided, and
    /// there is no cap anywhere</b> -- <see cref="SessionStore"/>'s <i>"No caps,
    /// anywhere"</i>, held by
    /// <c>SqliteStorageTests.NothingInTheStoreIsCappedByLengthOrByCount</c>.
    /// What replaced the truncation is the paging below, and oldest-first is the
    /// whole of why: rows are only ever appended, so numbering from the oldest
    /// end means an append can change the last page and no other, and a page a
    /// caller has already read never moves. Numbering from the newest end --
    /// which is what "newest-last and truncated from the front" was -- would
    /// renumber every page on every call.
    /// </para>
    /// </remarks>
    /// <param name="connection">The connection the call arrived on: who looks.</param>
    /// <param name="arguments">The call's arguments.</param>
    /// <returns>What to tell the caller.</returns>
    private async Task<ToolOutcome> CatchUpAsync(CallerConnection connection, JsonObject? arguments)
    {
        var location = Resolve(Required(arguments, SessionToolSurface.SessionParameter), SessionToolSurface.SessionParameter);
        var why = Why(arguments, SessionToolSurface.CatchUp);
        var at = DateTimeOffset.Now;
        SessionRecord record;

        try
        {
            record = await SessionLock.ReadRecordAsync(location).ConfigureAwait(false)
                ?? throw new SessionToolException(
                    $"'{location.FullPath}' has no '{SessionLayout.DataFileName}', so it is not a BrowserAI session and there is nothing to catch up on. "
                    + $"Call {SessionToolSurface.List} with a directory to see the sessions beneath it, or {SessionToolSurface.Init} to create one here.");
        }
        catch (SessionRecordException unreadable)
        {
            // A record this build cannot read is one it cannot write a row into either.
            SessionToolLog.LookNotRecorded(_logger, SessionLook.Naming(connection), location.FullPath, why, unreadable.Message);
            throw;
        }

        // The why of every call goes into the session's own log file while this process has
        // one open, a look's included.
        if (_live.TryGetValue(location.Key, out var held))
        {
            SessionToolLog.Why(held.Logger, SessionToolSurface.CatchUp, why);
        }

        // Asked before the answer is read, because it says how things stood when somebody came
        // to look and not how they stand once a long log has been read.
        var look = await LookByAsync(connection, location).ConfigureAwait(false);

        try
        {
            var (answer, page, from, to) = await ReadBackAsync(location, record, arguments).ConfigureAwait(false);

            await recordAsync(SessionStore.Successful, look with { Page = page, From = from, To = to }, refusal: null).ConfigureAwait(false);

            return answer;
        }
        catch (SessionToolException refused)
        {
            await recordAsync(SessionStore.Failed, look with { Page = PageAskedFor(arguments) }, refused.Message).ConfigureAwait(false);
            throw;
        }

        async Task recordAsync(string outcome, SessionLook looked, string? refusal)
        {
            var row = new StoredLook(
                SessionRecordReader.Stamp(at),
                RecordText.Sanitise(why),
                outcome,
                SessionRecordReader.Stamp(DateTimeOffset.Now),
                refusal is null ? null : Encoding.UTF8.GetBytes(refusal),
                looked.Write());

            try
            {
                await SessionStore.RecordLookAsync(location.DataFile, row).ConfigureAwait(false);
            }
            catch (SqliteException unwritten)
            {
                // The caller has asked to read and has been read to, so nothing here is
                // theirs to act on: the why goes where somebody can still find it.
                SessionToolLog.LookNotRecorded(_logger, looked.By, location.FullPath, why, unwritten.Message);
            }
        }
    }

    /// <summary>Who is looking into a session, and who has it open at this moment.</summary>
    /// <param name="connection">The connection the call arrived on.</param>
    /// <param name="location">The session directory.</param>
    /// <returns>The look, without what it read.</returns>
    private async Task<SessionLook> LookByAsync(CallerConnection connection, SessionPath location)
    {
        var by = SessionLook.Naming(connection);

        if (_live.TryGetValue(location.Key, out var live))
        {
            // Closed by its chat or by the idle countdown: its directory is still this
            // process's, and nobody uses it until a resume.
            if (live.Closed is not null)
            {
                return new SessionLook(by, SessionLookState.Closed);
            }

            return live.AttachedTo switch
            {
                null => new SessionLook(by, SessionLookState.NoChat),
                { } holder when ReferenceEquals(holder, connection) => new SessionLook(by, SessionLookState.SameChat),
                { } holder => new SessionLook(by, SessionLookState.AnotherChat, SessionLook.NameOf(holder)),
            };
        }

        switch (SessionLock.ProbeLiveness(location).State)
        {
            case SessionLiveness.NotHeld:
                return new SessionLook(by, SessionLookState.Closed);

            case SessionLiveness.Held:
                break;

            default:
                return new SessionLook(by, SessionLookState.Unknown);
        }

        // Held, and not by a session this process has open: another process's, or one this
        // process is in the middle of taking or letting go, which the guard's own pid tells.
        try
        {
            return await LockFile.ReadAsync(location.LockFile).ConfigureAwait(false) switch
            {
                null => new SessionLook(by, SessionLookState.Unknown),
                { ProcessId: var holder } when holder == Environment.ProcessId => new SessionLook(by, SessionLookState.OpeningOrClosing),
                _ => new SessionLook(by, SessionLookState.AnotherBrowserAi),
            };
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new SessionLook(by, SessionLookState.Unknown);
        }
    }

    /// <summary>The page a refused look asked for, or <see langword="null"/> when what it asked for was no page number.</summary>
    /// <param name="arguments">The call's arguments.</param>
    /// <returns>The page.</returns>
    private static long? PageAskedFor(JsonObject? arguments)
    {
        try
        {
            return Number(arguments, SessionToolSurface.PageParameter) ?? 1;
        }
        catch (SessionToolException)
        {
            return null;
        }
    }

    /// <summary>One page of a session's log, read for <c>browserai_catch_up</c>.</summary>
    /// <remarks>
    /// <b>A record that has gone since the call found it is told as that, since 2026-12-28</b>
    /// (previously the sentence about a page that could not be read for this as well): a
    /// destroy can come between the two, and there is then nothing to read again. And a
    /// refusal that passes is waited out here as it is for the record itself
    /// (<see cref="SessionLock.ReadStoreAsync"/>).
    /// </remarks>
    /// <param name="location">The session directory.</param>
    /// <param name="skip">How many entries come before the page.</param>
    /// <param name="page">The page's number, for the refusal.</param>
    /// <returns>The entries on it, the oldest first.</returns>
    /// <exception cref="SessionToolException">The record has gone, or could not be read.</exception>
    internal static async Task<IReadOnlyList<SessionLogRow>> PageOfAsync(SessionPath location, long skip, int page)
    {
        try
        {
            return await SessionLock.ReadStoreAsync(location, opened => SessionRecordReader.Log(opened, skip, PageSize), RenameWindow.Budget).ConfigureAwait(false);
        }
        catch (SqliteException refused)
        {
            throw new SessionToolException(File.Exists(location.DataFile)
                ? $"'{location.DataFile}' could not be read for page {page.ToString(CultureInfo.InvariantCulture)}: {refused.Message}"
                : $"The session at '{location.FullPath}' was removed while this call was reading it: its '{SessionLayout.DataFileName}' is gone, so there is nothing to catch up on.");
        }
    }

    /// <summary>
    /// What <c>browserai_catch_up</c> answers: the log page asked for, and on
    /// page 1 the directory as it is now.
    /// </summary>
    /// <param name="location">The session directory.</param>
    /// <param name="record">Its record, as it was read for this call.</param>
    /// <param name="arguments">The call's arguments, for the page.</param>
    /// <returns>The answer, the page it is, and the first and the last entry on it.</returns>
    private async Task<(ToolOutcome Answer, int Page, long From, long To)> ReadBackAsync(SessionPath location, SessionRecord record, JsonObject? arguments)
    {
        var asked = Number(arguments, SessionToolSurface.PageParameter);

        // ⚠️ WHERE PAGE 2 STARTS COMES FROM THE ENTRIES ALONE, since 2026-12-28 (previously
        // every page held a hundred). Page 1 carries the directory as well, so it holds the
        // first entries that fit in a room of their own, and the rest is on the pages after it.
        // Counted from what is in the log and never from what is in the directory, so the same
        // entries are on the same page at every look.
        var first = await PageOfAsync(location, skip: 0, page: 1).ConfigureAwait(false);
        var onPageOne = FitsOnPageOne(first);

        // An entry can have arrived since the record was read.
        var total = Math.Max(record.LogLength, first.Count);
        var pages = 1 + ((total - onPageOne + PageSize - 1) / PageSize);

        // ⚠️ COMPARED AS A `long` AND NARROWED ONLY AFTER THE BOUND HOLDS, and
        // it was `(int)(asked ?? 1)` in an unchecked context until 2026-08-26 --
        // so an out-of-range page was served as a DIFFERENT page. 2^32 + 1
        // truncated to 1, the range check below then passed, and the answer said
        // "page 1 of 1" to a caller who had asked for page 4,294,967,297.
        // int.MaxValue + 1 was worse in the other direction: it wrapped
        // NEGATIVE, so the refusal quoted a number the caller never sent.
        var wanted = asked ?? 1;

        if (wanted < 1 || wanted > pages)
        {
            throw new SessionToolException(
                $"'{SessionToolSurface.PageParameter}' = {wanted.ToString(CultureInfo.InvariantCulture)} is outside this session's log, which is "
                + $"{total.ToString(CultureInfo.InvariantCulture)} entr(ies) over {pages.ToString(CultureInfo.InvariantCulture)} page(s) of at most {PageSize.ToString(CultureInfo.InvariantCulture)}. "
                + $"Pages are numbered from the OLDEST end, so page 1 is where the session started and page {pages.ToString(CultureInfo.InvariantCulture)} is what happened most recently. Nothing was changed.");
        }

        // Safe now, and only now: the bound above is what makes this narrowing
        // lossless and not a second answer.
        var page = (int)wanted;
        var skip = page is 1 ? 0 : onPageOne + ((long)(page - 2) * PageSize);

        var rows = page is 1 ? [.. first.Take(onPageOne)] : await PageOfAsync(location, skip, page).ConfigureAwait(false);

        var text = new StringBuilder();

        AppendTheLog(text, location, rows, page, pages, skip, total);

        if (page is 1)
        {
            text = await AroundTheLogAsync(text.ToString(), location, record).ConfigureAwait(false);
        }

        return (new ToolOutcome(text.ToString(), IsError: false), page, skip + 1, skip + rows.Count);
    }

    /// <summary>
    /// How many of a session's first entries page 1 of <c>browserai_catch_up</c> holds: those
    /// that fit in <see cref="LogOnPageOne"/>, and one at least.
    /// </summary>
    /// <remarks>
    /// <b>How an entry ended is counted at its longest</b>, so a call that is answered after a
    /// look does not move where page 2 starts. The text of a failure is counted as it is, and
    /// only a call that fails after a look, among the session's first, can move an entry to
    /// page 2 that a look had on page 1.
    /// </remarks>
    /// <param name="first">The first <see cref="PageSize"/> entries, or all there are.</param>
    /// <returns>How many.</returns>
    private static int FitsOnPageOne(IReadOnlyList<SessionLogRow> first)
    {
        var used = 0;

        for (var index = 0; index < first.Count; index++)
        {
            used += LengthOf(index + 1, first[index]);

            if (used > LogOnPageOne)
            {
                return Math.Max(1, index);
            }
        }

        return first.Count;
    }

    /// <summary>What an entry takes of a page, with how it ended at its longest.</summary>
    /// <param name="number">Its position in the log.</param>
    /// <param name="row">The entry.</param>
    /// <returns>The length, in characters.</returns>
    private static int LengthOf(long number, SessionLogRow row)
    {
        var alone = new StringBuilder();

        Render(alone, number, row with { Outcome = SessionStore.Successful, SettledAt = null });

        return alone.Length + OutcomeAtItsLongest;
    }

    /// <summary>
    /// Page 1 whole: what the session is, the log, what is in its directory now and how it got
    /// here, within <see cref="PageOneLength"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Bounded since 2026-12-28.</b> A hundred entries with ordinary reasons were more than
    /// the whole of it, and so were a few dozen folders with long names. The parts beside the
    /// log are written with the room they have always had, and only when the page is too long
    /// for that, again with less: fewer folders by name, and long names and texts shortened.
    /// Whatever is left out is counted where it would have stood.
    /// </para>
    /// <para>
    /// <b>The directory is walked and the guard asked once</b>, so the attempts speak of one
    /// moment.
    /// </para>
    /// </remarks>
    /// <param name="log">The log half.</param>
    /// <param name="location">The session directory.</param>
    /// <param name="record">Its record.</param>
    /// <returns>The page.</returns>
    private async Task<StringBuilder> AroundTheLogAsync(string log, SessionPath location, SessionRecord record)
    {
        var now = DateTimeOffset.Now;
        var destroy = DestroyOf(location, record);
        var inUse = InUse(location, record);

        // ⚠️ 8 b, 2026-10-04, the maintainer's words verbatim: "8 b - log in our
        // catchup resume that it was the user who closed it." The last close the
        // record knows of; while somebody holds the session it is open, so the
        // newest recorded close is named as that and nothing is inferred.
        var held = _live.ContainsKey(location.Key) || SessionLock.ProbeLiveness(location).State is not SessionLiveness.NotHeld;
        var lastClose = held ? (record.ClosedHistory.Count is 0 ? null : record.ClosedHistory[^1]) : record.LastClose;

        var contents = await SessionInventory.OfAsync(location).ConfigureAwait(false);
        var output = await OutputSizeAsync(location).ConfigureAwait(false);
        var page = string.Empty;

        foreach (var room in PageRoom.FromTheWidest)
        {
            var rest = new StringBuilder();

            WhatIsHereNowInto(rest, location, contents, output, now, destroy, room);
            _ = rest.Append(HowItGotHere(record, room));

            var head = new StringBuilder()
                .Append("Session: ").Append(location.FullPath).Append('\n')
                .Append("  browser: ").Append(record.Browser).Append('\n')
                .Append("  created: ").Append(Stamp(record.Created)).Append("   (").Append(Age(now - record.Created)).Append(" ago)\n")
                .Append("  last touched: ").Append(Stamp(record.LastUsed)).Append("   (").Append(Age(now - record.LastUsed)).Append(" ago)\n")
                .Append("  ").Append(inUse).Append('\n')
                .Append("  ").Append(SessionErrors.Recorded(record.Purpose)).Append('\n');

            if (lastClose is { } close)
            {
                _ = head.Append("  ").Append(held ? "last recorded close" : "last close").Append(": ").Append(room.Cut(CloseReasons.Of(close))).Append('\n');
            }

            if (destroy is DestroyStands.CutOff && record.DestroyBegun is { } begun)
            {
                _ = head.Append("  NOTE: ").Append(ADestroyHasNotFinished(begun, room)).Append('\n');
            }

            // Q261 (b). On page 1 only, with the rest of the header: it is a fact
            // about the SERVER and not about the page being fetched, and repeating
            // it on every page of a long log would be a line nobody reads. This
            // tool writes nothing but the row of its look, so nothing here stamps the
            // record -- the note is the whole of what a read can do.
            if (record.BrowserAiVersion is { Length: > 0 } stamped
                && !string.Equals(stamped, BuildVersion.Current, StringComparison.Ordinal))
            {
                _ = head.Append("  NOTE: ").Append(ServedByADifferentVersion(stamped)).Append('\n');
            }

            if (room != PageRoom.Widest)
            {
                _ = head.Append("  ").Append(PageRoom.Marker).Append(" stands where a long name or text was shortened, so that this page is not cut on its way to you.\n");
            }

            page = $"{head}{log}{rest}";

            if (page.Length <= PageOneLength)
            {
                break;
            }
        }

        return new StringBuilder(WholeLinesWithin(page));
    }

    /// <summary>A page as far as <see cref="PageOneLength"/> goes, with a last line that counts what is left out.</summary>
    /// <remarks>What stands last is how the session got here, and before it the kinds of files that can hold something sensitive.</remarks>
    /// <param name="page">The page.</param>
    /// <returns>The page, or its first lines.</returns>
    private static string WholeLinesWithin(string page)
    {
        if (page.Length <= PageOneLength)
        {
            return page;
        }

        const string Left = " more line(s) about this session did not fit on this page and are left out here.\n";

        var lines = page.TrimEnd('\n').Split('\n');
        var kept = new StringBuilder();
        var shown = 0;

        // The room of the last line, whose count is a few digits.
        while (shown < lines.Length && kept.Length + lines[shown].Length + 1 <= PageOneLength - Left.Length - PageRoom.Marker.Length - 10)
        {
            _ = kept.Append(lines[shown]).Append('\n');
            shown++;
        }

        return kept.Append("  ").Append(PageRoom.Marker).Append(' ').Append((lines.Length - shown).ToString(CultureInfo.InvariantCulture)).Append(Left).ToString();
    }

    /// <summary>The log half of a page: which page it is, its entries, and the call that fetches the next.</summary>
    /// <param name="text">Where it goes.</param>
    /// <param name="location">The session directory.</param>
    /// <param name="rows">The page's entries.</param>
    /// <param name="page">The page's number.</param>
    /// <param name="pages">How many there are.</param>
    /// <param name="skip">How many entries come before it.</param>
    /// <param name="total">How many entries there are.</param>
    private static void AppendTheLog(StringBuilder text, SessionPath location, IReadOnlyList<SessionLogRow> rows, int page, long pages, long skip, long total)
    {
        // ⚠️ THE VOLATILE HALF IS ON PAGE 1 AND NOWHERE ELSE, and that is not
        // tidiness. The inventory is a fresh directory walk and the in-use line
        // is a fresh probe, so repeating them would let two pages of one answer
        // disagree about one session in one minute -- about information that has
        // nothing to do with the page being fetched. The log half is stable by
        // construction: rows are only ever appended, and numbering from the
        // OLDEST end means an append can change the last page and no other.
        _ = text.Append('\n')
            .Append("WHAT WAS DONE HERE -- the session's own log, oldest first. This is what BrowserAI did; it says nothing about what a page wrote to disk.\n")
            .Append("  page ").Append(page.ToString(CultureInfo.InvariantCulture))
            .Append(" of ").Append(pages.ToString(CultureInfo.InvariantCulture))
            .Append(", entries ").Append((total is 0 ? 0 : skip + 1).ToString(CultureInfo.InvariantCulture))
            .Append('-').Append((skip + rows.Count).ToString(CultureInfo.InvariantCulture))
            .Append(" of ").Append(total.ToString(CultureInfo.InvariantCulture)).Append('\n');

        // Said once and above the rows, for the reader who would otherwise take a look for
        // work of the chat that had the session, or for a change of what it is for (239.2).
        if (rows.Any(IsALook))
        {
            _ = text.Append("  LOOKED AT marks somebody reading this session with ").Append(SessionToolSurface.CatchUp)
                .Append(": no work was done in it, and what it is for did not change.\n");
        }

        // Once as well, since 2026-12-28 (previously behind every such entry, which made a
        // page of them three times as long).
        if (rows.Any(HasNoAnswer))
        {
            _ = text.Append("  'no answer was recorded' says that the call is still running, or that it hung, or that the browser server or BrowserAI ended before it answered.\n");
        }

        if (rows.Count is 0)
        {
            _ = text.Append("  (nothing: this session's record carries no entries at all, which means no browser call was ever forwarded through it)\n");
        }
        else
        {
            var number = skip;

            foreach (var row in rows)
            {
                number++;

                // An entry that is longer by itself than page 1 has room for stands on it
                // alone, with its texts cut, and says by how much.
                Render(text, number, row, page is 1 && LengthOf(number, row) > LogOnPageOne ? (LogOnPageOne - LengthOf(number, row with { Why = string.Empty, Failure = null })) / 3 : int.MaxValue);
            }
        }

        if (page < pages)
        {
            _ = text.Append("  → ").Append(pages - page).Append(" more page(s). The next is ")
                .Append(SessionToolSurface.CatchUp).Append("(session='").Append(location.FullPath)
                .Append("', ").Append(SessionToolSurface.PageParameter).Append('=').Append(page + 1)
                .Append(", ").Append(SessionToolSurface.WhyParameter).Append("='...'). Page numbers count from the OLDEST entry, so a page you have already read never changes when the session goes on working.\n");
        }
        else if (pages > 1)
        {
            _ = text.Append("  → this is the last page; it is the only one that can change while the session is live.\n");
        }
    }

    /// <summary>
    /// How much of page 1 of <c>browserai_catch_up</c> a client hands its model whole, in
    /// characters: what the page stays within.
    /// </summary>
    /// <remarks>
    /// <b>Codex cuts any tool result from 12,000 characters up</b>, with some thirty of its own
    /// in front, measured 2026-10-03 (<c>internals/kb/mcp/protocol.md</c>); it takes the middle out, which
    /// on page 1 is where the files with credentials are named. Claude Code hands an ordinary
    /// result over whole up to 50,000.
    /// </remarks>
    internal const int PageOneLength = 11_900;

    /// <summary>How much of <see cref="PageOneLength"/> the entries of the log take, in characters.</summary>
    /// <remarks>
    /// <b>4,500, chosen 2026-12-28</b>: between twenty-five and thirty entries with a reason of
    /// one short sentence. The rest is for what the session is and what its directory holds,
    /// which is a line of its own for each of thirteen kinds of files when a session has them all.
    /// </remarks>
    internal const int LogOnPageOne = 4_500;

    /// <summary>The longest an entry says how it ended, in characters: "   -- no answer was recorded", or a failure that took hours.</summary>
    private const int OutcomeAtItsLongest = 28;

    /// <summary>How much room the parts of page 1 beside the log have.</summary>
    /// <param name="Folders">How many folders a call or a page named get a line in the breakdown.</param>
    /// <param name="FoldersPerKind">How many folders, and how many endings, a line about one kind of file names.</param>
    /// <param name="Name">How long a name may be.</param>
    /// <param name="Logins">How many characters the names of saved logins take together.</param>
    /// <param name="Text">How long a quoted text may be.</param>
    /// <param name="Statements">How many values of one field of the record are printed.</param>
    private sealed record PageRoom(int Folders, int FoldersPerKind, int Name, int Logins, int Text, int Statements)
    {
        /// <summary>What stands where something was shortened.</summary>
        public const string Marker = "[...]";

        /// <summary>The room every part has as long as the page fits.</summary>
        public static PageRoom Widest { get; } = new(FoldersInTheBreakdown, FoldersNamedPerKind, int.MaxValue, SavedLoginNamesLength, int.MaxValue, int.MaxValue);

        /// <summary>The rooms that are tried, one after the other, until the page fits.</summary>
        public static IReadOnlyList<PageRoom> FromTheWidest { get; } =
        [
            Widest,
            new(FoldersInTheBreakdown, FoldersNamedPerKind, Name: 60, SavedLoginNamesLength, Text: 300, Statements: 6),
            new(Folders: 3, FoldersPerKind: 1, Name: 40, Logins: 100, Text: 120, Statements: 3),
        ];

        /// <summary>A path or a name, with its middle taken out when it is too long: its start says where it is and its end what it is.</summary>
        /// <param name="name">The name.</param>
        /// <returns>The name, or its start and its end.</returns>
        public string Shown(string name) =>
            name.Length <= Name ? name : $"{name[..Whole(name, Name / 3)]}{Marker}{name[Whole(name, name.Length - (Name - (Name / 3) - Marker.Length))..]}";

        /// <summary>A text, ended early when it is too long.</summary>
        /// <param name="text">The text.</param>
        /// <returns>The text, or its start.</returns>
        public string Cut(string text) => text.Length <= Text ? text : $"{text[..Whole(text, Text)]} {Marker}";

        /// <summary>A place to cut at that is not inside one character.</summary>
        /// <param name="text">What is cut.</param>
        /// <param name="at">Where.</param>
        /// <returns>There, or one before it.</returns>
        internal static int Whole(string text, int at) => at > 0 && at < text.Length && char.IsLowSurrogate(text[at]) ? at - 1 : at;
    }

    /// <summary>
    /// How many log entries one <c>browserai_catch_up</c> page carries, page 1 excepted, which
    /// holds as many of the first as <see cref="LogOnPageOne"/> has room for.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>A PAGE SIZE, NOT A TRUNCATION -- and that is the whole of the
    /// change (2026-08-26, previously <c>LoggedEntriesShown = 40</c>).</b> The
    /// old constant printed the newest forty entries of a record that held up to
    /// 250 and elided the rest with a sentence naming the file, so the tool that
    /// exists to answer <i>what was I doing here</i> showed 13-40 % of what the
    /// record held and the remainder was reachable only by opening a JSON file
    /// by hand. Nothing is elided now; everything is reachable, a page at a
    /// time.
    /// </para>
    /// <para>
    /// <b>Numbered from the OLDEST end, which is what makes a page stable.</b>
    /// The log is append-only and nothing evicts, so entry <i>i</i> names the
    /// same entry forever and an append can only ever change the last page.
    /// Numbering from the newest end -- the shape the old truncation used --
    /// shifts every boundary on every call, so page 2 of a live session would be
    /// a different set of entries each time it was fetched.
    /// </para>
    /// </remarks>
    internal const int PageSize = 100;

    /// <summary>The two JSON-RPC methods a page-tool resolution sends the child.</summary>
    private const string ToolsListMethod = "tools/list";

    /// <inheritdoc cref="ToolsListMethod"/>
    private const string ToolsCallMethod = "tools/call";

    /// <summary>
    /// The upstream tool that says which page a page-tool call would run in.
    /// </summary>
    /// <remarks>
    /// <b>Named here and not hand-written as a schema.</b> This is a tool
    /// NAME and an argument VALUE -- both of them upstream's own spellings, both
    /// read out of the golden snapshot -- and not a definition of anything:
    /// the schema comes from the child's own list, taken at build time from the
    /// same pinned payload and checked against the live child at run time, and is
    /// what <c>UpstreamSnapshotTests</c> diffs. <i>Corrected 2026-10-08 (previously
    /// "the schema still comes from the child at run time").</i> If upstream ever renames this tool the
    /// snapshot diff is what says so.
    /// </remarks>
    private const string TabsTool = "browser_tabs";

    /// <inheritdoc cref="TabsTool"/>
    private const string TabsList = "list";

    /// <summary>Renders one log row into the answer.</summary>
    /// <remarks>
    /// <para>
    /// <b>A stale <c>in-flight</c> row says <i>no answer was recorded</i>, which
    /// is the true statement.</b> The row was written before the call was
    /// forwarded; if nothing settled it, the call hung, the child died or the
    /// process was killed -- and a reader that saw a bare tool name with no
    /// outcome would have to guess which. A <c>false</c> there would be a lie
    /// and a <c>true</c> would be worse. ⚠️ <i>Corrected 2026-12-28 (previously "so the
    /// call hung, the child died, or the process ended first")</i>: a session another
    /// conversation is driving is read while it works, and then the call is simply still
    /// running.
    /// </para>
    /// <para>
    /// <b>Only a failure carries a payload, and it is printed.</b> A successful
    /// call's answer went back to the caller byte-identical and is not stored;
    /// a failure's is, because it is the one thing a later reader cannot
    /// reconstruct.
    /// </para>
    /// </remarks>
    /// <param name="text">Where it goes.</param>
    /// <param name="number">Its position in the whole log, counting from the oldest.</param>
    /// <param name="row">The row.</param>
    /// <param name="most">How long the reason may be, and how long the failure.</param>
    private static void Render(StringBuilder text, long number, SessionLogRow row, int most = int.MaxValue)
    {
        _ = text.Append("  ").Append(number.ToString(CultureInfo.InvariantCulture)).Append(". ")
            .Append(Stamp(row.At)).Append("  ").Append(IsALook(row) ? "LOOKED AT" : row.Tool);

        _ = row.Outcome switch
        {
            // Who looked, who had the session and what was read, or that nobody wrote it down:
            // BrowserAI 2.0.0 recorded a look at a session it held as a call like any other.
            _ when IsALook(row) => row.Look is { } look ? text.Append(' ').Append(look.Describe()) : text.Append("; who looked was not recorded"),
            SessionStore.Successful => text.Append("   ✓").Append(Took(row)),
            SessionStore.Failed => text.Append("   ✗ FAILED").Append(Took(row)),

            // 23.2 c, 2026-10-10: a call the hold-back held is a valid call held once, not a
            // failure.
            SessionStore.HeldBack => text.Append("   HELD BACK").Append(Took(row)),
            _ => text.Append("   -- no answer was recorded"),
        };

        _ = text.Append('\n');

        Indented(text, "      why: ", row.Why, most);

        if (row.Failure is { Length: > 0 } failure)
        {
            Indented(text, row.Outcome is SessionStore.HeldBack ? "      it was held back with: " : "      it failed with: ", failure, most);
        }
    }

    /// <summary>Whether a row is somebody reading the session back, and not something done in it.</summary>
    /// <param name="row">The row.</param>
    /// <returns>Whether it is a look.</returns>
    private static bool IsALook(SessionLogRow row) => string.Equals(row.Tool, SessionToolSurface.CatchUp, StringComparison.Ordinal);

    /// <summary>Whether a row is a call nothing has settled.</summary>
    /// <param name="row">The row.</param>
    /// <returns>Whether its answer was never recorded.</returns>
    private static bool HasNoAnswer(SessionLogRow row) =>
        !IsALook(row) && row.Outcome is not (SessionStore.Successful or SessionStore.Failed or SessionStore.HeldBack);

    /// <summary>How long a settled call took, as a clause, or nothing.</summary>
    /// <param name="row">The row.</param>
    /// <returns>The clause.</returns>
    private static string Took(SessionLogRow row) =>
        row.SettledAt is { } settled
            ? $" after {Math.Max(0, (settled - row.At).TotalSeconds).ToString("F2", CultureInfo.InvariantCulture)}s"
            : string.Empty;

    /// <summary>
    /// Writes free text under a label, with every line after the first indented
    /// to match.
    /// </summary>
    /// <remarks>
    /// <b>A <c>why</c> may be multi-line since the caps were removed</b>, and an
    /// unindented second line reads as a new entry to the model this answer is
    /// written for. The sanitiser has already dropped every control character
    /// except <c>\n</c>, so this is the only place line breaks have to be
    /// handled at all.
    /// </remarks>
    /// <param name="text">Where it goes.</param>
    /// <param name="label">The label, which sets the indent.</param>
    /// <param name="value">The text.</param>
    /// <param name="most">How long it may be, each line's indent included; what is left out is counted behind it.</param>
    private static void Indented(StringBuilder text, string label, string value, int most)
    {
        var indent = new string(' ', label.Length);
        var first = true;
        var used = 0;

        for (var at = 0; at < value.Length; at++)
        {
            used += value[at] is '\n' ? label.Length + 1 : 1;

            if (used > most)
            {
                var kept = PageRoom.Whole(value, at);

                value = $"{value[..kept]} {PageRoom.Marker} {(value.Length - kept).ToString(CultureInfo.InvariantCulture)} more characters, which '{SessionLayout.DataFileName}' holds";
                break;
            }
        }

        foreach (var line in value.Split('\n'))
        {
            _ = text.Append(first ? label : indent).Append(line).Append('\n');
            first = false;
        }
    }

    /// <summary>The directory as it is right now, walked at the moment of asking.</summary>
    /// <param name="text">Where it goes.</param>
    /// <param name="location">The session directory.</param>
    /// <param name="now">The instant the ages are against.</param>
    internal static async Task AppendWhatIsHereNowAsync(StringBuilder text, SessionPath location, DateTimeOffset now) =>
        WhatIsHereNowInto(
            text,
            location,
            await SessionInventory.OfAsync(location).ConfigureAwait(false),
            await OutputSizeAsync(location).ConfigureAwait(false),
            now,
            DestroyStands.None,
            PageRoom.Widest);

    /// <summary>The same from a walk that was made.</summary>
    /// <param name="text">Where it goes.</param>
    /// <param name="location">The session directory.</param>
    /// <param name="contents">What the walk found.</param>
    /// <param name="output">The line about <c>output\</c>.</param>
    /// <param name="now">The instant the ages are against.</param>
    /// <param name="destroy">Whether a destroy is deleting the session, or was cut off.</param>
    /// <param name="room">How much of it there is room for.</param>
    private static void WhatIsHereNowInto(StringBuilder text, SessionPath location, SessionContents contents, string output, DateTimeOffset now, DestroyStands destroy, PageRoom room)
    {
        _ = text.Append('\n').Append("WHAT IS HERE NOW -- the directory, walked just now. This is what is true; it does not know why any of it exists.\n");

        // A destroy between the page of the log and this walk, which nothing holds apart
        // (2026-12-28, previously told as a directory that could not be read).
        if (contents.Failure is not null && !Directory.Exists(location.FullPath))
        {
            _ = text.Append("  the directory is gone: the session was removed while this call was reading it. What is above is what its record said just before, and nothing of the session is on disk any more.\n");

            return;
        }

        if (contents.Failure is { } failure)
        {
            _ = text.Append("  ⚠️ the directory could not be read (").Append(failure)
                .Append("), so this half of the answer is UNKNOWN, not empty. Do not read it as 'nothing here'.\n");

            return;
        }

        _ = text
            .Append("  total: ").Append(Sizes.Describe(contents.Bytes)).Append(" in ")
            .Append(contents.Files.ToString(CultureInfo.InvariantCulture)).Append(" file(s)\n")
            .Append("  ").Append(output).Append('\n');

        if (contents.LastWritten is { } written)
        {
            _ = text.Append("  last file written: ").Append(Stamp(written.ToLocalTime()))
                .Append("   (").Append(Age(now - written)).Append(" ago -- a browser writes into the profile continuously while a page is open, so this moves when the record does not)\n");
        }

        AppendBreakdown(text, contents.Kinds, room);

        // ⚠️ THE PROFILE IS NAMED WHOLE, with its cookie store, since
        // 2026-10-04 (previously "⚠️ CREDENTIALS: the profile holds a cookie
        // store at '<store>'. This session may be signed in to something, whether or
        // not any cookie tool appears above -- cookies arrive from navigation.
        // browserai_destroy is what removes it."): 4 a, every file that can hold
        // something sensitive, and the profile holds more than cookies.
        //
        // ⚠️ AND WITHOUT A COOKIE STORE TOO, since 2026-10-04 (previously "no
        // cookie store in the profile, so nothing has signed in through this session
        // yet." for every profile without one, files or not): a profile holds
        // history, the cache, the sites' storage and the tabs to restore, and none
        // of them is a cookie. Only a profile with no file in it is still answered
        // that way.
        //
        // ⚠️ AND NOTHING IS CONCLUDED FROM A COOKIE STORE THAT A DESTROY CAN HAVE
        // DELETED, since 2026-12-28 (previously "so nothing has signed in through this
        // session yet" for this as well).
        var signedIn = destroy switch
        {
            DestroyStands.UnderWay => $"which does not say that nothing signed in (a {SessionToolSurface.Destroy} call is deleting the session right now)",
            DestroyStands.CutOff => $"which does not say that nothing signed in (the {SessionToolSurface.Destroy} that has not finished can have deleted it)",
            _ => "so nothing has signed in through this session yet",
        };

        _ = text.Append((contents.Profile, contents.CookieStore) switch
        {
            ({ } profile, { } store) => $"  ⚠️ CREDENTIALS: '{profile.RelativePath}' is the browser profile ({Sizes.Describe(profile.Bytes)}). It holds the cookie store at '{store}', so this session may be signed in to something, whether or not any cookie tool appears above -- cookies arrive from navigation -- and the sites' stored data, the history of the pages visited, the cache of what they served, and the tabs that were open with what was typed into their fields, passwords left out. {SessionToolSurface.Destroy} is what removes it.\n",
            ({ } profile, null) => $"  ⚠️ SENSITIVE: '{profile.RelativePath}' is the browser profile ({Sizes.Describe(profile.Bytes)}). It has no cookie store, {signedIn}, and it can still hold the sites' stored data, the history of the pages visited, the cache of what they served, and the tabs that were open with what was typed into their fields, passwords left out. {SessionToolSurface.Destroy} is what removes it.\n",
            _ => $"  no cookie store in the profile, {signedIn}.\n",
        });

        // ⚠️ ONE LINE PER KIND, since 2026-10-04, the maintainer's words
        // verbatim: "1 a / 2 b / 3 a / 4 a - is there not also sessions.md or other
        // logs? Name everythign sensitive." And since 2026-12-28 the line says how many
        // there are and where, and names a saved login alone. See Sensitive for every kind
        // and what each was measured to hold.
        foreach (var group in contents.Sensitive)
        {
            _ = text.Append("  ").Append(Sensitive(group, room)).Append('\n');
        }
    }

    /// <summary>
    /// What is in each folder of a session, the largest first: a line for each of BrowserAI's
    /// own, a line for each of the first <see cref="FoldersInTheBreakdown"/> a call or a page
    /// named, or fewer where the page has no room for them, and one line for all the others.
    /// </summary>
    /// <remarks>
    /// <b>Bounded since 2026-12-28</b> (previously a line for every folder), in the way the
    /// lines about sensitive files were bounded that day with the maintainer's 239.3: a session
    /// whose calls named a folder a round got hundreds of lines here, more than Codex hands its
    /// model of one tool result, and the lines about credentials after them were what it cut.
    /// </remarks>
    /// <param name="text">Where it goes.</param>
    /// <param name="kinds">What is there, by folder, the largest first.</param>
    /// <param name="room">How many of them there is room for.</param>
    private static void AppendBreakdown(StringBuilder text, IReadOnlyList<ArtifactKind> kinds, PageRoom room)
    {
        var named = 0;
        var more = 0;
        var files = 0;
        long bytes = 0;

        foreach (var kind in kinds)
        {
            if (kind.Chosen && ++named > room.Folders)
            {
                more++;
                files += kind.Files;
                bytes += kind.Bytes;
                continue;
            }

            _ = text.Append("  ").Append(kind with { Name = room.Shown(kind.Name) }).Append('\n');
        }

        if (more is not 0)
        {
            _ = text
                .Append("  ").Append(more.ToString(CultureInfo.InvariantCulture)).Append(more is 1 ? " more folder: " : " more folders: ")
                .Append(files.ToString(CultureInfo.InvariantCulture)).Append(" file(s), ").Append(Sizes.Describe(bytes)).Append('\n');
        }
    }

    /// <summary>
    /// The line about every file of one sensitive kind: how many there are, where, and what
    /// can be in them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>The folder and not the files' names, since 2026-12-28</b>, the maintainer's
    /// 239.3, in his words verbatim: <i>"239.3 can we also just name the container folder? or
    /// something else generic? thoughts?"</i>, and <i>"239.3*"</i> to one line per kind with
    /// the folder, how many there are and what can be in them. A session holds hundreds of
    /// page snapshots, and their names say nothing their folder and their ending do not.
    /// <b>A saved login keeps its name</b>, because it looks like any other <c>.json</c>
    /// file and is told by its contents. <i>Corrected that day (previously "In the style the
    /// maintainer approved for Q365.4, 2026-10-03 ... more than one are named in one line,
    /// the first ten of them by path and the rest by count").</i>
    /// </para>
    /// <para>
    /// <b>The two labels say which kind holds what</b>, kept by the maintainer on 2026-12-28,
    /// 239.4 a, in his words <i>"239.4*"</i>. <i>PLAINTEXT
    /// CREDENTIALS</i> is a kind that holds what the session typed or sent, a typed
    /// password, a cookie or an authorisation header, measured on 2026-10-04 in
    /// headless Chromium 1247 and Firefox 1553 against a local page with sample
    /// values (<c>internals/kb/playwright/tools-and-artifacts.md</c>): a page snapshot taken
    /// after typing held the typed password in both, and a saved request held the
    /// bearer token. <i>SENSITIVE</i> is one that holds what a page showed, logged
    /// or served, which carries a credential only where a page put one there: the
    /// console log held a token because the page's address carried it.
    /// </para>
    /// <para>
    /// <b>A file saved under a name a call or a page chose is SENSITIVE</b>, because
    /// its name cannot say which kind it is, and its line says that a saved request
    /// holds headers, cookies and tokens included. <i>Corrected 2026-10-04
    /// (previously "a kind measured to hold a typed password, a cookie or a token"),
    /// which the console log met by way of the address without being labelled
    /// by it.</i>
    /// </para>
    /// </remarks>
    /// <param name="group">One kind and its files.</param>
    /// <param name="room">How many names there is room for.</param>
    /// <returns>The line, without its indent or its line break.</returns>
    private static string Sensitive(SensitiveFiles group, PageRoom room)
    {
        var size = Sizes.Describe(group.Bytes);

        // BrowserAI's own record is one thing however many files SQLite keeps it
        // in: the database, and its journal beside it while the session is open.
        if (group.Kind is SensitiveKind.Record)
        {
            var record = group.Files.FirstOrDefault(file => string.Equals(file.RelativePath, SessionLayout.DataFileName, StringComparison.OrdinalIgnoreCase))
                ?? group.Files[0];
            var journal = group.Files.Count > 1 ? ", with its journal" : string.Empty;

            return $"⚠️ SENSITIVE: '{record.RelativePath}' is this session's record ({size}{journal}). "
                + "It holds every call's 'why', the session's purposes and the text of every failure, which can quote a page, in clear text. "
                + $"{SessionToolSurface.Destroy} is what removes it.";
        }

        // ⚠️ THE BROWSER'S TEMPORARY FOLDER IS NAMED WHOLE, since 2026-10-10, 4.1 a,
        // the maintainer's words verbatim: "4.1 a - but why hidden? Keep it visible.
        // It is a legitimate parts of the session." The session child's TEMP moved
        // into the session that day, so the folder is one of the session's own, and
        // its files are the browser's, under names nobody chose: what to say is the
        // folder, what it holds, and what removes it. Deleting a file the browser
        // has open would fail, so this line does not ask for that.
        if (group.Kind is SensitiveKind.Temporary)
        {
            return $"⚠️ SENSITIVE: '{group.Files[0].RelativePath}' is the temporary folder of this session's browser ({size}). "
                + "It holds the browser's temporary files, images included. "
                + $"Treat it as a secret; {SessionToolSurface.Destroy} removes it with the session.";
        }

        var one = group.Files.Count is 1;

        // Every kind's words, singular and plural, in one place.
        var (label, what, whats, holds, hold) = group.Kind switch
        {
            SensitiveKind.HttpArchive => (
                "PLAINTEXT CREDENTIALS",
                "HTTP Archive",
                "HTTP Archives",
                "It holds every request and response with its headers, so every bearer token and session cookie that crossed the wire, in clear text.",
                "They hold every request and response with its headers, so every bearer token and session cookie that crossed the wire, in clear text."),
            SensitiveKind.SavedLogin => (
                "PLAINTEXT CREDENTIALS",
                "saved login written by browser_storage_state",
                "saved logins written by browser_storage_state",
                "It holds the cookies and site storage needed to sign in as this session, in clear text.",
                "They hold the cookies and site storage needed to sign in as this session, in clear text."),
            SensitiveKind.Trace => (
                "PLAINTEXT CREDENTIALS",
                "Playwright trace",
                "Playwright traces",
                "It holds every action with the text it typed, passwords included, what the pages showed and logged, every request with its headers, cookies included, and what the pages served, in clear text.",
                "They hold every action with the text it typed, passwords included, what the pages showed and logged, every request with its headers, cookies included, and what the pages served, in clear text."),
            SensitiveKind.Transcript => (
                "PLAINTEXT CREDENTIALS",
                "transcript",
                "transcripts",
                "It holds every call's arguments, so text typed into the page, passwords included, in clear text.",
                "They hold every call's arguments, so text typed into the page, passwords included, in clear text."),
            SensitiveKind.NetworkCapture => (
                "PLAINTEXT CREDENTIALS",
                "request or response saved by browser_network_request",
                "requests and responses saved by browser_network_request",
                "It can hold headers or a body as they crossed the wire, so cookies, tokens and what the server sent back, in clear text.",
                "They can hold headers or bodies as they crossed the wire, so cookies, tokens and what the server sent back, in clear text."),
            SensitiveKind.Log => (
                "SENSITIVE",
                "log a browser tool wrote",
                "logs the browser tools wrote",
                "It can hold what the pages wrote to their console, or the addresses they requested, with any token in them, in clear text.",
                "They can hold what the pages wrote to their console, or the addresses they requested, with any token in them, in clear text."),
            SensitiveKind.PageSnapshot => (
                "PLAINTEXT CREDENTIALS",
                "page snapshot",
                "page snapshots",
                "It can hold the text of the page and what was typed into its fields, passwords included, in clear text.",
                "They can hold the text of the pages and what was typed into their fields, passwords included, in clear text."),
            SensitiveKind.Image => (
                "SENSITIVE",
                "image",
                "images",
                "It is a screenshot, or a picture a page served, and shows whatever was on the page.",
                "They are screenshots, or pictures a page served, and show whatever was on the pages."),
            SensitiveKind.Pdf => (
                "SENSITIVE",
                "PDF",
                "PDFs",
                "It is a page saved as one, or one a page served, and holds the page as printed.",
                "They are pages saved as PDFs, or PDFs a page served, and hold the pages as printed."),
            SensitiveKind.Video => (
                "SENSITIVE",
                "video the browser recorded",
                "videos the browser recorded",
                "It shows everything the pages showed while it recorded.",
                "They show everything the pages showed while they recorded."),
            SensitiveKind.OtherOutput => (
                "SENSITIVE",
                "file under a name a call or a page chose",
                "files under names a call or a page chose",
                "It is a download, or a tool's answer saved with 'filename', and can hold whatever the page served or the tool returned; a saved request holds its headers, cookies and tokens included, in clear text.",
                "They are downloads, or tools' answers saved with 'filename', and can hold whatever the pages served or the tools returned; a saved request holds its headers, cookies and tokens included, in clear text."),
            SensitiveKind.Download => (
                "SENSITIVE",
                "file the browser downloaded",
                "files the browser downloaded",
                "It can hold whatever the page served.",
                "They can hold whatever the pages served."),
            _ => throw new System.Diagnostics.UnreachableException($"No words for {group.Kind}."),
        };

        // Where to find them. What a trace and a transcript are made of has names of
        // upstream's own, so those two say the pattern; every other file is told by its
        // folder and its ending; and a saved login by nothing but its contents, so it is
        // named.
        var where = group.Kind switch
        {
            SensitiveKind.SavedLogin => $" ({Endings(group.Files, room)}, {size}): {Named(group.Files, room)}",
            SensitiveKind.Trace => $" ({size} with all that belongs to {(one ? "it" : "them")}) {InFolders(group.Files, file => FolderOf(file.RelativePath), room)}, named '{PatternOfTraces(group.Files)}'",
            SensitiveKind.Transcript => $" ({Endings(group.Files, room)}, {size}) {InFolders(group.Files, file => FolderOf(FolderOf(file.RelativePath)), room)}, named '{Path.Combine("session-*", "session.md")}'",
            _ => $" ({Endings(group.Files, room)}, {size}) {InFolders(group.Files, file => FolderOf(file.RelativePath), room)}",
        };

        // Anything under output\ and downloads\ can be deleted by the caller; the record
        // above cannot, and destroy removes it. A trace's folder goes whole, because the
        // network log and the saved pages beside it are part of it.
        var ending = group.Kind is SensitiveKind.Trace && group.Files.All(file => !string.Equals(FolderOf(file.RelativePath), SessionLayout.OutputFolderName, StringComparison.OrdinalIgnoreCase))
            ? $"Treat {(one ? "it as a secret" : "them as secrets")} and delete the whole folder when you are done."
            : one
                ? "Treat it as a secret and delete it when you are done."
                : "Treat them as secrets and delete them when you are done.";

        return $"⚠️ {label}: {group.Files.Count.ToString(CultureInfo.InvariantCulture)} {(one ? what : whats)}{where}. {(one ? holds : hold)} {ending}";
    }

    /// <summary>How many folders, and how many file endings, a line about one kind of file names before it counts the rest.</summary>
    /// <remarks>
    /// <b>Three, chosen 2026-12-28 with the maintainer's 239.3</b>: BrowserAI's tools write one
    /// kind into one folder, so a second and a third are folders a call named, and a session
    /// whose calls named dozens still gets one line somebody reads.
    /// </remarks>
    internal const int FoldersNamedPerKind = 3;

    /// <summary>
    /// How many folders a call or a page named get a line of their own in the breakdown of a
    /// session, before it counts the rest.
    /// </summary>
    /// <remarks>
    /// <b>Ten, chosen 2026-12-28</b>: the breakdown says where the room went, and the largest
    /// folders say that, while the lines about sensitive files name the fullest folders of each
    /// kind beside it. Ten lines of some 70 characters are a seventeenth of what Codex hands its
    /// model of one tool result, about 12,000 characters measured 2026-10-03, where 300 of them
    /// were more than all of it. BrowserAI's own folders are six and are always named.
    /// </remarks>
    internal const int FoldersInTheBreakdown = 10;

    /// <summary>How many characters one answer spends on naming saved logins before it counts the rest.</summary>
    /// <remarks>
    /// <b>1,000, chosen 2026-12-28 with the maintainer's 239.3</b> against what Codex hands its
    /// model of one tool result, about 12,000 characters measured 2026-10-03: some twenty names
    /// of the length <c>browser_storage_state</c> gives, a twelfth of that room.
    /// </remarks>
    internal const int SavedLoginNamesLength = 1_000;

    /// <summary>The saved logins by path, until their names fill <see cref="SavedLoginNamesLength"/>.</summary>
    /// <param name="files">The files.</param>
    /// <param name="room">How much room their names have.</param>
    /// <returns>"'a'", "'a' and 'b'", or the first of them and "and 12 more".</returns>
    private static string Named(IReadOnlyList<SessionFile> files, PageRoom room)
    {
        var quoted = new List<string>();
        var length = 0;

        foreach (var file in files)
        {
            var name = $"'{room.Shown(file.RelativePath)}'";

            // The comma and the space after it are part of what a name costs.
            length += name.Length + 2;

            if (quoted.Count > 0 && length > room.Logins)
            {
                break;
            }

            quoted.Add(name);
        }

        return Listed(quoted, files.Count - quoted.Count, "more");
    }

    /// <summary>The folders the files of one kind are in, the fullest first, each with how many when there is more than one.</summary>
    /// <param name="files">The files.</param>
    /// <param name="folderOf">The folder a file is found by.</param>
    /// <param name="room">How many of them there is room for.</param>
    /// <returns>"in the folder 'output'", or "in the folders 'output' (200), 'output\shots' (12) and 2 more folders (9)".</returns>
    private static string InFolders(IReadOnlyList<SessionFile> files, Func<SessionFile, string> folderOf, PageRoom room)
    {
        var folders = files
            .CountBy(folderOf, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(folder => folder.Value)
            .ThenBy(folder => folder.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (folders.Count is 1)
        {
            return $"in the folder '{room.Shown(folders[0].Key)}'";
        }

        var named = folders.Take(room.FoldersPerKind).ToList();
        var rest = files.Count - named.Sum(folder => folder.Value);
        var more = folders.Count - named.Count;

        return "in the folders " + Listed(
            [.. named.Select(folder => $"'{room.Shown(folder.Key)}' ({folder.Value.ToString(CultureInfo.InvariantCulture)})")],
            more,
            $"{(more is 1 ? "more folder" : "more folders")} ({rest.ToString(CultureInfo.InvariantCulture)})");
    }

    /// <summary>The endings the files of one kind have, the commonest first.</summary>
    /// <param name="files">The files.</param>
    /// <param name="room">How many of them there is room for.</param>
    /// <returns>".yml", ".json and .txt", "no ending", or the first three and "2 more endings".</returns>
    private static string Endings(IReadOnlyList<SessionFile> files, PageRoom room)
    {
        var endings = files
            .CountBy(file => Path.GetExtension(file.RelativePath) is { Length: > 1 } ending ? ending : "no ending", StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(ending => ending.Value)
            .ThenBy(ending => ending.Key, StringComparer.OrdinalIgnoreCase)
            .Select(ending => room.Shown(ending.Key))
            .ToList();
        var more = endings.Count - room.FoldersPerKind;

        return Listed([.. endings.Take(room.FoldersPerKind)], Math.Max(0, more), more is 1 ? "more ending" : "more endings");
    }

    /// <summary>The names a session's traces share.</summary>
    /// <param name="traces">The files each of them is counted by.</param>
    /// <returns>Upstream's own <c>trace-*.trace</c> where every one has it, and the ending alone where a call chose a name.</returns>
    private static string PatternOfTraces(IReadOnlyList<SessionFile> traces)
    {
        var ending = Path.GetExtension(traces[0].RelativePath);

        return traces.All(trace => Path.GetFileName(trace.RelativePath).StartsWith("trace-", StringComparison.OrdinalIgnoreCase))
            ? $"trace-*{ending}"
            : $"*{ending}";
    }

    /// <summary>The folder a path in the session is in.</summary>
    /// <param name="path">The path, relative to the session.</param>
    /// <returns>The folder, relative to the session.</returns>
    private static string FolderOf(string path) => Path.GetDirectoryName(path) ?? string.Empty;

    /// <summary>A few things in a sentence, and how many more there are.</summary>
    /// <param name="named">The ones that are named.</param>
    /// <param name="more">How many are not.</param>
    /// <param name="mores">What those are called.</param>
    /// <returns>"a", "a and b", "a, b and c", or "a, b, c and 4 more".</returns>
    private static string Listed(IReadOnlyList<string> named, int more, string mores)
    {
        var all = more > 0 ? (IReadOnlyList<string>)[.. named, $"{more.ToString(CultureInfo.InvariantCulture)} {mores}"] : named;

        return all.Count is 1 ? all[0] : $"{string.Join(", ", all.Take(all.Count - 1))} and {all[^1]}";
    }

    /// <summary>
    /// What the session has written to <c>output\</c>, and who is responsible
    /// for removing it.
    /// </summary>
    /// <remarks>
    /// <b>Reported and never acted on -- the maintainer's decision, 2026-08-25.</b>
    /// Nothing in BrowserAI deletes an artifact, ever: not on a schedule, not at
    /// a size, not when a session closes. What a caller gets instead is the
    /// number, on both of the tools that describe a session, so that retention
    /// is a decision somebody takes and not one the server takes quietly on
    /// their behalf. <c>browserai_destroy</c> is the whole of the deletion
    /// story.
    /// </remarks>
    /// <param name="location">The session directory.</param>
    /// <returns>The line.</returns>
    private static async Task<string> OutputSizeAsync(SessionPath location)
    {
        var output = Path.Combine(location.FullPath, SessionLayout.OutputFolderName);
        var (bytes, files) = await SessionLayout.SizeAndFilesAsync(output).ConfigureAwait(false);

        return OutputLine(bytes, files);
    }

    /// <summary>The output line, out of a size and a count however they were found.</summary>
    /// <param name="bytes">What <c>output\</c> holds, in bytes.</param>
    /// <param name="files">How many files.</param>
    /// <returns>The line.</returns>
    private static string OutputLine(long bytes, int files) =>
        $"output: {Sizes.Describe(bytes)} in {files.ToString(CultureInfo.InvariantCulture)} file(s) -- "
        + $"BrowserAI never deletes any of it, on any schedule or at any size; {SessionToolSurface.Destroy} is what removes a session and everything under it.";

    /// <summary>A duration in the largest unit that does not round to zero.</summary>
    /// <remarks>
    /// A whole number of minutes or seconds that is one is written in the singular, "1 minute"
    /// and "1 second": the listing's age line appears only past one minute, so "1 minutes" was
    /// the first age it showed. <i>Corrected 2026-10-12 (previously every figure took the
    /// plural).</i> Days and hours carry a decimal and keep the plural.
    /// </remarks>
    /// <param name="span">How long.</param>
    /// <returns>The figure, for a person or a model to act on.</returns>
    internal static string Age(TimeSpan span) =>
        span switch
        {
            { TotalDays: >= 1 } => $"{span.TotalDays.ToString("F1", CultureInfo.InvariantCulture)} days",
            { TotalHours: >= 1 } => $"{span.TotalHours.ToString("F1", CultureInfo.InvariantCulture)} hours",
            { TotalMinutes: >= 1 } => Whole(span.TotalMinutes, "minute"),
            _ => Whole(Math.Max(0, span.TotalSeconds), "second"),
        };

    /// <summary>A figure rounded to a whole number of a unit, in the singular when it is one.</summary>
    /// <param name="figure">How many.</param>
    /// <param name="unit">The unit, in the singular.</param>
    /// <returns>For example <c>1 minute</c> or <c>3 minutes</c>.</returns>
    private static string Whole(double figure, string unit)
    {
        var whole = figure.ToString("F0", CultureInfo.InvariantCulture);
        return whole is "1" ? $"1 {unit}" : $"{whole} {unit}s";
    }

    private async Task<ToolOutcome> ListAsync(JsonObject? arguments)
    {
        var (root, prefix) = Subtree(Required(arguments, "directory"));
        var lines = new List<string>();
        var found = 0;

        var followed = await _index.FollowUnderAsync(prefix).ConfigureAwait(false);
        var listed = followed
            .Where(static entry => entry.Session is not null && entry.Record is not null)
            .Select(static entry => (Session: entry.Session!, Record: entry.Record!))
            .ToList();

        // ⚠️ 80 c, 2026-10-12, the maintainer's words verbatim: "78-82 your recommendation".
        // The sizes come from the background's measurement of the session folders, the one
        // the page shows, and the listing walks nothing: it waits for a measurement only
        // when none has weighed a session it names, and says how old the sizes are when
        // they are not fresh. Corrected that day (previously every listing walked each
        // session it named, twice).
        var measured = listed.Count is 0
            ? null
            : await _folders.ForAsync([.. listed.Select(static item => item.Session)], SessionTimes.FolderSizesFreshFor).ConfigureAwait(false);

        foreach (var (session, record) in listed)
        {
            found++;
            var folder = measured?.ById(CensusPageSessions.IdOf(session.FullPath));
            var size = folder?.Bytes is { } bytes ? Megabytes(bytes) : "could not be measured";
            var output = folder is { Bytes: not null } ? OutputLine(folder.OutputBytes, folder.OutputFiles) : "output: could not be measured";

            lines.Add(
                $"{session.FullPath}\n"
                + $"  browser: {record.Browser}   size on disk: {size}\n"
                + $"  created: {Stamp(record.Created)}   last used: {Stamp(record.LastUsed)}\n"
                + $"  {output}\n"
                + $"  {InUse(session, record)}\n"
                + (record.DestroyLeftUnfinished is { } unfinished && DestroyOf(session, record) is DestroyStands.CutOff
                    ? $"  NOTE: {ADestroyHasNotFinished(unfinished, PageRoom.Widest)}\n"
                    : string.Empty)
                + $"  {SessionErrors.Recorded(record.Purpose)}");
        }

        // ⚠️ A SESSION WHOSE RECORD CANNOT BE READ IS LISTED TOO, since 2026-12-28, with why.
        // The index knows the folder, and a profile with logins may sit in it. Previously it
        // was left out, and a folder that held no other session was answered with "No
        // BrowserAI sessions". A folder that is gone, or holds no record at all, is no
        // session and stays out.
        foreach (var entry in followed)
        {
            if (entry is { Session: { } unread, Record: null, IsRemovable: false })
            {
                found++;
                lines.Add(
                    $"{unread.FullPath}\n"
                    + $"  its record could not be read: {entry.Problem}"
                    + (entry.State is SessionIndexEntryState.VolumeMissing ? string.Empty : $"\n  {InUse(unread, record: null)}"));
            }
        }

        var age = measured is null ? TimeSpan.Zero : _environment.Clock.GetUtcNow() - measured.MeasuredAt;
        var sizesAre = age > SessionTimes.FolderSizesFreshFor
            ? $"Sizes were measured {Age(age)} ago, and are being measured again.\n"
            : string.Empty;

        // ⚠️ ON THE EMPTY ANSWER ONLY, and never above the walk. A listing that
        // found sessions has already proved the tree is there, and `list` is the
        // one door where an absent path produces no refusal at all: measured
        // 2026-08-26, `browserai_list` on an unmounted drive letter answered
        // "No BrowserAI sessions under 'Q:\'. That is an answer, not an
        // error" in 1 ms, which is TRUE and tells a caller who typed the wrong
        // letter nothing. `CanonicalPath` knows -- `VolumeIdentity.Of` says
        // `NoSuchDrive` -- and drops it, on the ground that an absent letter
        // "falls through to the ordinary creation failure, which already says
        // what to do". This door creates nothing, so there is no such sentence.
        //
        // One filesystem call, against a root the canonicaliser has already
        // proven local: a UNC spelling and a mapped letter are both refused
        // above, so the 22-second call this product is ordered around cannot be
        // reached from here.
        if (found is 0 && !Directory.Exists(root))
        {
            return new ToolOutcome(
                $"No BrowserAI sessions under '{root}' -- and there is no directory at '{root}' on this machine, so there could not be. "
                + "Check the path: a drive letter with nothing mounted on it and a directory that was never created both look like this from here. "
                + $"Call {SessionToolSurface.List} with a directory that exists to see the sessions beneath it, or {SessionToolSurface.Init} with an absolute path to create one.",
                IsError: false);
        }

        return found is 0
            ? new ToolOutcome(
                $"No BrowserAI sessions under '{root}'. Sessions live wherever a caller put them, and this tool reports only what is under the path you named.",
                IsError: false)
            : new ToolOutcome(
                $"{found.ToString(CultureInfo.InvariantCulture)} session(s) under '{root}':\n{sizesAre}\n" + string.Join("\n\n", lines),
                IsError: false);
    }

    /// <summary>
    /// The one line <c>browserai_list</c> prints about whether a session is
    /// being driven right now.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-08-20. Until then the listing reported browser,
    /// purpose, dates and size and performed no liveness check at all</b>, so a
    /// caller could not tell an abandoned session from one another agent was
    /// inside -- which is the distinction that matters most in the turn before
    /// <c>browserai_destroy</c>.
    /// </para>
    /// <para>
    /// <b>Through the lock probe, and never the process-liveness check.</b>
    /// <see cref="SessionLock.ProbeLiveness"/> asks the kernel about
    /// <c>browserai.lock</c>; the process check asks for a handle on a peer,
    /// which a token may not be able to open and which names a pid Windows may
    /// already have reused. <b>It never opens the record</b> -- a database open
    /// is orders of magnitude dearer, it can create a file in a directory nobody
    /// asked it to touch, and the newest holder statement cannot answer this
    /// question anyway.
    /// </para>
    /// <para>
    /// ⚠️ ***Corrected 2026-08-26 (previously "under this directory's own gate
    /// at zero timeout ... the gate is what separates nobody has this from
    /// somebody is mid-rewrite").*** The gate is gone from this path and the
    /// defect it was closing is gone with the file it was about. Between
    /// 2026-08-20 and 2026-08-24 the listing read a bare probe's *not held* as
    /// free and printed <i>in use: no</i> about a session another agent was
    /// driving, because every forwarded call rewrote the record and dropped the
    /// ownership handle to do it. Nothing rewrites the guard: the only window
    /// left is between the rename and the first hold at acquisition, inside the
    /// per-directory gate, and what is seen there is *free* about a directory
    /// somebody is in the middle of taking -- a momentary truth that corrects
    /// itself.
    /// </para>
    /// <para>
    /// <b>Three answers, and the third one is the reason this is not a
    /// <see langword="bool"/>.</b> An unreadable <c>browserai.lock</c> is not a free
    /// session; it is an unanswered question, and printing it as free is the one
    /// direction that costs a caller a session it was about to destroy.
    /// </para>
    /// <para>
    /// ⚠️ <b>THE HOLDER IS DELIBERATELY NOT NAMED, AND THAT IS THE TRAP THIS
    /// METHOD IS BUILT AROUND.</b> A sharing violation says the file is held; it
    /// does not say by whom, and the record inside can describe a previous
    /// holder. That exact gap produced a wrong <i>sentence</i> -- never a wrong
    /// owner -- on 2026-08-19, and it is [a hazard row](../../../internals/HAZARDS.md#hazard-index).
    /// Turning this answer into <i>"held by PID n"</i> would publish that
    /// sentence to a model on every listing and not once in a refusal, so
    /// what is printed is the fact the probe can support and a note saying which
    /// fact it is not.
    /// </para>
    /// <para>
    /// <b>A session this process is already driving is answered without asking
    /// the kernel.</b> That is more accurate -- it says <i>which</i> BrowserAI --
    /// and it removes the whole self-probing half of the cost and of the
    /// handle-collision exposure above.
    /// </para>
    /// <para>
    /// <b>Cost: one <c>CreateFile</c>/<c>CloseHandle</c> per listed entry, plus
    /// the gate's own create/acquire/release/close.</b> No process handle and no
    /// second directory walk. ⚠️ ***Corrected 2026-08-24 (previously "and nothing
    /// else. No process handle, no mutex, no second directory walk") -- there IS
    /// now a mutex per entry, and the figures below are the file half only. The
    /// uncontended acquire alone was measured at 0.007-0.009 ms; the create/close
    /// pair is unmeasured and is deliberately not guessed at here.*** Measured
    /// 2026-08-20 at <b>0.035 ms</b> free and <b>0.049 ms</b>
    /// held
    /// ([kb](../../../internals/kb/windows/detection.md#the-pre-gate-probe-as-a-liveness-report----measured-2026-08-20)),
    /// against <b>0.6-2.3 ms</b> for the <see cref="SessionLayout.SizeOnDiskAsync"/>
    /// recursive enumeration this same loop already performs for every entry --
    /// measured on the same day over a 310-file tree, and a session whose
    /// profile has been used is far larger than that. <b>It is a seventeenth of
    /// a cost the listing already pays, on the smallest tree available to
    /// measure.</b>
    /// </para>
    /// <para>
    /// <b>A drive-root listing cannot become pathological on this account</b>:
    /// the loop is over the session <i>index</i> -- one file per session
    /// BrowserAI has ever been told about -- and the <c>directory</c> argument
    /// <i>filters</i> that list and does not cause a walk of it. Pointing this
    /// tool at <c>C:\</c> therefore adds one file open per known session and
    /// never one per file on the volume, and the entries it adds them for are
    /// exactly the entries it was already going to weigh.
    /// </para>
    /// <para>
    /// ⚠️ <b>That was true of this probe and read as though it were true of the
    /// listing, and until 2026-08-24 the listing was the expensive half.</b> The
    /// subtree filter ran <i>after</i> the record was opened, so every session on
    /// the machine had its <c>browserai.json</c> strictly parsed -- and each of
    /// those opens carried <c>RenameWindow</c>'s budget -- to print the few under
    /// the prefix. <see cref="SessionIndex.FollowUnderAsync"/> is what moved the
    /// filter above the open.
    /// </para>
    /// <para>
    /// ⚠️ <b>A session that is being destroyed is told as that, since 2026-12-28</b> (previously
    /// "in use: YES -- something holds ..."): what holds it is the destroy.
    /// </para>
    /// </remarks>
    /// <param name="session">The canonicalised session directory.</param>
    /// <param name="record">Its record, or <see langword="null"/> when it could not be read.</param>
    /// <returns>The line, framed so a model can act on it.</returns>
    private string InUse(SessionPath session, SessionRecord? record)
    {
        if (DestroyOf(session, record) is DestroyStands.UnderWay)
        {
            return $"in use: no, it is being destroyed -- a {SessionToolSurface.Destroy} call is deleting it right now, so its files go while you read this, and what is missing was deleted.";
        }

        if (_live.ContainsKey(session.Key))
        {
            return "in use: YES -- this BrowserAI process is driving it right now.";
        }

        var answer = SessionLock.ProbeLiveness(session);

        return answer.State switch
        {
            SessionLiveness.Held =>
                $"in use: YES -- something holds '{session.LockFile}' right now. That is the kernel's answer about the file, not about who: the guard names whoever took the directory, so this does not say which process.",

            SessionLiveness.NotHeld =>
                $"in use: no -- nothing held '{session.LockFile}'. It is a snapshot, not a reservation: another agent can open the session immediately afterwards.",

            _ =>
                $"in use: UNKNOWN -- {answer.Why} Treat it as possibly in use; this is not the same answer as 'no'.",
        };
    }

    /// <summary>Whether a <c>browserai_destroy</c> has touched a session that is still there.</summary>
    private enum DestroyStands
    {
        /// <summary>None has.</summary>
        None,

        /// <summary>One is deleting it at this moment.</summary>
        UnderWay,

        /// <summary>One began and did not finish.</summary>
        CutOff,
    }

    /// <summary>
    /// A destroy of this process, in <see cref="_destroying"/> from the moment it takes the
    /// session apart until the last file it can delete is gone.
    /// </summary>
    /// <param name="destroying">Where it is kept.</param>
    /// <param name="key">The session's key.</param>
    private sealed class DestroyMark(ConcurrentDictionary<string, DestroyMark> destroying, string key) : IDisposable
    {
        /// <summary>Says that the destroy has begun. A second call changes nothing.</summary>
        public void Begin() => destroying[key] = this;

        /// <summary>Says that it is over, and leaves the mark of a later destroy alone.</summary>
        public void Dispose() => destroying.TryRemove(new KeyValuePair<string, DestroyMark>(key, this));
    }

    /// <summary>What a destroy has to do with a session, at this moment.</summary>
    /// <remarks>
    /// <b>This process knows its own destroys, and the record tells of the rest.</b> A destroy
    /// of another BrowserAI is under way while the guard is held and nobody has taken the
    /// session since it began. Once it has let the guard go for its last pass it reads as cut
    /// off, whose words, <i>has not finished</i>, are true of both.
    /// </remarks>
    /// <param name="session">The canonicalised session directory.</param>
    /// <param name="record">Its record, or <see langword="null"/> when it could not be read.</param>
    /// <returns>How a destroy stands.</returns>
    private DestroyStands DestroyOf(SessionPath session, SessionRecord? record)
    {
        if (_destroying.ContainsKey(session.Key))
        {
            return DestroyStands.UnderWay;
        }

        if (record?.DestroyBegun is not { } begun)
        {
            return DestroyStands.None;
        }

        return begun.At >= record.TakenAt && SessionLock.ProbeLiveness(session).State is SessionLiveness.Held
            ? DestroyStands.UnderWay
            : DestroyStands.CutOff;
    }

    /// <summary>What an answer about a session says of a destroy that began and has not finished.</summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> Until then a resume of such a session opened it on an empty
    /// profile and said nothing of the destroy.
    /// </remarks>
    /// <param name="begun">When it began, and why.</param>
    /// <param name="room">How much of the reason the answer has room for.</param>
    /// <returns>Three sentences.</returns>
    private static string ADestroyHasNotFinished(Statement<string> begun, PageRoom room) =>
        $"A {SessionToolSurface.Destroy} of this session began at {SessionErrors.When(begun.At)}, which gave the reason \"{room.Cut(begun.Value.Replace('\n', ' '))}\", and it has not finished. "
        + "What it had deleted is gone, which can include the browser profile with its logins, the downloads and the output. "
        + $"If the session was meant to go, call {SessionToolSurface.Destroy} on it again.";

    /// <summary>What a refused <c>browserai_destroy</c> adds when it had already closed the session.</summary>
    internal const string ClosedBeforeTheRefusal =
        " The session was open, and this call had already closed it and its browser before it met this. Nothing in the directory was deleted.";

    /// <summary>
    /// Takes a session's directory so that it can be deleted: by writing this process into it
    /// where that can be done, and as it stands where the volume has no room for the write.
    /// </summary>
    /// <remarks>
    /// <b>The second half was added 2026-12-28.</b> On a full volume the record could not be
    /// read, because SQLite makes a file of 32 KB beside it, and the holder could not be
    /// written, so the one tool that frees the room refused.
    /// <see cref="SessionLock.TryTakeWithoutWritingAsync"/> says why nothing is handed over
    /// there that the ordinary take would refuse to hand over for any other reason. The first
    /// read does not wait: a full volume answers with the same code as a holder that is just
    /// ending, and the read that does wait comes when the take without a write was refused too.
    /// </remarks>
    /// <param name="location">The canonicalised session directory.</param>
    /// <param name="closedFirst">Whether this call has already closed the session, which a refusal then says.</param>
    /// <returns>Why it could not be taken, or the lock.</returns>
    private async Task<(string Refusal, SessionLock? Taken)> TakeToDestroyAsync(SessionPath location, bool closedFirst)
    {
        var closed = closedFirst ? ClosedBeforeTheRefusal : string.Empty;
        SessionRecord? record;

        try
        {
            record = await SessionLock.ReadRecordAsync(location, TimeSpan.Zero).ConfigureAwait(false);
        }
        catch (SessionRecordException)
        {
            var asItStands = await SessionLock.TryTakeWithoutWritingAsync(location, _logger).ConfigureAwait(false);

            if (asItStands.Acquired is { } unwritten)
            {
                return (string.Empty, unwritten);
            }

            try
            {
                record = await SessionLock.ReadRecordAsync(location).ConfigureAwait(false);
            }
            catch (SessionRecordException failure)
            {
                return (failure.Message + closed, null);
            }
        }

        if (record is null)
        {
            return ($"'{location.FullPath}' has no '{SessionLayout.DataFileName}', so it is not a BrowserAI session and {SessionToolSurface.Destroy} will not touch it. "
                + $"This refusal is what makes the tool safe: it deletes session directories and nothing else.{(closedFirst ? closed : " Nothing was changed.")}", null);
        }

        var taken = await SessionLock.TryAcquireAsync(
            location,
            // No `Entry`: this call takes the record in order to delete it,
            // and an entry appended to a file that is about to be unlinked is a
            // write nobody reads. The `why` is in the answer instead, and since
            // 2026-12-28 in the `destroyBegun` statement, for a destroy that is cut off.
            new SessionLockRequest { Browser = record.Browser, Purpose = record.Purpose },
            _logger).ConfigureAwait(false);

        // The one outcome a write that was refused has.
        if (taken.Outcome is SessionLockOutcome.Unreadable
            && await SessionLock.TryTakeWithoutWritingAsync(location, _logger).ConfigureAwait(false) is { Acquired: { } held })
        {
            return (string.Empty, held);
        }

        return ($"'{location.FullPath}' was not destroyed. {taken.Message}{closed}", taken.Acquired);
    }

    private async Task<ToolOutcome> DestroyAsync(CallerConnection connection, JsonObject? arguments)
    {
        var location = Resolve(Required(arguments, "directory"), "directory");

        // ⚠️ READ BEFORE ANYTHING IS TORN DOWN, and it is the ordering that
        // matters and not the read. A missing `why` has to be a refusal that
        // changed nothing, and by the time the session's browser is closed and
        // its tree is walked there is nothing left to refuse into.
        var why = Why(arguments, SessionToolSurface.Destroy);

        // Says nothing until the session is this call's to delete.
        using var mark = new DestroyMark(_destroying, location.Key);

        // ⚠️ NOT A SESSION ANOTHER OPEN CLIENT DRIVES -- Q366 b, 2026-10-03. The
        // session host holds every client's sessions, so a destroy is asked the
        // question a lock asks between processes. One whose client went is taken
        // over and destroyed; one being let go is waited for, and then the
        // directory is free for the path below.
        if (_live.TryGetValue(location.Key, out var named))
        {
            switch (named.Claim(connection, out var holder))
            {
                case SessionClaim.HeldElsewhere:
                    return new ToolOutcome(
                        SessionErrors.SessionDrivenByAnotherClient(SessionToolSurface.Destroy, location.FullPath, holder!.Conversation()),
                        IsError: true);

                case SessionClaim.Releasing:
                    // The release waits for a close in flight, and a destroy does not:
                    // it deletes what the close would save.
                    named.CutTheCloseShort();
                    await named.Released.ConfigureAwait(false);
                    break;

                default:
                    break;
            }
        }

        if (_live.TryRemove(location.Key, out var live))
        {
            mark.Begin();

            // Torn down first: the browser has to go before the tree it is
            // writing into, and this process's own handles on browserai.lock and
            // browserai.data have to be closed before any of it can be deleted.
            //
            // ⚠️ CALLED BY NAME, inside `await using` so that the object's
            // disposal is still visible where it is created. The second call the
            // scope makes is a no-op: `TearDownAsync` has already taken the
            // one-shot guard. Corrected 2026-12-21 (previously "BY ITS OWN NAME,
            // so that the reap this teardown starts says `destroy` in the log"):
            // the reap is gone, and what the call by name still carries is the
            // cut below.
            //
            // ⚠️ AND IT CUTS A CLOSE IN FLIGHT SHORT, decided 2026-10-04 for the
            // maintainer's review: every other teardown waits for one, and a
            // destroy deletes the profile that close would flush, so waiting would
            // keep the caller for up to the cap for nothing that survives.
            await using (live)
            {
                await live.TearDownAsync(cutTheCloseShort: true).ConfigureAwait(false);
            }
        }

        // The check that keeps this tool, which deletes trees, off a directory that is
        // no session. ⚠️ Corrected 2026-12-28 (previously "The single check that makes it
        // safe to hand a model a tool that deletes trees: it cannot be aimed at
        // Documents\."): init takes any local directory, whatever it holds, and one it
        // took passes this check, a person's own files in it included.
        // ⚠️ BEFORE THE READ, BECAUSE THE READ CANNOT ANSWER IT. A directory
        // holding the old record is intact and is a session -- just not one this
        // build can open -- so the honest answer is neither "not a session" nor
        // "damaged", and this tool must not delete a tree it cannot recognise
        // the contents of. The sentence is the maintainer's, verbatim.
        if (SessionLayout.OldFormatRefusal(location) is { } notThisFormat)
        {
            return new ToolOutcome(
                $"{notThisFormat}\n\nI cannot clean this up -- remove the entire directory yourself.{(live is null ? string.Empty : ClosedBeforeTheRefusal)}",
                IsError: true);
        }

        var (refusal, taken) = await TakeToDestroyAsync(location, closedFirst: live is not null).ConfigureAwait(false);

        if (taken is not { } held)
        {
            return new ToolOutcome(refusal, IsError: true);
        }

        var record = held.Record;

        held.ScopeTheCallersRecords();
        mark.Begin();

        // Before the first file goes, so that a destroy that is cut off can be told of
        // (2026-12-28). One that cannot be written stops nothing.
        try
        {
            await held.AppendLifecycleAsync(RecordFields.DestroyBegun, RecordText.Sanitise(why)).ConfigureAwait(false);
        }
        catch (SqliteException refused)
        {
            SessionLog.DestroyNotRecorded(_logger, location.FullPath, refused);
        }

        // ⚠️ Corrected 2026-08-18 (previously `held.Dispose()` on this line,
        // defended as "Windows will not remove a file this process is holding
        // open, and the lock has done its job the moment ownership is proven").
        // The first half is true of browserai.json and the second half is the defect:
        // ownership was proven for an instant and the DELETE happened outside
        // it, with the recursive walk below in between. A peer that resumed in
        // that gap was told it owned the directory, launched a browser into
        // profile\, and had its tree removed underneath it -- while this call
        // reported the peer's own open files as "something still has them open".
        // The window is a full walk of a Chromium profile wide, not microseconds
        // (internals/reviews/2026-08-18-adversarial-locking.md, A1).
        // The size walk and both delete passes run on the file-system thread and are
        // awaited, the maintainer's 79 c.
        var size = await SessionLayout.SizeOnDiskAsync(location.FullPath).ConfigureAwait(false);
        var failures = new List<string>();

        // §E's one shared routine, which browserai_reinstall_browser also uses:
        // a post-order walk with a try/catch per node, so one file a browser or
        // a virus scanner still holds open costs that file and not the whole
        // call. A destroy that silently left half a tree would be the founding
        // failure shape.
        //
        // This pass runs with browserai.lock and browserai.data STILL OPEN, so it
        // removes everything except those two and the directory above them. Its failure list is
        // discarded because those two are in it by construction and neither is
        // news; the pass below is the one whose survivors the caller is told
        // about, and it re-tries anything this one could not take.
        await TreeDelete.RemoveAsync(location.FullPath, []).ConfigureAwait(false);

        // Release and finish inside one hold of the per-directory gate, so the
        // instant in which browserai.lock is unheld and still on disk is an
        // instant no peer's create-or-take can be inside. Whether the record still
        // stands is asked inside it too: once the gate is free, a record there can be
        // a new session's.
        var theRecordStands = false;

        await held.ReleaseAndDeleteAsync(async () =>
        {
            theRecordStands = await RemoveWithItsRecordAsync(location, failures, _environment.HeldRecordPatience).ConfigureAwait(false);

            // Inside the gate too: past it, a session here can be a new one.
            mark.Dispose();
        }).ConfigureAwait(false);

        // ⚠️ A RECORD THAT IS STILL THERE IS A SESSION THAT IS STILL THERE, since
        // 2026-12-28 (previously the answer below for this as well, which said that the
        // record was gone and that a second call would be refused, and forgot the session
        // in the index). Something had it open for the whole wait, so the session keeps its
        // entry, and asking again is what finishes it.
        if (theRecordStands)
        {
            SessionToolLog.NotYetDestroyed(_logger, location.FullPath, _environment.HeldRecordPatience, failures.Count);

            return new ToolOutcome(
                $"Destroying the session at '{location.FullPath}' ({Megabytes(size)}) removed what it could. Its purpose was: {record.Purpose}\nYou said it was being destroyed because: {why}"
                + $"\n\nBUT {failures.Count.ToString(CultureInfo.InvariantCulture)} {SurvivorsHeading}\n"
                + Listing(failures)
                + $"\n\nThe session is NOT destroyed yet: its record, '{SessionLayout.DataFileName}', is still there, because something kept it open for the {_environment.HeldRecordPatience.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture)} s this call waited. A program that reads the record does that. Its browser is closed, and everything that is not listed above is gone."
                + $"\nCall {SessionToolSurface.Destroy} on '{location.FullPath}' again once no other program has the record open: that call removes the rest. Until then {SessionToolSurface.List} still shows the session.",
                IsError: true);
        }

        await _index.ForgetAsync(location).ConfigureAwait(false);
        SessionToolLog.Destroyed(_logger, location.FullPath, failures.Count);
        Volatile.Read(ref _destroyed)?.Invoke(location);

        var summary =
            $"Destroyed the session at '{location.FullPath}' ({Megabytes(size)}). Its purpose was: {record.Purpose}\nYou said it was being destroyed because: {why}";

        // ⚠️ THE SURVIVOR ARM IS `IsError: true`, CHANGED 2026-08-19 (previously
        // `IsError: false`, defended as "a destroy that removed a
        // nine-thousand-file profile and could not remove eleven locked files
        // has done what it was asked"). That defence still stands and is not
        // what moved: the maintainer's call is that a call which did not
        // entirely do the thing it is named for must not be indistinguishable,
        // to a model scanning result shapes, from one that did.
        //
        // The objection this was taken over is recorded in internals/QUESTIONS.md §11 --
        // an error invites a retry, and a retry finds no session and refuses,
        // which is a worse message than the truthful one. The refinement that
        // answers it is the text below: it says the session IS destroyed, says
        // in as many words not to call this tool again, and says what to do
        // instead. A model that reads it cannot reach the retry the objection
        // predicted.
        //
        // INLINE, NOT IN `SessionErrors`, deliberately, and the
        // directory's own AGENTS.md is why the question comes up: refusals live
        // in the catalogue. This is not a refusal. Nothing was declined, the
        // work was done, and what is returned is a report composed out of the
        // summary, the tally and the listing -- three things a catalogue row
        // cannot hold.
        return failures.Count is 0
            ? new ToolOutcome(summary, IsError: false)
            : new ToolOutcome(
                $"{summary}\n\nBUT {failures.Count.ToString(CultureInfo.InvariantCulture)} {SurvivorsHeading}\n"
                + Listing(failures)
                + "\n\nThe session itself IS destroyed: its record is gone and BrowserAI's index has forgotten it, so what is listed above is residue on disk, not a session."
                + $"\nDo NOT call {SessionToolSurface.Destroy} on '{location.FullPath}' again -- there is no session there for it to destroy, and it will refuse."
                + "\nWhat is left is outside BrowserAI: wait for whatever still holds those files to exit and then delete them yourself, or leave them. Nothing in BrowserAI reads them again.",
                IsError: true);
    }

    /// <summary>
    /// The last pass of a destroy, made again for as long as something has one of BrowserAI's
    /// own files in the session open.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-12-28, for a look at the same moment</b> (previously one pass, whose
    /// refusals were the answer). A look takes no lock, and SQLite opens the record and the two
    /// files beside it without sharing their deletion, so while a <c>browserai_catch_up</c>, a
    /// listing or another BrowserAI reads the record, or a look writes its row, Windows refuses
    /// to delete the three. Each of them has the record open for milliseconds, and the destroy
    /// that met one left the folder with the record in it. A look that writes while the record
    /// is being deleted also makes the two files beside it again, and SQLite removes them when
    /// that look closes (<c>internals/kb/windows/processes.md</c>, measured 2026-12-28).
    /// </para>
    /// <para>
    /// <b>Only BrowserAI's own files are waited for.</b> A file of the browser's that will not
    /// go is named in the answer after one pass, as it was: nothing says when a browser lets go
    /// of its profile, and without the record what is left is no session. The wait is the one
    /// <c>FileSystemThread.ReplaceFileAsync</c> makes for a holder of a file it replaces, the
    /// maintainer's 157 a, with the same budget and pauses.
    /// </para>
    /// </remarks>
    /// <param name="location">The session directory, which the caller has let go of inside its gate.</param>
    /// <param name="failures">What the last of the passes could not remove.</param>
    /// <param name="patience">How long to go on.</param>
    /// <returns>Whether the session's record is still there.</returns>
    private static async Task<bool> RemoveWithItsRecordAsync(SessionPath location, List<string> failures, TimeSpan patience)
    {
        string[] ours = [SessionLayout.LockFileName, SessionLayout.DataFileName, .. SessionLayout.DataCompanionFileNames];

        var clock = Stopwatch.StartNew();
        var delay = SessionTimes.RenameRetryFirstDelayMilliseconds;

        while (true)
        {
            failures.Clear();
            await TreeDelete.RemoveAsync(location.FullPath, failures).ConfigureAwait(false);

            if (!ours.Any(name => File.Exists(Path.Combine(location.FullPath, name))) || clock.Elapsed >= patience)
            {
                return File.Exists(location.DataFile);
            }

            await Task.Delay(delay).ConfigureAwait(false);
            delay = Math.Min(delay * 2, SessionTimes.RenameRetryLongestDelayMilliseconds);
        }
    }

    /// <summary>What to look for when a session's record takes no more writes.</summary>
    private const string WhatStopsARecord =
        "The volume is full, the directory has become read-only, or the record has been damaged, and no call on this session will work until that is fixed.";

    /// <summary>
    /// Writes an open session's new purpose behind the entry of the call that gives it, or says
    /// why it could not.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> The entry is written first, so when the purpose is refused the
    /// call is in the log. The answer then said that the call's own entry could not be written.
    /// <b>An answer and not a refusal</b>, because half of what was asked is in the record, so
    /// it is here and not in <c>SessionErrors</c>.
    /// </remarks>
    /// <param name="live">The session.</param>
    /// <param name="row">The call's entry, which is settled as failed when this is refused.</param>
    /// <param name="purpose">The new purpose.</param>
    /// <returns>The answer, or <see langword="null"/> when the purpose was written.</returns>
    private static async Task<string?> PurposeRefusedAsync(LiveSession live, long row, string purpose)
    {
        try
        {
            await live.Lock.AppendPurposeAsync(purpose).ConfigureAwait(false);

            return null;
        }
        catch (SqliteException refused)
        {
            var told = $"The purpose of '{live.Location.FullPath}' was NOT changed. It is still: {live.Lock.Record.Purpose}\n"
                + $"This call is in the session's log, but the new purpose could not be written to '{live.Location.DataFile}' ({refused.Message}). {WhatStopsARecord}";

            await live.Lock.SettleAsync(row, SessionStore.Failed, Encoding.UTF8.GetBytes(told)).ConfigureAwait(false);

            return told;
        }
    }

    private async Task<ToolOutcome> ChangePurposeAsync(CallerConnection connection, JsonObject? arguments)
    {
        var location = Resolve(Required(arguments, "session"), "session");
        var purpose = RecordText.Sanitise(Required(arguments, "purpose"));
        var why = Why(arguments, SessionToolSurface.ChangePurpose);

        // Q366 b: the claim a destroy asks, for the same reason.
        if (_live.TryGetValue(location.Key, out var named))
        {
            switch (named.Claim(connection, out var holder))
            {
                case SessionClaim.HeldElsewhere:
                    return new ToolOutcome(
                        SessionErrors.SessionDrivenByAnotherClient(SessionToolSurface.ChangePurpose, location.FullPath, holder!.Conversation()),
                        IsError: true);

                case SessionClaim.Releasing:
                    await named.Released.ConfigureAwait(false);
                    break;

                default:
                    break;
            }
        }

        if (_live.TryGetValue(location.Key, out var live))
        {
            var previous = live.Lock.Record.Purpose;

            // ⚠️ THE ROW FIRST AND THE STATEMENT SECOND, and the ordering is the
            // one property this used to buy with a single rewrite. Both are
            // appends now, so there is no "one write" to make them atomic in --
            // and a reader that lands between them finds a purpose change whose
            // explanation has ALREADY arrived, which is the harmless order. The
            // reverse would show a purpose nothing accounts for.
            var row = await live.Lock.AppendAsync(SessionToolSurface.ChangePurpose, why).ConfigureAwait(false);

            if (await PurposeRefusedAsync(live, row, purpose).ConfigureAwait(false) is { } unchanged)
            {
                return new ToolOutcome(unchanged, IsError: true);
            }

            await live.Lock.SettleAsync(row, SessionStore.Successful, failure: null).ConfigureAwait(false);

            SessionToolLog.Why(live.Logger, SessionToolSurface.ChangePurpose, why);
            SessionToolLog.PurposeChanged(_logger, location.FullPath, previous, purpose);

            return new ToolOutcome($"Purpose of '{location.FullPath}' is now: {purpose}\nIt was: {previous}", IsError: false);
        }

        var recorded = await SessionLock.ReadRecordAsync(location).ConfigureAwait(false)
            ?? throw new SessionToolException(
                $"'{location.FullPath}' has no '{SessionLayout.DataFileName}', so it is not a BrowserAI session and has no purpose to set. Nothing was changed.");

        SessionLockResult taken;

        try
        {
            taken = await SessionLock.TryAcquireAsync(
                location,
                new SessionLockRequest
                {
                    Browser = recorded.Browser,
                    Purpose = purpose,
                    Entry = new SessionCall(SessionToolSurface.ChangePurpose, why),
                },
                _logger).ConfigureAwait(false);
        }
        catch (SqliteException refused)
        {
            // The new purpose goes in as the directory is taken and the call's entry after it,
            // and a take that fails before that is an answer and no exception.
            return new ToolOutcome(
                $"Purpose of '{location.FullPath}' is now: {purpose}\nIt was: {recorded.Purpose}\n"
                + $"But this call's entry could not be written to '{location.DataFile}' ({refused.Message}), so the session's log does not show the change or why it was made. {WhatStopsARecord}",
                IsError: true);
        }

        if (taken.Acquired is not { } held)
        {
            return new ToolOutcome($"The purpose of '{location.FullPath}' was not changed. {taken.Message}", IsError: true);
        }

        held.ScopeTheCallersRecords();
        await held.SettleOpeningAsync(SessionStore.Successful, failure: null).ConfigureAwait(false);
        await held.DisposeAsync().ConfigureAwait(false);

        // THE PROCESS LOG, because a closed session has no logging stack of its
        // own -- SessionLogging is created by OpenAsync and disposed when the
        // session is torn down. The line carries the directory for that reason:
        // it lands in a machine-wide file beside every other session's, where a
        // scoped logger would not have needed saying.
        SessionToolLog.WhyForClosedSession(_logger, SessionToolSurface.ChangePurpose, location.FullPath, why);
        SessionToolLog.PurposeChanged(_logger, location.FullPath, recorded.Purpose, purpose);

        return new ToolOutcome(
            $"Purpose of '{location.FullPath}' is now: {purpose}\nIt was: {recorded.Purpose}\nThe session was not running, so it was updated in place and left closed.",
            IsError: false);
    }

    /// <summary>
    /// The sixth authored tool: delete one shared browser tree and download it
    /// again, or refuse and say what is using it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Changed 2026-08-19 at Firefox support (previously no arguments at
    /// all -- "there is nothing to name: the install is shared by every session
    /// on this machine").</b> <b>The stated reason expired and was not
    /// overruled.</b> With one family provisioned there was genuinely nothing to
    /// name; with <see cref="ProvisionedBrowsers.Families"/> holding two there
    /// are two trees, two revisions and two mutexes, and the caller's broken
    /// browser is exactly one of them. So the tool now takes one
    /// <b>required</b> argument. The other two candidates were weighed and
    /// rejected:
    /// </para>
    /// <list type="bullet">
    /// <item>
    /// <b>Reinstall both trees.</b> Keeps the no-arguments property, and makes
    /// the blast radius worse in the one situation the tool exists for: a
    /// caller with a broken Firefox pays 331 MB, loses a working Chromium for
    /// the length of its own re-download, and if the network fails mid-way ends
    /// the call with two broken browsers instead of one. A repair tool must not
    /// be able to break something that was working.
    /// </item>
    /// <item>
    /// <b>Optional, defaulting to Chromium.</b> The worst of the three: a caller
    /// whose Firefox is broken calls it, Chromium is deleted and re-downloaded,
    /// and the answer says a reinstall succeeded. Success-shaped, nothing fixed
    /// -- the failure class the whole product is written against.
    /// </item>
    /// </list>
    /// <para>
    /// <b>Required and not optional-with-no-default.</b> <i>Corrected
    /// 2026-08-20 (previously "following <c>mode</c> on <c>init</c> ... the
    /// precedent already settled in this file").</i> That precedent went with
    /// session modes; the rule it stated survives on its own, which is that an
    /// argument whose omission cannot be answered honestly is required. The
    /// caller always knows which family: the refusal that sent them here names
    /// it, <c>browserai.data</c> records it, and <c>browserai_list</c> prints it per
    /// session.
    /// </para>
    /// <para>
    /// <b>Naming the family narrows the refusal as well as the delete.</b> The
    /// running-process check was always per-directory; with the family named it
    /// is per-family in effect too, so an open Chromium session no longer blocks
    /// a Firefox reinstall. Nothing was relaxed to achieve that -- the check asks
    /// the same question of a smaller tree.
    /// </para>
    /// <para>
    /// <b>It refuses and does not coordinate, and that is the design and
    /// not a limitation.</b> A browser install is shared by every session on the
    /// machine that uses that family, so "make this safe" would mean terminating
    /// browsers other agents are driving. There is deliberately no force
    /// argument: force here has exactly one meaning and it is the wrong one.
    /// </para>
    /// <para>
    /// <b><c>ffmpeg</c> and <c>winldd</c> are shared by both families and are
    /// deliberately not touched.</b> Both installs fetch them into the same
    /// browsers root under their own revision directories, each with its own
    /// completion marker, so a family's reinstall deletes
    /// <c>chromium-&lt;rev&gt;</c> or <c>firefox-&lt;rev&gt;</c> and nothing
    /// else. A corrupt <c>ffmpeg</c> is therefore <i>not</i> repairable through
    /// this tool by either family -- recorded as a limitation and not
    /// discovered as one.
    /// </para>
    /// <para>
    /// <b>Download-beside-and-swap does not work on Windows</b>, which is what
    /// makes the refusal load-bearing and not merely polite: a directory
    /// holding open executables cannot be renamed, so there is no arrangement in
    /// which the old tree keeps serving while a new one is fetched. The window
    /// with no browser installed is unavoidable and is stated.
    /// </para>
    /// <para>
    /// ⚠️ <b>Corrected 2026-08-19 (previously "The check here answers 'is
    /// anything RUNNING FROM the tree', and that is half the question ... a session
    /// that opened a browser between the check and the delete makes the delete
    /// fail on an open executable, so THAT race produces a refusal with evidence
    ///, not a corrupted tree").</b> The second half was too generous. A
    /// browser opened in that window fails the delete <i>on Windows</i>, which is
    /// true and is not the whole race: the peer's session is <b>created</b> in
    /// that window too, and a session whose tree was deleted from under it is not
    /// a failed delete, it is a live session pointing at nothing. The answer is
    /// the machine-wide claim this method now takes first -- see
    /// <see cref="MaintenanceLock"/> -- which stops the peer's <c>init</c> instead
    /// of losing a race with it.
    /// </para>
    /// <para>
    /// <b>And the session gate is now unconditional.</b> It used to be asked only
    /// when a process was already running out of the tree, so a session that was
    /// open with its browser not currently launched let the delete through. The
    /// maintainer's decision of 2026-08-19: <i>"No reinstall if there is any
    /// session running system wide. Including any reinstall sessions."</i> See
    /// <see cref="WhoHoldsTheRootAsync"/>. ⚠️ <i>Added 2026-12-28 by addition, his 267</i>: what
    /// ends by itself is waited for and not refused, which is another reinstall, an install that
    /// is running and the browser of a session that was closed. An open session is refused for,
    /// as before.
    /// </para>
    /// <para>
    /// ⚠️ <b>Corrected 2026-08-18 (previously "No extra lock is taken around the
    /// check-then-delete, and the reason is that the delete is itself the guard ...
    /// Taking the provisioning mutex here instead would deadlock against the
    /// installer, which takes it on its own thread").</b> Both halves were wrong.
    /// The delete guards against running <b>executables</b> and the case that
    /// corrupts is a <b>writer</b>: a concurrent installer is <c>node.exe</c> out
    /// of the payload, extracting <i>into</i> the tree, which
    /// <see cref="BrowserProcesses.RunningFrom"/> cannot see at all. And a
    /// different thread taking a mutex is a wait, not a deadlock -- the
    /// real obstacle was thread affinity in an <c>async</c> method, which
    /// <c>BrowserProvisioner.ReinstallAsync</c> now solves the same way
    /// <c>BrowserProvisioner.Start</c> always did. <b>The second question is
    /// asked there, under the provisioning mutex</b>, because that is where the
    /// answer can be held across the delete.
    /// </para>
    /// </remarks>
    private async Task<ToolOutcome> ReinstallBrowserAsync(CallInHand call, JsonObject? arguments, CancellationToken cancellationToken)
    {
        var target = Browser(arguments, "browser", fallback: null, ProvisionedBrowsers.ReinstallTargets);
        var root = _environment.Paths.BrowsersDirectory;
        BrowsersHeldBy? toldOf = null;
        long? unknownSince = null;

        try
        {
            while (true)
            {
                // ⚠️ FIRST, AND HELD FOR THE WHOLE REINSTALL. This is the WRITER half of the
                // machine-wide reader/writer claim on the browsers root, and it is the
                // whole gate: every open session holds the same file shared, so this
                // open is refused by the kernel while any of them lives -- of any
                // family, in any process, on this machine. Everything below -- the
                // process census, the recursive delete and the download -- happens
                // inside it, so a peer's `browserai_init` cannot launch a browser into a
                // tree this call is part way through deleting.
                //
                // The ordering is the deadlock argument: this is the OUTERMOST lock and
                // the provisioning mutexes are taken under it, never the other way
                // round. See MaintenanceLock's remarks.
                var claim = await MaintenanceLock.TryTakeExclusiveAsync(root, target).ConfigureAwait(false);
                BrowsersHeldBy? heldBy = BrowsersHeldBy.AnInstall;

                using (var maintenance = claim.Lock)
                {
                    if (maintenance is null)
                    {
                        (var refusal, heldBy) = await WhoHoldsTheRootAsync(claim.Denial, claim.Detail).ConfigureAwait(false);

                        if (refusal is not null)
                        {
                            return new ToolOutcome(refusal, IsError: true);
                        }
                    }
                    else if (await (ProvisionedBrowsers.IsShared(target)
                        ? ReinstallSharedAsync(call, cancellationToken)
                        : ReinstallFamilyAsync(call, target, cancellationToken)).ConfigureAwait(false) is { } outcome)
                    {
                        return outcome;
                    }
                }

                // ⚠️ WHAT ENDS BY ITSELF IS WAITED FOR, since 2026-12-28, the maintainer's 267
                // (previously each of the three was a refusal that asked for the same call
                // again). Without the claim, so nothing is kept from starting by a call that
                // only waits.
                if (heldBy is { } by)
                {
                    unknownSince = null;
                    call.WaitsFor(SessionErrors.WaitsForTheBrowsers(SessionToolSurface.ReinstallBrowser, by, await HowFarItIsAsync(by).ConfigureAwait(false)));

                    if (toldOf != by)
                    {
                        var what = await WhatHoldsThemAsync(by).ConfigureAwait(false);

                        toldOf = by;
                        SessionToolLog.WaitsForTheBrowsers(_logger, SessionToolSurface.ReinstallBrowser, what);
                    }
                }
                else
                {
                    // A session that is just being opened or closed, most often, which the next
                    // look finds or does not meet any more. Never waited for without an end.
                    unknownSince ??= _environment.Clock.GetTimestamp();

                    if (_environment.Clock.GetElapsedTime(unknownSince.Value) >= SessionTimes.BrowserCloseCap)
                    {
                        return new ToolOutcome(
                            $"{SessionToolSurface.ReinstallBrowser} was not run and nothing was changed: something has '{MaintenanceLock.PathIn(root)}' open, and it is neither a reinstall nor a session BrowserAI knows of. "
                            + $"Every session that is open in any conversation has to be closed first, and when that does not help, the person has to find the program that has the file open. Then call {SessionToolSurface.ReinstallBrowser} again.",
                            IsError: true);
                    }
                }

                if (!await StillThereAfterAMomentAsync(call, cancellationToken).ConfigureAwait(false))
                {
                    return new ToolOutcome(SessionErrors.TheClientWentWhileTheCallWaited(SessionToolSurface.ReinstallBrowser), IsError: true);
                }
            }
        }
        finally
        {
            call.WaitsFor(null);
        }
    }

    /// <summary>The refusal every tool earns that needs this machine's browsers root and cannot open its claim.</summary>
    /// <remarks>
    /// ⚠️ <b>The kernel's answer picks between this and a wait</b>, since 2026-08-24: an ACL
    /// denial, a full volume and a path that is too long are not a reinstall that ends. A sharing
    /// violation on this open really is contention, by the exclusion arithmetic in
    /// <see cref="MaintenanceLock"/>'s remarks.
    /// </remarks>
    /// <param name="tool">The tool being refused.</param>
    /// <param name="detail">Windows' own message.</param>
    /// <returns>The refusal.</returns>
    private ToolOutcome TheRootCouldNotBeOpened(string tool, string detail) =>
        new(SessionErrors.TheBrowsersRootCouldNotBeClaimed(tool, _environment.Paths.BrowsersDirectory, detail), IsError: true);

    /// <summary>
    /// Waits until no reinstall holds this machine's browsers, and then makes the call from
    /// its start.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The maintainer's 267, 2026-12-28</b>: what BrowserAI can wait for itself, it waits for
    /// inside the call. <i>Previously an <c>init</c> and a resume that met a reinstall were
    /// refused, with "Call the same tool again once it lands".</i> The call answers
    /// <c>still_running</c> within 45 seconds and says how far the reinstall is.
    /// </para>
    /// <para>
    /// <b>The take IS the check.</b> An open that a reinstall's exclusive handle refuses is the
    /// shared open a session needs anyway. It is let go again before the call starts anew,
    /// because the call takes it itself, and one that meets the next reinstall waits for that.
    /// </para>
    /// </remarks>
    /// <param name="call">The call.</param>
    /// <param name="tool">Its tool.</param>
    /// <param name="again">The call, from its start.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>The call's own answer, or why it was not made.</returns>
    private async Task<ToolOutcome> OnceTheReinstallIsOverAsync(CallInHand call, string tool, Func<Task<ToolOutcome>> again, CancellationToken cancellationToken)
    {
        var logged = false;

        try
        {
            do
            {
                var shared = await MaintenanceLock.TakeSharedAsync(_environment.Paths.BrowsersDirectory).ConfigureAwait(false);
                var isOver = shared.Lock is not null;

                shared.Lock?.Dispose();

                if (isOver)
                {
                    call.WaitsFor(null);
                    return await again().ConfigureAwait(false);
                }

                if (shared.Denial is MaintenanceDenial.Unreachable)
                {
                    return TheRootCouldNotBeOpened(tool, shared.Detail);
                }

                call.WaitsFor(SessionErrors.WaitsForTheBrowsers(tool, BrowsersHeldBy.AReinstall, await HowFarItIsAsync(BrowsersHeldBy.AReinstall).ConfigureAwait(false)));

                if (!logged)
                {
                    var what = await WhatHoldsThemAsync(BrowsersHeldBy.AReinstall).ConfigureAwait(false);

                    logged = true;
                    SessionToolLog.WaitsForTheBrowsers(_logger, tool, what);
                }
            }
            while (await StillThereAfterAMomentAsync(call, cancellationToken).ConfigureAwait(false));
        }
        finally
        {
            call.WaitsFor(null);
        }

        return new ToolOutcome(SessionErrors.TheClientWentWhileTheCallWaited(tool), IsError: true);
    }

    /// <summary>Waits until the next look at what a call waits for.</summary>
    /// <param name="call">The call.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>Whether its client is still there.</returns>
    private async Task<bool> StillThereAfterAMomentAsync(CallInHand call, CancellationToken cancellationToken)
    {
        _ = await Task.WhenAny(Task.Delay(SessionTimes.ProvisioningPoll, _environment.Clock, cancellationToken), call.Connection.Gone).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        return call.Connection.IsOpen;
    }

    /// <summary>How far a reinstall is that a call waits for; nothing else is measured.</summary>
    /// <param name="by">What it waits for.</param>
    /// <returns>The reading, or <see langword="null"/>.</returns>
    private async Task<MaintenanceProgress?> HowFarItIsAsync(BrowsersHeldBy by) =>
        by is BrowsersHeldBy.AReinstall ? await MaintenanceLock.ProgressOfAsync(_environment.Paths.BrowsersDirectory).ConfigureAwait(false) : null;

    /// <summary>What a call waits for, for the log.</summary>
    /// <param name="by">What it waits for.</param>
    /// <returns>Half a sentence.</returns>
    private async Task<string> WhatHoldsThemAsync(BrowsersHeldBy by) => by switch
    {
        BrowsersHeldBy.AReinstall => $"a reinstall holds them, and their claim says: {await MaintenanceLock.DescribeAsync(_environment.Paths.BrowsersDirectory).ConfigureAwait(false)}",
        BrowsersHeldBy.AnInstall => "a download is running",
        _ => "the browser of a closed session is still ending",
    };

    /// <summary>
    /// What a reinstall that could not take the exclusive claim does about it: the refusal, or
    /// what it waits for.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>The kernel decides, and this only says which of the causes it
    /// was -- a correction of 2026-08-20 (previously a census that decided).</b>
    /// The gate used to be a census that counted sessions and
    /// refused on the count; it is now the exclusive open itself, which is
    /// refused while any session holds the same file shared. That is strictly
    /// stronger: a session whose index entry is missing, or whose process this
    /// one cannot see, still holds a handle.
    /// </para>
    /// <para>
    /// ⚠️ <b>Another reinstall is asked of the kernel as well, since 2026-12-28</b> (previously
    /// "if the census finds none, another reinstall has it"). A reinstall can only hold the
    /// claim exclusively when no session holds it shared, so a shared open that is refused means
    /// a reinstall, and one that is given means that something else has it: a session, or one
    /// whose closed browser is still ending, or something BrowserAI has no name for, which a call
    /// may not wait for without an end.
    /// </para>
    /// <para>
    /// ⚠️ <i>Corrected 2026-08-24</i>: <b>the claim can also be one that could not be opened at
    /// all</b>, which is asked first. A census of zero over a file nothing could open used to
    /// conclude that another reinstall was running on a machine where none was.
    /// </para>
    /// <para>
    /// ⚠️ <b>The family filter is gone, and the maintainer removed it on purpose:
    /// <i>"No matter the browser type."</i></b> <see cref="LiveSessionsAsync"/> used to
    /// take a family and list only sessions of it, because only a Chromium
    /// session can hold an executable out of the Chromium tree. That reasoning is
    /// still true and no longer relevant: the claim is one file at the root of the
    /// browsers directory and knows nothing about families, so a live Firefox
    /// session refuses a Chromium reinstall. Listing only the matching family
    /// would now name none of the sessions the caller has to close.
    /// </para>
    /// <para>
    /// <b>There is no drain and no intent marker, and writer starvation is
    /// accepted</b> -- the maintainer's words: <i>"it should not start a
    /// drain/preventstart process of sorts. Keep it simple. Let the user solve the
    /// open sessions block."</i> So an open session is refused for and never waited for: when
    /// it closes is somebody's choice and not something that comes by itself.
    /// </para>
    /// <para>
    /// ⚠️ <b>A close frees the claim, since 2026-12-28</b>
    /// (<see cref="LiveSession.EndTheChildAndLetTheBrowsersGoAsync"/>), so the refusal asks
    /// for that and for nothing more. <i>Corrected that day (previously "A session lets its
    /// claim go in its teardown and nowhere else", for which the refusal named a destroy, or
    /// the end of the conversation).</i>
    /// </para>
    /// </remarks>
    /// <param name="denial">What the kernel said.</param>
    /// <param name="detail">Windows' own message, for a claim that could not be opened.</param>
    /// <returns>The whole refusal, or what to wait for, or neither when what holds the claim has no name.</returns>
    private async Task<(string? Refusal, BrowsersHeldBy? WaitsFor)> WhoHoldsTheRootAsync(MaintenanceDenial denial, string detail)
    {
        var root = _environment.Paths.BrowsersDirectory;

        if (denial is MaintenanceDenial.Unreachable)
        {
            return (SessionErrors.TheBrowsersRootCouldNotBeClaimed(SessionToolSurface.ReinstallBrowser, root, detail), null);
        }

        // "Including any reinstall sessions." -- the maintainer. Let go at once: it is asked
        // and not used.
        var shared = await MaintenanceLock.TakeSharedAsync(root).ConfigureAwait(false);
        var noReinstall = shared.Lock is not null;

        shared.Lock?.Dispose();

        if (!noReinstall)
        {
            return (null, BrowsersHeldBy.AReinstall);
        }

        var claimants = await LiveSessionsAsync().ConfigureAwait(false);

        if (claimants.Count is not 0)
        {
            return (
                $"{SessionToolSurface.ReinstallBrowser} was not run: it needs this machine's browsers root to itself, and {claimants.Count.ToString(CultureInfo.InvariantCulture)} session(s) are holding it:\n"
                + Listing(claimants)
                + "\nNothing was changed and nothing was terminated. "
                + "A session of either browser holds these installs until its browser is closed. "
                + $"Call {SessionToolSurface.Close} on each of them: it keeps the session, and {SessionToolSurface.Resume} opens it again afterwards. One that another conversation is driving can be closed only there, or by the person. Then call {SessionToolSurface.ReinstallBrowser} again. "
                + "There is no force option, because it would end browsers other agents are driving.",
                null);
        }

        // Closed, and it gives its claim up as soon as its browser has ended.
        return (null, _live.Values.Any(static session => session.BrowsersClaim.IsHeld) ? BrowsersHeldBy.AClosingBrowser : null);
    }

    /// <summary>
    /// <c>browserai_reinstall_browser</c> against <c>ffmpeg</c> and
    /// <c>winldd</c>, which both families use.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>THE REFUSAL IS DELIBERATELY WIDER THAN THE FAMILY PATH'S, AND THIS
    /// IS THE DECISION.</b> A family reinstall is gated on <i>a process running
    /// out of that tree</i>, and for a family that question and <i>a session is
    /// driving this browser</i> are the same question: <c>chrome.exe</c> lives
    /// for the session's life and holds its own image open, so the gate reads as
    /// "somebody is using this" and Windows refuses to unlink an open image as a
    /// second line of defence.
    /// </para>
    /// <para>
    /// <b>For the shared components the two questions come apart.</b>
    /// <c>ffmpeg-win64.exe</c> exists only while a recording is running and
    /// <c>PrintDeps.exe</c> only during dependency validation at launch -- so a
    /// process-only gate answers <i>nothing is using it</i> on a machine with ten
    /// live sessions, any of which starts the codec the instant a
    /// <c>video</c> artifact is asked for, and the tree is then being deleted
    /// underneath it. The consequence is not symmetric either: deleting a family
    /// tree under a live browser is refused by the filesystem, and deleting
    /// <c>ffmpeg-&lt;rev&gt;</c> while nothing happens to be running out of it
    /// succeeds.
    /// </para>
    /// <para>
    /// <b>So this refuses while ANY session is open, of EITHER family</b>, and
    /// still reports a process running out of either tree that no session
    /// accounts for. The direction of the trade is chosen on what each mistake
    /// costs: a refusal that says <i>close your sessions</i> is recoverable in a
    /// turn, and a shared tree corrupted <i>by the operation that exists to
    /// repair it</i> is the failure this whole value was added to fix.
    /// </para>
    /// <para>
    /// ⚠️ <b>The family path caught up on 2026-08-19 and the gap between them
    /// narrowed to one thing: WHICH sessions count.</b> Both now refuse on an
    /// open session unconditionally; this one counts every family and a family
    /// reinstall counts its own. What was described above as "stricter" is now
    /// only <i>wider</i>. ⚠️ <i>Corrected 2026-12-28 by addition</i>: nothing is left of
    /// the gap. Since the claim of 2026-08-20 knows no family, an open session of either
    /// one refuses each of the three.
    /// </para>
    /// <para>
    /// <b>Still no force flag</b>, for the same reason the family path has none.
    /// </para>
    /// </remarks>
    /// <param name="call">The call, whose wait is over when the delete begins.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>What to tell the caller, or <see langword="null"/> when an install is running and nothing was done.</returns>
    private async Task<ToolOutcome?> ReinstallSharedAsync(CallInHand call, CancellationToken cancellationToken)
    {
        var directories = await _environment.Provisioner.SharedComponentDirectoriesAsync().ConfigureAwait(false);
        var named = string.Join("' and '", directories);
        var running = new List<RunningImage>();

        // ⚠️ NO SESSION GATE HERE ANY MORE, and its absence is the design and
        // not a deletion. The caller could not have reached this method with a
        // session open anywhere on the machine: `ReinstallBrowserAsync` holds the
        // browsers root EXCLUSIVELY, and every live session holds the same file
        // shared. What used to be a census this method ran is now the kernel's
        // answer to one open, taken before this method was called.
        foreach (var directory in directories)
        {
            try
            {
                running.AddRange(BrowserProcesses.RunningFrom(directory));
            }
            catch (Win32Exception failure)
            {
                return new ToolOutcome(
                    $"{SessionToolSurface.ReinstallBrowser} was not run: BrowserAI could not enumerate processes to check whether anything is still using '{directory}' ({failure.Message}). Nothing was changed. "
                    + "It refuses instead of guessing, because deleting a tree that something is running from leaves a directory that is neither the old install nor the new one.",
                    IsError: true);
            }
        }

        if (running.Count is not 0)
        {
            // Live processes out of a shared tree that no session accounts for.
            // Reported by full path, never terminated.
            return new ToolOutcome(
                SessionErrors.UnattributableBrowserRunning(
                    SessionToolSurface.ReinstallBrowser,
                    named,
                    [.. running.Select(entry => (entry.ProcessId, entry.ImagePath))]),
                IsError: true);
        }

        var outcome = await _environment.Provisioner.ReinstallSharedAsync(() => call.WaitsFor(null), cancellationToken).ConfigureAwait(false);

        return outcome.Deleted ? AnswerFor(ProvisionedBrowsers.Shared, outcome) : null;
    }

    private async Task<ToolOutcome?> ReinstallFamilyAsync(CallInHand call, string browser, CancellationToken cancellationToken)
    {
        var directory = await _environment.Provisioner.DirectoryForAsync(browser).ConfigureAwait(false);

        // ⚠️ NO SESSION GATE HERE ANY MORE -- see ReinstallSharedAsync for the
        // same note. It is the exclusive claim on the browsers root, taken
        // before this method was called, and it does not distinguish families:
        // a live Firefox session refuses a Chromium reinstall.
        //
        // Every process running an executable out of the tree about to be
        // deleted, found by full image path and never by image name.
        IReadOnlyList<RunningImage> running;

        try
        {
            running = BrowserProcesses.RunningFrom(directory);
        }
        catch (Win32Exception failure)
        {
            return new ToolOutcome(
                $"{SessionToolSurface.ReinstallBrowser} was not run: BrowserAI could not enumerate processes to check whether a browser is still using '{directory}' ({failure.Message}). Nothing was changed. "
                + "It refuses instead of guessing, because deleting a browser tree that something is running from leaves a directory that is neither the old install nor the new one.",
                IsError: true);
        }

        if (running.Count is not 0)
        {
            // Live browsers, and no session anywhere accounts for them -- the
            // gate above already answered the case where one does. §H.4 row 13:
            // reported, never terminated.
            return new ToolOutcome(
                SessionErrors.UnattributableBrowserRunning(
                    SessionToolSurface.ReinstallBrowser,
                    directory,
                    [.. running.Select(entry => (entry.ProcessId, entry.ImagePath))]),
                IsError: true);
        }

        var outcome = await _environment.Provisioner.ReinstallAsync(browser, () => call.WaitsFor(null), cancellationToken).ConfigureAwait(false);

        return outcome.Deleted ? AnswerFor(browser, outcome) : null;
    }

    /// <summary>
    /// The answer both reinstall paths compose, which is the same sentence set
    /// over one tree or two.
    /// </summary>
    /// <param name="target">What the caller named.</param>
    /// <param name="outcome">What happened. Every sentence here asserts a delete, so one that deleted nothing does not come here.</param>
    /// <returns>What to tell the caller.</returns>
    private static ToolOutcome AnswerFor(string target, ReinstallOutcome outcome)
    {
        var removed = outcome.RemovedBytes < 0
            ? "an amount that could not be measured"
            : Megabytes(outcome.RemovedBytes);

        if (outcome.Failures.Count is not 0)
        {
            return new ToolOutcome(
                $"'{outcome.Named}' was only partly removed, so nothing was downloaded on top of it and the {target} install is now incomplete. {outcome.Failures.Count.ToString(CultureInfo.InvariantCulture)} item(s) survived:\n"
                + Listing(outcome.Failures)
                + $"\nSomething still has those files open. Once it has exited, call {SessionToolSurface.ReinstallBrowser} again -- it will delete what is left and download a complete tree.",
                IsError: true);
        }

        return outcome.Status.State is ProvisioningState.Installed
            ? new ToolOutcome(
                $"Re-provisioned {target}. '{outcome.Named}' was deleted ({removed}) and downloaded again. {outcome.Status.Detail}",
                IsError: false)
            : new ToolOutcome(
                $"'{outcome.Named}' was deleted ({removed}) and the download that should have replaced it did not complete, so there is no {target} installed now. {outcome.Status.Detail} "
                + $"Call {SessionToolSurface.ReinstallBrowser} again once the cause is fixed; {SessionToolSurface.Init} also starts a download and returns immediately.",
                IsError: true);
    }

    /// <summary>
    /// Every session open on this machine, as lines a refusal can name.
    /// </summary>
    /// <remarks>
    /// <b>Two sources, because neither alone is "anywhere".</b> The sessions this
    /// process is driving are known directly; sessions driven by <i>another</i>
    /// BrowserAI are found through the index, whose entries are followed to a
    /// <c>browserai.lock</c> whose holder is checked with
    /// <see cref="ProcessLiveness.IsAlive"/> -- pid and creation time together,
    /// never a pid alone, because Windows reuses pids and a reclaim keyed on one
    /// eventually reads a stranger as the holder.
    /// <para>
    /// ⚠️ <b>The family filter is gone, removed 2026-08-20 at the maintainer's
    /// decision</b> *(previously "Filtered by family since 2026-08-19, and the
    /// filter is what makes the refusal actionable ... listing a live Chromium
    /// session beside a blocked Firefox reinstall would tell the caller to close
    /// the wrong browser")*. His words were <i>"any init or resume should take a
    /// system level lock. No matter the browser type"</i>, and the lock is one
    /// file at the root of the browsers directory that knows nothing about
    /// families -- so a live Firefox session really does refuse a Chromium
    /// reinstall, and listing only the matching family would name none of the
    /// sessions the caller has to close. The old reasoning was not wrong and is
    /// no longer the question: it was about which sessions can hold an
    /// <i>executable</i> out of a tree, and the gate is no longer about
    /// executables.
    /// </para>
    /// <para>
    /// <b>This list explains a refusal; it never decides one.</b> The kernel
    /// decides, on the exclusive open. So a session this walk cannot see -- an
    /// index entry that was swept, a record that will not parse -- costs the
    /// refusal a line instead of costing the machine a guarantee.
    /// </para>
    /// </remarks>
    /// <returns>
    /// One line per open session, of any family. A closed one whose browser is still ending is
    /// not among them: that ends by itself, and a reinstall waits for it.
    /// </returns>
    private async Task<List<string>> LiveSessionsAsync()
    {
        var lines = new List<string>();

        foreach (var session in _live.Values)
        {
            // A closed session has given its claim up, or gives it up as soon as its browser
            // has ended, and closing it once more would not help.
            if (session.BrowsersClaim.IsHeld && session.Closed is null)
            {
                lines.Add($"  {session.Location.FullPath} -- open in this BrowserAI (browser '{session.Lock.Record.Browser}')");
            }
        }

        foreach (var entry in await _index.FollowAsync().ConfigureAwait(false))
        {
            if (entry.Session is not { } session || entry.Record is not { } record)
            {
                continue;
            }

            if (_live.ContainsKey(session.Key))
            {
                continue;
            }

            // ⚠️ THE GUARD, NOT THE RECORD'S PID. The newest holder statement
            // says who took the directory, which is a different question from
            // whether anybody still has it -- and the kernel answers the second
            // one without opening a process handle a token may not be allowed to
            // open, and without naming a pid Windows may already have reused.
            if (SessionLock.ProbeLiveness(session).State is SessionLiveness.Held)
            {
                lines.Add($"  {session.FullPath} -- held by another process since {Stamp(record.LastUsed)}");
            }
        }

        return lines;
    }

    private async Task<ToolOutcome> OpenAsync(
        CallerConnection connection,
        SessionPath location,
        SessionLockRequest request,
        SessionRunSettings settings,
        bool createdHere,
        IReadOnlyList<string> notes,
        MaintenanceLock claim,
        CancellationToken cancellationToken,
        string? movedFrom = null,
        string? why = null,
        bool noticeGiven = false,
        Statement<RecordedClose>? unrecorded = null,
        bool startTheBrowser = false)
    {
        // Nothing below is owned by anyone until the session is in the
        // dictionary, and the finally disposes whatever is left. That is the only
        // shape in which a half-built session cannot leave a directory locked, a
        // node child running, or a log file open.
        var handedOver = false;
        SessionLogging? logging = null;
        SessionLock? acquired = null;
        ChildConnection? child = null;
        LiveSession? session = null;

        // 161: the gate a resume's start of a Firefox browser holds, completed on every path.
        TaskCompletionSource? browserStart = null;

        try
        {
            // The session's logging stack is built FIRST, before the lock, so
            // that taking the lock is one of the things it records at the level
            // this call asked for. An earlier version acquired first and logged
            // the acquisition at the process-wide level, which left a `debug`
            // session's records starting mid-story.
            logging = _environment.OpenSessionLog(location.FullPath, settings.Debug ? LogLevel.Debug : LogLevel.Warning);
            var sessionLogger = logging.Factory.CreateLogger<SessionManager>();

            if (movedFrom is not null)
            {
                SessionToolLog.DirectoryMoved(sessionLogger, movedFrom, location.FullPath);
            }

            var taken = await SessionLock.TryAcquireAsync(location, request, sessionLogger).ConfigureAwait(false);

            if (taken.Acquired is not { } held)
            {
                return new ToolOutcome(taken.Message, IsError: true);
            }

            held.ScopeTheCallersRecords();
            acquired = held;

            // ⚠️ THE CONNECTION KEEPS WHO CREATED THE SESSION, since 2026-10-14, the
            // maintainer's 169 c. The session object built below is torn down by the next
            // resume before that resume opens the session again, and an open that is then
            // refused leaves no object behind. Recorded once the record exists, so an init
            // whose open fails after it is still this connection's. See
            // CallerConnection.Created.
            if (createdHere)
            {
                connection.Created(location.Key, held.Record.Created);
            }

            // The family comes from the session's own record and not from a
            // constant: `resume` reads it out of the record, and a profile
            // belongs to the browser that made it.
            //
            // 253 a: the person's monitor and theme, read for this launch and kept nowhere.
            var look = WindowsLook.Read();
            var config = BrowserConfiguration.ForSession(location, settings.Headed, request.Browser, settings.Transcript, settings.Run, await HiddenUserAgentAsync(request.Browser, settings.Headed, sessionLogger, cancellationToken).ConfigureAwait(false), _environment.HostRegion().TimeZone, look);

            WindowsLookLog.Starting(sessionLogger, look, request.Browser, settings.Headed, settings.Run);

            // ⚠️ 241 a, 2026-12-28: before the browser that acts as a phone or a tablet starts on a
            // profile that holds tabs, Chromium is told to reopen them where one of them would be
            // lost. Once per profile, with this session's lock held. See DeviceTabs.
            var mayReopen = DeviceTabs.Concern(request.Browser, settings.Run) && DeviceTabs.MayHoldTabs(config.ProfileDirectory);

            if (mayReopen
                && !await DeviceTabs.AreKeptAsync(config.ProfileDirectory).ConfigureAwait(false)
                && await TheBrowserIsInstalledAsync(request.Browser).ConfigureAwait(false))
            {
                await DeviceTabs.KeepAsync(_environment, location, logging, ChildRequestIdPrefix(location), cancellationToken).ConfigureAwait(false);
            }

            var configFile = Path.Combine(
                _environment.InstanceDirectory,
                $"playwright-mcp-{location.Hash[..16]}.json");

            var options = await ChildLaunch.CreateAsync(
                _environment.Payload,
                _environment.Paths.BrowsersDirectory,

                // ⚠️ THE OUTPUT ROOT AND NOT THE SESSION ROOT, AND SINCE
                // 2026-08-26 IT IS THE WHOLE OF THE CONTAINMENT AND NOT THE
                // cheapest of several levers. Upstream resolves a relative
                // `filename` against the child's cwd and refuses anything that
                // resolves outside `outputDir` or that cwd -- BrowserAI writes
                // both as this one directory and writes
                // `allowUnrestrictedFileAccess: false` so the check runs -- so
                // the two allowed roots coincide instead of overlapping, and a
                // caller's own string never reaches the filesystem through
                // anything of ours.
                Path.Combine(location.FullPath, SessionLayout.OutputFolderName),
                configFile,
                config,
                name: $"playwright-mcp[{location.Hash[..8]}]",

                // ⚠️ P5 a, 2026-10-03: the child's temporary folder is BrowserAI's
                // own, so what a killed browser launch leaves -- an empty
                // `playwright-artifacts-*` each time, measured that day -- is not
                // left in the user's %TEMP% for ever.
                //
                // ⚠️ AND IT IS THE SESSION'S SINCE 2026-10-10, 4.1 a, the
                // maintainer's words verbatim: "4.1 a - but why hidden? Keep it
                // visible. It is a legitimate parts of the session." Corrected that
                // day (previously `Path.Combine(_environment.InstanceDirectory,
                // ChildLaunch.TemporaryFolderName)`, the run's own folder outside
                // every session, where the 2026-10-08 privacy census found a
                // picture a page served). In the session's folder, catch_up names
                // what is in it and destroy removes it with the session.
                temporaryDirectory: Path.Combine(location.FullPath, SessionLayout.TemporaryFolderName)).ConfigureAwait(false);

            // CA2000 is disabled for these two statements and nothing else.
            // Ownership moves into the live session and then into the dictionary
            // that DisposeAsync drains, and the finally below covers every path
            // that does not get there -- but both types are IAsyncDisposable
            // and not IDisposable, and the rule's dataflow does not follow an
            // `await x.DisposeAsync()` in a finally.
            // ⚠️ A CHILD'S NOTIFICATIONS GO TO WHOEVER DRIVES THE SESSION WHEN THEY
            // ARRIVE -- Q366 b, 2026-10-03. The session host serves many
            // connections, and the one a session is attached to can change while
            // the child lives, so the relay asks the session each time and not the
            // connection that opened it.
            var relayTo = new StrongBox<LiveSession?>();

            ValueTask relay(JsonRpcNotification notification, CancellationToken token) =>
                Volatile.Read(ref relayTo.Value)?.AttachedTo is { } driving
                    ? driving.RelayAsync(notification, token)
                    : ValueTask.CompletedTask;

#pragma warning disable CA2000
            child = await _environment.ConnectChild(
                options,
                logging.Factory,
                ChildRequestIdPrefix(location),
                relay,
                cancellationToken).ConfigureAwait(false);

            // ⚠️ THE CHILD'S OWN LIST AGAINST THE ONE THIS BINARY ANSWERS WITH, byte
            // for byte, right after the handshake and before any call -- step 1 of
            // the one-binary plan, 2026-10-08. tools/list is answered from the list
            // compiled into the binary, so a child that lists anything else is a
            // broken install, and the session does not open. No page exists yet, so
            // none of a page's own tools can be in the answer.
            await _environment.UpstreamTools.CheckSessionChildAsync(child, location.FullPath, cancellationToken).ConfigureAwait(false);

            // 10 b, 2026-10-10: the install is told it matches, which ends a broken
            // install's notice once a later session's child lists the tools again.
            if (_environment.InstallHealth is { } intact)
            {
                await intact.IntactAsync().ConfigureAwait(false);
            }

            session = new LiveSession(location, held, claim, child, settings, logging, config, configFile, createdHere, _environment, await BrowserExecutableForAsync(request.Browser).ConfigureAwait(false))
            {
                NoticeGiven = noticeGiven,
            };
#pragma warning restore CA2000

            // 161: marked BEFORE it is published, so a call that names the session waits for
            // the start below and never reaches the child ahead of it.
            if (startTheBrowser)
            {
                browserStart = session.BeginTheBrowserStart();
            }

            // Attached BEFORE it is published, so no other connection can meet it
            // with nobody driving it and take it over.
            session.AttachTo(connection);
            session.WhenIdleFires(OnIdleFiredAsync);
            session.WhenTheBrowserEndsOnItsOwn(OnTheBrowserEndedAsync);
            Volatile.Write(ref relayTo.Value, session);

            if (!_live.TryAdd(location.Key, session))
            {
                return new ToolOutcome(
                    $"'{location.FullPath}' was opened by another call on this connection while this one was starting. Nothing was changed by this call; use the session that exists.",
                    IsError: true);
            }

            // Everything above is now owned by the dictionary.
            handedOver = true;

            // The call that opened the session named it, so its countdown starts now
            // (F2, 2026-10-08), and the answer below can say so of every session.
            session.NoteActivity();

            // ⚠️ THE ROW THE ACQUISITION WROTE IS SETTLED HERE AND NOWHERE
            // EARLIER. It was written `in-flight` before the child was launched,
            // which is the same ordering every forwarded call uses and for the
            // same reason: a launch that hangs still leaves a record of what the
            // directory was for.
            await held.SettleOpeningAsync(SessionStore.Successful, failure: null).ConfigureAwait(false);
            await _index.RecordAsync(location).ConfigureAwait(false);
            SessionToolLog.Opened(sessionLogger, location.FullPath, settings.Headed, createdHere);

            // ⚠️ 8 b, 2026-10-04: a close nobody recorded is written down now, dated
            // when it was found, and then this opening, so a reader can tell an
            // opening no close followed. Best effort: the session is open either way.
            await RecordTheOpeningAsync(held, request.Entry?.Tool ?? SessionToolSurface.Init, unrecorded, settings, sessionLogger).ConfigureAwait(false);

            if (why is not null)
            {
                SessionToolLog.Why(sessionLogger, SessionToolSurface.Resume, why);
            }

            // ⚠️ 161, 2026-10-13: a resumed Firefox session's browser is started here, and the
            // answer says what Firefox reopened. A browser that is not installed yet cannot
            // be started, and the session then answers as a Chromium one does, with its
            // browser started by the first browser call. See FirefoxRestore.
            (string Note, SessionClosure? Closed)? started = null;

            if (startTheBrowser)
            {
                // ⚠️ THE CALLER'S TOKEN ENDS THE CALLER'S WAIT AND NEVER THE START, since
                // 2026-12-28, as it is with the agent's own close: the session is open and
                // recorded as opened by now, and Firefox comes up whoever still waits. The
                // start watches it and closes the blank page, so it runs to its end, which
                // Playwright's launch timeout and the restore's own wait bound.
                var starting = StartTheBrowserAsync(session, request.Browser, mayReopen, browserStart!);

                // The start lets the waiting calls go itself, after this method may have
                // ended, so the finally below no longer does.
                browserStart = null;

                // Observed, so a start whose caller has gone is not left as an exception
                // nobody read.
                _ = starting.ContinueWith(
                    static task => _ = task.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);

                try
                {
                    started = await starting.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    FirefoxRestoreLog.CallerLeftTheStart(session.Logger, location.FullPath);
                    throw;
                }
            }

            // ⚠️ A SESSION THAT CLOSED WHILE ITS BROWSER STARTED IS NOT READY, since
            // 2026-12-28: the start stops looking once the session is closed, so what it
            // found says nothing, and the reason of the close is the answer. Previously it
            // was answered as ready, with the note that no tab had come up within the wait.
            //
            // ⚠️ F5 a, 2026-10-08: every answer that opens a visible window ends with the
            // line that says the window can go again at no loss.
            var answer = started?.Closed is { } closure
                ? new ToolOutcome(ClosedWhileItsBrowserStarted(location.FullPath, CloseReasons.Of(closure, connection), notes), IsError: true)
                : new ToolOutcome(
                    await DescribeAsync(
                        session,
                        started is { } start ? [.. notes, start.Note] : notes,
                        closing: settings.Headed ? SettingsHoldBack.HeadedHint : null).ConfigureAwait(false),
                    IsError: false);

            // ⚠️ A CONNECTION THAT ENDED WHILE THIS OPEN RAN has already detached
            // whatever it found in the dictionary, and this session was not in it
            // yet. Asked after the add, so one of the two always sees the other,
            // and after the opening is settled, so the record says it opened.
            if (!connection.IsOpen && session.DetachFrom(connection))
            {
                await JudgeDetachedAsync(session, connection).ConfigureAwait(false);
            }

            return answer;
        }
        catch (InstallIsBrokenException broken)
        {
            // ⚠️ 2026-10-08: the session's child lists different tools from the
            // list this binary answers with, which is a broken install and not a
            // runtime that failed to start. The refusal is the exception's own
            // message, and it names the first tool that differs.
            SessionToolLog.CouldNotOpen(_logger, location.FullPath, broken);
            await FailedAsync(acquired, broken).ConfigureAwait(false);

            // ⚠️ 10 b, 2026-10-10: the person is told too, by one toast per background
            // run and a notice on the dashboard, and the model reads the refusal below
            // either way, since the notice never throws.
            if (_environment.InstallHealth is { } health)
            {
                await health.BrokenAsync(broken.Difference ?? "a difference the check did not name").ConfigureAwait(false);
            }

            return new ToolOutcome(broken.Message, IsError: true);
        }
        catch (Exception collision) when (collision is FirefoxProfileLockedException or ProfileUnusableException)
        {
            // Row 11 and not row 7, because it is not a runtime that failed
            // to start: nothing was started, deliberately, and the sentence
            // already names the recovery. Reachable from `init` as well as
            // `resume` since 2026-08-19 -- previously only from `resume`, which
            // reads the family out of browserai.data, because `init` could not record
            // Firefox at all. ⚠️ And since 2026-12-28 for a profile folder no browser can use,
            // which is a sentence of its own for the same reason.
            SessionToolLog.CouldNotOpen(_logger, location.FullPath, collision);
            await FailedAsync(acquired, collision).ConfigureAwait(false);

            return new ToolOutcome(collision.Message, IsError: true);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            SessionToolLog.CouldNotOpen(_logger, location.FullPath, failure);
            await FailedAsync(acquired, failure).ConfigureAwait(false);

            return new ToolOutcome(
                SessionErrors.BrowserRuntimeDidNotStart(location.FullPath, failure.Message),
                IsError: true);
        }
        finally
        {
            // 161: a start that never ran lets every waiting call go on.
            _ = browserStart?.TrySetResult();

            if (!handedOver)
            {
                if (session is not null)
                {
                    // Built, but never reached the dictionary. Disposing it
                    // releases the lock, the child and the log in one go.
                    await session.DisposeAsync().ConfigureAwait(false);
                }
                else
                {
                    if (child is not null)
                    {
                        await child.DisposeAsync().ConfigureAwait(false);
                    }

                    // A failed open must not leave the directory owned. The
                    // record stays on disk, which is what makes the next resume
                    // able to say who had it.
                    if (acquired is not null)
                    {
                        await acquired.DisposeAsync().ConfigureAwait(false);
                    }

                    // And nor may it leave the browsers root claimed. A shared
                    // claim nobody releases is a reinstall that can never run
                    // again on this machine, and the caller would have no way to
                    // find out why. `LiveSession` owns it on the path that
                    // succeeds; this is every path that does not.
                    claim.Dispose();

                    // Last, so the release above is still recorded in it.
                    logging?.Dispose();
                }
            }
        }
    }

    /// <summary>
    /// Starts the browser of a resumed session whose resume does that, a Firefox or a Chromium that
    /// acts as a phone or a tablet, lets every call that waits for the start go
    /// on once it has ended, however it ended, and says what it found.
    /// </summary>
    /// <remarks>
    /// <b>It takes no token of the caller's</b>, since 2026-12-28; see where it is called.
    /// </remarks>
    /// <param name="session">The session, published and gated.</param>
    /// <param name="browser">Its browser family.</param>
    /// <param name="mayReopen">Whether a Chromium's profile may hold tabs to reopen; a Firefox's is asked itself.</param>
    /// <param name="settled">What the waiting calls wait for, from <see cref="LiveSession.BeginTheBrowserStart"/>.</param>
    /// <returns>
    /// The note for the resume's answer, and how the session was closed while the browser
    /// started, or <see langword="null"/> when it was not. The close is read before the waiting
    /// calls go on, so one that such a call makes is not taken for one made during the start.
    /// </returns>
    private async Task<(string Note, SessionClosure? Closed)> StartTheBrowserAsync(LiveSession session, string browser, bool mayReopen, TaskCompletionSource settled)
    {
        try
        {
            var note = !await TheBrowserIsInstalledAsync(browser).ConfigureAwait(false)
                ? WhatTheFirstBrowserCallReopens
                : BrowserConfiguration.IsFirefox(browser)
                    ? FirefoxRestore.Note(await FirefoxRestore.StartAsync(session, _environment.Clock, CancellationToken.None).ConfigureAwait(false))
                    : FirefoxRestore.Note(await FirefoxRestore.ReopenAsync(session, mayReopen, readsErrorPages: false, _environment.Clock, CancellationToken.None).ConfigureAwait(false), "Chromium");

            return (note, session.Closed);
        }
        finally
        {
            _ = settled.TrySetResult();
        }
    }

    /// <summary>
    /// The browser's executable for a family, absolute, which a session's exit watch
    /// finds the browser's main process by.
    /// </summary>
    /// <param name="browser">The family.</param>
    /// <returns>The path, or <see langword="null"/> for a family this build does not provision.</returns>
    private async Task<string?> BrowserExecutableForAsync(string browser) =>
        ProvisionedBrowsers.ExecutableWithin(browser) is { } within
            ? Path.Combine(await _environment.Provisioner.DirectoryForAsync(browser).ConfigureAwait(false), within)
            : null;

    /// <summary>
    /// Whether a family's browser is installed, asked without starting anything, so a resume
    /// knows whether it can start a session's browser itself.
    /// </summary>
    /// <remarks>
    /// <b>161, 2026-10-13.</b> A resume that started a browser still being provisioned would
    /// wait inside the child's own launch for the whole download, which is what
    /// <see cref="WaitForTheBrowserAsync"/> keeps every browser call from doing. A probe
    /// that cannot answer is read as not installed: the session then answers as a Chromium
    /// one does, and its first browser call waits for the download or says why there is none.
    /// </remarks>
    /// <param name="browser">The family.</param>
    /// <returns>Whether its browser is installed.</returns>
    private async Task<bool> TheBrowserIsInstalledAsync(string browser)
    {
        try
        {
            var status = _environment.ProvisioningProbe?.Invoke(browser) ?? await _environment.Provisioner.PeekAsync(browser).ConfigureAwait(false);

            return status.State is ProvisioningState.Installed;
        }
#pragma warning disable CA1031 // A probe that throws leaves the start to the first browser call, which names its own cause.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            SessionToolLog.ProvisioningUnreadable(_logger, browser, failure);
            return false;
        }
    }

    /// <summary>
    /// Whether a resume would lose a tab if it went on now: a Chromium session that is to act as a
    /// phone or a tablet for the first time, whose browser has to keep its tabs first
    /// (<see cref="DeviceTabs"/>, 241 a, 2026-12-28) and is not installed.
    /// </summary>
    /// <param name="location">The session.</param>
    /// <param name="browser">Its browser's family.</param>
    /// <param name="run">The settings the resume asks for.</param>
    /// <returns>Whether the resume has to have that browser first.</returns>
    private async Task<bool> TheTabsNeedAMissingBrowserAsync(SessionPath location, string browser, RunOptions run)
    {
        var profile = Path.Combine(location.FullPath, SessionLayout.ProfileFolderName);

        return DeviceTabs.Concern(browser, run)
            && DeviceTabs.MayHoldTabs(profile)
            && !await DeviceTabs.AreKeptAsync(profile).ConfigureAwait(false)
            && !await TheBrowserIsInstalledAsync(browser).ConfigureAwait(false);
    }

    /// <summary>
    /// Waits for the browser a resume needs before it may touch anything, and then makes the
    /// resume from its start.
    /// </summary>
    /// <remarks>
    /// <b>The maintainer's 260.12, 2026-12-28.</b> <i>Previously the resume was refused, with
    /// "Call browserai_resume again, the same way, once the browser is there."</i> From its start,
    /// because the session may have been closed, destroyed or taken over by another client while
    /// this waited, and what a resume finds is judged there. Nothing was changed before the
    /// wait, so nothing is done twice, and its caller is not told a second time what it changes:
    /// a hold-back is used up when the call has gone through (<see cref="HeldBackCalls"/>).
    /// </remarks>
    /// <param name="call">The resume.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <param name="location">The session.</param>
    /// <param name="browser">Its browser's family.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>The resume's own answer, or why the browser is not there.</returns>
    private async Task<ToolOutcome> ResumeOnceTheBrowserIsThereAsync(
        CallInHand call,
        JsonObject? arguments,
        SessionPath location,
        string browser,
        CancellationToken cancellationToken)
    {
        var logged = false;

        var status = await WaitForTheDownloadAsync(SessionToolSurface.Resume, browser, call.Connection.Gone, waits, cancellationToken).ConfigureAwait(false);

        // Nobody is left to open it for.
        if (status is null || !call.Connection.IsOpen)
        {
            return new ToolOutcome(SessionErrors.TheClientWentWhileTheCallWaited(SessionToolSurface.Resume), IsError: true);
        }

        return status.State is ProvisioningState.Installed
            ? await ResumeAsync(call, arguments, cancellationToken).ConfigureAwait(false)
            : new ToolOutcome(SessionErrors.DeviceNeedsTheBrowser(location.FullPath, status.Detail, status.NextAttemptIn), IsError: true);

        void waits(string? sentence)
        {
            call.WaitsFor(sentence);

            if (sentence is not null && !logged)
            {
                logged = true;
                SessionToolLog.WaitsForItsBrowser(_logger, SessionToolSurface.Resume, location.FullPath, browser);
            }
        }
    }

    /// <summary>
    /// Writes the opening's statement, after the close nobody recorded when there is
    /// one, into the record the open has just taken.
    /// </summary>
    /// <param name="held">The open's lock.</param>
    /// <param name="tool">The tool that opened it.</param>
    /// <param name="unrecorded">The close nobody recorded, read before the open, or <see langword="null"/>.</param>
    /// <param name="settings">
    /// What this run uses, written as a <c>settings</c> statement when it differs from the
    /// newest: F2 d, 2026-10-08, what a later resume is compared with.
    /// </param>
    /// <param name="logger">The session's own logger.</param>
    /// <returns>The record, which never fails.</returns>
    private static async Task RecordTheOpeningAsync(SessionLock held, string tool, Statement<RecordedClose>? unrecorded, SessionRunSettings settings, ILogger logger)
    {
        try
        {
            if (unrecorded is { } found)
            {
                await held.RecordCloseAsync(found.Value.Write(), CloseReasons.Of(found)).ConfigureAwait(false);
            }

            await held.AppendLifecycleAsync(RecordFields.Opened, tool).ConfigureAwait(false);
            _ = await held.AppendSettingsAsync(settings.Write()).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is SqliteException or ObjectDisposedException)
        {
            SessionLog.CloseNotRecorded(logger, held.Location.FullPath, "opening", failure);
        }
    }

    /// <summary>
    /// What a browser that ended with nobody asking means for a session nobody drives:
    /// it is let go, its close already recorded.
    /// </summary>
    /// <param name="live">The session.</param>
    /// <returns>The release, or nothing when a client drives it.</returns>
    private async Task OnTheBrowserEndedAsync(LiveSession live)
    {
        if (!live.IsDetached)
        {
            return;
        }

        await ReleaseDetachedAsync(live, "its browser ended with nobody asking").ConfigureAwait(false);
    }

    /// <summary>
    /// The user agent a hidden Chromium launch sends in place of its own, or
    /// <see langword="null"/> for a headed launch or a Firefox one.
    /// </summary>
    /// <remarks>
    /// <b>6 b, decided 2026-10-04 by the maintainer, in his words verbatim:
    /// <i>"6 b"</i></b>: a hidden Chromium sends what a headed one sends, read off the
    /// browser itself. ⚠️ <b>Where the browser cannot be asked, it sends what this build's
    /// Playwright gives a visible Chromium</b> (<see cref="HeadedUserAgent.Expected"/>), since
    /// 2026-12-28. <i>Previously such a launch kept the browser's own user agent</i>: the config
    /// is written when the session opens, and a session opened while its browser is still being
    /// provisioned, the first one on a new PC, has no browser to ask. The session's log says
    /// so, and the next resume asks.
    /// </remarks>
    /// <param name="browser">The session's family.</param>
    /// <param name="headed">Whether this launch has a window.</param>
    /// <param name="logger">The session's own logger.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>The user agent, or <see langword="null"/>.</returns>
    private async Task<string?> HiddenUserAgentAsync(string browser, bool headed, ILogger logger, CancellationToken cancellationToken)
    {
        if (headed || BrowserConfiguration.IsFirefox(browser))
        {
            return null;
        }

        if (_environment.HeadedUserAgent is { } seam)
        {
            return seam(browser);
        }

        if ((await _environment.Provisioner.PeekAsync(browser).ConfigureAwait(false)).State is not ProvisioningState.Installed
            || ProvisionedBrowsers.ExecutableWithin(browser) is not { } within)
        {
            UserAgentLog.NotInstalledYet(logger, browser);
            return HeadedUserAgent.Expected();
        }

        return await HeadedUserAgent.ForAsync(
            Path.Combine(await _environment.Provisioner.DirectoryForAsync(browser).ConfigureAwait(false), within),
            _environment.InstanceDirectory,
            logger,
            cancellationToken).ConfigureAwait(false) ?? HeadedUserAgent.Expected();
    }

    /// <summary>
    /// Records that the call which took the directory did not end well, on the
    /// row it wrote before it tried.
    /// </summary>
    /// <remarks>
    /// <b>It runs before the lock is disposed and the failure payload is the
    /// exception with its stack.</b> The row is the only durable evidence that
    /// an <c>init</c> was attempted here at all -- the session never opened, so
    /// there is no live session to ask -- and a caller resuming the directory
    /// tomorrow meets *this browser would not start, and here is what it said*
    /// and not a purpose with nothing behind it.
    /// </remarks>
    /// <param name="acquired">The lock, if one was taken.</param>
    /// <param name="failure">What went wrong.</param>
    /// <returns>The settle, which never fails.</returns>
    private static Task FailedAsync(SessionLock? acquired, Exception failure) =>
        acquired?.SettleOpeningAsync(SessionStore.Failed, Encoding.UTF8.GetBytes(failure.ToString())) ?? Task.CompletedTask;

    /// <summary>
    /// The namespace this session's outgoing request ids are allocated in.
    /// </summary>
    /// <remarks>
    /// <b>One expression, because a relaunched child has to be handed the same
    /// one.</b> The ids are BrowserAI's own and are what a
    /// <c>notifications/cancelled</c> names; a second child allocating under a
    /// different prefix would be a difference nothing downstream could explain.
    /// </remarks>
    /// <param name="location">The session the child belongs to.</param>
    /// <returns>The prefix.</returns>
    private static string ChildRequestIdPrefix(SessionPath location) => $"browserai-{location.Hash[..8]}-";

    /// <summary>The line that says what size the session's pages have.</summary>
    /// <param name="session">The session.</param>
    /// <returns>The line: its viewport, or the device that brings one.</returns>
    private static string Size(LiveSession session) =>
        session.Settings.Run.Device is { } device
            ? $"  device: {device} -- its page size, screen, sharpness, touch and user agent, in this session's {session.Lock.Record.Browser} and not in the device's own browser\n"
            : $"  viewport: {session.Settings.Run.Viewport} -- a screenshot arrives at this size unscaled, so it is what one costs you\n";

    private async Task<string> DescribeAsync(LiveSession session, IReadOnlyList<string> notes, string? lead = null, string? closing = null)
    {
        var record = session.Lock.Record;
        var text = new StringBuilder();

        // The answer's first line, when the call has one thing to say before
        // anything else: since 2026-10-04 that is a resume of a session that is
        // already live, which leads with the maintainer's own words.
        if (lead is not null)
        {
            _ = text.Append(lead).Append('\n');
        }

        foreach (var note in notes)
        {
            _ = text.Append("NOTE: ").Append(note).Append('\n');
        }

        if (!session.CreatedHere && !session.NoticeGiven)
        {
            session.NoticeGiven = true;

            _ = text.Append("NOTE: you are driving a session this connection did not create; it was opened ")
                .Append(Stamp(record.Created))
                .Append(". Another agent may be using it.\n");
        }

        if (session.Lock.GateWasAbandoned)
        {
            _ = text.Append("NOTE: the per-directory lock was found abandoned by a process that died holding it. The session was taken, but whatever that process was writing may be incomplete.\n");
        }

        if (text.Length is not 0)
        {
            _ = text.Append('\n');
        }

        _ = text
            .Append("Session ready. Pass session='").Append(session.Location.FullPath).Append("' on every browser tool call.\n")
            .Append("  directory: ").Append(session.Location.FullPath).Append('\n')
            .Append("  browser: ").Append(record.Browser).Append('\n')

            // ⚠️ ADDED 2026-10-03. The field report of 2026-10-01 had nothing
            // in this answer to tell it the session had come back headless.
            // ⚠️ Corrected 2026-10-10, the texts polish, page #58 (previously "true -- a
            // window is open for this run"): no browser has started when init or resume
            // answers, so the line says the parameter's own words. ⚠️ Corrected 2026-10-13,
            // a reading of the texts of 161 (previously "no browser has started when init or
            // resume answers", unqualified): a Firefox session's resume has started its
            // browser by the time it answers, and the parameter's words are true of both.
            .Append("  headed: ").Append(session.Settings.Headed ? "true -- this run's browser has a visible window" : "false")
            .Append('\n')

            // ⚠️ ADDED 2026-10-08, E2: the idle setting the countdown runs on, which
            // replaced the headed line's "and it is never closed for being idle".
            .Append("  ").Append(IdleSetting.ParameterName).Append(": ").Append(session.Settings.Idle.ToString())
            .Append(session.Settings.Idle.IsNever
                ? " -- this browser is never closed for being idle"
                : session.Settings.Headed
                    ? $" -- the browser closes after {session.Settings.Idle.InWords()} with no call naming this session and nobody using its window"
                    : $" -- the browser closes after {session.Settings.Idle.InWords()} with no call naming this session")
            .Append('\n')
            .Append("  profile: ").Append(Path.Combine(session.Location.FullPath, SessionLayout.ProfileFolderName)).Append('\n')
            .Append("  output: ").Append(Path.Combine(session.Location.FullPath, SessionLayout.OutputFolderName))
            .Append(" -- the files the tools write land here, a trace and a transcript in folders of their own. Pass a plain 'filename' such as login.png: a path outside this directory is refused by the browser server. A name that already exists is OVERWRITTEN.\n")
            .Append("  downloads: ").Append(Path.Combine(session.Location.FullPath, SessionLayout.DownloadsFolderName)).Append('\n')
            .Append("  purpose: ").Append(record.Purpose).Append('\n')
            .Append("  created: ").Append(Stamp(record.Created)).Append("   last used: ").Append(Stamp(record.LastUsed)).Append('\n')
            .Append(Size(session))
            .Append("  browserProvisioning: ").Append(await ProvisioningAsync(record.Browser).ConfigureAwait(false)).Append('\n');

        if (session.Config.HarPath is { } har)
        {
            _ = text
                .Append("  ⚠️ NETWORK CAPTURE IS ON for this run: '").Append(har)

                // ⚠️ 2026-12-28 (previously "is being written there in clear text -- every
                // bearer token and session cookie that crosses the wire"): the browser writes
                // the file when it closes, so a caller that read it before found nothing.
                .Append("'. Every request and response, headers included, is recorded, and that file is written in clear text when the browser closes properly, with every bearer token and session cookie that crossed the wire. ")
                .Append("Close with ").Append(SessionToolSurface.Close).Append(" before you read it: a browser that is killed loses the recording. Service workers are BLOCKED while it is on, so the site may behave differently from an ordinary run. Delete the file when you are done with it.\n");
        }

        _ = text.Append(HowItGotHere(record, PageRoom.Widest));

        // Scoped to the root this session sits under, never machine-wide: an
        // aggregate over everything would pull unrelated projects' sessions into
        // whatever context happens to be open, and the paths were the caller's
        // own choice and not a boundary.
        if (Path.GetDirectoryName(session.Location.FullPath) is { Length: > 0 } root)
        {
            var siblings = (await BeneathAsync(root).ConfigureAwait(false))
                .Where(directory => !string.Equals(directory, session.Location.FullPath, StringComparison.OrdinalIgnoreCase))
                .ToList();

            _ = text.Append("  other sessions under ").Append(root).Append(": ")
                .Append(siblings.Count.ToString(CultureInfo.InvariantCulture));

            if (siblings.Count is not 0)
            {
                _ = text.Append(" -- ").Append(string.Join(", ", siblings.Take(10).Select(directory => Path.GetFileName(directory))));
            }

            _ = text.Append('\n');
        }

        // The answer's last line, when the call has one thing to leave the caller with:
        // since 2026-10-08 that is F5's line on an answer that opened a visible window.
        if (closing is not null)
        {
            _ = text.Append(closing).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>
    /// Starts provisioning if it has not happened, and answers <b>without
    /// waiting for it</b>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This is the line <c>init</c> must not block on.</b> A caller held for
    /// three minutes inside one tool call has had whatever timing it was managing
    /// corrupted, with nothing to read and no basis for deciding whether to keep
    /// waiting. So the download starts here and the answer says so; every upstream
    /// call waits for it meanwhile, as a slow call whose caller is told how far it is
    /// (<see cref="WaitForTheBrowserAsync"/>) -- including
    /// <c>browser_get_config</c>, which resolves the executable before it answers
    /// -- BrowserAI's own tools keep working throughout, and the same child
    /// navigates once the install lands.
    /// </para>
    /// <para>
    /// The word in the result is the state itself -- <c>installed</c>,
    /// <c>provisioning</c>, <c>failed</c> -- because a caller that has to parse
    /// English to find out whether a navigation will work is one upstream wording
    /// change away from getting it wrong.
    /// </para>
    /// <para>
    /// ⚠️ <b>The middle word became <c>provisioning</c> on 2026-08-18 (previously
    /// <c>downloading</c>).</b> One word covers five phases -- waiting on another
    /// process's provisioning mutex, deleting an abandoned tree, downloading,
    /// extracting, and pruning superseded revisions -- and only one of them is a
    /// download. The cached-run path reaches the mutex-waiter routinely, so the
    /// misleading phase was not the rare one. There is no fourth word for it:
    /// the three buckets a caller acts on are <i>installed</i> / <i>not yet</i> /
    /// <i>failed</i>, and a mutex-loser belongs in the middle exactly as a
    /// downloader does. What separates the five is
    /// <see cref="ProvisioningStatus.Detail"/>, the sentence printed beside the
    /// word -- and both of its unfinished branches say what a browser call does
    /// meanwhile, because <c>downloading</c>
    /// implied a recovery that <c>provisioning</c> does not. <c>internals/QUESTIONS.md</c>
    /// §9 records the decision.
    /// </para>
    /// </remarks>
    /// <param name="browser">The family this session was created for.</param>
    /// <returns>The state, lower-cased, and one sentence of detail.</returns>
    private async Task<string> ProvisioningAsync(string browser)
    {
        try
        {
            var status = await _environment.Provisioner.EnsureAsync(browser).ConfigureAwait(false);

            // Spelled out and not derived from the enum's name: the word is
            // part of the surface a caller reads, and ToLowerInvariant on an
            // enum name would make renaming a C# member a silent change to what
            // the model is told.
            var word = status.State switch
            {
                ProvisioningState.Installed => "installed",
                ProvisioningState.Provisioning => "provisioning",
                _ => "failed",
            };

            // A failure names what the next browser call does, since 2026-12-28, as the
            // refusal of a browser call does.
            return status.State is ProvisioningState.Failed
                ? $"{word} -- {SessionErrors.Sentence(status.Detail)} {SessionErrors.NextDownload(status.NextAttemptIn)}"
                : $"{word} -- {status.Detail}";
        }
#pragma warning disable CA1031 // A provisioning probe that throws must not fail an init: the session is usable, and the answer says what could not be read.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            return $"unknown -- the browsers root '{_environment.Paths.BrowsersDirectory}' could not be examined: {failure.Message}";
        }
    }

    private static async Task<string?> ExistingAsync(SessionPath location)
    {
        SessionRecord? record;

        try
        {
            record = await SessionLock.ReadRecordAsync(location).ConfigureAwait(false);
        }
        catch (SessionRecordException failure)
        {
            return $"'{location.FullPath}' already holds a BrowserAI record, and it cannot be read: {failure.Message} "
                + $"{SessionToolSurface.Init} will not overwrite a session record it does not understand.";
        }

        return record is null
            ? null
            : SessionErrors.SessionAlreadyExists(
                location.FullPath,
                record.Browser,
                record.Created,
                record.LastUsed,
                record.Purpose)
                + (record.DestroyLeftUnfinished is { } unfinished ? $" {ADestroyHasNotFinished(unfinished, PageRoom.Widest)}" : string.Empty);
    }

    /// <summary>
    /// Whether a path a record carries names the directory the record was found
    /// in.
    /// </summary>
    /// <remarks>
    /// <b>Read and not Named, because the record may have been written on
    /// another machine.</b> A recorded path this build would not have written is
    /// not this directory, and the move/copy test downstream settles what to do
    /// about it by asking whether it exists -- which is a filesystem call this one
    /// is not entitled to make on a stranger's string.
    /// </remarks>
    private static bool SamePath(string recorded, SessionPath location)
    {
        if (CanonicalPath.Of(recorded, PathOrigin.Read, RecordFields.Directory).Canonical is not { } canonical)
        {
            return false;
        }

        try
        {
            return string.Equals(SessionPath.For(canonical).Key, location.Key, StringComparison.Ordinal);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// The subtree <c>browserai_list</c> was pointed at, as a display path and as
    /// a case-folded prefix.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>It goes through the same function every other door does -- corrected
    /// 2026-08-26, previously a bare <c>Path.GetFullPath</c> plus an upper-cased
    /// prefix, with no alias resolution at all.</b> That second chain existed
    /// because the shared one refused a volume root, and a volume root is exactly
    /// what a caller passes to <c>list</c> to see everything. The cost of the
    /// exception was the worst answer this product could give: a caller who
    /// listed <c>D:\link\work</c> where the sessions live under
    /// <c>C:\real\work</c> was told <i>"No BrowserAI sessions under '...'. That is
    /// an answer, not an error"</i> -- confidently, wrongly, and with
    /// nothing to correct because it was not a refusal.
    /// </para>
    /// <para>
    /// <b>What made it fixable was splitting the two questions.</b>
    /// <see cref="CanonicalPath"/> answers <i>what does the filesystem call
    /// this</i> and has no opinion about volume roots;
    /// <see cref="SessionPath.For"/> answers <i>may this be a session
    /// directory</i>, which is the question <c>list</c> is not asking.
    /// </para>
    /// </remarks>
    private static (string Root, string Prefix) Subtree(string directory)
    {
        var verdict = CanonicalPath.Of(directory, PathOrigin.Named, "directory");

        if (verdict.Refusal is { } refusal)
        {
            throw new SessionToolException(refusal);
        }

        return (verdict.Canonical!, CanonicalPath.PrefixOf(verdict.Canonical!));
    }

    /// <summary>Every session under a root, newest use first.</summary>
    /// <remarks>
    /// <para>
    /// <b>Scoped by root and never by machine.</b> The machine-wide view is
    /// <see cref="SessionIndex"/>'s and stays available through
    /// <c>browserai_list</c>; this answers the narrower question an agent
    /// arriving in one tree has -- <i>what else is here</i> -- so it meets that
    /// tree's sessions and nobody else's.
    /// </para>
    /// <para>
    /// ⚠️ <b>Its one caller is the line in the <c>init</c>/<c>resume</c> answer
    /// that names the siblings -- 2026-08-29, previously two.</b> The other wrote
    /// <c>browserai-sessions.json</c> beside the sessions, from the same walk,
    /// and it is deleted: nothing read it, and this line already carried its
    /// content to the only reader either had. <b>So the entries this returns are
    /// directories and nothing else.</b> They used to carry purpose, created,
    /// last-used and a <see cref="SessionLayout.SizeOnDiskAsync"/> per sibling -- a
    /// recursive enumeration of every session under the root, on every session
    /// open -- and only the file printed them.
    /// </para>
    /// <para>
    /// ⚠️ <b>The prefix comes from the one derivation -- W8, closed 2026-08-26.</b>
    /// This re-derived it: <c>ToUpperInvariant</c>, then append a separator, three
    /// lines from a call into <see cref="SessionIndex"/>, whose own remark
    /// forbade re-deriving the predicate in as many words. It was benign because
    /// <paramref name="root"/> is a directory name off an already-canonical
    /// <see cref="SessionPath"/> -- and nothing said so, and nothing would have
    /// noticed when it stopped being true.
    /// </para>
    /// </remarks>
    /// <param name="root">The canonical directory the sessions sit under.</param>
    /// <returns>Each session's directory, newest use first.</returns>
    private async Task<List<string>> BeneathAsync(string root)
    {
        var prefix = CanonicalPath.PrefixOf(root);
        var entries = new List<(string Directory, DateTimeOffset LastUsed)>();

        foreach (var entry in await _index.FollowUnderAsync(prefix).ConfigureAwait(false))
        {
            if (entry.Session is not { } session || entry.Record is not { } record)
            {
                continue;
            }

            entries.Add((session.FullPath, record.LastUsed));
        }

        entries.Sort((left, right) => right.LastUsed.CompareTo(left.LastUsed));

        return [.. entries.Select(entry => entry.Directory)];
    }

    private static string Megabytes(long bytes) =>
        ((double)bytes / (1024 * 1024)).ToString("F1", CultureInfo.InvariantCulture) + " MiB";

    /// <summary>
    /// How this session got here: every field that has been more than one thing,
    /// oldest statement first.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This block is what replaced <c>acknowledgeCopy</c>.</b> A resumed copy
    /// used to be refused until the caller passed a flag, because taking it over
    /// overwrote the only evidence that it was a copy. Nothing is overwritten:
    /// the <c>directory</c> field still carries the original path beside the new
    /// one, with the instant each was recorded, so the resume can simply
    /// <i>tell</i> the model where the directory has been and let it act on
    /// that. A confirmation flag whose entire content can be returned as fact is
    /// a question that did not need asking.
    /// </para>
    /// <para>
    /// <b>Only fields that moved are printed.</b> An ordinary session has one
    /// statement per field and produces nothing here, so this costs a model
    /// nothing to read until there is something to say.
    /// </para>
    /// <para>
    /// ⚠️ <b>The "at the cap" hedge is gone with the cap (2026-08-26).</b> The
    /// old record kept 32 statements per field and trimmed out of the middle, so
    /// every list of that length had to be printed with <i>statements between
    /// the first and these may have been dropped</i> -- a sentence that could not
    /// say whether anything actually had been. Nothing evicts now, so what is
    /// printed is the whole history and there is nothing to hedge.
    /// </para>
    /// </remarks>
    /// <param name="record">The record read from <c>browserai.data</c>.</param>
    /// <param name="room">How many statements of a field there is room for; those between the first and the last are counted.</param>
    /// <returns>The block, or an empty string when nothing has changed.</returns>
    private static string HowItGotHere(SessionRecord record, PageRoom room)
    {
        var fields = new List<string>();

        line(fields, room, RecordFields.Directory, record.DirectoryHistory, static value => $"'{value}'");
        line(fields, room, RecordFields.Browser, record.BrowserHistory, static value => value);
        line(fields, room, RecordFields.Purpose, record.PurposeHistory, static value => value);
        line(fields, room, RecordFields.BrowserAiVersion, record.BrowserAiVersionHistory, static value => value);
        line(
            fields,
            room,
            RecordFields.Holder,
            record.HolderHistory,
            static holder => $"PID {holder.ProcessId.ToString(CultureInfo.InvariantCulture)}{(holder.ClientProcessName is { } client ? $" started by {client}" : string.Empty)}");

        return fields.Count is 0
            ? string.Empty
            : "  how this session got here -- every field of browserai.data is an ordered list of timestamped statements, and these are the ones that have been more than one thing:\n"
                + string.Join(string.Empty, fields);

        static void line<T>(List<string> into, PageRoom room, string name, IReadOnlyList<Statement<T>> statements, Func<T, string> render)
        {
            if (statements.Count < 2)
            {
                return;
            }

            var shown = statements.Select(statement => $"{Stamp(statement.At)} {room.Cut(render(statement.Value))}").ToList();
            var between = shown.Count - room.Statements;

            // The first says where it began and the last where it stands.
            if (between > 0)
            {
                shown = [shown[0], $"({between.ToString(CultureInfo.InvariantCulture)} more)", .. shown.Skip(between + 1)];
            }

            into.Add($"    {name}: {string.Join(" → ", shown)}\n");
        }
    }

    private static string Stamp(DateTimeOffset moment) => moment.ToString("O", CultureInfo.InvariantCulture);

    /// <summary>
    /// The throwing adapter over <see cref="CanonicalPath"/>, for the tools.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>One adapter at the tool seam, and the function itself never throws.</b>
    /// <see cref="CanonicalPath.Of"/> returns a verdict because it is also the
    /// read path, where a refusal is an entry's <c>Problem</c> and not an
    /// answer and an exception per malformed index entry would be a construction
    /// cost per session on the machine. Here it is a <see cref="SessionToolException"/>,
    /// which is what every authored tool already answers with.
    /// </para>
    /// <para>
    /// ⚠️ <b>Every door takes this route since 2026-08-26 -- previously
    /// <c>init</c> and <c>resume</c> went through a second entry point
    /// (<c>ResolveToOpen</c>) that ran the boundary refusals, and
    /// <c>destroy</c>, <c>change_purpose</c>, <c>catch_up</c> and <c>list</c> did
    /// not.</b> The split existed so that a session created on a share by a
    /// build older than the refusals stayed removable. Nothing was ever
    /// distributed, so that population is empty -- and the cost of the split was
    /// real: <c>destroy</c> on a UNC path reached <c>Directory.Exists</c> and
    /// took <b>21 seconds</b> to answer <i>that is not a session</i>, measured
    /// through the wire on 2026-08-26.
    /// </para>
    /// </remarks>
    /// <param name="directory">The path the caller named.</param>
    /// <param name="argument">Which argument it arrived in.</param>
    /// <returns>The canonical session path.</returns>
    /// <exception cref="SessionToolException">It was refused, or it is a volume root.</exception>
    private static SessionPath Resolve(string directory, string argument) => Resolve(directory, argument, out _);

    /// <inheritdoc cref="Resolve(string, string)"/>
    /// <param name="directory">The path the caller named.</param>
    /// <param name="argument">Which argument it arrived in.</param>
    /// <param name="verdict">
    /// What the function made of it, so <c>init</c> and <c>resume</c> can say in
    /// their answer that the spelling moved.
    /// </param>
    private static SessionPath Resolve(string directory, string argument, out PathVerdict verdict)
    {
        verdict = CanonicalPath.Of(directory, PathOrigin.Named, argument);

        if (verdict.Refusal is { } refusal)
        {
            throw new SessionToolException(refusal);
        }

        try
        {
            return SessionPath.For(verdict.Canonical!);
        }
        catch (ArgumentException failure)
        {
            throw new SessionToolException(SessionErrors.DirectoryUnusable(argument, directory, failure.Message));
        }
    }

    /// <summary>
    /// The one line an answer carries when the directory a caller named is not
    /// the one the filesystem calls it, or when that could not be established.
    /// </summary>
    /// <remarks>
    /// <b>Silent normalisation with one note, and not a refusal or nothing at
    /// all.</b> The refusal this replaced taught something true -- <i>BrowserAI
    /// takes only the filesystem's own spelling</i> -- and charged a turn for it,
    /// every turn, to a caller whose alias was not its own choice: a
    /// <c>subst</c> in the user's shell, a redirected profile, a junctioned
    /// <c>AppData</c>. The lesson survives here at no turn's cost, and on a
    /// surface that is not scarce: a result is outside the client's truncation
    /// budget entirely, where a tool description is not.
    /// </remarks>
    /// <param name="named">What the caller wrote.</param>
    /// <param name="location">What it resolved to.</param>
    /// <param name="verdict">The verdict, for the unverified case.</param>
    /// <returns>The note, or <see langword="null"/> when there is nothing to say.</returns>
    private static string? SpellingNote(string named, SessionPath location, PathVerdict verdict)
    {
        if (verdict.Unestablished is { } unestablished)
        {
            return $"BrowserAI could not confirm this directory's spelling: {unestablished}.";
        }

        // Case-insensitively, because a case difference is not an alias -- it is
        // one session by design, and the drive letter alone re-spells on every
        // path that came from a shell spelling it lower-case. A note on every
        // session opened from Git Bash would be noise standing exactly where the
        // signal goes.
        return string.Equals(named.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), location.FullPath, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"The directory you named is a second spelling: the session is at '{location.FullPath}', which is what the filesystem calls it. That is the path BrowserAI records and the one to pass back.";
    }

    /// <summary>
    /// The <c>why</c> an authored session-scoped call must carry.
    /// </summary>
    /// <remarks>
    /// <b>Through the catalogue and not through <see cref="Required"/>.</b>
    /// The generic sentence says a value is missing and that BrowserAI has no
    /// default; that is right for a directory and useless for this one, because
    /// a model that supplies <i>something</i> has satisfied the schema and
    /// recorded nothing. <c>SessionErrors.WhyMissing</c> is the same sentence the
    /// upstream tools' refusal uses, so a caller meets one wording and not
    /// two.
    /// </remarks>
    /// <param name="arguments">The call's arguments.</param>
    /// <param name="tool">The tool being called, for the refusal.</param>
    /// <returns>What the caller said it was for.</returns>
    private static string Why(JsonObject? arguments, string tool) =>
        Optional(arguments, SessionToolSurface.WhyParameter)
        ?? throw new SessionToolException(SessionErrors.WhyMissing(tool));

    /// <summary>
    /// <c>browserai_page_tool</c>'s argument object, required and unexamined.
    /// </summary>
    /// <remarks>
    /// <b>It is checked for being an object and for nothing else.</b> What is
    /// inside it has to satisfy a schema the PAGE wrote, which BrowserAI has
    /// never seen and does not validate -- and neither does upstream, which hands
    /// the whole object to the page's handler verbatim. A clone is taken so the
    /// node that goes to the child cannot be the caller's own, which the SDK may
    /// still read after this call.
    /// </remarks>
    /// <param name="arguments">The caller's arguments.</param>
    /// <returns>A detached copy of the object to send.</returns>
    /// <exception cref="SessionToolException">It is absent, or it is not an object.</exception>
    private static JsonNode ArgumentObject(JsonObject? arguments)
    {
        if (arguments?[SessionToolSurface.ArgumentsParameter] is not { } value
            || value.GetValueKind() is JsonValueKind.Null)
        {
            throw new SessionToolException(
                $"'{SessionToolSurface.ArgumentsParameter}' is required and was not given. Pass an empty object for a page tool that takes nothing: BrowserAI will not invent one, because what reaches the page is exactly what you wrote here.");
        }

        return value.GetValueKind() is JsonValueKind.Object
            ? value.DeepClone()
            : throw new SessionToolException(
                $"'{SessionToolSurface.ArgumentsParameter}' must be an object, and it arrived as {ArgumentKind.Of(value)}. Nothing was done.");
    }

    internal static string Required(JsonObject? arguments, string name) =>
        Optional(arguments, name)
        ?? throw new SessionToolException(
            $"'{name}' is required and was not given. BrowserAI has no default for it, because a default is a decision made on the caller's behalf that the caller never notices making.");

    private static string? Optional(JsonObject? arguments, string name)
    {
        if (arguments?[name] is not { } value || value.GetValueKind() is JsonValueKind.Null)
        {
            return null;
        }

        if (value.GetValueKind() is not JsonValueKind.String)
        {
            throw new SessionToolException($"'{name}' must be a string, and it arrived as {ArgumentKind.Of(value)}. Nothing was done.");
        }

        var text = value.GetValue<string>();

        return string.IsNullOrWhiteSpace(text)
            ? throw new SessionToolException($"'{name}' was given as an empty string, which names nothing. Give it a value or leave it out.")
            : text;
    }

    /// <summary>
    /// A whole number an argument carried, or <see langword="null"/> when it
    /// carried none.
    /// </summary>
    /// <remarks>
    /// <b>A named refusal for every wrong shape, never a parse that happens to
    /// work.</b> <c>"3"</c> is a string and is refused, not coerced:
    /// a schema says <c>integer</c>, and a server that quietly accepts the
    /// string form teaches a model that the schema is advisory. A fraction is
    /// refused for the same reason -- page 1.5 is not a page.
    /// </remarks>
    /// <param name="arguments">The call's arguments.</param>
    /// <param name="name">The argument.</param>
    /// <returns>The number.</returns>
    private static long? Number(JsonObject? arguments, string name)
    {
        if (arguments?[name] is not { } value || value.GetValueKind() is JsonValueKind.Null)
        {
            return null;
        }

        if (value.GetValueKind() is not JsonValueKind.Number)
        {
            throw new SessionToolException(
                $"'{name}' must be a whole number, and it arrived as {ArgumentKind.Of(value)}. Nothing was done.");
        }

        // ⚠️ Corrected 2026-10-10, the texts polish, page #37 (previously "it arrived as
        // '<the raw text>'. Nothing was changed."): a number BrowserAI cannot read as a
        // whole one is named the way every other refusal names a number.
        return value.GetValue<JsonElement>().TryGetInt64(out var number)
            ? number
            : throw new SessionToolException(
                $"'{name}' must be a whole number, and it arrived as {ArgumentKind.Of(value)}. Nothing was done.");
    }

    private static bool? Flag(JsonObject? arguments, string name)
    {
        if (arguments?[name] is not { } value || value.GetValueKind() is JsonValueKind.Null)
        {
            return null;
        }

        return value.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new SessionToolException($"'{name}' must be true or false, and it arrived as {ArgumentKind.Of(value)}. Nothing was done."),
        };
    }

    /// <summary>
    /// The family a call named, normalised to the spelling upstream uses.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Normalised and not echoed, because the answer is written to
    /// <c>browserai.data</c> and read back forever.</b> The comparison is
    /// case-insensitive so <c>"Firefox"</c> is accepted, and what is stored is
    /// the canonical member of <see cref="ProvisionedBrowsers.Families"/> -- the
    /// same string <c>browsers.json</c> keys on, the config generator writes as
    /// <c>browserName</c>, and the provisioner mutex hashes.
    /// </para>
    /// <para>
    /// ⚠️ <b>The accepted set is a parameter since 2026-08-19, and the two
    /// callers pass different sets on purpose.</b> <c>browserai_init</c> passes
    /// <see cref="ProvisionedBrowsers.Families"/>, because a session's browser is
    /// a thing that renders web pages; <c>browserai_reinstall_browser</c> passes
    /// <see cref="ProvisionedBrowsers.ReinstallTargets"/>, which adds
    /// <c>shared</c>. Before that this method read <c>Families</c> directly, so
    /// widening the reinstall would have widened <c>init</c> in the same edit and
    /// nothing would have failed -- a session could then have been opened against
    /// a codec.
    /// </para>
    /// </remarks>
    /// <param name="arguments">The call's arguments.</param>
    /// <param name="name">The parameter to read, which differs between the two callers.</param>
    /// <param name="fallback">What an absent argument means, or <see langword="null"/> to require one.</param>
    /// <param name="accepted">What this caller accepts, which is also what the refusal lists.</param>
    /// <returns>The canonical name, spelled the way this build spells it.</returns>
    private static string Browser(JsonObject? arguments, string name, string? fallback, IReadOnlyList<string> accepted)
    {
        var asked = (fallback is null ? Required(arguments, name) : Optional(arguments, name)) ?? fallback;

        foreach (var value in accepted)
        {
            if (string.Equals(asked, value, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        throw new SessionToolException(
            $"'{asked}' is not something this build provisions. The {accepted.Count.ToString(CultureInfo.InvariantCulture)} accepted values are: "
            + $"{string.Join(", ", accepted)}. Nothing was changed.");
    }

    /// <summary>
    /// The per-run arguments one <c>init</c> or <c>resume</c> call gave.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Read the same way on both calls, deliberately.</b> ⚠️ <i>Corrected 2026-10-08
    /// (previously "None of these is written to the record, so there is nothing to read
    /// back and nothing a resume could contradict: a session created at one viewport is
    /// resumed at another without being destroyed first.")</i>: since F2 d each run's
    /// settings are recorded and a resume is compared with them, so a session created at
    /// one viewport is resumed at another after one hold-back, still without being
    /// destroyed first. Nothing is read back INTO a call: one that leaves an optional
    /// setting out asks for its default.
    /// </para>
    /// <para>
    /// ⚠️ <b><c>consoleLevel</c> was here until 2026-08-20 and is gone.</b> The
    /// console level is <c>debug</c> always: measured, <c>error</c> to
    /// <c>debug</c> costs +1 character on a navigation response and +5
    /// otherwise, because the events line is a pointer and not the message
    /// text -- and <c>browser_console_messages</c> already takes its own read
    /// level, which can be lowered at the moment of asking where a capture level
    /// chosen at <c>init</c> cannot be raised retroactively.
    /// </para>
    /// </remarks>
    /// <param name="arguments">The call's arguments.</param>
    /// <returns>What this launch was asked for.</returns>
    private RunOptions Run(JsonObject? arguments)
    {
        // The machine as it is at this call: this process outlives a journey to another time
        // zone. See HostRegion.
        var machine = _environment.HostRegion();

        return new()
        {
            Viewport = Viewport(arguments),
            Device = Device(arguments),
            Locale = Optional(arguments, "locale") ?? machine.Locale,
            TimeZone = Optional(arguments, "timezone") ?? machine.TimeZone,
            IgnoreHttpsErrors = Flag(arguments, "ignoreHTTPSErrors") ?? false,
            CaptureNetwork = Flag(arguments, "captureNetwork") ?? false,
        };
    }

    // ⚠️ DELETED 2026-10-08: `Unapplied`, which listed every per-run argument a resume
    // PASSED that differed from what the live session's browser was launched with, as
    // "'name' (running: value, asked: value)", for Q324 a's refusal. F2 d compares every
    // setting, a left-out one at its default, in `SettingsHoldBack.Differences`.

    /// <summary>
    /// The per-run settings an <c>init</c> or a <c>resume</c> asks for: the four it
    /// states, and the five it may leave to this machine's defaults.
    /// </summary>
    /// <remarks>
    /// <b>F2, decided 2026-10-08 by the maintainer</b>: <c>headed</c>,
    /// <c>transcript</c>, <c>captureNetwork</c> and <c>idleMinutes</c> are stated on
    /// every call, and a call that leaves any out is refused naming every one it left
    /// out, before anything is read or created. A wrong type is refused by the reader of
    /// each, as before.
    /// </remarks>
    /// <param name="tool">The tool called, which the refusal names.</param>
    /// <param name="arguments">The call's arguments.</param>
    /// <returns>What the call asks for, every optional setting it left out at its default.</returns>
    /// <exception cref="SessionToolException">A stated setting is missing or is not a value it takes.</exception>
    private SessionRunSettings Asked(string tool, JsonObject? arguments)
    {
        var missing = RunSettingNames.Stated.Where(name => arguments?[name] is null).ToList();

        if (missing.Count is not 0)
        {
            throw new SessionToolException(SessionErrors.SettingsNotStated(tool, missing));
        }

        return new SessionRunSettings(
            Flag(arguments, RunSettingNames.Headed) ?? false,
            Flag(arguments, RunSettingNames.Transcript) ?? false,
            Flag(arguments, RunSettingNames.Debug) ?? false,
            Run(arguments),
            IdleSetting.From(arguments) ?? throw new SessionToolException(SessionErrors.SettingsNotStated(tool, [IdleSetting.ParameterName])));
    }

    /// <summary>The device a call named, or <see langword="null"/>: 241 a, 2026-12-28.</summary>
    /// <param name="arguments">The call's arguments.</param>
    /// <returns>Playwright's name for it.</returns>
    /// <exception cref="SessionToolException">Playwright has none of that name, or the call names a viewport as well.</exception>
    private static string? Device(JsonObject? arguments)
    {
        if (Optional(arguments, RunSettingNames.Device) is not { } asked)
        {
            return null;
        }

        if (DeviceCatalogue.Find(asked) is not { } device)
        {
            throw new SessionToolException(SessionErrors.DeviceUnknown(asked, DeviceCatalogue.Near(asked)));
        }

        return arguments?[RunSettingNames.Viewport] is null ? device.Name : throw new SessionToolException(SessionErrors.DeviceAndViewport());
    }

    /// <summary>The viewport a call named, or the default.</summary>
    /// <remarks>
    /// <b>Refused, not clamped.</b> A caller that wrote <c>1920</c> meant
    /// something, and a server that silently substituted 1920×1080 for it would
    /// answer every later question about the page at a size the caller never
    /// chose. The refusal names the form and the bounds.
    /// </remarks>
    /// <param name="arguments">The call's arguments.</param>
    /// <returns>The size.</returns>
    private static ViewportSize Viewport(JsonObject? arguments)
    {
        if (Optional(arguments, "viewport") is not { } asked)
        {
            return BrowserConfiguration.DefaultViewport;
        }

        return ViewportSize.TryParse(asked, out var size)
            ? size
            : throw new SessionToolException(
                $"'viewport' = '{asked}' is not a size BrowserAI accepts. Write it as WIDTHxHEIGHT in CSS pixels -- '{BrowserConfiguration.DefaultViewport}' is the default -- with each side between "
                + $"{ViewportSize.Smallest.ToString(CultureInfo.InvariantCulture)} and {ViewportSize.Largest.ToString(CultureInfo.InvariantCulture)}. "
                + "Nothing was created and nothing was changed. It is refused, not rounded to the nearest thing that works, because a size you did not choose is one every later screenshot is silently taken at.");
    }
}

/// <summary>What one authored tool produced.</summary>
/// <param name="Text">What to tell the caller.</param>
/// <param name="IsError">Whether this is a refusal and not an answer.</param>
internal sealed record ToolOutcome(string Text, bool IsError)
{
    /// <summary>Told in the moment before the answer goes out: <see cref="Proxy.CallAnswer.GoesOut"/>.</summary>
    public Action? GoesOut { get; init; }
}

/// <summary>
/// An authored tool refusing what it was asked, with a recovery in its message.
/// </summary>
internal sealed class SessionToolException : Exception
{
    /// <summary>Creates the exception with no message.</summary>
    public SessionToolException()
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">What is wrong, and how to recover.</param>
    public SessionToolException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">What is wrong, and how to recover.</param>
    /// <param name="innerException">What went wrong underneath.</param>
    public SessionToolException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Source-generated log messages for the session tools.</summary>
/// <remarks>Event ids start at 40, after <see cref="SessionLog"/>'s 1-8 and <see cref="SessionIndexLog"/>'s 20s.</remarks>
internal static partial class SessionToolLog
{
    /// <summary>A session was opened, by init or by resume.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="directory">The session directory.</param>
    /// <param name="headed">Whether this run of the session opened a window.</param>
    /// <param name="createdHere">Whether this connection created it.</param>
    [LoggerMessage(EventId = 40, Level = LogLevel.Information, Message = "Session open at {Directory}, headed: {Headed}; created by this connection: {CreatedHere}.")]
    public static partial void Opened(ILogger logger, string directory, bool headed, bool createdHere);

    /// <summary>
    /// The <c>why</c> a caller gave for one session-scoped call.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Information and not Debug, and it goes to the SESSION's own log
    /// and not to the process log.</b> The audience is whoever opens this
    /// directory next, and a level a caller has to turn on is a level that was
    /// off when the interesting call happened. ⚠️ <i>Corrected 2026-12-28 with the maintainer's
    /// 256 a by addition</i>: that reader has the session's record, which keeps every
    /// <c>why</c>. This line reaches the shared log, and only with the session's
    /// <c>debug</c> on.
    /// </para>
    /// <para>
    /// <b>The text is the caller's, unmodified.</b> It is free text from a model
    /// and it is written into a file another model may read, which is the same
    /// channel <c>purpose</c> is -- but it is not replayed into a tool answer, so
    /// the framing that guards <c>purpose</c> is not needed here and would be
    /// noise in a log line.
    /// </para>
    /// </remarks>
    /// <param name="logger">The session's own logger.</param>
    /// <param name="tool">The tool the caller named.</param>
    /// <param name="why">What the caller said it was for.</param>
    [LoggerMessage(EventId = 47, Level = LogLevel.Information, Message = "{Tool}: {Why}")]
    public static partial void Why(ILogger logger, string tool, string why);

    /// <summary>
    /// The <c>why</c> a caller gave for a call against a session that is not
    /// open.
    /// </summary>
    /// <remarks>
    /// <b>It names the directory because it has to.</b> A closed session has no
    /// log of its own open, so this goes to the machine-wide process log, where
    /// a line saying only <i>"browserai_change_purpose: because X"</i> could be
    /// about any session on the machine.
    /// </remarks>
    /// <param name="logger">The process log.</param>
    /// <param name="tool">The tool the caller named.</param>
    /// <param name="directory">The session directory.</param>
    /// <param name="why">What the caller said it was for.</param>
    [LoggerMessage(EventId = 48, Level = LogLevel.Information, Message = "{Tool} on the closed session at {Directory}: {Why}")]
    public static partial void WhyForClosedSession(ILogger logger, string tool, string directory, string why);

    /// <summary>A resume found the recorded path gone and repaired the record.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="recorded">The path the record named.</param>
    /// <param name="actual">Where the directory is now.</param>
    [LoggerMessage(
        EventId = 41,
        Level = LogLevel.Warning,
        Message = "Session directory moved: browserai.data recorded '{Recorded}', which no longer exists, and the session was opened at '{Actual}'. The record has been repaired.")]
    public static partial void DirectoryMoved(ILogger logger, string recorded, string actual);

    /// <summary>A session directory was deleted.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="directory">The session directory.</param>
    /// <param name="couldNotRemove">How many items survived the delete.</param>
    [LoggerMessage(EventId = 42, Level = LogLevel.Information, Message = "Session destroyed at {Directory}; {CouldNotRemove} item(s) could not be removed.")]
    public static partial void Destroyed(ILogger logger, string directory, int couldNotRemove);

    /// <summary>A session's purpose was replaced.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="directory">The session directory.</param>
    /// <param name="previous">What it was.</param>
    /// <param name="purpose">What it is now.</param>
    [LoggerMessage(EventId = 43, Level = LogLevel.Information, Message = "Purpose of {Directory} changed from '{Previous}' to '{Purpose}'.")]
    public static partial void PurposeChanged(ILogger logger, string directory, string previous, string purpose);

    /// <summary>The directory was locked and the child could not be started.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="directory">The session directory.</param>
    /// <param name="failure">Why.</param>
    [LoggerMessage(EventId = 44, Level = LogLevel.Error, Message = "Session at {Directory} was locked but its browser runtime could not be started; the lock has been released.")]
    public static partial void CouldNotOpen(ILogger logger, string directory, Exception failure);

    /// <summary>A browser-needing call was refused because its browser could not be installed.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="tool">The tool that was called.</param>
    /// <param name="browser">The family.</param>
    [LoggerMessage(
        EventId = 45,
        Level = LogLevel.Information,
        Message = "'{Tool}' was refused because {Browser} could not be installed. The session stays open.")]
    public static partial void CallRefusedWithoutItsBrowser(ILogger logger, string tool, string browser);

    /// <summary>A call waits for its browser's download, and goes on by itself after it.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="tool">The tool that was called.</param>
    /// <param name="directory">The session directory.</param>
    /// <param name="browser">The family.</param>
    [LoggerMessage(
        EventId = 57,
        Level = LogLevel.Information,
        Message = "'{Tool}' on the session at {Directory} waits until {Browser} is downloaded, and goes on by itself after that.")]
    public static partial void WaitsForItsBrowser(ILogger logger, string tool, string directory, string browser);

    /// <summary>The provisioning state could not be read at all.</summary>
    /// <remarks>
    /// Logged and not turned into a refusal: the browser may well be
    /// installed, and a probe that cannot answer must not stand between a caller
    /// and a working session. If it is genuinely missing, the launch says so with
    /// its own cause.
    /// </remarks>
    /// <param name="logger">Where it goes.</param>
    /// <param name="browser">The family.</param>
    /// <param name="failure">Why.</param>
    [LoggerMessage(
        EventId = 46,
        Level = LogLevel.Warning,
        Message = "Whether {Browser} is provisioned could not be determined; the call was allowed through, not refused on a guess.")]
    public static partial void ProvisioningUnreadable(ILogger logger, string browser, Exception failure);

    /// <summary>A connection took over a session whose client had gone.</summary>
    /// <param name="logger">The session's own logger.</param>
    /// <param name="directory">The session directory.</param>
    /// <param name="connection">The connection that took it, as a person reads it.</param>
    [LoggerMessage(
        EventId = 51,
        Level = LogLevel.Information,
        Message = "The session at {Directory} was kept while no client drove it, and {Connection} drives it now; its browser never closed.")]
    public static partial void TakenOver(ILogger logger, string directory, string connection);

    /// <summary>A session's client went, and the host keeps the session.</summary>
    /// <param name="logger">The session's own logger.</param>
    /// <param name="directory">The session directory.</param>
    /// <param name="connection">The connection that ended.</param>
    /// <param name="until">What ends the session from here, in one clause.</param>
    [LoggerMessage(
        EventId = 52,
        Level = LogLevel.Information,
        Message = "The client driving the session at {Directory} went away ({Connection}). Its browser is kept {Until}.")]
    public static partial void KeptWithoutAClient(ILogger logger, string directory, string connection, string until);

    /// <summary>A session whose client went was released, and why.</summary>
    /// <param name="logger">The process log: the session's own stack is being torn down.</param>
    /// <param name="directory">The session directory.</param>
    /// <param name="why">Why it was released.</param>
    [LoggerMessage(
        EventId = 53,
        Level = LogLevel.Information,
        Message = "Released the session at {Directory}, which no client drove: {Why}")]
    public static partial void ReleasedWithoutAClient(ILogger logger, string directory, string why);

    /// <summary>Releasing a session whose client went failed, and the session is left to the process's own shutdown.</summary>
    /// <param name="logger">The process log.</param>
    /// <param name="directory">The session directory.</param>
    /// <param name="failure">Why.</param>
    [LoggerMessage(
        EventId = 54,
        Level = LogLevel.Error,
        Message = "Releasing the session at {Directory}, which no client drove, failed. Its child's job still ends its browser when this process ends.")]
    public static partial void ReleaseFailed(ILogger logger, string directory, Exception failure);

    /// <summary>A look into a session was answered, or refused, and its row is not in that session's record.</summary>
    /// <remarks>
    /// <b>The one place the look is kept then</b>, so it carries who looked and why, which is
    /// what the row would have said (the maintainer's 239.2, 2026-12-28).
    /// </remarks>
    /// <param name="logger">The process log.</param>
    /// <param name="by">Who looked.</param>
    /// <param name="directory">The session directory.</param>
    /// <param name="why">What they said it was for.</param>
    /// <param name="reason">Why the row could not be written.</param>
    [LoggerMessage(
        EventId = 55,
        Level = LogLevel.Warning,
        Message = "{By} looked at the session at {Directory}, and the look could not be written into the session's record. Their why: {Why} The reason: {Reason}")]
    public static partial void LookNotRecorded(ILogger logger, string by, string directory, string why, string reason);

    /// <summary>A destroy ended with the session's record still there, because something kept it open.</summary>
    /// <param name="logger">The process log.</param>
    /// <param name="directory">The session directory.</param>
    /// <param name="patience">How long the destroy waited for it.</param>
    /// <param name="couldNotRemove">How many items are left.</param>
    [LoggerMessage(
        EventId = 56,
        Level = LogLevel.Warning,
        Message = "The session at {Directory} is not destroyed yet: something kept its record open for the {Patience} the destroy waited. {CouldNotRemove} item(s) could not be removed, and the session stays in the index.")]
    public static partial void NotYetDestroyed(ILogger logger, string directory, TimeSpan patience, int couldNotRemove);

    /// <summary>A call waits for this machine's browsers, and goes on by itself after that.</summary>
    /// <param name="logger">The process log.</param>
    /// <param name="tool">The tool that was called.</param>
    /// <param name="why">What holds them.</param>
    [LoggerMessage(
        EventId = 58,
        Level = LogLevel.Information,
        Message = "'{Tool}' waits for this machine's browsers and goes on by itself after that: {Why}.")]
    public static partial void WaitsForTheBrowsers(ILogger logger, string tool, string why);

    /// <summary>A valid call was held back once, and its caller told how to go on.</summary>
    /// <param name="logger">The process log.</param>
    /// <param name="tool">The tool that was called.</param>
    /// <param name="directory">The session it named.</param>
    [LoggerMessage(
        EventId = 59,
        Level = LogLevel.Information,
        Message = "'{Tool}' on {Directory} was held back once. The same call goes through when it comes again.")]
    public static partial void CallHeldBack(ILogger logger, string tool, string directory);

    // Ids 49 and 50 were `ChildRelaunched` and `ChildNotRelaunched`, written by
    // the in-place relaunch a resume made from 2026-09-17 when it met a dead
    // child. Since 2026-10-03 that resume opens the session again through the
    // ordinary open path, which records the open itself, and nothing writes
    // either; the ids are not reused for anything else.
    //
    // RETIRED-EVENT-IDS: 49, 50
}
