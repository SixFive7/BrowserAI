// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Hosting;
using BrowserAI.Proxy;

namespace BrowserAI.Sessions;

/// <summary>
/// What BrowserAI's own tools say of a session that was opened, closed or deleted, and how they write
/// a time, an age, a size and a list.
/// </summary>
/// <remarks>
/// Apart from the tools, so that an answer is read and changed as text, and a test compares with the
/// very words. A refusal stands in <see cref="SessionErrors"/>.
/// </remarks>
internal static class SessionAnswers
{
    /// <summary>
    /// The sentence <c>browserai_destroy</c> uses when it could not remove everything.
    /// </summary>
    /// <remarks>
    /// A constant so that tests find the exact words. Destroy does not promise that the folder is
    /// gone, because Windows keeps a file that a browser still has mapped, and releases it only
    /// some time after the browser ended. It promises to name what is left.
    /// </remarks>
    public const string SurvivorsHeading = "item(s) could not be removed, because something still has them open:";

    /// <summary>
    /// How many of the items that are left an answer names. The count in its sentence is always the
    /// full one.
    /// </summary>
    public const int SurvivorsNamed = 20;

    /// <summary>
    /// What a resume says when it found this session's browser server dead and started a new one.
    /// </summary>
    /// <remarks>
    /// A browser server that crashes loses the same as one that is killed: cookies and
    /// <c>localStorage</c> in Chromium, <c>localStorage</c> in Firefox. Which store it is cannot be
    /// foretold, so the caller is told to read back.
    /// </remarks>
    public const string ChildWasRelaunched =
        "the browser server for this session had died, and this resume started a new one with the per-run settings it asked for. The session's directory, profile and log are on disk and "
        + "unchanged -- but what is on disk is not everything that was written: a browser that did not shut down cleanly had no chance "
        + "to write it to disk, and measurement says recent cookie and localStorage writes may be gone, while IndexedDB and CacheStorage survive. "
        + "Read any stored value back before you rely on it. Nothing that lived only in the old process survived it: anything a previous call left on a page is gone.";

    /// <summary>
    /// What a resume says about the browser that the first browser call will start.
    /// </summary>
    /// <remarks>
    /// A resumed Firefox session gets this only when its browser is not installed yet. Otherwise
    /// the resume starts the browser itself, and <see cref="TabRestore.Note"/> says what came
    /// back.
    /// </remarks>
    public const string WhatTheFirstBrowserCallReopens =
        "the first browser call after this starts the browser, and its own session restore reopens the tabs this profile last recorded, if any. "
        + "Refs from earlier snapshots do not carry over: call browser_tabs and browser_snapshot before you act, because the selected tab may not be the one you left.";

    /// <summary>
    /// The first line of a resume that asked for exactly what the live session runs with.
    /// </summary>
    /// <remarks>
    /// A purpose is the one thing such a resume changes, because it is a statement in the record
    /// and no setting of the run. No idle time is named, because the agent may have set another
    /// one.
    /// </remarks>
    /// <param name="browserUp">Whether the session's browser is up.</param>
    /// <param name="purposeChanged">Whether the call passed a purpose, which was recorded.</param>
    /// <param name="never">Whether the session's idle setting is never.</param>
    public static string AlreadyLive(bool browserUp, bool purposeChanged, bool never = false) =>
        $"The session is already live, so nothing changed{(purposeChanged ? " but its recorded purpose, which is now the one you passed" : string.Empty)}: "
        + (browserUp
            ? "its browser, its tabs and its settings are as they were."
            : "its browser is not up yet, and the first browser call starts it with the settings the session already has, or waits for a resume that is starting it.")
        + (never
            ? " It has no idle countdown, because its idle setting is never."
            : " This call started its idle countdown again, as every call that names the session does.");

    /// <summary>
    /// The sessions whose browser a resume starts itself, as the end of a sentence. See <see cref="TabRestore"/> and
    /// <see cref="DeviceTabs"/>.
    /// </summary>
    public const string StartsAtTheResume = "a Firefox session or one that acts as a phone or a tablet";

    /// <summary>What <c>browserai_close</c> answers once the browser has closed itself.</summary>
    public const string ClosedByTheAgent =
        "Closed. The browser closed itself, so what it held is written to disk, and the session is kept: its profile with the logins and cookies, its site storage, and its tabs with their history. "
        + "Every browser call that names this session is refused until browserai_resume opens it again. "
        + $"The tabs reopen when the browser starts again: at that resume in {StartsAtTheResume}, at the first browser call after it in any other.";

    /// <summary>What <c>browserai_close</c> answers when no browser was up.</summary>
    /// <remarks>
    /// The session is closed all the same, and no close is sent, because upstream would start a
    /// browser in order to close it.
    /// </remarks>
    public const string ClosedWithNoBrowserUp =
        "Closed. No browser had started in this session, so nothing was lost. "
        + "Every browser call that names this session is refused until browserai_resume opens it again.";

    /// <summary>
    /// What <c>browserai_close</c> answers when the browser did not finish closing within
    /// <see cref="SessionTimes.BrowserCloseCap"/>.
    /// </summary>
    /// <remarks>
    /// The browser is then killed, and Chromium can need 30 seconds to write a cookie to disk.
    /// </remarks>
    public const string ClosedWhenTheCapRanOut =
        "Closed, but the browser did not finish closing within a minute, so BrowserAI ended it: what it had not yet written to disk may be lost, recent cookie and localStorage writes first. "
        + "The session is kept with everything that reached the disk. Every browser call that names this session is refused until browserai_resume opens it again.";

    /// <summary>
    /// What <c>browserai_close</c> answers when the browser or its server ended before the close was
    /// answered, so that nobody can say whether the browser finished.
    /// </summary>
    public const string ClosedWhenTheServerEnded =
        "Closed, but the session's browser or its browser server ended before the browser had finished closing: what the browser had not yet written to disk may be lost, recent cookie and localStorage writes first. "
        + "The session is kept with everything that reached the disk. Every browser call that names this session is refused until browserai_resume opens it again.";

    /// <summary>
    /// What <c>browserai_close</c> answers when the browser server answered the close with an error
    /// before it came to closing the browser.
    /// </summary>
    public const string ClosedWhenTheCloseFailed =
        "Closed, but the browser server answered the close with an error, so BrowserAI ended the browser: what it had not yet written to disk may be lost, recent cookie and localStorage writes first. "
        + "The session is kept with everything that reached the disk. Every browser call that names this session is refused until browserai_resume opens it again.";

    /// <summary>
    /// What the session's log says of a call whose caller stopped waiting for the close it asked for:
    /// a <c>browserai_close</c>, or a resume with other settings.
    /// </summary>
    /// <param name="hadBegun">Whether the session was closing by then. A close first waits for a resume that is starting the browser.</param>
    public static string TheCallerLeftTheClose(bool hadBegun) =>
        hadBegun
            ? "The caller stopped waiting before the close was over. The close went on, and the session's browser server was ended once it was."
            : "The caller stopped waiting before the close had begun, so nothing was closed.";

    /// <summary>
    /// What the session's log says of a resume that found the session open, and no longer once the call
    /// was written down.
    /// </summary>
    public const string NoLongerLiveWhenItWasWritten =
        "The session was closed, or its browser server ended, while this call was being written down. The call then went on to open the session again.";

    /// <summary>
    /// What is said of the network capture when a browser did not close properly. The browser
    /// writes the HTTP Archive only as it closes.
    /// </summary>
    public const string TheCaptureIsLost =
        "This run's network capture is written only when the browser closes properly, so it is lost.";

    /// <summary>
    /// <see cref="TheCaptureIsLost"/> with a space before it, or nothing for a run that captures
    /// nothing.
    /// </summary>
    public static string AboutTheCapture(LiveSession live) =>
        live.Settings.Run.CaptureNetwork ? $" {TheCaptureIsLost}" : string.Empty;

    /// <summary>What <c>browserai_close</c> answers when the session was closed already.</summary>
    public static string AlreadyClosed(string reason) =>
        $"Nothing was done: this session was already closed. {reason} {SessionToolSurface.Resume} opens it again.";

    /// <summary>
    /// What <c>browserai_close</c> answers when the session's browser server had ended on its own.
    /// </summary>
    public const string ServerHadAlreadyEnded =
        "Nothing was done: this session's browser server had already ended, so there was no browser to close. "
        + "browserai_resume starts a new one. A browser that ends without a clean close keeps only what it had already written to disk.";

    /// <summary>
    /// What <c>browserai_close</c> answers for a session that exists and that no BrowserAI holds.
    /// <c>lastClose</c> is <c>null</c> when the record knows of no close.
    /// </summary>
    public static string NotOpenSoNothingToClose(string path, string? lastClose) =>
        $"Nothing was done: '{path}' is not open, so it has no browser to close. "
        + (lastClose is null ? string.Empty : $"Its last close: {lastClose} ")
        + $"{SessionToolSurface.Resume} opens it again.";

    /// <summary>
    /// What a resume says when the close it made to change the settings ran out of time.
    /// </summary>
    public const string SwitchedWhenTheCapRanOut =
        "the browser did not finish closing within a minute, so BrowserAI ended it before opening it with the new settings: what it had not yet written to disk may be lost, recent cookie and localStorage writes first.";

    /// <summary>
    /// What a resume says when the browser or its server ended during the close it made to change the
    /// settings.
    /// </summary>
    public const string SwitchedWhenTheServerEnded =
        "the session's browser or its browser server ended before the browser had finished closing for the new settings: what the browser had not yet written to disk may be lost, recent cookie and localStorage writes first.";

    /// <summary>
    /// What a resume says when the browser server answered the close it made to change the settings
    /// with an error.
    /// </summary>
    public const string SwitchedWhenTheCloseFailed =
        "the browser server answered the close for the new settings with an error, so BrowserAI ended the browser before opening it with them: what it had not yet written to disk may be lost, recent cookie and localStorage writes first.";

    /// <summary>
    /// What a resume says when it applied its settings by starting a new child, in a session that
    /// had no browser up.
    /// </summary>
    public const string AppliedWithNoBrowserUp =
        "no browser was up in this session, so this resume applied the per-run settings it was asked for by starting a new browser server. No page was open to lose.";

    /// <summary>
    /// What a resume says when it took over a session whose client had gone and whose browser was
    /// kept.
    /// </summary>
    public const string KeptWhileItsClientWasAway =
        "the client that was driving this session went away, and BrowserAI kept its browser running, so nothing was closed and nothing needed restoring: "
        + "the pages, tabs and everything in them are as they were left. Refs from snapshots taken before are still valid only while those pages are unchanged; take a new snapshot if you are unsure.";

    /// <summary>
    /// What a resume says when it opened a session whose browser had been closed: why it was
    /// closed, and what is kept after that kind of close.
    /// </summary>
    /// <param name="closure">How and when the browser was closed.</param>
    /// <param name="asking">
    /// The connection resuming, so that a close it made itself reads as its own.
    /// </param>
    public static string ResumedAfterAClose(SessionClosure closure, CallerConnection? asking = null)
    {
        ArgumentNullException.ThrowIfNull(closure);

        var kept = CloseReasons.WasACleanClose(closure)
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
    /// What a call that opened a session answers when the session was closed again before that.
    /// </summary>
    /// <param name="path">The session directory.</param>
    /// <param name="reason">Why it was closed, from <see cref="CloseReasons"/>.</param>
    /// <param name="notes">
    /// The call's own notes, each without its <c>NOTE: </c> prefix. The one about the first browser call is left out,
    /// because every browser call is refused until the next resume.
    /// </param>
    public static string ClosedBeforeTheAnswer(string path, string reason, IReadOnlyList<string> notes) =>
        $"The session at '{path}' was opened, and it was closed again before this call was answered, so no browser is open in it. {reason} "
        + $"Call {SessionToolSurface.Resume} with directory='{path}' again to open it."
        + string.Concat(notes.Where(static note => note is not WhatTheFirstBrowserCallReopens).Select(static note => $"\nNOTE: {note}"));

    /// <summary>
    /// What a resume says about a session this process did not hold: why its browser was last
    /// closed.
    /// </summary>
    public static string LastClosed(Statement<RecordedClose> close) =>
        $"why this session was last closed: {CloseReasons.Of(close)}";

    /// <summary>
    /// The line for a session whose record was last written by another version of BrowserAI.
    /// </summary>
    /// <remarks>
    /// A note and no refusal: only the caller's tool list can be out of date. It is on a resume and
    /// on <c>browserai_catch_up</c> and not on browser calls, where nobody would read it.
    /// </remarks>
    public static string ServedByADifferentVersion(string recorded) =>
        $"this session's record was last written by BrowserAI {recorded} and the BrowserAI serving you now is {BuildVersion.Current}. "
        + "Nothing is wrong and nothing needs repairing -- the directory, the profile and the log are unchanged and this session works normally. "
        + "What may be stale is the tool list you are calling from, because a tool name can have been added, removed or renamed between those two versions, and a call to a name that has gone reads as your mistake and not as a moved surface. "
        + "Your client keeps the list it fetched, so only a reconnect of BrowserAI or a new conversation brings the new one.";

    /// <summary>
    /// What a refused <c>browserai_destroy</c> adds when it had already closed the session.
    /// </summary>
    internal const string ClosedBeforeTheRefusal =
        " The session was open, and this call had already closed it and its browser before it met this. Nothing in the directory was deleted.";

    /// <summary>
    /// What a resume adds when it closed the session for other settings and then could not open it.
    /// </summary>
    internal const string ClosedBeforeTheReopening =
        " The session was open, and this call had already closed it to open it again with other settings, so it is closed now.";

    /// <summary>
    /// One line per item, up to <see cref="SurvivorsNamed"/>, and a sentence when the list was cut.
    /// </summary>
    /// <remarks>
    /// That sentence is not indented as the items are, or it would be read as one of them. An item names a file, and a
    /// page can have chosen that name, so what does not show in it is written out.
    /// </remarks>
    internal static string Listing(IReadOnlyList<string> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var listing = string.Join("\n", items.Take(SurvivorsNamed).Select(RecordText.Escape));

        return items.Count <= SurvivorsNamed ? listing : $"{listing}\n{TruncationNote(items.Count)}";
    }

    /// <summary>The sentence a cut list ends with.</summary>
    internal static string TruncationNote(int total) =>
        $"Only the first {SurvivorsNamed.ToString(CultureInfo.InvariantCulture)} are listed; the "
        + $"{total.ToString(CultureInfo.InvariantCulture)} above is the whole tally, so "
        + $"{(total - SurvivorsNamed).ToString(CultureInfo.InvariantCulture)} more are not named here.";

    /// <summary>What stands before a number that was counted in a folder of which a part could not be read, and nothing before any other.</summary>
    internal static string AtLeast(bool partly) => partly ? "at least " : string.Empty;

    /// <summary>
    /// The line that says how much a session wrote to <c>output\</c>, and that nothing takes it away by itself: not on a
    /// schedule, not at a size and not when the session closes. A caller gets the number and decides.
    /// </summary>
    /// <param name="bytes">What the files weigh together.</param>
    /// <param name="files">How many they are.</param>
    /// <param name="partly">Whether a part of the session's folder could not be read.</param>
    public static string OutputLine(long bytes, int files, bool partly) =>
        $"output: {AtLeast(partly)}{Sizes.Describe(bytes)} in {AtLeast(partly)}{files.ToString(CultureInfo.InvariantCulture)} file(s) -- "
        + $"BrowserAI never deletes any of it, on any schedule or at any size; {SessionToolSurface.Destroy} is what removes a session and everything under it.";

    /// <summary>
    /// A duration in the largest unit that does not round to zero. Whole minutes and seconds take
    /// the singular at one; days and hours carry a decimal and stay plural.
    /// </summary>
    internal static string Age(TimeSpan span) =>
        span switch
        {
            { TotalDays: >= 1 } => $"{span.TotalDays.ToString("F1", CultureInfo.InvariantCulture)} days",
            { TotalHours: >= 1 } => $"{span.TotalHours.ToString("F1", CultureInfo.InvariantCulture)} hours",
            { TotalMinutes: >= 1 } => Whole(span.TotalMinutes, "minute"),
            _ => Whole(Math.Max(0, span.TotalSeconds), "second"),
        };

    /// <summary>
    /// A figure rounded to a whole number of a unit, for example <c>1 minute</c> or <c>3
    /// minutes</c>.
    /// </summary>
    public static string Whole(double figure, string unit)
    {
        var whole = figure.ToString("F0", CultureInfo.InvariantCulture);
        return whole is "1" ? $"1 {unit}" : $"{whole} {unit}s";
    }

    public static string Megabytes(long bytes) =>
        ((double)bytes / (1024 * 1024)).ToString("F1", CultureInfo.InvariantCulture) + " MiB";

    public static string Stamp(DateTimeOffset moment) => moment.ToString("O", CultureInfo.InvariantCulture);
}
