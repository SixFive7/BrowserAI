// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>The durations BrowserAI reads about a session, declared once.</summary>
internal static class SessionTimes
{
    /// <summary>How long a browser without a window may go unused before it is closed, when the agent sets no other time.</summary>
    public static TimeSpan BrowserIdlePeriod { get; } = TimeSpan.FromMinutes(HiddenIdleMinutes);

    /// <summary>
    /// The idle setting, in minutes, of a session without a window when the call names none. Long
    /// enough that the time an agent thinks between two calls closes no browser.
    /// </summary>
    public const int HiddenIdleMinutes = 10;

    /// <summary>
    /// The idle setting, in minutes, of a session with a window when the call names none. A window
    /// nobody uses then closes overnight and lets an update in. A person's input counts as use.
    /// </summary>
    public const int VisibleIdleMinutes = 60;

    /// <summary>
    /// How long Playwright's trace viewer goes on serving a trace folder after its last request. The
    /// viewer does not say when its tab closes, so only quiet tells that nobody uses it.
    /// </summary>
    public static TimeSpan TraceViewerLinger { get; } = TimeSpan.FromMinutes(VisibleIdleMinutes);

    /// <summary>
    /// How long Chromium's cookie store holds a change before it commits it to disk: the longest such
    /// time among the stores a page writes.
    /// </summary>
    /// <remarks>
    /// Chromium 160.0.8195.19 lost a cookie when it was killed up to 29.7 s after the write, and kept it
    /// from 30.6 s. The interval is a constant in Chromium's
    /// <c>net/extras/sqlite/sqlite_persistent_cookie_store.cc</c>. How to check it again is in
    /// <c>internals/facts/chromium.md</c>.
    /// </remarks>
    public static TimeSpan ChromiumCookieCommitInterval { get; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long every clean close BrowserAI makes gives the browser to answer <c>browser_close</c>
    /// before the child is ended anyway.
    /// </summary>
    /// <remarks>
    /// A close that answers takes little more than a second. One that does not is followed by a hard
    /// kill, which keeps only what the browser had committed by then. Twice the longest commit
    /// interval means that every write made before the close began is on disk by the end of it, on a
    /// slow system too.
    /// </remarks>
    public static TimeSpan BrowserCloseCap { get; } = ChromiumCookieCommitInterval * 2;

    /// <summary>
    /// How often a visible session's browser window is checked for a person's keyboard or mouse input,
    /// by one timer for the whole process. Short against the shortest idle time an agent can set, one
    /// minute, and more than the one second Microsoft asks of a periodic timer for the sake of power.
    /// </summary>
    public static TimeSpan VisibleInputCheckInterval { get; } = TimeSpan.FromSeconds(2);

    /// <summary>How late Windows may run each visible-input check, so that its wake-up can share one with another timer's.</summary>
    public static TimeSpan VisibleInputCheckTolerance { get; } = TimeSpan.FromSeconds(1);

    /// <summary>How long a session's child gets to answer <c>initialize</c> before it is called hung. <c>ChildConnection.ChildInitializationHang</c> says why.</summary>
    public static TimeSpan ChildInitializationHang { get; } = TimeSpan.FromMinutes(10);

    /// <summary>How long the readers of a child's output are given to drain after the child exits: a session's child, and a browser's installer.</summary>
    public static TimeSpan ChildStandardErrorDrain { get; } = TimeSpan.FromSeconds(2);

    /// <summary>How long a child gets to exit after its stdin closes before its job is closed.</summary>
    public static TimeSpan ChildShutdown { get; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a teardown waits for every process of a child's tree to be gone once its job is closed, and what a sweep gives a stray it ended.</summary>
    public static TimeSpan ChildTreeEnd { get; } = TimeSpan.FromSeconds(30);

    /// <summary>How long asking a browser build for its headed user agent may take before BrowserAI launches with its own. <c>HeadedUserAgent.AskBound</c> says why.</summary>
    public static TimeSpan HeadedUserAgentAskBound { get; } = TimeSpan.FromMinutes(2);

    /// <summary>How recently an instance directory may have been touched and still be spared by a sweep, because its process may be starting.</summary>
    public static TimeSpan InstanceDirectoryYoungAge { get; } = TimeSpan.FromMinutes(5);

    /// <summary>How long the background, at its end, goes on asking for its instance directory's removal while something still has a file in it open.</summary>
    public static TimeSpan InstanceDirectoryRemoval { get; } = TimeSpan.FromSeconds(2);

    /// <summary>How often a headed session whose client went is asked whether its browser is still up.</summary>
    public static TimeSpan DetachedWindowLook { get; } = TimeSpan.FromSeconds(15);

    /// <summary>How long a reader waits out a rename that is replacing the file it opens, a writer a holder of the file it replaces or of a session's first index entry, and a destroy whatever has the session's record open.</summary>
    public static TimeSpan RenameBudget { get; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a reader of a small text file of BrowserAI's own, such as the switch for agents' own code, waits for whoever holds it.</summary>
    public static TimeSpan TextRecordPatience { get; } = TimeSpan.FromSeconds(2);

    /// <summary>The first pause of those loops, in milliseconds. Doubled after every refusal.</summary>
    public const int RenameRetryFirstDelayMilliseconds = 5;

    /// <summary>The longest pause of those loops, in milliseconds.</summary>
    public const int RenameRetryLongestDelayMilliseconds = 100;

    /// <summary>How long a rename over a session-index entry that stands already keeps retrying. A session's first entry gets <see cref="RenameBudget"/>.</summary>
    public static TimeSpan IndexMoveBudget { get; } = TimeSpan.FromMilliseconds(500);

    /// <summary>The first pause between two tries of that rename, in milliseconds. Doubled after every refusal.</summary>
    public const int IndexMoveRetryFirstDelayMilliseconds = 5;

    /// <summary>The longest pause between two tries of that rename, in milliseconds.</summary>
    public const int IndexMoveRetryLongestDelayMilliseconds = 50;

    /// <summary>
    /// How long a walk over the session index waits for records that cannot be read just now, all of
    /// them together. A holder that is just ending lets go within it, and a full volume refuses every
    /// record until somebody makes room.
    /// </summary>
    public static TimeSpan IndexRecordPatience { get; } = TimeSpan.FromSeconds(2);

    /// <summary>How old the session index's own rename litter must be before a sweep clears it.</summary>
    public static TimeSpan IndexLitterAge { get; } = TimeSpan.FromHours(1);

    /// <summary>The first pause of the loop that waits out a transient refusal to open a session's record, in milliseconds. Doubled after every refusal.</summary>
    public const int RecordReadRetryFirstDelayMilliseconds = 5;

    /// <summary>The longest pause of that loop, in milliseconds.</summary>
    public const int RecordReadRetryLongestDelayMilliseconds = 100;

    /// <summary>
    /// How long a reader of a session's record asks again for an open SQLite could not make while the
    /// record is there.
    /// </summary>
    /// <remarks>
    /// What passes is a deletion beside the open, which holds a file for an instant
    /// (<c>internals/facts/windows.md</c>). What does not is a directory this process may not write into,
    /// whose refusal comes this much later. Counted from the first refusal, so there is always one
    /// more try: SQLite waits about 1.4 s of its own on a <c>browserai.data</c> another program keeps
    /// to itself.
    /// </remarks>
    public static TimeSpan RecordReopenPatience { get; } = TimeSpan.FromMilliseconds(250);

    /// <summary>How long Playwright tries one action on a page, such as a click, some text or a screenshot, before it says why it could not.</summary>
    /// <remarks>
    /// Playwright's own five seconds run out on a busy PC while nothing is wrong. A longer time costs something only
    /// when the page is the cause, a button that something covers for example: the agent is told so this much later.
    /// It ends <c>RelayConstants.AnswerMargin</c> before a call has to be answered, so that Playwright's own words are
    /// the call's first answer and not <c>still_running</c>.
    /// </remarks>
    public static TimeSpan ActionLimit { get; } = TimeSpan.FromSeconds(30);

    /// <summary>How long Playwright waits for a page to open.</summary>
    /// <remarks>
    /// A call that opens a page may outlast its first answer, so this ends as far before the second one, which the
    /// agent gets from <c>browserai_wait_for_result</c>. Playwright's own limit is a minute.
    /// </remarks>
    public static TimeSpan NavigationLimit { get; } = TimeSpan.FromSeconds(75);

    /// <summary>How long BrowserAI waits for a page's own tool to answer. <c>SessionToolSurface.PageToolBudget</c> says why.</summary>
    public static TimeSpan PageToolBudget { get; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// How old the measurement of the session folders may be and still be shown without its age, and
    /// before a listing starts a new one. An open browser writes all the time, so every size is old at
    /// once; a minute keeps the listings of one task on one measurement.
    /// </summary>
    public static TimeSpan FolderSizesFreshFor { get; } = TimeSpan.FromMinutes(1);

    /// <summary>How often a Firefox session's resume asks for the tab list while Firefox's session restore reopens the tabs. One list costs the child milliseconds.</summary>
    public static TimeSpan TabRestorePoll { get; } = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// The least time that a Firefox session's tab list must stay the same, once a reopened tab is up, before its
    /// resume says what came back. Tabs come up one by one, and one whose server is gone comes up about
    /// 1.8 s after the others, so a shorter quiet misses it. A browser that needed longer to start is given as
    /// long as that start took, because its tabs are slower by as much.
    /// </summary>
    public static TimeSpan TabRestoreQuiet { get; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// The longest a Firefox session's resume waits for the restore, counted from the first tab list's
    /// answer, so that a slow launch does not eat it. A tab whose server is gone takes about 1.8 s, and
    /// much longer on a PC that is very busy. A profile that holds a session file and reopens nothing
    /// costs the whole wait, so it stays inside the call's first answer. The look at which tabs show
    /// Firefox's error page is a part of it.
    /// </summary>
    public static TimeSpan TabRestoreWait { get; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long an opening waits for the browser servers it starts altogether, with the start of the
    /// browser in a resume that does that itself. Playwright gives a launch three minutes and the restore
    /// has <see cref="TabRestoreWait"/>, so only a server that has stopped answering reaches this.
    /// </summary>
    public static TimeSpan BrowserStartCap { get; } = TimeSpan.FromMinutes(5);

    /// <summary>How long provisioning may make no progress at all before its job is closed.</summary>
    public static TimeSpan ProvisioningStallCap { get; } = TimeSpan.FromMinutes(10);

    /// <summary>How long everything after a browser's own directory first appears may take.</summary>
    public static TimeSpan ProvisioningExtractionCap { get; } = TimeSpan.FromHours(1);

    /// <summary>How often provisioning's phase watcher looks.</summary>
    public static TimeSpan ProvisioningPoll { get; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long after an install that failed the next one may start. Without a pause every browser call
    /// after a failure starts another, and on a full disk each downloads Chromium's 331 MB up to five
    /// times.
    /// </summary>
    public static TimeSpan ProvisioningRetryPause { get; } = TimeSpan.FromMinutes(5);

    /// <summary>The most time that counts for provisioning's caps between two looks. A longer gap is a computer that slept, and the installer with it.</summary>
    public static TimeSpan ProvisioningLongestLook { get; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How long the start of a browser's installer waits for Windows to say which proxy it uses for one site. With a
    /// proxy script Windows fetches and runs that first, and on a network without an answer it may look
    /// for one for a long time.
    /// </summary>
    public static TimeSpan WindowsProxyAnswer { get; } = TimeSpan.FromSeconds(30);

    /// <summary>Playwright's own per-socket stall timeout on a browser download, which BrowserAI never sets.</summary>
    public static TimeSpan UpstreamDownloadStallTimeout { get; } = TimeSpan.FromSeconds(30);

    /// <summary>The bounded wait on a session directory's own gate. <c>LockScopes.PerDirectoryGate</c> says why.</summary>
    public static TimeSpan PerDirectoryGate { get; } = TimeSpan.FromSeconds(120);

    /// <summary>
    /// How long the row of a look waits for another writer of the session's record before the look is
    /// answered without it. Two programs that each wrote 1,000 lines to one store waited 50 ms at the
    /// longest.
    /// </summary>
    public static TimeSpan LookRecordPatience { get; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long the result of a call that answered <c>still_running</c> can be fetched once it is
    /// ready. A timer of its own ends it, so nothing waits for the next call to free the memory.
    /// </summary>
    public static TimeSpan ResultKeptFor { get; } = TimeSpan.FromHours(1);

}