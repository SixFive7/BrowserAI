// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Background;
using BrowserAI.Interop;
using BrowserAI.Proxy;
using BrowserAI.Sessions;

namespace BrowserAI.Relay;

/// <summary>Every sentence the relay answers with in place of the background, one row per condition.</summary>
/// <remarks>
/// <para>
/// The reader is a model, and through it the person at the computer. Each row is a tool result's text and says
/// what happened to the call, whether any of it may have run, and who does what next. A call the relay never
/// passed on reached nothing, so its row says it was NOT run. A call that was passed on may have clicked, typed
/// or navigated, so its row says to check before repeating it.
/// </para>
/// <para>
/// "Do not start BrowserAI yourself" has to stay in the rows that need a person: nothing technical stops an agent
/// from running the program from a shell, so the sentence is the guard.
/// </para>
/// <para>
/// Every public method is a row, and <c>RelayTests</c> counts them and provokes each through the engine; a clause
/// is therefore not public. <c>developerStart</c> is the command that starts the background of a build that is not
/// installed (<see cref="RelayFacts.DeveloperStart"/>), named in place of the Start Menu, which starts the
/// installed one.
/// </para>
/// </remarks>
internal static class RelayErrors
{
    /// <summary>Where a person reports a crash or a hang.</summary>
    public const string IssuesUrl = "https://github.com/SixFive7/BrowserAI/issues";

    /// <summary>The background crashed, and the call was never passed on.</summary>
    /// <remarks>
    /// Said at once to every call until the person's Start Menu start clears the crash record, because nothing else
    /// restarts a crashed background. Without an exit code nobody held the process when it ended, and then the moment is
    /// the one at which a relay found it gone, which can be days later.
    /// </remarks>
    public static string Crashed(DateTimeOffset at, int? exitCode, string logPath, string? developerStart = null) =>
        exitCode is null
            ? $"BrowserAI's background process crashed, and was found gone at {When(at)}. Nothing was run. "
                + ReportAndStartAgain($"{logPath} or an earlier day's log beside it", developerStart)
            : $"BrowserAI's background process crashed at {When(at)} (exit code {Code(exitCode)}). Nothing was run. "
                + ReportAndStartAgain(logPath, developerStart);

    /// <summary>The background crashed while a call it had been given was running.</summary>
    /// <remarks>Without an exit code the moment is the one at which it was found gone, as in <see cref="Crashed"/>.</remarks>
    public static string CrashedDuringTheCall(string tool, DateTimeOffset at, int? exitCode, string logPath, string? developerStart = null) =>
        exitCode is null
            ? $"BrowserAI's background process crashed while '{tool}' was running, and was found gone at {When(at)}. "
                + PassedOn
                + ReportAndStartAgain($"{logPath} or an earlier day's log beside it", developerStart)
            : $"BrowserAI's background process crashed at {When(at)} (exit code {Code(exitCode)}) while '{tool}' was running. "
                + PassedOn
                + ReportAndStartAgain(logPath, developerStart);

    /// <summary>
    /// The background's record names an end that this same version wrote and cannot read, and the call was never
    /// passed on.
    /// </summary>
    /// <remarks>
    /// A relay and its background are one binary, so this is a bug, said as a crash is. It is said at once, because a
    /// start of the same version writes the same end.
    /// </remarks>
    public static string UnreadableEnd(DateTimeOffset at, string version, string logPath, string? developerStart = null) =>
        $"BrowserAI's background process ended at {When(at)} and recorded a way of ending that its own version, {version}, cannot read, which is a bug in BrowserAI. Nothing was run. "
        + ReportAndStartAgain(logPath, developerStart);

    /// <summary>The background ended while a call it had been given was running, and recorded an end that this same version cannot read.</summary>
    public static string UnreadableEndDuringTheCall(string tool, DateTimeOffset at, string version, string logPath, string? developerStart = null) =>
        $"BrowserAI's background process ended at {When(at)} while '{tool}' was running, and recorded a way of ending that its own version, {version}, cannot read, which is a bug in BrowserAI. "
        + PassedOn
        + ReportAndStartAgain(logPath, developerStart);

    /// <summary>The background's record names an end that another version wrote, and no background came back while the call was held.</summary>
    /// <remarks>
    /// Only an update or a downgrade puts another version's record before a relay, and the background starts again by
    /// itself after either, so the call is held first, as for a clean end.
    /// </remarks>
    public static string EndedByAnotherVersion(string tool, string version, string logPath, TimeSpan held) =>
        $"BrowserAI's background was ended by version {version}, which this version cannot read. If it does not come back, check its log at {logPath}. "
        + $"No background process answered in the {Seconds(held)} seconds this call was held, so '{tool}' was NOT run: nothing reached a browser.";

    /// <summary>The background will not serve out of its data root or its install root: what it refused, why, and what puts it right.</summary>
    /// <remarks>
    /// Said at once: every start of BrowserAI meets the same refusal until it is put right, so it must not read as a
    /// crash that a Start Menu start would clear. This build always records what it refused; a record without that,
    /// from another build or edited by hand, is answered with the log.
    /// </remarks>
    public static string RootRefused(string tool, Hosting.RootRefusal? refusal, string logPath) =>
        (refusal is { } refused
            ? $"BrowserAI's background process does not start, because it will not serve out of its {refused.Noun} '{refused.Root}': {refused.Why}. "
            : $"BrowserAI's background process does not start, because it will not serve out of its data root or its install root; its log, {logPath}, says which and why. ")
        // "Put right" and not "the setting is changed": a copy in another folder is put right by
        // uninstalling it.
        + $"'{tool}' was NOT run: nothing reached a browser, and waiting cannot help, because every start of BrowserAI meets the same refusal until it is put right. "
        + (refusal is { } fix
            ? $"The person at this computer needs to {fix.Remedy} "
            : $"The person at this computer needs to read {logPath} and do what it says. ")
        + "Only that person can do this: do not start BrowserAI or change its settings yourself.";

    /// <summary>The name of the background's pipe is another Windows account's, or closed to this relay. Nothing was sent to it.</summary>
    /// <remarks>
    /// Said at once: the background cannot start while its name is taken. A relay that was started with fewer rights
    /// than its user has meets the same refusal without anybody else's doing, so the row for an account nobody knows
    /// names that too.
    /// </remarks>
    public static string PipeNotOurs(string tool, OtherAccount other, string? developerStart = null)
    {
        ArgumentNullException.ThrowIfNull(other);

        return $"{BackgroundPipe.TakenBy(other)} '{tool}' was NOT run: nothing reached a browser, and waiting cannot help while this is so. "
            + (other.Name is { } account
                ? $"The person at this computer needs to end that program of '{account}', which restarting the computer does too, and then "
                : "The person at this computer needs to restart the computer if somebody else uses it too, or let your client start BrowserAI outside its sandbox, and then ")
            + (developerStart is { Length: > 0 } command
                ? $"a developer starts BrowserAI's background process with {command}. "
                : "start BrowserAI from the Start Menu. ")
            + "Only that person can do this: do not start BrowserAI yourself, and do not retry this call until they have.";
    }

    /// <summary>The background has answered no liveness probe for <see cref="RelayConstants.HangBound"/>.</summary>
    /// <remarks>
    /// Nothing is ended and nothing restarts by itself: the person's Start Menu start ends a background that still answers
    /// nothing at all for <see cref="ProcessBounds.PersonStartHungBound"/>, and starts a new one. For a build that is not
    /// installed that start ends nothing, because there is no install root to check the process against.
    /// </remarks>
    public static string Hung(string tool, bool wasPassedOn, string logPath, string? developerStart = null) =>
        (wasPassedOn
            ? $"BrowserAI's background process stopped answering while '{tool}' was running: for {Seconds(RelayConstants.HangBound)} seconds it answered none of BrowserAI's checks that it is still working. "
                + (IsTheWait(tool) ? $"Once it answers again, call {WaitForResult} again with the same 'call'. " : PassedOn)
            : $"BrowserAI's background process is running but is not answering, so '{tool}' was NOT run: nothing reached a browser. ")
        + "Nothing was stopped and nothing was restarted. "
        + (developerStart is { Length: > 0 } command
            ? $"The person at this computer needs to read {logPath} and report the bug at {IssuesUrl}. "
                + $"This BrowserAI is not installed, so nothing ends the stuck process or starts another for it: a developer ends it and starts one with {command}. "
            : $"The person at this computer needs to read {logPath}, report the bug at {IssuesUrl}, and then start BrowserAI from the Start Menu. When the process still answers nothing for {Seconds(ProcessBounds.PersonStartHungBound)} seconds, that start ends it and starts a new one. "
                + "Only that person can do that: do not start BrowserAI yourself. ")
        + "If the background process answers again first, the next call goes through.";

    /// <summary>
    /// The recorded background process is alive, is at least <see cref="RelayConstants.HangBound"/> old, and did not
    /// open its pipe while the call was held.
    /// </summary>
    /// <remarks>
    /// Not <see cref="Hung"/>: a Start Menu start ends a background that takes a connection and does not answer. One
    /// without a pipe takes no connection, and the task starts no second one beside it, so the person has to end the
    /// process.
    /// </remarks>
    public static string NoPipe(string tool, int? processId, string logPath, TimeSpan held, string? developerStart = null)
    {
        var process = Process(processId);

        return $"BrowserAI's background process{process} has been running for more than {Seconds(RelayConstants.HangBound)} seconds and never opened its pipe in the {Seconds(held)} seconds this call was held, so '{tool}' was NOT run: nothing reached a browser. "
            + (developerStart is { Length: > 0 } command
                ? "Nothing was stopped and nothing was restarted. "
                    + $"The person at this computer needs to read {logPath} and report the bug at {IssuesUrl}. "
                    + $"This BrowserAI is not installed, so nothing ends that process or starts another for it: a developer ends it{process} and starts one with {command}. "
                : "Nothing was stopped and nothing was restarted, and a Start Menu start does not end it. "
                    + $"The person at this computer needs to read {logPath}, report the bug at {IssuesUrl}, end that process{process} in Task Manager or sign out of Windows and in again, and then start BrowserAI from the Start Menu. "
                    + "Only that person can do that: do not start BrowserAI yourself. ")
            + "If the background process opens its pipe first, the next call goes through.";
    }

    /// <summary>
    /// The recorded background process is alive, younger than <see cref="RelayConstants.HangBound"/>, and did not open
    /// its pipe while the call was held. No person is asked for anything yet.
    /// </summary>
    public static string StillStarting(string tool, int? processId, TimeSpan held) =>
        $"BrowserAI's background process{Process(processId)} is still starting and did not open its pipe in the {Seconds(held)} seconds this call was held, so '{tool}' was NOT run: nothing reached a browser. "
        + CallAgain;

    /// <summary>
    /// The background took the relay's connection and did not finish the greeting while the call was held, or had no free
    /// place on its pipe: slow, and not yet hung.
    /// </summary>
    public static string SlowToAnswer(string tool, TimeSpan held) =>
        $"BrowserAI's background process is running, but it was not ready to take calls within the {Seconds(held)} seconds this one was held, so '{tool}' was NOT run: nothing reached a browser. "
        + CallAgain;

    /// <summary>No background answered while the call was held, and the relay had not found out why when the call had to be answered.</summary>
    /// <remarks>Not <see cref="NotRunning"/>, which claims that no process runs: nobody has established that yet.</remarks>
    public static string NoReasonYet(string tool, TimeSpan held) =>
        $"No background process of BrowserAI answered in the {Seconds(held)} seconds this call was held, and why is not known yet, so '{tool}' was NOT run: nothing reached a browser. "
        + CallAgain;

    /// <summary>
    /// The call was held because the relay had agreed to end for an update, and the background neither called the
    /// update off nor went through with it in time.
    /// </summary>
    public static string UpdateBeingAgreed(string tool, TimeSpan held) =>
        $"BrowserAI was about to install an update when this call came, and whether that goes ahead was not decided in the {Seconds(held)} seconds the call was held, so '{tool}' was NOT run: nothing reached a browser. "
        + CallAgain;

    /// <summary>The background was passed the call and has not answered it in time, nor said that it is still running.</summary>
    /// <remarks>
    /// Nothing is ended, and no person is sent anywhere: that is for <see cref="Hung"/>. A call may have run, so its
    /// reader is sent to the session's record before it repeats anything. A wait for a result and a list change nothing,
    /// and are called again. A reinstall has no session, and what it did shows in the next call that needs the browser.
    /// </remarks>
    public static string Unanswered(string tool, TimeSpan since) =>
        $"BrowserAI's background process has not answered '{tool}' in the {Seconds(since)} seconds since that call came in, "
        + (IsTheWait(tool)
            ? $"so whether the result is ready is not known. Nothing was stopped. Call {WaitForResult} again with the same 'call'."
            : "so what became of it is not known. Nothing was stopped, and its answer will not reach you any more. "
                + tool switch
                {
                    SessionToolSurface.List => "It changes nothing: call it again.",
                    SessionToolSurface.ReinstallBrowser =>
                        "The call had already been passed on, so it may have removed the browser and may still be downloading a new one. "
                        + "Go on with your work before you repeat it: a call that needs that browser waits for its download, or says what is wrong with it.",
                    _ => $"The call had already been passed on, so it may have run, in part or in full, and may still be running: read {SessionToolSurface.CatchUp} for its session before you repeat it.",
                });

    /// <summary>No background process appeared while the call was held, and the task says why, or says nothing.</summary>
    /// <remarks>
    /// A disabled task is left as it is, because that is the person's choice. A Start Menu start registers a missing task
    /// again, and shows the person what is wrong and what to do when it cannot.
    /// </remarks>
    public static string NotRunning(string tool, TaskState task, string taskName, string? detail, TimeSpan held) =>
        $"BrowserAI's background process is not running, and none started in the {Seconds(held)} seconds this call was held, so '{tool}' was NOT run: nothing reached a browser. "
        + task switch
        {
            TaskState.Disabled =>
                $"Its scheduled task, '{taskName}', is disabled, and BrowserAI does not change that. "
                + $"The person at this computer needs to enable it, in Task Scheduler (Task Scheduler Library, '{taskName}', Enable) or with schtasks /Change /TN \"{taskName}\" /ENABLE, and then start BrowserAI from the Start Menu. ",
            TaskState.Missing =>
                $"Its scheduled task, '{taskName}', is missing, so nothing starts BrowserAI at sign-in. "
                + "The person at this computer needs to start BrowserAI from the Start Menu, which makes the task again and starts BrowserAI. "
                + "If that fails, BrowserAI shows them why and what to do. ",

            // A start from the Start Menu finds the same task, so it has to go first.
            TaskState.NotOurs =>
                $"A scheduled task with its task's name, '{taskName}', belongs to another Windows account on this PC, and BrowserAI neither starts nor replaces it. "
                + $"The person at this computer needs to delete it in Task Scheduler (Task Scheduler Library, '{taskName}', Delete), which takes administrator rights, and then start BrowserAI from the Start Menu, which registers BrowserAI's own. ",

            // With no pack id the task has no name, and a Start Menu start runs nothing.
            TaskState.Unnamed =>
                "This BrowserAI is installed, but its pack id is unknown, so its scheduled task has no name and nothing starts its background process, a person's own start included. "
                + "The person at this computer needs to reinstall BrowserAI, which registers the task. ",
            _ => "The person at this computer needs to start BrowserAI from the Start Menu. ",
        }
        // Said without a source, because it is BrowserAI's own sentence about the Task Scheduler.
        + (detail is { Length: > 0 } said ? $"{said.TrimEnd('.', ' ')}. " : string.Empty)
        + "Only that person can do this: do not start BrowserAI or change its task yourself, and do not retry this call until they have.";

    /// <summary>
    /// The last background ended for an update a short while ago, and the start that Velopack makes after it asks the Task
    /// Scheduler for the next one for <see cref="ProcessBounds.AfterUpdateAskBound"/> from its own beginning.
    /// </summary>
    /// <remarks>No person is asked for anything yet. When that time is over the answer is <see cref="NotRunning"/>.</remarks>
    public static string StartsAfterAnUpdate(string tool, TimeSpan held) =>
        $"BrowserAI's background process ended to install an update, and the next one did not start in the {Seconds(held)} seconds this call was held, so '{tool}' was NOT run: nothing reached a browser. "
        + "BrowserAI may still start it by itself, which can take some minutes on a busy PC: wait a minute, and then call again. "
        + "Do not start BrowserAI or change its task yourself.";

    /// <summary>This build is not installed, so nothing will start a background for it. Said at once, with the command a developer runs.</summary>
    public static string NotInstalled(string tool, string executable, string dataRoot) =>
        $"No BrowserAI background process is running for this build, so '{tool}' was NOT run: nothing reached a browser. "
        + $"This BrowserAI, {executable}, is not installed, so nothing starts a background process for it, and waiting cannot help. "
        + $"A developer starts one with {DeveloperStart(executable, dataRoot)}, and the next call goes through.";

    /// <summary>The command that starts the background of a build that is not installed, quoted as a person types it.</summary>
    /// <remarks>Internal, because it is a clause and not a row: the tests count the public ones.</remarks>
    internal static string DeveloperStart(string executable, string dataRoot) =>
        $"\"{executable}\" --background --data-root \"{dataRoot}\"";

    /// <summary>What a person does about a background that ended by a bug, and that only they can start again.</summary>
    private static string ReportAndStartAgain(string logPath, string? developerStart) =>
        developerStart is { Length: > 0 } command
            ? $"The person at this computer needs to read {logPath} and report the bug at {IssuesUrl}. " + NothingStartsItAgain(command)
            : $"The person at this computer needs to read {logPath}, report the bug at {IssuesUrl}, and then start BrowserAI from the Start Menu. "
                + "Only that person can restart it: do not start BrowserAI yourself, and do not retry this call until they have.";

    /// <summary>What a build that is not installed needs once its background has gone: a developer's start.</summary>
    private static string NothingStartsItAgain(string command) =>
        $"This BrowserAI is not installed, so nothing starts its background process again and waiting cannot help: a developer starts one with {command}, and the next call goes through.";

    /// <summary>The background stopped, with no crash recorded, while a call it had been given was running.</summary>
    /// <remarks>
    /// Also said when why it stopped is not known by the time the call has to be answered; a crash is then the next
    /// call's answer.
    /// </remarks>
    public static string StoppedDuringTheCall(string tool, string? developerStart = null) =>
        $"BrowserAI's background process stopped while '{tool}' was running. "
        + PassedOn
        + (developerStart is { Length: > 0 } command
            ? NothingStartsItAgain(command)
            // "In case" and not "while it starts again": after an uninstall, the Task Scheduler's End or a
            // sign-out nothing starts one.
            : $"BrowserAI holds the next call for up to {Seconds(RelayConstants.HoldBound)} seconds in case the background process starts again; if it does not, the person at this computer needs to start BrowserAI from the Start Menu. "
                + "Do not start BrowserAI yourself.");

    /// <summary>The background refused this relay's greeting. Its own sentence is passed on whole, because only the background knows why.</summary>
    public static string BackgroundRefused(string tool, string? refusal) =>
        $"'{tool}' was NOT run: nothing reached a browser. BrowserAI's background process refused this connection and "
        + (refusal is { Length: > 0 } said ? $"said: {said}" : "gave no reason.");

    /// <summary>An update is installing, and the call was not run.</summary>
    /// <remarks>
    /// A short window meets it: a message that reaches a relay after it agreed to end, and a relay a client starts
    /// while the installer still runs. "Call again in a few seconds" is said only to a client that starts BrowserAI
    /// again by itself.
    /// </remarks>
    public static string UpdateInstalling(string tool, string? version, string? clientName) =>
        $"BrowserAI is installing an update{To(version)}, so '{tool}' was NOT run: nothing reached a browser. "
        + UpdateRemedy(clientName)
        + SessionsAfterAnUpdate;

    /// <summary>A person chose Install now, and the update ended the relay while a call was running.</summary>
    public static string UpdateInstallingDuringTheCall(string tool, string? version, string? clientName) =>
        $"BrowserAI is installing an update{To(version)} and ended this connection while '{tool}' was running. "
        + PassedOn
        + UpdateRemedy(clientName, passedOn: true)
        + SessionsAfterAnUpdate;

    /// <summary>
    /// A client frame that is not a JSON-RPC message: the message of the <c>-32700</c> the relay answers with when it
    /// can find the frame's id, so that the sender does not wait for ever.
    /// </summary>
    public static string UnreadableFrame() =>
        "BrowserAI could not read that frame as one JSON-RPC message, so nothing was passed on: send the request again.";

    /// <summary>A request whose id is neither a string nor a whole number of 64 bits: the message of the <c>-32600</c> it is refused with.</summary>
    public static string IdNotTaken() =>
        "The id of that request is neither a string nor a whole number that fits in 64 bits, so BrowserAI did nothing with it: send the request again with an id that is one of the two.";

    /// <summary>The tool that waits for the result of a call that answered <c>still_running</c>.</summary>
    internal const string WaitForResult = SessionToolSurface.WaitForResult;

    /// <summary>What a reader does about a held call that a slow background, and nothing a person can put right, kept from running.</summary>
    private static readonly string CallAgain =
        $"Call it again: BrowserAI holds that call for up to {Seconds(RelayConstants.HoldBound)} seconds too, and passes it on as soon as its background process takes it.";

    /// <summary>The middle of every row about a call that had been passed on.</summary>
    private const string PassedOn =
        "The call had already been passed on to it, so part of it may have happened: check what it was doing before you repeat it. ";

    /// <summary>What becomes of a session when an update installs.</summary>
    private const string SessionsAfterAnUpdate =
        $" A session you were using is closed by the update and not lost: its profile, files and log stay on disk, so call {SessionToolSurface.Resume} on its directory before you use it again.";

    /// <summary>What a client needs once an update has ended its relay, spelled for that client.</summary>
    /// <remarks>
    /// Claude Code run with <c>-p</c> or in VS Code starts BrowserAI again by itself, and in a terminal it needs a
    /// reconnect. Codex needs a new conversation. DeepSeek Harness tries by itself for a while and then needs a
    /// restart.
    /// </remarks>
    /// <param name="clientName">What the client called itself.</param>
    /// <param name="passedOn">
    /// Whether the call had already been passed on. Its row then says to check before repeating it, so this clause may
    /// not ask for a call.
    /// </param>
    /// <returns>One or two sentences.</returns>
    private static string UpdateRemedy(string? clientName, bool passedOn = false) =>
        KnownClients.Matches(clientName, KnownClients.ClaudeCode)
            ? (passedOn
                // No "in a few seconds" here: when the next call comes is the model's to decide, and one before
                // the installer finishes meets the row above.
                ? "When your client runs with -p or in VS Code, it starts the updated BrowserAI by itself on its next call."
                : "When your client runs with -p or in VS Code, call again in a few seconds: it starts the updated BrowserAI by itself on that call.")
                + " In a terminal session it shows BrowserAI as disconnected instead, and the person at this computer needs to run /mcp, choose BrowserAI and choose Reconnect before BrowserAI answers again."
            : KnownClients.Matches(clientName, KnownClients.Codex)
                ? "Your client does not start BrowserAI again once this one has ended, so BrowserAI answers again in a new conversation."
            : KnownClients.Matches(clientName, KnownClients.DeepSeekHarness)
                // Read in its code and not measured, so nothing here promises that it comes back.
                ? (passedOn
                    ? "Your client tries to start BrowserAI again by itself for about two and a half minutes."
                    : "Your client tries to start BrowserAI again by itself for about two and a half minutes, so call again in a few seconds.")
                    + " If BrowserAI does not answer after that, the person at this computer needs to restart DeepSeek Harness."
                : passedOn
                    ? "If your client starts BrowserAI again by itself, BrowserAI answers again once the update is installed; if it shows BrowserAI as disconnected, reconnect the BrowserAI server, or start a new conversation."
                    : "If your client starts BrowserAI again by itself, call again in a few seconds; if it shows BrowserAI as disconnected, reconnect the BrowserAI server, or start a new conversation.";

    /// <summary>Whether a call only waits for another call's result, so that repeating it repeats nothing.</summary>
    internal static bool IsTheWait(string tool) => string.Equals(tool, WaitForResult, StringComparison.Ordinal);

    private static string Process(int? processId) =>
        processId is { } pid ? $" (pid {pid.ToString(CultureInfo.InvariantCulture)})" : string.Empty;

    private static string When(DateTimeOffset at) => SessionErrors.When(at);

    private static string Code(int? exitCode) =>
        exitCode is { } code ? code.ToString(CultureInfo.InvariantCulture) : "unknown";

    private static string Seconds(TimeSpan span) =>
        span.TotalSeconds.ToString("0", CultureInfo.InvariantCulture);

    private static string To(string? version) => version is { Length: > 0 } named ? $" to version {named}" : string.Empty;
}
