// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI;

/// <summary>
/// The waits between BrowserAI's own processes and on Windows and the tools it calls,
/// and how long its process log is kept, declared once.
/// </summary>
/// <remarks>
/// <para>
/// <b>One of the named classes of the numbers index</b>, decision F3 of the
/// one-binary build, the maintainer's words of 2026-10-07 verbatim: <i>"Maybe we should
/// start tracking all magical numbers used in this project in an index of sorts so
/// that we can at a later date re-check the data by using the provenance of these
/// records to re-determine if the number is still accurate?"</i> Every number here has a
/// row in <see href="../../internals/kb/numbers.md">the numbers index</see> that says what it
/// governs, where it came from and how to check it again, and <c>NumbersIndexTests</c>
/// holds the two against each other in both directions. A literal duration anywhere
/// else in the product is a red build.
/// </para>
/// <para>
/// <b>Each member here is the value of a member its owner keeps</b>, so the code that
/// reads it did not move: <c>CoordinatorProtocol.HandOutBound</c> is
/// <see cref="HandOutBound"/>, and the remarks on the owner still say why the value
/// is what it is.
/// </para>
/// </remarks>
internal static class ProcessBounds
{
    /// <summary>
    /// How long a folder link's start waits for the background's answer, and how long a
    /// person's start waits before it tells the person that it is still waiting: 10 s. The
    /// value of <c>CoordinatorProtocol.HandOutBound</c>.
    /// </summary>
    public static TimeSpan HandOutBound { get; } = TimeSpan.FromSeconds(10);

    // ⚠️ DELETED 2026-10-10, by the maintainer's decision "9 a": ServerPipeCallBound,
    // 500 ms, the value of ServerPipeProtocol.CallBound, how long a client gave one
    // call on a server's own pipe. The pipe per server and its client went with S a
    // on 2026-10-08, nothing read the bound after that, and it went with
    // ServerPipeProtocol. Its row left internals/kb/numbers.md the same day.

    // ⚠️ DELETED 2026-10-11, by the maintainer's decision 34 d: BackgroundFirstFrameBound,
    // 10 s, the value of BackgroundServer.FirstFrameBound, how long a connection to the
    // background could take to send its first message. That bound is
    // RelayConstants.HoldBound since that day, and its row left internals/kb/numbers.md the same
    // day. Corrected 2026-12-28 by addition: it is RelayConstants.HangBound now, still
    // 150 s, because a relay holds a call for 45 s since then.

    /// <summary>
    /// How long one look for the background waits while every instance of its pipe is
    /// busy: 2 s. The value of <c>BackgroundFinder.BusyBound</c>.
    /// </summary>
    public static TimeSpan BackgroundBusyBound { get; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long a client waits before it asks again for a pipe whose every instance was
    /// busy: 10 ms. Read by <c>BackgroundClient.AskAsync</c> and <c>BackgroundFinder</c>.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-11 with the maintainer's decision 54</b>, in place of
    /// <c>WaitNamedPipeW</c>, which parked its caller until an instance was free. The
    /// background makes its next instance before it hands a connection over, so a busy
    /// pipe lasts the instant between the two, and a short delay between two asks is all
    /// that window needs.
    /// </remarks>
    public static TimeSpan PipeBusyRetry { get; } = TimeSpan.FromMilliseconds(10);

    /// <summary>
    /// How long the background waits after it could not take a connection before it tries
    /// again: 1 s. Read by <c>BackgroundServer</c>'s listener.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28</b>, when a failure stopped ending the listener. What is left to
    /// fail is Windows refusing to make or connect an instance, for lack of memory among other
    /// things, and a listener that asked again at once would add to that.
    /// </remarks>
    public static TimeSpan BackgroundAcceptRetry { get; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long a relay waits for a background whose pipe has closed to finish exiting:
    /// 2 s. The value of <c>BackgroundFinder.ExitBound</c>.
    /// </summary>
    public static TimeSpan BackgroundExitBound { get; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long disposal waits for the sign-out window's thread to leave its loop: 5 s.
    /// The value of <c>SessionEndWindow.LeaveBound</c>.
    /// </summary>
    public static TimeSpan SessionEndWindowLeaveBound { get; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long a write of the background's record goes on trying to rename itself over
    /// a record a reader has open: 2 s. The value of <c>BackgroundRecord.WriteBound</c>.
    /// </summary>
    public static TimeSpan BackgroundRecordWriteBound { get; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long a write of the background's record waits between two tries of the
    /// rename: 20 ms. The value of <c>BackgroundRecord.WriteRetry</c>.
    /// </summary>
    public static TimeSpan BackgroundRecordWriteRetry { get; } = TimeSpan.FromMilliseconds(20);

    /// <summary>
    /// How long the uninstall hook waits for the background to answer its stop and to end: 45 s.
    /// The value of <c>BackgroundStop.Bound</c>.
    /// </summary>
    public static TimeSpan BackgroundStopBound { get; } = TimeSpan.FromSeconds(45);

    /// <summary>
    /// How long a person's start waits for a background the task started to open its
    /// pipe, and before that for BrowserAI's updater to end where it runs: 30 s. The value of
    /// <c>PersonStart.DefaultStartBound</c>.
    /// </summary>
    public static TimeSpan PersonStartBound { get; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long a background may leave a person's start's question unanswered, or its pipe
    /// taken, before that start judges it hung and ends it: 150 s, <see cref="ClientLimits.StricterToolCall"/>
    /// halved. The value of <c>PersonStart.DefaultHungBound</c>.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-26</b>, the build's choice, for the maintainer's review: as long as a
    /// relay waits before it calls the background hung (<c>RelayConstants.HangBound</c>, the
    /// same half), because ending it closes every browser of every session, and since that day
    /// the background runs below every program at Normal, so a busy machine makes it slow.
    /// </remarks>
    public static TimeSpan PersonStartHungBound { get; } = ClientLimits.StricterToolCall / 2;

    /// <summary>
    /// How often a person's start looks for that pipe while it waits: 100 ms. The value
    /// of <c>PersonStart.LookInterval</c>.
    /// </summary>
    public static TimeSpan PersonStartLookInterval { get; } = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// How long one call to the Task Scheduler may take before it is abandoned: 5 s. The
    /// value of <c>ScheduledTasks.CallBound</c>.
    /// </summary>
    public static TimeSpan ScheduledTasksCallBound { get; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long the start after an update goes on asking the Task Scheduler for the background
    /// before it gives up: 60 s. Read by the configuration app's <c>Program</c>.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28</b> (previously it asked once). Every BrowserAI has ended by then and
    /// nothing else brings it back before the next sign-in or a person's start.
    /// </remarks>
    public static TimeSpan AfterUpdateAskBound { get; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long that start waits after an ask that did not start the background: 5 s. Read by
    /// the configuration app's <c>Program</c>.
    /// </summary>
    public static TimeSpan AfterUpdateAskPause { get; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The budget RegisterAI is handed for one run where nothing outside BrowserAI limits
    /// the wait, as its <c>--timeout</c>: 30 s, RegisterAI's own default. The page's
    /// buttons, the status read and the pass every start of the background runs use it. The value of <c>McpRegistrar.ToolTimeout</c>.
    /// <i>Corrected 2026-12-21 (previously "and the background's pass after an update use
    /// it"), the maintainer's 229.</i>
    /// </summary>
    public static TimeSpan RegisterAiTimeout { get; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long BrowserAI waits for that run, the tool's own budget and a margin: 32 s.
    /// The value of <c>McpRegistrar.ToolBudget</c>.
    /// </summary>
    public static TimeSpan RegisterAiBudget { get; } = TimeSpan.FromSeconds(32);

    /// <summary>
    /// The budget RegisterAI is handed in the install hook, as its <c>--timeout</c>: 20 s,
    /// sized so that the wait below and the sign-in task fit Velopack's 30 s for that hook.
    /// </summary>
    public static TimeSpan RegisterAiInstallTimeout { get; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// How long the install hook waits for that run, the output's drain included: 22 s.
    /// </summary>
    public static TimeSpan RegisterAiInstallBudget { get; } = TimeSpan.FromSeconds(22);

    /// <summary>
    /// The least budget RegisterAI is handed in the uninstall hook, as its <c>--timeout</c>:
    /// 5 s, what is left once the background's stop has taken its whole bound. A stop that
    /// ends sooner leaves more, up to <see cref="RegisterAiTimeout"/>.
    /// </summary>
    public static TimeSpan RegisterAiUninstallTimeout { get; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long the uninstall hook waits for that run at the least, the output's drain
    /// included: 7 s, so that the background's stop, this wait and the sign-in task's removal
    /// fit Velopack's 60 s for that hook with <see cref="HookMargin"/> to spare.
    /// </summary>
    public static TimeSpan RegisterAiUninstallBudget { get; } = TimeSpan.FromSeconds(7);

    /// <summary>
    /// How long Velopack lets the install hook run before it kills it: 30 s, a literal in
    /// its <c>install.rs</c> with no option to change it.
    /// </summary>
    public static TimeSpan VelopackInstallHookLimit { get; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long Velopack lets the update hook run before it kills it: 15 s, a literal in
    /// its <c>apply_windows_impl.rs</c> with no option to change it.
    /// </summary>
    public static TimeSpan VelopackUpdateHookLimit { get; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How long Velopack lets the uninstall hook run before it kills it: 60 s, a literal
    /// in its <c>uninstall.rs</c> with no option to change it.
    /// </summary>
    public static TimeSpan VelopackUninstallHookLimit { get; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// What every hook's longest path leaves unspent of Velopack's limit, for the steps that
    /// take milliseconds and for starting and ending the process: 3 s.
    /// </summary>
    public static TimeSpan HookMargin { get; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// How long after an install or an update hook has ended the background begins a
    /// registration pass, and after another process's pass it waited for: 10 s, in which
    /// Velopack has ended this process if there was a hook. Read by <c>SettingsFollower</c>
    /// and <c>HookEnd</c>.
    /// </summary>
    public static TimeSpan AfterAnotherPass { get; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How often a registration pass asks again for a lock Windows does not let it open: 1 s.
    /// Read by <c>RegistrationPassLock</c>.
    /// </summary>
    public static TimeSpan RegistrationLockReopen { get; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long BrowserAI waits for RegisterAI's two output pipes to drain once the run
    /// is over: 5 s. Read by <c>RegisterAi</c>.
    /// </summary>
    public static TimeSpan RegisterAiOutputDrain { get; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long the page's <i>Reset to defaults</i> waits for a program that holds BrowserAI's
    /// settings file open, before the page says that nothing was reset: 2 s.
    /// Read by <c>SettingsFollower.ResetAsync</c>.
    /// </summary>
    public static TimeSpan SettingsResetPatience { get; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long the page's listener is given to stop and close its connections, and how long
    /// the page's end waits for the last of its own records to be written: 5 s.
    /// Read by <c>PageListener.DisposeAsync</c> and <c>PageService.DisposeAsync</c>.
    /// </summary>
    public static TimeSpan PageListenerStopBound { get; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How often a listener reads what holds the update, to tell the open tabs of a
    /// change: 1 s. The value of <c>PageService.HoldsWatchPeriod</c>.
    /// </summary>
    public static TimeSpan PageHoldsWatchPeriod { get; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long a draw of the page, or the address handed to a click on BrowserAI, waits for
    /// work it can do without, a read of the sessions or the write of the page's own record,
    /// before it goes on: 500 ms. Read by <c>PageService</c>.
    /// </summary>
    public static TimeSpan PageReadPatience { get; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// How long an open tab of BrowserAI's page waits between two tries to open its stream again
    /// after it ended without a word: 3 s, which is what Chromium waited itself while the stream
    /// was an event stream. Written into the page's script by <c>PageAssets.Script</c>.
    /// </summary>
    public static TimeSpan PageStreamRetry { get; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// How long BrowserAI's page waits for the click that follows a finger's or a pen's release,
    /// before it draws a new state that arrived during the press: 500 ms. Written into the page's
    /// script by <c>PageAssets.Script</c>.
    /// </summary>
    public static TimeSpan PageTapPatience { get; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// How long the page's listener stays once the last tab has left: 1 minute, Q336 a.
    /// The value of <c>PageTabs.ProductLinger</c>.
    /// </summary>
    public static TimeSpan PageTabsLinger { get; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How often the page reads what BrowserAI's processes use while a tab shows the figures:
    /// 2 s, the maintainer's 59 b. The value of <c>PageService.UsageInterval</c>.
    /// </summary>
    public static TimeSpan PageUsageInterval { get; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How far back the page's CPU and memory charts reach: 2 minutes, the build's choice. The
    /// value of <c>PageService.UsageWindow</c>.
    /// </summary>
    public static TimeSpan PageUsageWindow { get; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// The shortest period a coalescable timer may be given: 1 ms, because Windows takes
    /// the period as a whole number of milliseconds and reads zero as a timer that fires
    /// once. Read by <c>CoalescableTimer.Start</c>.
    /// </summary>
    public static TimeSpan ShortestTimerPeriod { get; } = TimeSpan.FromMilliseconds(1);

    /// <summary>
    /// How many days a rolled file of the process log is kept: 30. The value of
    /// <c>RollingFileWriter.RetentionDays</c>.
    /// </summary>
    public const int ProcessLogRetentionDays = 30;
}
