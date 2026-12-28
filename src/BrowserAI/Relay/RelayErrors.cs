// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Proxy;
using BrowserAI.Sessions;

namespace BrowserAI.Relay;

/// <summary>
/// Every sentence the relay answers with in place of the background, one row per
/// condition.
/// </summary>
/// <remarks>
/// <para>
/// <b>The reader is a model, and through it the person at the computer.</b> A tool
/// result is the only channel that reaches the model in both clients, so each row
/// is a tool result's text, and each says three things: what happened to the call,
/// whether any of it may have run, and who does what next. A row that needs a person
/// says so in as many words, because the model cannot fix a stopped background
/// process and must not try. <i>"Only that person can restart it: do not start
/// BrowserAI yourself"</i> went into R's sentence at the maintainer's request
/// (2026-10-08), since nothing technically stops an agent from running the program
/// from a shell and the sentence is the guard.
/// </para>
/// <para>
/// <b>Every public method is provoked by a test</b>, through the engine and a real
/// condition, and <c>RelayTests</c> holds the census the way <c>ErrorCatalogueTests</c>
/// holds <see cref="SessionErrors"/>'s: a row nothing can reach is documentation, not
/// behaviour.
/// </para>
/// <para>
/// <b>Two kinds of call, and the sentence says which.</b> A call the relay never
/// passed on reached nothing, and the row says it was NOT run. A call already passed
/// on to the background may have clicked, typed or navigated before the answer
/// stopped coming, so that row says to check before repeating and never claims that
/// nothing ran.
/// </para>
/// </remarks>
internal static class RelayErrors
{
    /// <summary>Where a person reports a crash or a hang.</summary>
    public const string IssuesUrl = "https://github.com/SixFive7/BrowserAI/issues";

    /// <summary>
    /// The background crashed, and the call was never passed on: R's accepted text,
    /// verbatim.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Said at once, to every call, until the person's Start Menu start clears the
    /// crash record</b> (R, "r ok", 2026-10-08): waiting cannot help, because nothing
    /// restarts a crashed background but that person. It replaced the plan's draft of
    /// 2026-10-04, which counted restarts that no longer happen.
    /// </para>
    /// <para>
    /// The exit code reads <c>unknown</c> when nothing recorded one: a fail-fast leaves
    /// no record of its own.
    /// </para>
    /// </remarks>
    /// <param name="at">When the background ended.</param>
    /// <param name="exitCode">Its exit code, or <see langword="null"/>.</param>
    /// <param name="logPath">The log the person reads.</param>
    /// <param name="developerStart">
    /// For a build that is not installed, the command that starts its background, named
    /// in place of the Start Menu (<see cref="RelayFacts.DeveloperStart"/>); otherwise
    /// <see langword="null"/>. Added 2026-10-10 for round 2 of the texts review, #136.
    /// </param>
    /// <returns>The sentence.</returns>
    public static string Crashed(DateTimeOffset at, int? exitCode, string logPath, string? developerStart = null) =>
        $"BrowserAI's background process crashed at {When(at)} (exit code {Code(exitCode)}). Nothing was run. "
        + (developerStart is { Length: > 0 } command
            ? $"The person at this computer needs to read {logPath} and report the bug at {IssuesUrl}. " + NothingStartsItAgain(command)
            : $"The person at this computer needs to read {logPath}, report the bug at {IssuesUrl}, and then start BrowserAI from the Start Menu. "
                + "Only that person can restart it: do not start BrowserAI yourself, and do not retry this call until they have.");

    /// <summary>
    /// The background crashed while a call it had been given was running.
    /// </summary>
    /// <remarks>
    /// Said when the pipe closes under a call in flight and a crash is recorded. The
    /// call had reached a browser server, so this row says to check before repeating,
    /// and keeps R's instruction about who restarts BrowserAI.
    /// </remarks>
    /// <param name="tool">The tool the call named.</param>
    /// <param name="at">When the background ended.</param>
    /// <param name="exitCode">Its exit code, or <see langword="null"/>.</param>
    /// <param name="logPath">The log the person reads.</param>
    /// <param name="developerStart">As for <see cref="Crashed"/>: the command a build that is not installed is started with, or <see langword="null"/> (#137).</param>
    /// <returns>The sentence.</returns>
    public static string CrashedDuringTheCall(string tool, DateTimeOffset at, int? exitCode, string logPath, string? developerStart = null) =>
        $"BrowserAI's background process crashed at {When(at)} (exit code {Code(exitCode)}) while '{tool}' was running. "
        + PassedOn
        + (developerStart is { Length: > 0 } command
            ? $"The person at this computer needs to read {logPath} and report the bug at {IssuesUrl}. " + NothingStartsItAgain(command)
            : $"The person at this computer needs to read {logPath}, report the bug at {IssuesUrl}, and then start BrowserAI from the Start Menu. "
                + "Only that person can restart it: do not start BrowserAI yourself, and do not retry this call until they have.");

    /// <summary>
    /// The background's record names an end that this same version wrote and cannot read,
    /// and the call was never passed on: a bug, said as a crash is.
    /// </summary>
    /// <remarks>
    /// <b>The maintainer's 23.3 b, 2026-10-10, in his words verbatim: <i>"23.3 b"</i></b>: a
    /// relay and its background are one binary, so a version that cannot read its own end
    /// is a defect, and the person is sent to the log and a bug report, as for
    /// <see cref="Crashed"/>. Said at once, because a start of the same version writes the
    /// same end.
    /// </remarks>
    /// <param name="at">When the record says the background ended.</param>
    /// <param name="version">This version, which wrote the record.</param>
    /// <param name="logPath">The log the person reads.</param>
    /// <param name="developerStart">As for <see cref="Crashed"/>: the command a build that is not installed is started with, or <see langword="null"/>.</param>
    /// <returns>The sentence.</returns>
    public static string UnreadableEnd(DateTimeOffset at, string version, string logPath, string? developerStart = null) =>
        $"BrowserAI's background process ended at {When(at)} and recorded a way of ending that its own version, {version}, cannot read, which is a bug in BrowserAI. Nothing was run. "
        + (developerStart is { Length: > 0 } command
            ? $"The person at this computer needs to read {logPath} and report the bug at {IssuesUrl}. " + NothingStartsItAgain(command)
            : $"The person at this computer needs to read {logPath}, report the bug at {IssuesUrl}, and then start BrowserAI from the Start Menu. "
                + "Only that person can restart it: do not start BrowserAI yourself, and do not retry this call until they have.");

    /// <summary>
    /// The background ended while a call it had been given was running, and recorded an
    /// end that this same version cannot read: a bug, said as a crash during a call is.
    /// </summary>
    /// <remarks>
    /// <b>The maintainer's 23.3 b, 2026-10-10.</b> The call had reached a browser server, so
    /// this row says to check before repeating, as <see cref="CrashedDuringTheCall"/> does.
    /// </remarks>
    /// <param name="tool">The tool the call named.</param>
    /// <param name="at">When the record says the background ended.</param>
    /// <param name="version">This version, which wrote the record.</param>
    /// <param name="logPath">The log the person reads.</param>
    /// <param name="developerStart">As for <see cref="Crashed"/>.</param>
    /// <returns>The sentence.</returns>
    public static string UnreadableEndDuringTheCall(string tool, DateTimeOffset at, string version, string logPath, string? developerStart = null) =>
        $"BrowserAI's background process ended at {When(at)} while '{tool}' was running, and recorded a way of ending that its own version, {version}, cannot read, which is a bug in BrowserAI. "
        + PassedOn
        + (developerStart is { Length: > 0 } command
            ? $"The person at this computer needs to read {logPath} and report the bug at {IssuesUrl}. " + NothingStartsItAgain(command)
            : $"The person at this computer needs to read {logPath}, report the bug at {IssuesUrl}, and then start BrowserAI from the Start Menu. "
                + "Only that person can restart it: do not start BrowserAI yourself, and do not retry this call until they have.");

    /// <summary>
    /// The background's record names an end that another version wrote, and no background
    /// came back while the call was held: said neutrally, naming that version.
    /// </summary>
    /// <remarks>
    /// <b>The maintainer's 23.3 b, 2026-10-10</b>, whose words the first two sentences are,
    /// with the log's path after <i>check its log</i>: <i>"BrowserAI's background was ended
    /// by version X, which this version cannot read. If it does not come back, check its
    /// log."</i> Only an update or a downgrade puts another version's record before a relay,
    /// and the background starts again by itself after either, so the call is held first,
    /// as for a clean end.
    /// </remarks>
    /// <param name="tool">The tool the call named.</param>
    /// <param name="version">The version that wrote the record.</param>
    /// <param name="logPath">The log the person reads.</param>
    /// <param name="held">How long the call was held.</param>
    /// <returns>The sentence.</returns>
    public static string EndedByAnotherVersion(string tool, string version, string logPath, TimeSpan held) =>
        $"BrowserAI's background was ended by version {version}, which this version cannot read. If it does not come back, check its log at {logPath}. "
        + $"No background process answered in the {Seconds(held)} seconds this call was held, so '{tool}' was NOT run: nothing reached a browser.";

    /// <summary>
    /// The background will not serve out of its data root or its install root: what it
    /// refused, why, and what puts it right, said at once to every call.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The maintainer's 9 a, 2026-10-10.</b> Until that day a refused root was
    /// recorded as a crash and every call met <see cref="Crashed"/>, which sends the
    /// person to the log, a bug report and the Start Menu: the wrong errand for a setting,
    /// and a Start Menu start meets the same refusal. The background writes the refusal
    /// into its record in the parts this sentence is made of
    /// (<see cref="Hosting.RootRefusal"/>), and a record that carries no parts, which
    /// nothing of this build writes, is answered with the log instead.
    /// ⚠️ <i>That form is a guard, said 2026-10-10 for round 2 of the texts review, #148</i>:
    /// <c>BackgroundRecord.RefusedAsync</c> writes all four parts every time, so only a record
    /// another build wrote, or one edited by hand, reaches it; it stays so that such a
    /// record is still answered with the log, and not with the crash.
    /// <c>RelayTests.ARefusedRootIsAnsweredAtOnceWithWhatWasRefusedAndItsRemedy</c> provokes
    /// it with a record written that way.
    /// </para>
    /// <para>
    /// <b>Said at once</b> (D8 a): nothing that happens while a call is held changes a
    /// setting, and every start of BrowserAI meets the same refusal until it is changed.
    /// </para>
    /// </remarks>
    /// <param name="tool">The tool the call named.</param>
    /// <param name="refusal">What was refused and how to put it right, or <see langword="null"/>.</param>
    /// <param name="logPath">The log the person reads.</param>
    /// <returns>The sentence.</returns>
    public static string RootRefused(string tool, Hosting.RootRefusal? refusal, string logPath) =>
        (refusal is { } refused
            // The texts polish, 2026-10-10, pages #149 and #150 (previously "will not
            // start: it will not serve out of ..."), which said "will not" twice.
            ? $"BrowserAI's background process does not start, because it will not serve out of its {refused.Noun} '{refused.Root}': {refused.Why}. "
            : $"BrowserAI's background process does not start, because it will not serve out of its data root or its install root; its log, {logPath}, says which and why. ")
        // Corrected 2026-10-10, with the standard location of the maintainer's 21 (previously
        // "until the setting is changed"): a copy in another folder is put right by
        // uninstalling it, which changes no setting.
        + $"'{tool}' was NOT run: nothing reached a browser, and waiting cannot help, because every start of BrowserAI meets the same refusal until it is put right. "
        + (refusal is { } fix
            ? $"The person at this computer needs to {fix.Remedy} "
            : $"The person at this computer needs to read {logPath} and do what it says. ")
        + "Only that person can do this: do not start BrowserAI or change its settings yourself.";

    /// <summary>
    /// The background stopped answering: no liveness probe was answered for the hang
    /// bound, or it never got as far as running a held call.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>D10 in the maintainer's version, with R's timeout</b> (2026-10-08): <i>"I want
    /// no crash monitoring or autoamtic restarts. [...] I want the user to be informed to
    /// check the logs and report the bug so we solve the root issue."</i> So nothing is
    /// ended and nothing restarts; the person's Start Menu start is what ends a stuck
    /// background and starts a new one (RESOLUTIONS 10).
    /// </para>
    /// <para>
    /// <b>Two forms.</b> A call that was passed on and then met the silence may have run
    /// in part. A call that arrived while the background was already silent, or that was
    /// held while the background failed to finish its greeting, was not passed on at all.
    /// </para>
    /// <para>
    /// <b>And only after <see cref="RelayConstants.HangBound"/> of silence</b>, since 250,
    /// 2026-12-28: a call that has waited <see cref="RelayConstants.AnswerWithin"/> before
    /// that is answered with <see cref="Unanswered"/> or <see cref="SlowToAnswer"/>, which
    /// send nobody anywhere.
    /// </para>
    /// </remarks>
    /// <param name="tool">The tool the call named.</param>
    /// <param name="wasPassedOn">Whether the call had already been passed on to the background.</param>
    /// <param name="logPath">The log the person reads.</param>
    /// <param name="developerStart">
    /// As for <see cref="Crashed"/>: the command a build that is not installed is started
    /// with, or <see langword="null"/>. A Start Menu start ends no stuck background of such
    /// a build, which has no install root to verify it against (#138).
    /// </param>
    /// <returns>The sentence.</returns>
    public static string Hung(string tool, bool wasPassedOn, string logPath, string? developerStart = null) =>
        (wasPassedOn
            ? $"BrowserAI's background process stopped answering while '{tool}' was running: for {Seconds(RelayConstants.HangBound)} seconds it answered none of BrowserAI's checks that it is still working. "
                + (IsTheWait(tool) ? $"Once it answers again, call {WaitForResult} again with the same 'call'. " : PassedOn)
            : $"BrowserAI's background process is running but is not answering, so '{tool}' was NOT run: nothing reached a browser. ")
        + "Nothing was stopped and nothing was restarted. "
        + (developerStart is { Length: > 0 } command
            ? $"The person at this computer needs to read {logPath} and report the bug at {IssuesUrl}. "
                + $"This BrowserAI is not installed, so nothing ends the stuck process or starts another for it: a developer ends it and starts one with {command}. "
            : $"The person at this computer needs to read {logPath}, report the bug at {IssuesUrl}, and then start BrowserAI from the Start Menu, which ends the stuck process and starts a new one. "
                + "Only that person can do that: do not start BrowserAI yourself. ")
        + "If the background process answers again first, the next call goes through.";

    /// <summary>
    /// The recorded background process is alive, is at least
    /// <see cref="RelayConstants.HangBound"/> old, and never opened its pipe in the whole of
    /// the call's hold.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Only about a process of that age, since 2026-12-28</b> (previously about any,
    /// once the call had been held 150 s). A call is held 45 s since that day, and a process
    /// that slow to start is not one a person ends: before that age the answer is
    /// <see cref="StillStarting"/>.
    /// </para>
    /// <para>
    /// <b>Added 2026-10-10 for the texts review's #115</b>: this case was answered with
    /// <see cref="Hung"/>, whose Start Menu start ends a background that takes the page's
    /// connection and does not answer. A background with no pipe takes no connection, and
    /// the task starts no second one while it runs, so a Start Menu start ends nothing
    /// here; the person ends the process, and the sentence names its pid when the record
    /// does.
    /// </para>
    /// </remarks>
    /// <param name="tool">The tool the call named.</param>
    /// <param name="processId">The process the record names, or <see langword="null"/>.</param>
    /// <param name="logPath">The log the person reads.</param>
    /// <param name="held">How long the call was held.</param>
    /// <param name="developerStart">As for <see cref="Crashed"/>: the command a build that is not installed is started with, or <see langword="null"/> (#139).</param>
    /// <returns>The sentence.</returns>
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
    /// The recorded background process is alive, younger than
    /// <see cref="RelayConstants.HangBound"/>, and did not open its pipe while the call was
    /// held.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28 with 250</b>, when a held call came to be answered after 45 s:
    /// the reader is told to call again, and no person is asked for anything until the
    /// process is old enough for <see cref="NoPipe"/>.
    /// </remarks>
    /// <param name="tool">The tool the call named.</param>
    /// <param name="processId">The process the record names, or <see langword="null"/>.</param>
    /// <param name="held">How long the call was held.</param>
    /// <returns>The sentence.</returns>
    public static string StillStarting(string tool, int? processId, TimeSpan held) =>
        $"BrowserAI's background process{Process(processId)} is still starting and did not open its pipe in the {Seconds(held)} seconds this call was held, so '{tool}' was NOT run: nothing reached a browser. "
        + CallAgain;

    /// <summary>
    /// The background took the relay's connection and did not finish the greeting while the
    /// call was held.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28 with 250</b> (previously <see cref="Hung"/>, at the same moment,
    /// which was then 150 s): a background that is slow for 45 s is not hung, and the hang's
    /// own sentence still comes once it has been silent for
    /// <see cref="RelayConstants.HangBound"/>.
    /// </remarks>
    /// <param name="tool">The tool the call named.</param>
    /// <param name="held">How long the call was held.</param>
    /// <returns>The sentence.</returns>
    public static string SlowToAnswer(string tool, TimeSpan held) =>
        $"BrowserAI's background process is running, but it was not ready to take calls within the {Seconds(held)} seconds this one was held, so '{tool}' was NOT run: nothing reached a browser. "
        + CallAgain;

    /// <summary>
    /// No background answered while the call was held, and the relay had not found out why
    /// when the call had to be answered.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28 with 250.</b> The question is asked at the call's deadline and
    /// can take about 7 s: a background that is ending, the record, the Task Scheduler.
    /// <see cref="RelayConstants.AnswerGrace"/> after the deadline the call is answered
    /// without it. <see cref="NotRunning"/> would claim that no process runs, which nobody
    /// has established then.
    /// </remarks>
    /// <param name="tool">The tool the call named.</param>
    /// <param name="held">How long the call was held.</param>
    /// <returns>The sentence.</returns>
    public static string NoReasonYet(string tool, TimeSpan held) =>
        $"No background process of BrowserAI answered in the {Seconds(held)} seconds this call was held, and why is not known yet, so '{tool}' was NOT run: nothing reached a browser. "
        + CallAgain;

    /// <summary>
    /// The call was held because the relay had agreed to end for an update, and the
    /// background neither called the update off nor went through with it in time.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28 with 250</b>: until then such a call waited for as long as the
    /// background said nothing. The call itself calls the update off, so an answer
    /// ordinarily comes in milliseconds.
    /// </remarks>
    /// <param name="tool">The tool the call named.</param>
    /// <param name="held">How long the call was held.</param>
    /// <returns>The sentence.</returns>
    public static string UpdateBeingAgreed(string tool, TimeSpan held) =>
        $"BrowserAI was about to install an update when this call came, and whether that goes ahead was not decided in the {Seconds(held)} seconds the call was held, so '{tool}' was NOT run: nothing reached a browser. "
        + CallAgain;

    /// <summary>
    /// The background was passed the call and has answered neither it nor, for a while,
    /// anything else.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>250, 2026-12-28, the maintainer's wish that every call has an answer inside the
    /// shortest limit a client puts on one.</b> A background that works answers a slow call
    /// itself, with <c>still_running</c>; this is for one that does not, after
    /// <see cref="RelayConstants.AnswerWithin"/> when it has been silent and
    /// <see cref="RelayConstants.AnswerGrace"/> later when it has not. Nothing is ended, and
    /// no person is sent anywhere: that is <see cref="Hung"/>'s, after
    /// <see cref="RelayConstants.HangBound"/> of silence.
    /// </para>
    /// <para>
    /// <b>Two forms.</b> A call may have run, so its reader is sent to the session's record
    /// before it repeats anything. A wait for a result runs nothing, and is called again.
    /// </para>
    /// </remarks>
    /// <param name="tool">The tool the call named.</param>
    /// <param name="since">How long ago the call reached the relay.</param>
    /// <returns>The sentence.</returns>
    public static string Unanswered(string tool, TimeSpan since) =>
        $"BrowserAI's background process has not answered '{tool}' in the {Seconds(since)} seconds since that call came in, "
        + (IsTheWait(tool)
            ? $"so whether the result is ready is not known. Nothing was stopped. Call {WaitForResult} again with the same 'call'."
            : "so what became of it is not known. Nothing was stopped, and its answer will not reach you any more. "
                + $"The call had already been passed on, so it may have run, in part or in full, and may still be running: read {SessionToolSurface.CatchUp} for its session before you repeat it.");

    /// <summary>
    /// No background process appeared while the call was held, and the task says
    /// why, or says nothing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Three task states, one row</b> (RESOLUTIONS 9): a disabled task is named with
    /// how to enable it and is left as it is (D12 b, the person's choice stands); a
    /// missing task is named, and a Start Menu start registers it again; and when the
    /// task is ready, or could not be read, nothing about it is said. Each form tells the
    /// PERSON to start BrowserAI from the Start Menu, which is the one start a relay may
    /// ask for, since relays never start anything themselves (S).
    /// </para>
    /// <para>
    /// <b>A Start Menu start registers a missing task only from the copy the install
    /// saved</b>, <c>background-task.xml</c>, and only when it can read that copy and the
    /// Task Scheduler takes it; otherwise it registers nothing, says why in its log
    /// (6103, 6113) and a reinstall is what is left. <i>Corrected 2026-10-10 (previously
    /// "which registers the task again and starts BrowserAI", a promise with no
    /// condition)</i>, the texts review's #116.
    /// </para>
    /// <para>
    /// <b>Said only after the hold bound</b>, because the background appears by itself
    /// at sign-in and after an update, and a call held through either is served.
    /// </para>
    /// </remarks>
    /// <param name="tool">The tool the call named.</param>
    /// <param name="task">Where the task stands.</param>
    /// <param name="taskName">The task's name in the Task Scheduler.</param>
    /// <param name="detail">What the Task Scheduler said, or <see langword="null"/>.</param>
    /// <param name="held">How long the call was held.</param>
    /// <returns>The sentence.</returns>
    public static string NotRunning(string tool, TaskState task, string taskName, string? detail, TimeSpan held) =>
        $"BrowserAI's background process is not running, and none started in the {Seconds(held)} seconds this call was held, so '{tool}' was NOT run: nothing reached a browser. "
        + task switch
        {
            TaskState.Disabled =>
                $"Its scheduled task, '{taskName}', is disabled, and BrowserAI does not change that. "
                + $"The person at this computer needs to enable it, in Task Scheduler (Task Scheduler Library, '{taskName}', Enable) or with schtasks /Change /TN \"{taskName}\" /ENABLE, and then start BrowserAI from the Start Menu. ",
            TaskState.Missing =>
                $"Its scheduled task, '{taskName}', is missing, so nothing starts BrowserAI at sign-in. "
                + "The person at this computer needs to start BrowserAI from the Start Menu, which registers the task again from the copy the install saved and starts BrowserAI. "
                + "If that copy cannot be read or the Task Scheduler refuses it, the start registers nothing and says why in BrowserAI's log, and the person needs to reinstall BrowserAI. ",

            // Added 2026-10-10, round 2 of the texts review, #140: with no pack id the task
            // has no name, and a Start Menu start runs nothing (PersonStart's 6112).
            TaskState.Unnamed =>
                "This BrowserAI is installed, but its pack id is unknown, so its scheduled task has no name and nothing starts its background process, a person's own start included. "
                + "The person at this computer needs to reinstall BrowserAI, which registers the task. ",
            _ => "The person at this computer needs to start BrowserAI from the Start Menu. ",
        }
        // The texts polish, 2026-10-10, page #142 (previously "The Task Scheduler reported:
        // " before the detail, which is BrowserAI's own sentence about the Task Scheduler).
        + (detail is { Length: > 0 } said ? $"{said.TrimEnd('.', ' ')}. " : string.Empty)
        + "Only that person can do this: do not start BrowserAI or change its task yourself, and do not retry this call until they have.";

    /// <summary>
    /// This build is not installed, so nothing will start a background for it.
    /// </summary>
    /// <remarks>
    /// <b>D11 a, decided 2026-10-08</b>: a checkout, the suite or a debugging session
    /// runs a binary with no install and no task, and its relay never starts a
    /// background. Said at once (D8 a: <i>"answer at once when waiting can't help"</i>),
    /// with the command a developer runs.
    /// </remarks>
    /// <param name="tool">The tool the call named.</param>
    /// <param name="executable">This binary's path.</param>
    /// <param name="dataRoot">The data root the relay serves.</param>
    /// <returns>The sentence.</returns>
    public static string NotInstalled(string tool, string executable, string dataRoot) =>
        $"No BrowserAI background process is running for this build, so '{tool}' was NOT run: nothing reached a browser. "
        + $"This BrowserAI, {executable}, is not installed, so nothing starts a background process for it, and waiting cannot help. "
        + $"A developer starts one with {DeveloperStart(executable, dataRoot)}, and the next call goes through.";

    /// <summary>The command that starts the background of a build that is not installed.</summary>
    /// <remarks>
    /// Split out of <see cref="NotInstalled"/> on 2026-10-10, unchanged, so the relay's
    /// facts carry the same command into every answer that would otherwise send the
    /// person to the Start Menu (round 2 of the texts review, #136 to #139).
    /// </remarks>
    /// <param name="executable">This binary's path.</param>
    /// <param name="dataRoot">The data root the relay serves.</param>
    /// <returns>The command, quoted as a person types it.</returns>
    /// <remarks>Internal, because it is a clause and not a row: the census counts the public ones.</remarks>
    internal static string DeveloperStart(string executable, string dataRoot) =>
        $"\"{executable}\" --background --data-root \"{dataRoot}\"";

    /// <summary>What a build that is not installed needs once its background has gone: a developer's start.</summary>
    /// <param name="command">The command that starts its background.</param>
    /// <returns>The sentence.</returns>
    private static string NothingStartsItAgain(string command) =>
        $"This BrowserAI is not installed, so nothing starts its background process again and waiting cannot help: a developer starts one with {command}, and the next call goes through.";

    /// <summary>
    /// The background stopped, with no crash recorded, while a call it had been given
    /// was running.
    /// </summary>
    /// <remarks>
    /// The in-flight shape the plan gave it on 2026-10-04 ("The background dies"):
    /// the call may have happened in part. What follows is the relay's own behaviour,
    /// said so the model knows the next call is held and not lost. <i>Added 2026-12-28 by
    /// addition, 250</i>: said as well when why it stopped has not been found out by the time
    /// the call has to be answered; a crash is then the next call's answer.
    /// </remarks>
    /// <param name="tool">The tool the call named.</param>
    /// <param name="developerStart">
    /// As for <see cref="Crashed"/>: the command a build that is not installed is started
    /// with, or <see langword="null"/>. Nothing starts such a build's background again, so
    /// its next call is answered at once. Added 2026-10-10 with the texts review's #136.
    /// </param>
    /// <returns>The sentence.</returns>
    public static string StoppedDuringTheCall(string tool, string? developerStart = null) =>
        $"BrowserAI's background process stopped while '{tool}' was running. "
        + PassedOn
        + (developerStart is { Length: > 0 } command
            ? NothingStartsItAgain(command)
            // The texts polish, 2026-10-10, page #144 (previously "... while the background
            // process starts again; if it does not start, ..."): after an uninstall, the
            // Task Scheduler's End or a sign-out nothing starts one.
            : $"BrowserAI holds the next call for up to {Seconds(RelayConstants.HoldBound)} seconds in case the background process starts again; if it does not, the person at this computer needs to start BrowserAI from the Start Menu. "
                + "Do not start BrowserAI yourself.");

    /// <summary>The background refused this relay's greeting, and said why.</summary>
    /// <remarks>
    /// The background's own sentence is passed on whole: it is the one that knows
    /// whether the builds differ, the data roots differ or it is stopping. The relay
    /// goes on looking, so the next call meets whatever serves the pipe then.
    /// </remarks>
    /// <param name="tool">The tool the call named.</param>
    /// <param name="refusal">The background's sentence, or <see langword="null"/> when its error carried none.</param>
    /// <returns>The sentence.</returns>
    // The texts polish, 2026-10-10, page #145 (previously "... refused this connection and
    // said: it gave no reason." when the error carried no message).
    public static string BackgroundRefused(string tool, string? refusal) =>
        $"'{tool}' was NOT run: nothing reached a browser. BrowserAI's background process refused this connection and "
        + (refusal is { Length: > 0 } said ? $"said: {said}" : "gave no reason.");

    /// <summary>
    /// An update is installing, and the call was not run: U2's sentence.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Kept for one short window only</b> (U2, "u2 looks good", 2026-10-08): a
    /// message that reaches a relay after it agreed to end and before the new version
    /// is in place, and a relay a client starts while the installer still runs. In
    /// the words the design proposed for him to approve, <i>"BrowserAI is installing an
    /// update; nothing was run; call again in a few seconds"</i>.
    /// </para>
    /// <para>
    /// ⚠️ <b>"Call again in a few seconds" moved into the remedy, 2026-10-10</b>, for the
    /// texts review's #120: it opened the sentence for every client, while the remedy
    /// says that Codex gets BrowserAI back only in a new conversation and Claude Code in a
    /// terminal only after a reconnect. It is said now only where the client starts
    /// BrowserAI again by itself. <i>Corrected 2026-10-10 (previously "BrowserAI is
    /// installing an update{to version}; nothing was run; call again in a few
    /// seconds.")</i>; the wording is the maintainer's to approve on the review page.
    /// </para>
    /// <para>
    /// <b>Then what each client needs</b> (H1-T a, RESOLUTIONS 12): Claude Code run with
    /// <c>-p</c> or in VS Code starts the new BrowserAI by itself; in a terminal it
    /// needs <c>/mcp</c>, BrowserAI, Reconnect; Codex needs a new conversation. <i>Added
    /// 2026-12-26 by addition</i>: DeepSeek Harness tries by itself for a while, and after that
    /// needs a restart.
    /// </para>
    /// </remarks>
    /// <param name="tool">The tool the call named.</param>
    /// <param name="version">The version being installed, or <see langword="null"/> when nobody named it.</param>
    /// <param name="clientName">What the client put in <c>clientInfo.name</c>, if anything.</param>
    /// <returns>The sentence.</returns>
    public static string UpdateInstalling(string tool, string? version, string? clientName) =>
        // The texts polish, 2026-10-10, page #146 (previously "...; nothing was run. '{tool}'
        // did not reach a browser, and nothing changed."), one fact said once, in the form
        // every other answer says it.
        $"BrowserAI is installing an update{To(version)}, so '{tool}' was NOT run: nothing reached a browser. "
        + UpdateRemedy(clientName)
        + SessionsAfterAnUpdate;

    /// <summary>
    /// An update is installing, and it ended the relay while a call was running.
    /// </summary>
    /// <remarks>
    /// Said when the background commits an update with <c>now</c> set, which is a
    /// person's Install now: calls still running are cut off. Ordinarily no call is
    /// running, because a relay agrees to end only with nothing in flight.
    /// </remarks>
    /// <param name="tool">The tool the call named.</param>
    /// <param name="version">The version being installed, or <see langword="null"/> when nobody named it.</param>
    /// <param name="clientName">What the client put in <c>clientInfo.name</c>, if anything.</param>
    /// <returns>The sentence.</returns>
    public static string UpdateInstallingDuringTheCall(string tool, string? version, string? clientName) =>
        // The texts polish, 2026-10-10, page #147 (previously "and ended while", with no object).
        $"BrowserAI is installing an update{To(version)} and ended this connection while '{tool}' was running. "
        + PassedOn
        + UpdateRemedy(clientName, passedOn: true)
        + SessionsAfterAnUpdate;

    /// <summary>A client frame that is not a JSON-RPC message.</summary>
    /// <remarks>
    /// The message of the <c>-32700</c> the relay answers with when it can find the
    /// frame's id, so the sender fails instead of waiting for an answer that is never
    /// coming. Nothing is passed on.
    /// </remarks>
    /// <returns>The sentence.</returns>
    public static string UnreadableFrame() =>
        "BrowserAI could not read that frame as one JSON-RPC message, so nothing was passed on: send the request again.";

    /// <summary>The tool that waits for the result of a call that answered <c>still_running</c>.</summary>
    internal const string WaitForResult = SessionToolSurface.WaitForResult;

    /// <summary>What a reader does about a held call that a slow background, and nothing a person can put right, kept from running.</summary>
    private static readonly string CallAgain =
        $"Call it again: BrowserAI holds that call for up to {Seconds(RelayConstants.HoldBound)} seconds too, and passes it on as soon as its background process takes it.";

    /// <summary>The middle of every row about a call that had been passed on.</summary>
    private const string PassedOn =
        "The call had already been passed on to it, so part of it may have happened: check what it was doing before you repeat it. ";

    /// <summary>What becomes of a session when an update installs, said after every update row.</summary>
    private const string SessionsAfterAnUpdate =
        $" A session you were using is closed by the update and not lost: its profile, files and log stay on disk, so call {SessionToolSurface.Resume} on its directory before you use it again.";

    /// <summary>What a client needs once an update has ended its relay, spelled for that client.</summary>
    /// <remarks>
    /// Not a public row: one condition and one sentence, and this is the recovery
    /// clause inside it, as <c>SessionErrors</c> spells its own. The names are
    /// <see cref="KnownClients"/>' and were read off the wire.
    /// </remarks>
    /// <param name="clientName">What the client called itself.</param>
    /// <param name="passedOn">
    /// Whether the call had already been passed on, so that part of it may have happened.
    /// <i>Added 2026-10-10, round 2 of the texts review, #145</i>: the answer then says to
    /// check before repeating the call, so its remedy says when BrowserAI answers again and
    /// asks for no call (previously both rows were told to call again in a few seconds).
    /// </param>
    /// <returns>One or two sentences.</returns>
    private static string UpdateRemedy(string? clientName, bool passedOn = false) =>
        KnownClients.Matches(clientName, KnownClients.ClaudeCode)
            ? (passedOn
                // The texts polish, 2026-10-10, page #147 (previously "..., a few seconds
                // from now." and "BrowserAI answers again in a few seconds"): when the next
                // call comes is the model's to decide, and one before the installer
                // finishes meets the row above.
                ? "When your client runs with -p or in VS Code, it starts the updated BrowserAI by itself on its next call."
                : "When your client runs with -p or in VS Code, call again in a few seconds: it starts the updated BrowserAI by itself on that call.")
                + " In a terminal session it shows BrowserAI as disconnected instead, and the person at this computer needs to run /mcp, choose BrowserAI and choose Reconnect before BrowserAI answers again."
            : KnownClients.Matches(clientName, KnownClients.Codex)
                ? "Your client does not start BrowserAI again once this one has ended, so BrowserAI answers again in a new conversation."
            : KnownClients.Matches(clientName, KnownClients.DeepSeekHarness)
                // Its code read on 2026-12-26 and not measured, so nothing here promises that it comes back.
                ? (passedOn
                    ? "Your client tries to start BrowserAI again by itself for about two and a half minutes."
                    : "Your client tries to start BrowserAI again by itself for about two and a half minutes, so call again in a few seconds.")
                    + " If BrowserAI does not answer after that, the person at this computer needs to restart DeepSeek Harness."
                : passedOn
                    ? "If your client starts BrowserAI again by itself, BrowserAI answers again once the update is installed; if it shows BrowserAI as disconnected, reconnect the BrowserAI server, or start a new conversation."
                    : "If your client starts BrowserAI again by itself, call again in a few seconds; if it shows BrowserAI as disconnected, reconnect the BrowserAI server, or start a new conversation.";

    /// <summary>Whether a call only waits for another call's result, so that repeating it repeats nothing.</summary>
    /// <param name="tool">The tool the call named.</param>
    /// <returns><see langword="true"/> for <see cref="WaitForResult"/>.</returns>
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
