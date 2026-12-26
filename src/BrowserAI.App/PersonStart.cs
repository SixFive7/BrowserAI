// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using BrowserAI.Coordination;
using BrowserAI.Interop;
using BrowserAI.Registration;
using Microsoft.Extensions.Logging;

namespace BrowserAI.App;

/// <summary>How a person's start came out.</summary>
internal enum PersonStartOutcome
{
    /// <summary>A background handed out a tab's address.</summary>
    Shown,

    /// <summary>No tab: the log says why.</summary>
    NotShown,
}

/// <summary>What a person's start needs to reach or start the background.</summary>
internal sealed record PersonStartSettings
{
    /// <summary>The background's pipe.</summary>
    public required string PipeName { get; init; }

    /// <summary>The background's record.</summary>
    public required string RecordPath { get; init; }

    /// <summary>The install root, or <see langword="null"/> for a build that is not installed.</summary>
    public required string? InstallRoot { get; init; }

    /// <summary>The data root.</summary>
    public required string DataRoot { get; init; }

    /// <summary>This build's own full path, which the line for a build that is not installed names.</summary>
    /// <remarks>
    /// <i>Added 2026-10-10</i>, the texts review's #166: a bare <c>BrowserAI.exe</c> is found
    /// through the PATH, where the hooks put the installed build, whose background serves a
    /// pipe this build's relays do not use. The relay's own sentence names the same path
    /// (<c>RelayErrors.NotInstalled</c>).
    /// </remarks>
    public required string Executable { get; init; }

    /// <summary>The task the background runs as, or <see langword="null"/> when its name cannot be told.</summary>
    public required string? TaskName { get; init; }

    /// <summary>The task's definition, for a task that is missing.</summary>
    public required Func<Task<string?>> Definition { get; init; }

    /// <summary>The Task Scheduler: the suite's seam.</summary>
    public required ILogonTasks Tasks { get; init; }

    /// <summary>How long the person is left with nothing on the screen while a background does not answer <c>show</c>.</summary>
    public TimeSpan HandOutBound { get; init; } = CoordinatorProtocol.HandOutBound;

    /// <summary>How long a background has to answer <c>show</c> before it is judged hung.</summary>
    public TimeSpan HungBound { get; init; } = PersonStart.DefaultHungBound;

    /// <summary>
    /// Shows the person a box with a title and a text, and completes once it is closed; or
    /// <see langword="null"/> for a start nobody is watching. It is asked at most twice: after
    /// <see cref="HandOutBound"/> that BrowserAI has not answered yet, which is not waited
    /// for, and, after that box alone, that no page came, which is.
    /// </summary>
    public required Func<string, string, Task>? TellThePerson { get; init; }

    /// <summary>The log this start writes to, for the box that says no page came.</summary>
    public required string LogPath { get; init; }

    /// <summary>Finds this install's updater by its full image path, while it runs: the suite's seam.</summary>
    public Func<string, IDisposable?> FindUpdater { get; init; } = BrowserProcesses.RunningUpdaterOf;

    /// <summary>How long a background the task started has to open its pipe, and how long the updater is waited for before the task is asked.</summary>
    public TimeSpan StartBound { get; init; } = PersonStart.DefaultStartBound;

    /// <summary>What the task's <c>$(Arg0)</c> carries for this start, which the background's first tab reads as its occasion.</summary>
    public string StartedBy { get; init; } = PersonStart.StartedByPerson;

    /// <summary>
    /// Ends a hung background by its pid, given the creation time its record names and the
    /// install root its image must lie under, and answers why not when it did not end it:
    /// the suite's seam, as <see cref="Tasks"/> is.
    /// </summary>
    /// <remarks>
    /// <i>Added 2026-10-10</i>, the texts review's #173: what Windows says about a process it
    /// would not open or end cannot be provoked in the suite's own process, whose own pid
    /// always opens, so an arm hands that reason in. The default is the one that ends
    /// anything, <see cref="PersonStart.EndByItsVerifiedIdentity"/>.
    /// </remarks>
    public Func<int, long, string, string?> EndProcess { get; init; } = PersonStart.EndByItsVerifiedIdentity;
}

/// <summary>
/// A person's start: the Start Menu, <c>Setup.exe</c> after a non-silent install, a
/// double-click, a toast's button. It opens a tab on the background's page, and it is
/// the only thing that ever restarts BrowserAI.
/// </summary>
/// <remarks>
/// <para>
/// <b>D13 a, the maintainer's words of 2026-10-08, verbatim: <i>"d13 a"</i></b>,
/// amended by R the same day: a person's start finds the background's pipe and hands
/// over <c>show</c>; with no background it asks the Task Scheduler to run the task,
/// registering it first if it is missing, waits for the pipe, and does the same. It
/// never becomes the background itself, so the background has one way into existence.
/// </para>
/// <para>
/// <b>R and RESOLUTIONS 10</b>: with a crash recorded, it clears the record and starts
/// a background through the task. A background that takes the connection and does not
/// answer <c>show</c> within <see cref="PersonStartSettings.HungBound"/> is judged
/// hung: it is ended by its pid after that pid's image path is verified to lie under
/// the install root, the record is cleared, and a new one is started through the task.
/// That is the person's own action, never an automatic one.
/// </para>
/// <para>
/// ⚠️ <b>A background that is only slow is not ended</b>, since 2026-12-26, the build's
/// choice, for the maintainer's review. <i>Corrected that day (previously "within
/// <c>HandOutBound</c>", 10 s)</i>: ending it closes every browser of every session, the
/// pipe takes a connection without the background running, so a background that waits for a
/// processor or the disk looks like one that hangs, and since that day it runs below every
/// program at Normal. After <see cref="PersonStartSettings.HandOutBound"/> the person is told
/// that it has not answered yet, and the question stays open: the page opens the moment it is
/// answered. A start shows that box once, however often it waits, and one that showed it and
/// gets no page says so in a last one.
/// </para>
/// <para>
/// ⚠️ <b>While this install's updater runs no background is started</b>, since 2026-12-26
/// (<see cref="PersonStartSettings.FindUpdater"/>): during an update the old one has left for
/// it, the updater ends whatever runs under the install root, and the start it makes afterwards
/// asks for the new one.
/// </para>
/// </remarks>
internal static partial class PersonStart
{
    /// <summary>
    /// How long a person's start waits for a background the task started to open its
    /// pipe: a hang detector over a start measured at a few hundred milliseconds.
    /// </summary>
    public static TimeSpan DefaultStartBound { get; } = ProcessBounds.PersonStartBound;

    /// <summary>
    /// How long a background that took the connection may leave the question unanswered
    /// before it is judged hung: as long as a relay gives it.
    /// </summary>
    public static TimeSpan DefaultHungBound { get; } = ProcessBounds.PersonStartHungBound;

    /// <summary>The title of the box a person meets when BrowserAI has not answered their start yet.</summary>
    public const string SlowTitle = "BrowserAI has not answered yet";

    /// <summary>The title of the box a person meets when that wait came to no page.</summary>
    public const string NoPageTitle = "BrowserAI could not open its page";

    /// <summary>How often the pipe is looked for while it waits.</summary>
    public static TimeSpan LookInterval { get; } = ProcessBounds.PersonStartLookInterval;

    /// <summary>The value the task's <c>$(Arg0)</c> carries for a person's start.</summary>
    public const string StartedByPerson = "person";

    /// <summary>The value it carries for the start <c>Setup.exe</c> makes after a non-silent install.</summary>
    public const string StartedByTheInstaller = "first-run";

    /// <summary>The value it carries for the start Velopack's restart makes after an update.</summary>
    public const string StartedAfterAnUpdate = "after-update";

    /// <summary>Opens a tab on the background's page, starting the background first when none runs.</summary>
    /// <param name="settings">Where the background is.</param>
    /// <param name="page">The page asked for, or <see langword="null"/> for the status page.</param>
    /// <param name="logger">Where it reports.</param>
    /// <returns>The address, or <see langword="null"/> with the outcome when none was handed out.</returns>
    public static async Task<(PersonStartOutcome Outcome, string? Address)> ShowAsync(PersonStartSettings settings, string? page, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);

        var box = new WaitingBox(settings, logger);
        var shown = await ShowAsync(settings, page, box, logger).ConfigureAwait(false);

        if (shown.Outcome is not PersonStartOutcome.Shown)
        {
            await box.SayThatNoPageCameAsync().ConfigureAwait(false);
        }

        return shown;
    }

    private static async Task<(PersonStartOutcome Outcome, string? Address)> ShowAsync(PersonStartSettings settings, string? page, WaitingBox box, ILogger logger)
    {
        var parameters = page is { Length: > 0 } named ? $"{{\"page\":\"{JsonEncodedText.Encode(named)}\"}}" : null;
        var answer = await AskForThePageAsync(settings, parameters, box, endsAHungOne: settings.InstallRoot is not null).ConfigureAwait(false);

        switch (answer.Outcome)
        {
            case BackgroundAnswerOutcome.Answered:
                return (PersonStartOutcome.Shown, answer.ResultMember("address"));

            case BackgroundAnswerOutcome.Refused:
                PersonStartLog.Refused(logger, answer.Sentence ?? "no reason given");
                return (PersonStartOutcome.NotShown, null);

            case BackgroundAnswerOutcome.NoAnswer:
                if (!await EndTheHungBackgroundAsync(settings, answer.ServerProcessId, answer.Sentence, logger).ConfigureAwait(false))
                {
                    return (PersonStartOutcome.NotShown, null);
                }

                break;

            default:
                await ClearARecordedCrashAsync(settings, logger).ConfigureAwait(false);
                break;
        }

        return await StartThroughTheTaskAsync(settings, parameters, box, logger).ConfigureAwait(false);
    }

    /// <summary>
    /// Asks a background for the page and waits for it as long as
    /// <see cref="PersonStartSettings.HungBound"/>, telling the person after
    /// <see cref="PersonStartSettings.HandOutBound"/> that it has not answered yet.
    /// </summary>
    /// <remarks>
    /// <b>One question, kept open</b>, so that a slow background answers it when it comes to
    /// it, and hands out one tab and not one per try. A connection that closes without an
    /// answer is no silence: a background that ended meanwhile closes it, and the next try
    /// finds none, or the one that came after it.
    /// </remarks>
    /// <param name="settings">Where the background is.</param>
    /// <param name="parameters">The question's parameters.</param>
    /// <param name="box">Tells the person.</param>
    /// <param name="endsAHungOne">Whether a background that stays silent is then ended, for what the person is told.</param>
    /// <returns>What came back: <see cref="BackgroundAnswerOutcome.NoAnswer"/> only once the whole bound has passed.</returns>
    private static async Task<BackgroundAnswer> AskForThePageAsync(PersonStartSettings settings, string? parameters, WaitingBox box, bool endsAHungOne)
    {
        var deadline = Environment.TickCount64 + (long)settings.HungBound.TotalMilliseconds;

        using var over = new CancellationTokenSource();
        var telling = box.TellWhenItTakesLongAsync(endsAHungOne, over.Token);

        try
        {
            while (true)
            {
                var left = TimeSpan.FromMilliseconds(Math.Max(0, deadline - Environment.TickCount64));
                var answer = await BackgroundClient.AskAsync(settings.PipeName, BackgroundPipe.Show, parameters, left).ConfigureAwait(false);

                // With less than one look left, the bound has passed: the clock this reads
                // moves in steps, and the wait inside the question does not end on one.
                if (answer.Outcome is not BackgroundAnswerOutcome.NoAnswer
                    || deadline - Environment.TickCount64 < (long)LookInterval.TotalMilliseconds)
                {
                    return answer;
                }

                await Task.Delay(LookInterval).ConfigureAwait(false);
            }
        }
        finally
        {
            await over.CancelAsync().ConfigureAwait(false);
            await telling.ConfigureAwait(false);
        }
    }

    /// <summary>What one start shows the person: one box while it waits, and a last one when no page came.</summary>
    /// <param name="settings">How the person is told, and after how long.</param>
    /// <param name="logger">Where it reports.</param>
    private sealed class WaitingBox(PersonStartSettings settings, ILogger logger)
    {
        private bool _shown;

        /// <summary>Tells the person after a while that the background has not answered, unless it has.</summary>
        /// <param name="endsAHungOne">Whether a background that stays silent is then ended.</param>
        /// <param name="over">Ends the wait: the question has come out.</param>
        /// <returns>A task that ends once the person is being told, or need not be.</returns>
        public async Task TellWhenItTakesLongAsync(bool endsAHungOne, CancellationToken over)
        {
            try
            {
                await Task.Delay(settings.HandOutBound, over).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            PersonStartLog.StillWaiting(logger, settings.HandOutBound.TotalSeconds, settings.HungBound.TotalSeconds);

            if (_shown || settings.TellThePerson is not { } tell)
            {
                return;
            }

            _shown = true;

            // Not waited for: the page opens when the answer comes, and the box goes with this
            // process, whoever is first.
            _ = tell(SlowTitle, SlowSentence(settings.HungBound, endsAHungOne));
        }

        /// <summary>
        /// Says that no page came, to a person who was told that it would, and waits until the
        /// box is closed, because this process ends after it and takes both boxes along.
        /// </summary>
        /// <returns>The box, or nothing for a start that showed none.</returns>
        public Task SayThatNoPageCameAsync() =>
            _shown && settings.TellThePerson is { } tell ? tell(NoPageTitle, NoPageSentence(settings.LogPath)) : Task.CompletedTask;
    }

    /// <summary>What a person who was told to wait is told when no page came.</summary>
    /// <param name="logPath">The log.</param>
    /// <returns>The sentence.</returns>
    internal static string NoPageSentence(string logPath) => $"BrowserAI could not open its page, and its log says why:\n\n{logPath}";

    /// <summary>What the person is told while the background has not answered.</summary>
    /// <param name="hungBound">How long it has before it is judged hung.</param>
    /// <param name="endsAHungOne">Whether it is then ended.</param>
    /// <returns>The sentences.</returns>
    internal static string SlowSentence(TimeSpan hungBound, bool endsAHungOne)
    {
        const string Waiting = "BrowserAI is running and has not answered yet. A busy PC can cause that. Its page opens as soon as it answers.";

        return endsAHungOne
            ? string.Create(CultureInfo.InvariantCulture, $"{Waiting}\n\nIf there is no answer within {hungBound.TotalSeconds:0} seconds of your click, BrowserAI is restarted, which closes every browser it drives.")
            : Waiting;
    }

    private static async Task<(PersonStartOutcome Outcome, string? Address)> StartThroughTheTaskAsync(PersonStartSettings settings, string? parameters, WaitingBox box, ILogger logger)
    {
        if (settings.InstallRoot is not { } installRoot)
        {
            // D11 a: nothing starts a background for a build that is not installed.
            PersonStartLog.NotInstalled(logger, settings.Executable, settings.DataRoot);
            return (PersonStartOutcome.NotShown, null);
        }

        if (settings.TaskName is not { Length: > 0 } taskName)
        {
            // Installed, with no pack id to name its task by. Corrected 2026-10-10
            // (previously this took the not-installed line above, which told the person
            // the build is not installed), the texts review's #166.
            PersonStartLog.NoTaskName(logger, installRoot);
            return (PersonStartOutcome.NotShown, null);
        }

        if (!await TheUpdaterHasGoneAsync(settings, installRoot, logger).ConfigureAwait(false))
        {
            return (PersonStartOutcome.NotShown, null);
        }

        var run = await settings.Tasks.RunAsync(taskName, settings.StartedBy).ConfigureAwait(false);

        if (run.Change is TaskChange.NotRegistered)
        {
            // RESOLUTIONS 9: a person's start registers a missing task again, from the
            // definition the install hook wrote, and only then runs it.
            var definition = await settings.Definition().ConfigureAwait(false);

            if (definition is null)
            {
                PersonStartLog.NoDefinition(logger, taskName);
                return (PersonStartOutcome.NotShown, null);
            }

            var registered = await settings.Tasks.RegisterAsync(taskName, definition).ConfigureAwait(false);

            // Said once the outcome is known. Corrected 2026-10-10 (previously 6104 was
            // written first, whatever the scheduler answered, so a refusal read "is
            // registered again: Failed"), the texts review's #168.
            if (registered.Change is not TaskChange.Registered)
            {
                PersonStartLog.NotRegisteredAgain(logger, taskName, registered.Detail);
                return (PersonStartOutcome.NotShown, null);
            }

            PersonStartLog.Registered(logger, taskName);
            run = await settings.Tasks.RunAsync(taskName, settings.StartedBy).ConfigureAwait(false);
        }

        if (run.Change is not TaskChange.Started)
        {
            // D12 b: a disabled task stays disabled. This log line carries what the
            // Task Scheduler said, its HRESULT included; the sentence that says how to
            // enable the task is the relay's (RelayErrors.NotRunning), which every call
            // meets. Corrected 2026-10-09 (previously "the sentence says how to enable
            // it"), found by a reading of the code on 2026-10-09.
            PersonStartLog.TaskNotRun(logger, run.Detail);
            return (PersonStartOutcome.NotShown, null);
        }

        var deadline = Environment.TickCount64 + (long)settings.StartBound.TotalMilliseconds;

        while (Environment.TickCount64 < deadline)
        {
            var answer = await AskForThePageAsync(settings, parameters, box, endsAHungOne: false).ConfigureAwait(false);

            switch (answer.Outcome)
            {
                case BackgroundAnswerOutcome.Answered:
                    return (PersonStartOutcome.Shown, answer.ResultMember("address"));

                case BackgroundAnswerOutcome.Refused:
                    PersonStartLog.Refused(logger, answer.Sentence ?? "no reason given");
                    return (PersonStartOutcome.NotShown, null);

                case BackgroundAnswerOutcome.NoAnswer:
                    PersonStartLog.NewBackgroundHung(logger, answer.Sentence ?? "no reason given");
                    return (PersonStartOutcome.NotShown, null);
            }

            await Task.Delay(LookInterval).ConfigureAwait(false);
        }

        // In seconds, as a person reads a bound. Corrected 2026-10-10 (previously the
        // TimeSpan itself, which a log line prints as 00:00:30), the texts review's #170.
        PersonStartLog.NoPipeInTime(logger, taskName, settings.StartBound.TotalSeconds);
        return (PersonStartOutcome.NotShown, null);
    }

    /// <summary>Waits until this install's updater does not run, for <see cref="PersonStartSettings.StartBound"/> at most.</summary>
    /// <remarks>
    /// <b>Waited for, because it runs for two reasons that look alike.</b> It installs an
    /// update, from the moment the background hands it one until it has started BrowserAI
    /// again. And Velopack's stub in the install root starts BrowserAI through it
    /// (<c>Update.exe start</c>), where it is gone a moment later and the person wants a page.
    /// A start that waits through an update is ended by the updater with everything else under
    /// the install root, or opens its page afterwards.
    /// </remarks>
    /// <param name="settings">How it is looked for.</param>
    /// <param name="installRoot">The install root it lies in.</param>
    /// <param name="logger">Where it reports.</param>
    /// <returns><see langword="false"/> when it still runs once the bound has passed.</returns>
    private static async Task<bool> TheUpdaterHasGoneAsync(PersonStartSettings settings, string installRoot, ILogger logger)
    {
        var deadline = Environment.TickCount64 + (long)settings.StartBound.TotalMilliseconds;
        var waiting = false;

        while (TheUpdaterRuns(settings, installRoot, logger))
        {
            if (!waiting)
            {
                waiting = true;
                PersonStartLog.WaitsForTheUpdater(logger, settings.StartBound.TotalSeconds);
            }

            if (Environment.TickCount64 >= deadline)
            {
                PersonStartLog.UpdaterStillRuns(logger, settings.StartBound.TotalSeconds);
                return false;
            }

            await Task.Delay(LookInterval).ConfigureAwait(false);
        }

        return true;
    }

    private static bool TheUpdaterRuns(PersonStartSettings settings, string installRoot, ILogger logger)
    {
        try
        {
            using var updater = settings.FindUpdater(installRoot);
            return updater is not null;
        }
        catch (Win32Exception failure)
        {
            PersonStartLog.UpdaterNotChecked(logger, failure);
            return false;
        }
    }

    private static async Task ClearARecordedCrashAsync(PersonStartSettings settings, ILogger logger)
    {
        if (await BackgroundRecord.ReadAsync(settings.RecordPath).ConfigureAwait(false) is not { Ended: null } record
            || ProcessLiveness.IsAlive(record.ProcessId, record.CreatedFileTime))
        {
            return;
        }

        // R: the person's start is what clears a recorded crash, and this is it. A code
        // nothing recorded reads "unknown", as the relay's crash sentence has it.
        // Corrected 2026-10-10 (previously the code itself, which a log line prints as
        // "(null)" when there is none), the texts review's #171.
        PersonStartLog.CrashCleared(
            logger,
            record.ProcessId,
            record.ExitCode is { } code ? code.ToString(CultureInfo.InvariantCulture) : "unknown");
        await BackgroundRecord.ClearAsync(settings.RecordPath).ConfigureAwait(false);
    }

    /// <summary>A reason to put before a full stop of the line's own: its own full stop taken off.</summary>
    /// <remarks>
    /// <i>Added 2026-10-10</i>, the texts review's #172 and #173: 6108 and 6109 write a full
    /// stop after the reason, and most reasons already end in one, so those lines ended in
    /// two. Every reason <see cref="BackgroundClient"/> gives for a background that did not
    /// answer ends in one, and so do three of those <see cref="BrowserProcesses"/> gives for
    /// a process it would not open or end.
    /// </remarks>
    /// <param name="why">The reason.</param>
    /// <returns>The reason, ending in no full stop.</returns>
    private static string Clause(string why) => why.TrimEnd().TrimEnd('.');

    private static async Task<bool> EndTheHungBackgroundAsync(PersonStartSettings settings, int? processId, string? why, ILogger logger)
    {
        var record = await BackgroundRecord.ReadAsync(settings.RecordPath).ConfigureAwait(false);

        // A pipe that stayed busy gave no connection to read a pid from, and the record has it.
        // What the record names is verified below like any other: its creation time, and its
        // image under the install root.
        var asked = processId ?? record?.ProcessId;

        PersonStartLog.Hung(logger, asked ?? 0, Clause(why ?? "no reason given"));

        if (record is null || asked is not { } pid || record.ProcessId != pid)
        {
            PersonStartLog.HungNotEnded(logger, asked ?? 0, "its pid is not the one the background's record names, so it is not known to be BrowserAI's");
            return false;
        }

        if (settings.InstallRoot is not { } root)
        {
            PersonStartLog.HungNotEnded(logger, pid, "this build is not installed, so there is no install root its image could be verified against");
            return false;
        }

        if (settings.EndProcess(pid, record.CreatedFileTime, root) is { } refusal)
        {
            PersonStartLog.HungNotEnded(logger, pid, Clause(refusal));
            return false;
        }

        await BackgroundRecord.ClearAsync(settings.RecordPath).ConfigureAwait(false);
        PersonStartLog.HungEnded(logger, pid);
        return true;
    }

    /// <summary>
    /// Ends a process by its pid once its creation time and its image under the install
    /// root are verified: <see cref="PersonStartSettings.EndProcess"/>'s default.
    /// </summary>
    /// <param name="processId">The pid the record names.</param>
    /// <param name="createdFileTime">The creation time the record names.</param>
    /// <param name="installRoot">The install root its image must lie under.</param>
    /// <returns><see langword="null"/> when it was ended; otherwise why not.</returns>
    internal static string? EndByItsVerifiedIdentity(int processId, long createdFileTime, string installRoot)
    {
        // The person's action, and only on a pid whose creation time and image were
        // both verified just now against the record and the install root (the
        // repository's rule: never by image name).
        using var target = BrowserProcesses.OpenToEnd(processId, createdFileTime, installRoot, out var refusal);

        // Both say why on every failure, so there is no reason to make up. Corrected
        // 2026-10-10, round 2 of the texts review, #205 (previously a fallback reason,
        // "it could not be opened", which no failure gave).
        return target is not null && target.TryTerminate(out refusal)
            ? null
            : refusal ?? throw new System.Diagnostics.UnreachableException("BrowserProcesses.OpenToEnd and TryTerminate gave no reason for a failure, which each gives on every one.");
    }
}

/// <summary>Source-generated log messages for <see cref="PersonStart"/>.</summary>
internal static partial class PersonStartLog
{
    [LoggerMessage(EventId = 6101, Level = LogLevel.Warning, Message = "The background refused to open a page: {Why}")]
    public static partial void Refused(ILogger logger, string why);

    // Corrected 2026-10-10 (previously "Start one with: BrowserAI.exe --background
    // --data-root ...", and written for an installed build with no task name too), the
    // texts review's #166: this build's own full path, quoted, as the relay's sentence
    // names it, and only for a build with no install root. The other build is 6112.
    [LoggerMessage(EventId = 6102, Level = LogLevel.Warning, Message = "No background runs for this build, and a build that is not installed has nothing that starts one. Start one with: \"{Executable}\" --background --data-root \"{DataRoot}\"")]
    public static partial void NotInstalled(ILogger logger, string executable, string dataRoot);

    // The texts polish, 2026-10-10, pages #209 and #210 (previously "the definition the
    // install wrote" and "from the definition the install saved"): the saved copy, by the
    // name of the file to look for, as the task's own description calls it.
    [LoggerMessage(EventId = 6103, Level = LogLevel.Error, Message = "The task '{Task}' is missing and its saved copy, background-task.xml, could not be read, so it was not registered again. Reinstalling BrowserAI registers it.")]
    public static partial void NoDefinition(ILogger logger, string task);

    // Corrected 2026-10-10 (previously "The task was missing and is registered again:
    // {Change}. {Detail}", written whatever the scheduler answered), the texts review's
    // #168: written only once the task is registered. A refusal is 6113.
    [LoggerMessage(EventId = 6104, Level = LogLevel.Information, Message = "The task '{Task}' was missing and is registered again from its saved copy, background-task.xml.")]
    public static partial void Registered(ILogger logger, string task);

    // Corrected 2026-10-10, round 2 of the texts review, #201 (previously "The Task
    // Scheduler did not start BrowserAI's background: {Change}. {Detail}", with the
    // TaskChange member's name, NotRegistered or Failed): the detail is the Task
    // Scheduler's answer in words, and it is all the line needs.
    [LoggerMessage(EventId = 6105, Level = LogLevel.Error, Message = "The Task Scheduler did not start BrowserAI's background. {Detail}")]
    public static partial void TaskNotRun(ILogger logger, string detail);

    // Corrected 2026-10-10 (previously "within {Bound}", a TimeSpan, which prints as
    // 00:00:30), the texts review's #170.
    //
    // The texts polish, 2026-10-10, page #212 (previously "The log of the background, and
    // the task's last run result, say why."): the background writes into this same log.
    [LoggerMessage(EventId = 6106, Level = LogLevel.Error, Message = "The task '{Task}' was started, and no background opened its pipe within {Seconds} seconds. The background's own lines in this log, and the task's last run result in Task Scheduler, say why.")]
    public static partial void NoPipeInTime(ILogger logger, string task, double seconds);

    // Corrected 2026-10-10 (previously an int?, which prints as "(null)" when the record
    // carries no code), the texts review's #171: "unknown" then.
    [LoggerMessage(EventId = 6107, Level = LogLevel.Warning, Message = "The background's record says pid {ProcessId} crashed (exit code {ExitCode}); this start clears the record and starts a new background.")]
    public static partial void CrashCleared(ILogger logger, int processId, string exitCode);

    // The reason arrives without a full stop of its own since 2026-10-10 (PersonStart.Clause),
    // the texts review's #172: every reason the client gives ended in one, so the line
    // ended in two.
    //
    // The texts polish, 2026-10-10, pages #214 and #217 (previously "took the connection
    // and did not answer: {Why}. This start judges it hung." and "... did not answer
    // either: {Why}"): the reason says how it did not answer.
    //
    // Corrected 2026-12-26 (previously "took the connection and is judged hung"): one whose
    // pipe stayed busy took none.
    [LoggerMessage(EventId = 6108, Level = LogLevel.Warning, Message = "The background (pid {ProcessId}) is judged hung: {Why}.")]
    public static partial void Hung(ILogger logger, int processId, string why);

    // As 6108, the texts review's #173: three of the reasons BrowserProcesses gives for a
    // process it would not open or end ended in a full stop.
    [LoggerMessage(EventId = 6109, Level = LogLevel.Error, Message = "The hung background (pid {ProcessId}) was not ended: {Why}.")]
    public static partial void HungNotEnded(ILogger logger, int processId, string why);

    [LoggerMessage(EventId = 6110, Level = LogLevel.Warning, Message = "The hung background (pid {ProcessId}) was ended, its record cleared, and a new one is started through the task.")]
    public static partial void HungEnded(ILogger logger, int processId);

    // Corrected 2026-12-26, as 6108 (previously "took the connection and is judged hung too").
    [LoggerMessage(EventId = 6111, Level = LogLevel.Error, Message = "The background the task started is judged hung too: {Why}")]
    public static partial void NewBackgroundHung(ILogger logger, string why);

    // Added 2026-10-10, the texts review's #166: an installed build whose pack id is
    // unknown, which took 6102's line until then. The hooks' own sentence for the same
    // case is SignInTask.Apply's.
    //
    // The texts polish, 2026-10-10, page #222 (previously "Installing BrowserAI again
    // registers the task."): the word every broken-install text uses.
    [LoggerMessage(EventId = 6112, Level = LogLevel.Error, Message = "No background runs for this build, which is installed in '{InstallRoot}'. The pack id is unknown, so the task that starts BrowserAI has no name and was not run. Reinstalling BrowserAI registers the task.")]
    public static partial void NoTaskName(ILogger logger, string installRoot);

    // Added 2026-10-10, the texts review's #168: the Task Scheduler refused the missing
    // task, or did not answer, and the detail is its own sentence.
    [LoggerMessage(EventId = 6113, Level = LogLevel.Error, Message = "The task '{Task}' was missing and was not registered again, so no background was started. {Detail}")]
    public static partial void NotRegisteredAgain(ILogger logger, string task, string detail);

    // Added 2026-12-26 with the bound of 150 s: a slow background is waited for, and the
    // log says since when the person has been told so.
    [LoggerMessage(EventId = 6114, Level = LogLevel.Warning, Message = "The background has not answered within {Seconds} s. This start goes on waiting, up to {HungSeconds} s, and opens the page when it answers.")]
    public static partial void StillWaiting(ILogger logger, double seconds, double hungSeconds);

    [LoggerMessage(EventId = 6115, Level = LogLevel.Information, Message = "BrowserAI's updater is running, so this start waits up to {Seconds} s for it to end before it starts a background.")]
    public static partial void WaitsForTheUpdater(ILogger logger, double seconds);

    [LoggerMessage(EventId = 6117, Level = LogLevel.Warning, Message = "BrowserAI's updater still runs after {Seconds} s, so this start opens no page and starts no background. BrowserAI starts again by itself once an update is installed.")]
    public static partial void UpdaterStillRuns(ILogger logger, double seconds);

    [LoggerMessage(EventId = 6116, Level = LogLevel.Warning, Message = "This start could not check whether BrowserAI's updater is running, so it goes on as if it is not.")]
    public static partial void UpdaterNotChecked(ILogger logger, Exception failure);
}
