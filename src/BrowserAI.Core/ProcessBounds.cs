// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;

namespace BrowserAI;

/// <summary>
/// The waits between BrowserAI's own processes and on Windows and the tools it calls, and how long
/// the process log is kept.
/// </summary>
/// <remarks>
/// Every number has a row in <c>internals/facts/numbers.md</c> with what it governs, where it comes
/// from and how to check it again. <c>NumbersIndexTests</c> holds the two against each other, and
/// refuses a duration written as a number anywhere else in the product. The code that uses a value
/// reads it through a member of its own.
/// </remarks>
internal static class ProcessBounds
{
    /// <summary>
    /// How long a person's start goes on without a page before it tells the person that it is still
    /// waiting, counted over the whole start.
    /// </summary>
    public static TimeSpan HandOutBound { get; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long a folder link's start waits for the background's answer before a box says that no folder
    /// was opened. It is long, because a background on a busy PC still opens the folder then; a person who
    /// saw nothing for that time has clicked again.
    /// </summary>
    public static TimeSpan LinkStartBound { get; } = TimeSpan.FromSeconds(30);

    /// <summary>How long one look for the background waits while every instance of its pipe is busy.</summary>
    public static TimeSpan BackgroundBusyBound { get; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long a client waits before it asks again for a pipe whose every instance was busy. The
    /// background makes the next instance before it hands a connection over, so the pipe is busy for an
    /// instant only.
    /// </summary>
    public static TimeSpan PipeBusyRetry { get; } = TimeSpan.FromMilliseconds(10);

    /// <summary>
    /// How long the background waits after it could not take a connection. Windows may be out of memory
    /// then, and asking again at once would add to that.
    /// </summary>
    public static TimeSpan BackgroundAcceptRetry { get; } = TimeSpan.FromSeconds(1);

    /// <summary>How long a relay waits for a background whose pipe has closed to finish exiting.</summary>
    public static TimeSpan BackgroundExitBound { get; } = TimeSpan.FromSeconds(2);

    /// <summary>How long disposal waits for the thread of the sign-out window to leave its loop.</summary>
    public static TimeSpan SessionEndWindowLeaveBound { get; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long a change of the background's record waits for another change to end, and then for a reader that
    /// has the record open.
    /// </summary>
    public static TimeSpan BackgroundRecordWriteBound { get; } = TimeSpan.FromSeconds(2);

    /// <summary>How long that write waits between two tries.</summary>
    public static TimeSpan BackgroundRecordWriteRetry { get; } = TimeSpan.FromMilliseconds(20);

    /// <summary>
    /// The pause between two tries of a background that serves to write the record it could not write when it started.
    /// Another program has the file open for as long as it likes, so this is no wait for a moment. As long after a start
    /// that was written without the record's lock the background looks whether its record is still there.
    /// </summary>
    public static TimeSpan BackgroundRecordLateRetry { get; } = TimeSpan.FromSeconds(10);

    /// <summary>How long the uninstall hook waits at the most for the background to answer its stop and to end.</summary>
    public static TimeSpan BackgroundStopBound { get; } = TimeSpan.FromSeconds(45);

    /// <summary>
    /// How long a person's start waits for a background that was just started to open its pipe. A relay
    /// calls one without a pipe still starting for as long, so the two say the same of it.
    /// </summary>
    public static TimeSpan PersonStartBound { get; } = ClientLimits.StricterToolCall / 2;

    /// <summary>
    /// After how long without a pipe a person's start asks the Task Scheduler again. A start that was
    /// asked while the background before it still ended is answered with success and starts nothing.
    /// </summary>
    public static TimeSpan PersonStartAskAgain { get; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How often a person's start reads the background's record while it waits for the pipe. Not at every
    /// look, because a background cannot replace its record while somebody reads it.
    /// </summary>
    public static TimeSpan PersonStartRecordInterval { get; } = TimeSpan.FromSeconds(1);

    /// <summary>How long a person's start waits for BrowserAI's updater to end before it starts a background.</summary>
    public static TimeSpan PersonStartUpdaterBound { get; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long a background may leave a person's start unanswered before that start judges it hung and
    /// ends it, when it answered nothing else either. As long as a relay waits before it calls it hung.
    /// </summary>
    /// <remarks>
    /// Long, because ending it closes every browser of every session, and the background runs at a low
    /// priority, so a busy computer alone makes it slow.
    /// </remarks>
    public static TimeSpan PersonStartHungBound { get; } = ClientLimits.StricterToolCall / 2;

    /// <summary>
    /// The pause before a person's start that waits for its page asks whether the background answers at
    /// all. As often as a relay asks that.
    /// </summary>
    public static TimeSpan PersonStartAliveInterval { get; } = TimeSpan.FromSeconds(10);

    /// <summary>How often a person's start looks for the pipe while it waits.</summary>
    public static TimeSpan PersonStartLookInterval { get; } = TimeSpan.FromMilliseconds(100);

    /// <summary>How long one call to the Task Scheduler may take before it is abandoned.</summary>
    public static TimeSpan ScheduledTasksCallBound { get; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long the start after an update goes on asking the Task Scheduler for the background. Nothing
    /// else brings the background back before the next sign-in or a person's start, and nobody waits for
    /// that start to end.
    /// </summary>
    public static TimeSpan AfterUpdateAskBound { get; } = TimeSpan.FromMinutes(10);

    /// <summary>How long that start waits after an ask that did not start the background.</summary>
    public static TimeSpan AfterUpdateAskPause { get; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The <c>--timeout</c> RegisterAI is given where nothing outside BrowserAI limits the wait:
    /// RegisterAI's own default.
    /// </summary>
    public static TimeSpan RegisterAiTimeout { get; } = TimeSpan.FromSeconds(30);

    /// <summary>How long BrowserAI waits for that run: the tool's own limit and a margin.</summary>
    public static TimeSpan RegisterAiBudget { get; } = TimeSpan.FromSeconds(32);

    /// <summary>
    /// The <c>--timeout</c> RegisterAI is given in the install hook, short enough for the run and the
    /// sign-in task to fit <see cref="VelopackInstallHookLimit"/>.
    /// </summary>
    public static TimeSpan RegisterAiInstallTimeout { get; } = TimeSpan.FromSeconds(20);

    /// <summary>How long the install hook waits for that run, the rest of its output included.</summary>
    public static TimeSpan RegisterAiInstallBudget { get; } = TimeSpan.FromSeconds(22);

    /// <summary>
    /// The least <c>--timeout</c> RegisterAI is given in the uninstall hook: what is left when stopping
    /// the background took its whole bound. A quicker stop leaves more, up to
    /// <see cref="RegisterAiTimeout"/>.
    /// </summary>
    public static TimeSpan RegisterAiUninstallTimeout { get; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long the uninstall hook waits for that run at the least, the rest of its output included, so
    /// that the whole hook fits <see cref="VelopackUninstallHookLimit"/>.
    /// </summary>
    public static TimeSpan RegisterAiUninstallBudget { get; } = TimeSpan.FromSeconds(7);

    /// <summary>
    /// How long Velopack lets the install hook run before it kills it. Fixed in Velopack's
    /// <c>install.rs</c>.
    /// </summary>
    public static TimeSpan VelopackInstallHookLimit { get; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long Velopack lets the update hook run before it kills it. Fixed in Velopack's
    /// <c>apply_windows_impl.rs</c>.
    /// </summary>
    public static TimeSpan VelopackUpdateHookLimit { get; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How long Velopack lets the uninstall hook run before it kills it. Fixed in Velopack's
    /// <c>uninstall.rs</c>.
    /// </summary>
    public static TimeSpan VelopackUninstallHookLimit { get; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// What every hook's longest path leaves of Velopack's limit, for its short steps and for ending the
    /// process. A hook counts its time from the creation of the process, so the start is in it already.
    /// </summary>
    public static TimeSpan HookMargin { get; } = TimeSpan.FromSeconds(3);

    /// <summary>After how much time a hook writes into its log how long each of its steps took.</summary>
    public static TimeSpan HookSlowAfter { get; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long the uninstall hook waits for a program that has something of the data open, before it leaves the
    /// folder that is in use where it is.
    /// </summary>
    public static TimeSpan DataRootMovePatience { get; } = TimeSpan.FromSeconds(2);

    /// <summary>What the uninstall hook keeps of its time for deleting the data after a yes.</summary>
    public static TimeSpan DataRootRemovalReserve { get; } = TimeSpan.FromSeconds(15);

    /// <summary>The least time a person gets to answer whether the data goes. With less left nobody is asked.</summary>
    public static TimeSpan DataRootQuestionLeast { get; } = TimeSpan.FromSeconds(10);

    /// <summary>How long a hook waits for a program that has the saved copy of the sign-in task open.</summary>
    public static TimeSpan SavedTaskPatience { get; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long BrowserAI tries to read its own program again, before it says that an AI app may not be pointed at it.
    /// </summary>
    public static TimeSpan ProgramReadPatience { get; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long the background waits before a registration pass, after an install or an update hook has
    /// ended and after another process's pass it waited for. Velopack ends every BrowserAI process in
    /// that time when there was a hook.
    /// </summary>
    public static TimeSpan AfterAnotherPass { get; } = TimeSpan.FromSeconds(10);

    /// <summary>How often a registration pass asks again for a lock Windows does not let it open.</summary>
    public static TimeSpan RegistrationLockReopen { get; } = TimeSpan.FromSeconds(1);

    /// <summary>How long BrowserAI waits for the rest of RegisterAI's output once the run is over.</summary>
    public static TimeSpan RegisterAiOutputDrain { get; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long the page's Reset to defaults waits for a program that holds the settings file open,
    /// before the page says that nothing was reset.
    /// </summary>
    public static TimeSpan SettingsResetPatience { get; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long the page's listener is given to stop and close its connections, and how long the page's
    /// end waits for the last of its own records to be written.
    /// </summary>
    public static TimeSpan PageListenerStopBound { get; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long the background's end waits for the person's last click on the switch for agents' own code: as long as
    /// that write itself tries, and the read after it. It runs beside the rest of the end, and stays below
    /// <see cref="BackgroundStopBound"/> and below the minute that Velopack waits for this process.
    /// </summary>
    public static TimeSpan PageSwitchStopBound { get; } = SessionTimes.RenameBudget + SessionTimes.TextRecordPatience;

    /// <summary>
    /// How often at most the page's listener writes down a request that it refused. The others it
    /// counts.
    /// </summary>
    public static TimeSpan PageRefusalPeriod { get; } = TimeSpan.FromMinutes(1);

    /// <summary>How often a listener reads what holds the update, to tell the open tabs of a change.</summary>
    public static TimeSpan PageHoldsWatchPeriod { get; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How often an open tab has the conversations' names read again from the apps' own records, where nothing else
    /// asks for them.
    /// </summary>
    public static TimeSpan PageNamesInterval { get; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How long a draw of the page, or the address handed to a click on BrowserAI, waits for work it
    /// can do without: a read of the sessions, or the write of the page's own record.
    /// </summary>
    public static TimeSpan PageReadPatience { get; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// How long the start of the page's listener waits for the record of its last port. Much longer than
    /// <see cref="PageReadPatience"/>, because without the record the page gets another address for good: an open tab,
    /// a bookmark and what a browser was told to always allow name the old one. A person's start waits for this and
    /// ends the background after <see cref="PersonStartHungBound"/>, so it has to stay far below that.
    /// </summary>
    public static TimeSpan PageRecallPatience { get; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long the opening of a trace is kept after it ended, for the tab that asks again every
    /// <see cref="PageHoldsWatchPeriod"/> until it gets the trace.
    /// </summary>
    public static TimeSpan PageOpeningKept { get; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long an open tab waits between two tries to open its stream again after it ended. The page's
    /// script uses it.
    /// </summary>
    public static TimeSpan PageStreamRetry { get; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// How long the page waits for the click that follows the release of a finger or a pen, before it
    /// draws a new state that arrived during the press. The page's script uses it.
    /// </summary>
    public static TimeSpan PageTapPatience { get; } = TimeSpan.FromMilliseconds(500);

    /// <summary>How often the page reads what BrowserAI's processes use while a tab shows the figures.</summary>
    public static TimeSpan PageUsageInterval { get; } = TimeSpan.FromSeconds(2);

    /// <summary>How far back the page's processor and memory charts reach.</summary>
    public static TimeSpan PageUsageWindow { get; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// The shortest period a coalescable timer may be given. Windows takes the period in whole
    /// milliseconds and reads zero as a timer that fires once.
    /// </summary>
    public static TimeSpan ShortestTimerPeriod { get; } = TimeSpan.FromMilliseconds(1);

    /// <summary>
    /// How long a record waits for another BrowserAI that is writing one to the same file, before it goes
    /// into the next file. Whatever logs waits with it.
    /// </summary>
    public static TimeSpan LogLockPatience { get; } = TimeSpan.FromSeconds(2);

    /// <summary>How many days a file of the process log is kept.</summary>
    public const int ProcessLogRetentionDays = 30;
}
