// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using BrowserAI.Background;
using BrowserAI.Interop;
using BrowserAI.Registration;
using BrowserAI.Runtime;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Page.Start;

/// <summary>What a person's start needs to reach or start the background.</summary>
internal sealed record PersonStartSettings
{
    public required string PipeName { get; init; }

    public required string RecordPath { get; init; }

    /// <summary>The install root, or <see langword="null"/> for a build that is not installed.</summary>
    public required string? InstallRoot { get; init; }

    public required string DataRoot { get; init; }

    /// <summary>
    /// This build's own full path, for the command that a build that is not installed is told
    /// (<see cref="WhyNoPage.CommandFor"/>).
    /// </summary>
    public required string Executable { get; init; }

    /// <summary>The task the background runs as, or <see langword="null"/> when its name cannot be told.</summary>
    public required string? TaskName { get; init; }

    /// <summary>Reads the saved definition, to register the task again when it is missing.</summary>
    public required Func<Task<string?>> Definition { get; init; }

    /// <summary>The Task Scheduler, which the suite replaces.</summary>
    public required ILogonTasks Tasks { get; init; }

    /// <summary>Reads where the task stands when it did not run, because the scheduler's own words do not say what to do.</summary>
    public Func<string, Task<ScheduledTaskReading>> ReadTask { get; init; } = ScheduledTasks.StateOfAsync;

    /// <summary>How long the person sees nothing while a background does not answer <c>show</c>, before a box says so.</summary>
    public TimeSpan HandOutBound { get; init; } = PageStart.HandOutBound;

    /// <summary>How long a background has to answer <c>show</c>, before one that answered nothing else either is judged hung.</summary>
    public TimeSpan HungBound { get; init; } = PersonStart.DefaultHungBound;

    /// <summary>
    /// The clock every wait of the start runs on. It stands still while the PC sleeps, because the background got none of
    /// that time either.
    /// </summary>
    public TimeProvider Clock { get; init; } = AwakeClock.OfThisPc;

    /// <summary>
    /// How long a background that the task started has to answer, or <see langword="null"/> for <see cref="HungBound"/>.
    /// The suite sets it where a hung background never answers and the new one has to.
    /// </summary>
    public TimeSpan? NewOneBound { get; init; }

    /// <summary>
    /// Shows the person a box with a title and a text, and completes once it is closed, or
    /// <see langword="null"/> for a start that nobody watches. It is called at most twice: after
    /// <see cref="HandOutBound"/>, to say that BrowserAI has not answered yet, and to say why no page came. Only
    /// the second is waited for.
    /// </summary>
    public required Func<string, string, Task>? TellThePerson { get; init; }

    /// <summary>Opens the address of a tab in the person's own browser, and says whether that worked.</summary>
    public required Func<string, Task<bool>> OpenAddress { get; init; }

    public required string LogPath { get; init; }

    /// <summary>Finds this install's updater by its full image path while it runs. The suite replaces it.</summary>
    public Func<string, IDisposable?> FindUpdater { get; init; } = BrowserProcesses.RunningUpdaterOf;

    /// <summary>
    /// How long a background that the task started has to open its pipe, and how long the updater is waited
    /// for before that.
    /// </summary>
    public TimeSpan StartBound { get; init; } = PersonStart.DefaultStartBound;

    /// <summary>What the task's <c>$(Arg0)</c> carries, which tells the background why its first tab opens.</summary>
    public string StartedBy { get; init; } = PersonStart.StartedByPerson;

    /// <summary>
    /// Ends a hung background by its pid, given the creation time its record names and the install root that
    /// its image must lie under, and says why when it did not. The suite replaces it, because its own process
    /// can always be opened, so it cannot provoke what Windows says about one that cannot.
    /// </summary>
    public Func<int, long, string, string?> EndProcess { get; init; } = PersonStart.EndByItsVerifiedIdentity;
}

/// <summary>
/// A person's start: from the Start Menu, by the installer after a non-silent install, by a double
/// click or by a toast's button. It opens a tab on the background's page.
/// </summary>
/// <remarks>
/// <para>
/// It asks the background for a tab through its pipe. Where none runs, it has the Task Scheduler run the
/// task, registering a missing task first, waits for the pipe and asks then. It never becomes the
/// background itself, so a background comes into existence in one way only.
/// </para>
/// <para>
/// After a crash or a hang nothing but a person's start brings BrowserAI back. It clears the record of a
/// crash. A background that answers nothing at all within <see cref="PersonStartSettings.HungBound"/> is
/// judged hung, and is ended by its pid once that pid's image is verified to lie under the install root.
/// </para>
/// <para>
/// A slow background must not be taken for a hung one, because ending it closes every browser of every
/// session. The two look alike: a pipe takes a connection without the background running, and the
/// background runs below the priority of ordinary programs, so on a busy PC it can wait long. So after
/// <see cref="PersonStartSettings.HandOutBound"/> the person is only told that it has not answered yet,
/// and the question stays open until the longer bound. Meanwhile the background is asked beside it whether
/// it answers at all (<see cref="BackgroundPipe.Alive"/>), because the page alone can be what is slow. One
/// answer proves that it lives, and then it is never ended here.
/// </para>
/// <para>
/// No background is started while this install's updater runs
/// (<see cref="PersonStartSettings.FindUpdater"/>): the updater ends whatever runs under the install
/// root, and the start it makes afterwards asks for the new background.
/// </para>
/// </remarks>
internal static partial class PersonStart
{
    /// <summary>How long a background that the task started has to open its pipe. A start takes a few hundred milliseconds.</summary>
    public static TimeSpan DefaultStartBound { get; } = ProcessBounds.PersonStartBound;

    /// <summary>How long a background may leave the question unanswered before it is judged hung: as long as a relay gives it.</summary>
    public static TimeSpan DefaultHungBound { get; } = ProcessBounds.PersonStartHungBound;

    public const string SlowTitle = "BrowserAI has not answered yet";

    public const string NoPageTitle = "BrowserAI could not open its page";

    public static TimeSpan LookInterval { get; } = ProcessBounds.PersonStartLookInterval;

    /// <summary>The pause before each question whether the background answers at all.</summary>
    public static TimeSpan AliveInterval { get; } = ProcessBounds.PersonStartAliveInterval;

    /// <summary>What the task's <c>$(Arg0)</c> carries for a person's start.</summary>
    public const string StartedByPerson = "person";

    /// <summary>What it carries for the start the installer makes after a non-silent install.</summary>
    public const string StartedByTheInstaller = "first-run";

    /// <summary>What it carries for the start that Velopack makes after an update.</summary>
    public const string StartedAfterAnUpdate = "after-update";

    /// <summary>
    /// Opens a tab on the background's page, starting the background first when none runs, and says whether it
    /// opened. A <paramref name="page"/> of <see langword="null"/> is the status page.
    /// </summary>
    /// <remarks>
    /// Every start without a page ends here, whatever went wrong, and here the person is told why. So nothing
    /// below shows that box itself.
    /// </remarks>
    public static async Task<bool> OpenAsync(PersonStartSettings settings, string? page, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);

        PersonStartEnd end;

        try
        {
            end = await EndOfAsync(settings, page, logger).ConfigureAwait(false);

            if (end is PersonStartEnd.Page tab && !await settings.OpenAddress(tab.Address).ConfigureAwait(false))
            {
                end = WhyNoPage.NotOpened(settings.LogPath);
            }
        }
#pragma warning disable CA1031 // The person who clicked sees nothing else, so a failure that nobody thought of is told as well.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            PersonStartLog.Failed(logger, failure);
            end = WhyNoPage.Unexpected(settings.LogPath);
        }

        if (end is not PersonStartEnd.NoPage why)
        {
            return true;
        }

        await TellAsync(why, settings.TellThePerson).ConfigureAwait(false);
        return false;
    }

    /// <summary>
    /// Tells the person why there is no page. It completes once the box is closed, because this process ends
    /// after it and takes the box along.
    /// </summary>
    /// <param name="why">What the person reads.</param>
    /// <param name="tell">Shows a title and a text, or <see langword="null"/> where nobody watches.</param>
    internal static Task TellAsync(PersonStartEnd.NoPage why, Func<string, string, Task>? tell) =>
        tell is null ? Task.CompletedTask : tell(NoPageTitle, why.Text);

    private static async Task<PersonStartEnd> EndOfAsync(PersonStartSettings settings, string? page, ILogger logger)
    {
        var parameters = page is { Length: > 0 } named ? $"{{\"page\":\"{JsonEncodedText.Encode(named)}\"}}" : null;
        var box = new WaitingBox(settings, logger);
        var before = await BackgroundRecord.ReadAsync(settings.RecordPath).ConfigureAwait(false);
        var (answer, lives) = await AskForThePageAsync(settings, parameters, box, endsAHungOne: settings.InstallRoot is not null, logger).ConfigureAwait(false);

        switch (answer.Outcome)
        {
            case BackgroundAnswerOutcome.Answered:
                return TheBackgroundAnswered(answer, settings, logger);

            case BackgroundAnswerOutcome.Refused:
                return TheBackgroundRefused(answer, settings, logger);

            case BackgroundAnswerOutcome.NotOurs:
                // Nothing is started: a background of this user finds the name taken and ends.
                return ThePipeIsNotOurs(answer, logger);

            case BackgroundAnswerOutcome.NoAnswer when lives:
                return ItAnswersAndGivesNoPage(settings, logger);

            case BackgroundAnswerOutcome.NoAnswer:
                if (await EndTheHungBackgroundAsync(settings, before, answer.ServerProcessId, answer.Sentence, logger).ConfigureAwait(false) is { } why)
                {
                    return why;
                }

                break;

            default:
                await ClearARecordedCrashAsync(settings, logger).ConfigureAwait(false);
                break;
        }

        return await StartThroughTheTaskAsync(settings, parameters, box, logger).ConfigureAwait(false);
    }

    private static PersonStartEnd TheBackgroundAnswered(BackgroundAnswer answer, PersonStartSettings settings, ILogger logger)
    {
        if (answer.ResultMember("address") is { Length: > 0 } address)
        {
            return new PersonStartEnd.Page(address);
        }

        PersonStartLog.NoAddress(logger);

        return WhyNoPage.NoAddress(settings.LogPath);
    }

    private static PersonStartEnd.NoPage TheBackgroundRefused(BackgroundAnswer answer, PersonStartSettings settings, ILogger logger)
    {
        PersonStartLog.Refused(logger, answer.Sentence ?? "no reason given");

        return WhyNoPage.Refused(answer.Sentence, settings.LogPath);
    }

    private static PersonStartEnd.NoPage ThePipeIsNotOurs(BackgroundAnswer answer, ILogger logger)
    {
        var whose = answer.Sentence ?? "The pipe of BrowserAI's background is not this user's.";

        PersonStartLog.PipeNotOurs(logger, whose);

        return WhyNoPage.PipeNotOurs(whose);
    }

    /// <summary>
    /// The background answers, and gave no page in all the time it had. Its browsers work, so nothing is ended for a page.
    /// </summary>
    private static PersonStartEnd.NoPage ItAnswersAndGivesNoPage(PersonStartSettings settings, ILogger logger)
    {
        PersonStartLog.AnswersWithoutAPage(logger, settings.HungBound.TotalSeconds);

        return settings.InstallRoot is null
            ? WhyNoPage.WorksAndNotInstalled(WhyNoPage.CommandFor(settings.Executable, settings.DataRoot))
            : WhyNoPage.WorksWithoutAPage(settings.LogPath);
    }

    /// <summary>
    /// Asks a background for the page and waits up to <see cref="PersonStartSettings.HungBound"/>, telling
    /// the person after <see cref="PersonStartSettings.HandOutBound"/> that it has not answered yet. Answers
    /// also whether the background answered anything beside it.
    /// </summary>
    /// <remarks>
    /// One question is kept open, so that a slow background hands out one tab and not one for each try. When a
    /// connection closes without an answer the background is most likely ending, so it is asked again: the
    /// next try finds none, or the one that came after it. A background that goes on closing it is judged like
    /// one that says nothing, and <see cref="BackgroundAnswerOutcome.NoAnswer"/> comes back only once the
    /// whole bound has passed.
    /// </remarks>
    private static async Task<(BackgroundAnswer Answer, bool Lives)> AskForThePageAsync(PersonStartSettings settings, string? parameters, WaitingBox box, bool endsAHungOne, ILogger logger)
    {
        var began = settings.Clock.GetTimestamp();

        using var over = new CancellationTokenSource();
        var telling = box.TellWhenItTakesLongAsync(endsAHungOne, over.Token);
        var living = AnswersAnythingAsync(settings, logger, over.Token);

        BackgroundAnswer answer;

        try
        {
            while (true)
            {
                var left = remaining();
                answer = await BackgroundClient.AskAsync(settings.PipeName, BackgroundPipe.Show, parameters, settings.HungBound, left > TimeSpan.Zero ? left : TimeSpan.Zero, settings.Clock).ConfigureAwait(false);

                // With less than one look left the bound counts as passed: this clock moves in steps, and the wait
                // inside the question does not end on one.
                if (answer.Outcome is not BackgroundAnswerOutcome.NoAnswer || remaining() < LookInterval)
                {
                    break;
                }

                await Task.Delay(LookInterval, settings.Clock).ConfigureAwait(false);
            }
        }
        finally
        {
            await over.CancelAsync().ConfigureAwait(false);
            await telling.ConfigureAwait(false);
        }

        return (answer, await living.ConfigureAwait(false));

        TimeSpan remaining() => settings.HungBound - settings.Clock.GetElapsedTime(began);
    }

    /// <summary>
    /// Asks the background, on a connection of its own, whether it answers at all, until it does or
    /// <paramref name="over"/> says that the wait for the page has ended.
    /// </summary>
    /// <remarks>
    /// One question at a time, because a background that does not get round to them must not find a heap of them. A refusal
    /// is an answer too.
    /// </remarks>
    private static async Task<bool> AnswersAnythingAsync(PersonStartSettings settings, ILogger logger, CancellationToken over)
    {
        while (true)
        {
            await Task.Delay(AliveInterval, settings.Clock, over).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

            if (over.IsCancellationRequested)
            {
                return false;
            }

            var answer = await BackgroundClient.AskAsync(settings.PipeName, BackgroundPipe.Alive, null, settings.HungBound, clock: settings.Clock, cancellationToken: over).ConfigureAwait(false);

            if (answer.Outcome is BackgroundAnswerOutcome.Answered or BackgroundAnswerOutcome.Refused)
            {
                PersonStartLog.AnswersBeforeItsPage(logger);
                return true;
            }
        }
    }

    /// <summary>The one box that a start shows while it waits, however often it waits.</summary>
    private sealed class WaitingBox(PersonStartSettings settings, ILogger logger)
    {
        private bool _shown;

        /// <summary>
        /// Tells the person that the background has not answered, once <see cref="PersonStartSettings.HandOutBound"/>
        /// has passed and <paramref name="over"/> has not said that the answer is there.
        /// </summary>
        public async Task TellWhenItTakesLongAsync(bool endsAHungOne, CancellationToken over)
        {
            try
            {
                await Task.Delay(settings.HandOutBound, settings.Clock, over).ConfigureAwait(false);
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

            // Not awaited: the page opens when the answer comes, whether or not the box is closed. The box ends
            // with this process.
            _ = tell(SlowTitle, SlowSentence(settings.HungBound, endsAHungOne));
        }
    }

    internal static string SlowSentence(TimeSpan hungBound, bool endsAHungOne)
    {
        const string Waiting = "BrowserAI is running and has not answered yet. A busy PC can cause that. Its page opens as soon as it answers.";

        return endsAHungOne
            ? string.Create(CultureInfo.InvariantCulture, $"{Waiting}\n\nIf nothing at all comes back within {hungBound.TotalSeconds:0} seconds of your click, BrowserAI is restarted, which closes every browser it drives. If it is only slow, its browsers stay open.")
            : Waiting;
    }

    private static async Task<PersonStartEnd> StartThroughTheTaskAsync(PersonStartSettings settings, string? parameters, WaitingBox box, ILogger logger)
    {
        if (settings.InstallRoot is not { } installRoot)
        {
            PersonStartLog.NotInstalled(logger, settings.Executable, settings.DataRoot);
            return WhyNoPage.NotInstalled(WhyNoPage.CommandFor(settings.Executable, settings.DataRoot));
        }

        if (settings.TaskName is not { Length: > 0 } taskName)
        {
            PersonStartLog.NoTaskName(logger, installRoot);
            return WhyNoPage.NoTaskName();
        }

        if (!await TheUpdaterHasGoneAsync(settings, installRoot, logger).ConfigureAwait(false))
        {
            return WhyNoPage.TheUpdaterStillRuns();
        }

        var asked = TimeProvider.System.GetUtcNow();
        var run = await settings.Tasks.RunAsync(taskName, settings.StartedBy).ConfigureAwait(false);

        if (run.Change is TaskChange.NotRegistered)
        {
            var definition = await settings.Definition().ConfigureAwait(false);

            if (definition is null)
            {
                PersonStartLog.NoDefinition(logger, taskName);
                return WhyNoPage.NoSavedTask();
            }

            var registered = await settings.Tasks.RegisterAsync(taskName, definition).ConfigureAwait(false);

            if (registered.Change is not TaskChange.Registered)
            {
                PersonStartLog.NotRegisteredAgain(logger, taskName, registered.Detail);
                return WhyNoPage.TaskNotRegistered(registered.Detail);
            }

            PersonStartLog.Registered(logger, taskName);
            run = await settings.Tasks.RunAsync(taskName, settings.StartedBy).ConfigureAwait(false);
        }

        PersonStartEnd.NoPage? notRun = null;

        if (run.Change is not TaskChange.Started)
        {
            var task = await settings.ReadTask(taskName).ConfigureAwait(false);

            notRun = WhyTheTaskDidNotRun(task, settings, taskName, run.Detail);

            // A scheduler that answers late starts the background all the same, so its pipe is waited for as after an
            // answer. The task is not run a second time.
            if (!run.CanStillCome || task.State is not (ScheduledTaskState.Ready or ScheduledTaskState.Unknown))
            {
                PersonStartLog.TaskNotRun(logger, run.Detail);
                return notRun;
            }

            PersonStartLog.NoAnswerYet(logger, run.Detail);
        }

        var began = settings.Clock.GetTimestamp();
        var toTheNewOne = settings with { HungBound = settings.NewOneBound ?? settings.HungBound };

        while (settings.Clock.GetElapsedTime(began) < settings.StartBound)
        {
            var (answer, lives) = await AskForThePageAsync(toTheNewOne, parameters, box, endsAHungOne: false, logger).ConfigureAwait(false);

            switch (answer.Outcome)
            {
                case BackgroundAnswerOutcome.Answered:
                    return TheBackgroundAnswered(answer, settings, logger);

                case BackgroundAnswerOutcome.Refused:
                    return TheBackgroundRefused(answer, settings, logger);

                case BackgroundAnswerOutcome.NotOurs:
                    return ThePipeIsNotOurs(answer, logger);

                case BackgroundAnswerOutcome.NoAnswer when lives:
                    return ItAnswersAndGivesNoPage(toTheNewOne, logger);

                case BackgroundAnswerOutcome.NoAnswer:
                    PersonStartLog.NewBackgroundHung(logger, answer.Sentence ?? "no reason given");
                    return WhyNoPage.TheNewOneHangs(settings.LogPath);
            }

            await Task.Delay(LookInterval, settings.Clock).ConfigureAwait(false);
        }

        if (notRun is null)
        {
            PersonStartLog.NoPipeInTime(logger, taskName, settings.StartBound.TotalSeconds);
        }
        else
        {
            PersonStartLog.TaskNotRun(logger, run.Detail);
        }

        return await WhyNoneCameAsync(settings, asked, notRun).ConfigureAwait(false);
    }

    /// <summary>
    /// Why the task did not run. The scheduler names a disabled task by a number and does not say what to do, so
    /// the task is looked at.
    /// </summary>
    private static PersonStartEnd.NoPage WhyTheTaskDidNotRun(ScheduledTaskReading task, PersonStartSettings settings, string taskName, string said) => task.State switch
    {
        // It stays disabled: BrowserAI does not undo what a person did.
        ScheduledTaskState.Disabled => WhyNoPage.TaskDisabled(taskName),
        ScheduledTaskState.NotOurs => WhyNoPage.TaskNotOurs(taskName, task.Detail),
        _ => WhyNoPage.TaskNotRun(said, settings.LogPath),
    };

    /// <summary>
    /// Why no background opened its pipe: what a background that refused its roots wrote in the record, or that the
    /// scheduler never said that it started one, or only that none was ready. A refusal from before this start is not
    /// this start's reason.
    /// </summary>
    private static async Task<PersonStartEnd.NoPage> WhyNoneCameAsync(PersonStartSettings settings, DateTimeOffset asked, PersonStartEnd.NoPage? notRun) =>
        await BackgroundRecord.ReadAsync(settings.RecordPath).ConfigureAwait(false) is { Ended: BackgroundEnd.Refused, Refusal: { } refusal, EndedAt: { } at } && at >= asked
            ? WhyNoPage.RootRefused(refusal)
            : notRun ?? WhyNoPage.NotReadyInTime(settings.StartBound, settings.LogPath);

    /// <summary>
    /// Waits until this install's updater does not run, for <see cref="PersonStartSettings.StartBound"/> at
    /// most, and answers <see langword="false"/> when it still runs then.
    /// </summary>
    /// <remarks>
    /// The updater runs for two reasons that look alike. It installs an update, and Velopack's stub in the
    /// install root starts BrowserAI through it (<c>Update.exe start</c>); then it is gone a moment later and
    /// the person wants a page. A start that waits through a real update is ended by the updater with
    /// everything else under the install root, or opens its page afterwards.
    /// </remarks>
    private static async Task<bool> TheUpdaterHasGoneAsync(PersonStartSettings settings, string installRoot, ILogger logger)
    {
        var began = settings.Clock.GetTimestamp();
        var waiting = false;

        while (TheUpdaterRuns(settings, installRoot, logger))
        {
            if (!waiting)
            {
                waiting = true;
                PersonStartLog.WaitsForTheUpdater(logger, settings.StartBound.TotalSeconds);
            }

            if (settings.Clock.GetElapsedTime(began) >= settings.StartBound)
            {
                PersonStartLog.UpdaterStillRuns(logger, settings.StartBound.TotalSeconds);
                return false;
            }

            await Task.Delay(LookInterval, settings.Clock).ConfigureAwait(false);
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

        PersonStartLog.CrashCleared(
            logger,
            record.ProcessId,
            record.ExitCode is { } code ? code.ToString(CultureInfo.InvariantCulture) : "unknown");
        await ClearAsync(settings, record, logger).ConfigureAwait(false);
    }

    /// <summary>
    /// Clears the record of a background that is gone. One that cannot be cleared stays, and the start goes on: the
    /// next background writes its own record over it.
    /// </summary>
    private static async Task ClearAsync(PersonStartSettings settings, BackgroundRecordState record, ILogger logger)
    {
        try
        {
            await BackgroundRecord.ClearAsync(settings.RecordPath, record).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            PersonStartLog.RecordNotCleared(logger, failure);
        }
    }

    /// <summary>A reason without its own full stop, for a log line that puts one behind it.</summary>
    private static string Clause(string why) => why.TrimEnd().TrimEnd('.');

    /// <summary>
    /// Ends a background that answered nothing at all. Answers <see langword="null"/> when it is gone, and otherwise what
    /// the person reads.
    /// </summary>
    /// <remarks>
    /// It ends only the one that was asked from the beginning. Another start can have ended that one meanwhile, and the
    /// background that came after it has had none of the time that a background gets. The start goes on as if this one
    /// had ended it, and asks the new one.
    /// </remarks>
    /// <param name="settings">What the start works with.</param>
    /// <param name="before">The record from before the wait.</param>
    /// <param name="processId">The process that took the connection, or <see langword="null"/> when none did.</param>
    /// <param name="why">Why it counts as hung.</param>
    /// <param name="logger">Where it is written down.</param>
    private static async Task<PersonStartEnd.NoPage?> EndTheHungBackgroundAsync(PersonStartSettings settings, BackgroundRecordState? before, int? processId, string? why, ILogger logger)
    {
        var record = await BackgroundRecord.ReadAsync(settings.RecordPath).ConfigureAwait(false);

        if (settings.InstallRoot is not null && (record?.ProcessId != before?.ProcessId || record?.CreatedFileTime != before?.CreatedFileTime))
        {
            PersonStartLog.AnotherCame(logger, before?.ProcessId ?? 0, record?.ProcessId ?? 0);
            return null;
        }

        // A pipe that stayed busy gave no connection to read a pid from, so the record's is used. It is
        // verified below like any other: its creation time, and its image under the install root.
        var asked = processId ?? record?.ProcessId;

        PersonStartLog.Hung(logger, asked ?? 0, Clause(why ?? "no reason given"));

        if (settings.InstallRoot is not { } root)
        {
            PersonStartLog.HungNotEnded(logger, asked ?? 0, "this build is not installed, so there is no install root its image could be verified against");
            return WhyNoPage.HungAndNotInstalled(WhyNoPage.CommandFor(settings.Executable, settings.DataRoot));
        }

        if (record is null || asked is not { } pid || record.ProcessId != pid)
        {
            PersonStartLog.HungNotEnded(logger, asked ?? 0, "its pid is not the one the background's record names, so it is not known to be BrowserAI's");
            return WhyNoPage.HungAndNotEnded(settings.LogPath);
        }

        if (settings.EndProcess(pid, record.CreatedFileTime, root) is { } refusal)
        {
            PersonStartLog.HungNotEnded(logger, pid, Clause(refusal));
            return WhyNoPage.HungAndNotEnded(settings.LogPath);
        }

        await ClearAsync(settings, record, logger).ConfigureAwait(false);
        PersonStartLog.HungEnded(logger, pid);
        return null;
    }

    /// <summary>
    /// Ends a process by its pid, once its creation time and its image under the install root are verified.
    /// Answers <see langword="null"/> when it was ended, and otherwise why not.
    /// </summary>
    internal static string? EndByItsVerifiedIdentity(int processId, long createdFileTime, string installRoot)
    {
        using var target = BrowserProcesses.OpenToEnd(processId, createdFileTime, installRoot, out var refusal);

        // Both calls give a reason with every failure, so there is none to make up here.
        return target is not null && target.TryTerminate(out refusal)
            ? null
            : refusal ?? throw new System.Diagnostics.UnreachableException("BrowserProcesses.OpenToEnd and TryTerminate gave no reason for a failure, which each gives on every one.");
    }
}

internal static partial class PersonStartLog
{
    [LoggerMessage(EventId = 6101, Level = LogLevel.Warning, Message = "The background refused to open a page: {Why}")]
    public static partial void Refused(ILogger logger, string why);

    [LoggerMessage(EventId = 6102, Level = LogLevel.Warning, Message = "No background runs for this build, and a build that is not installed has nothing that starts one. Start one with: \"{Executable}\" --background --data-root \"{DataRoot}\"")]
    public static partial void NotInstalled(ILogger logger, string executable, string dataRoot);

    [LoggerMessage(EventId = 6103, Level = LogLevel.Error, Message = "The task '{Task}' is missing and its saved copy, background-task.xml, could not be read, so it was not registered again. Reinstalling BrowserAI registers it.")]
    public static partial void NoDefinition(ILogger logger, string task);

    [LoggerMessage(EventId = 6104, Level = LogLevel.Information, Message = "The task '{Task}' was missing and is registered again from its saved copy, background-task.xml.")]
    public static partial void Registered(ILogger logger, string task);

    [LoggerMessage(EventId = 6105, Level = LogLevel.Error, Message = "The Task Scheduler did not start BrowserAI's background. {Detail}")]
    public static partial void TaskNotRun(ILogger logger, string detail);

    [LoggerMessage(EventId = 6123, Level = LogLevel.Warning, Message = "The Task Scheduler has not said that it started BrowserAI's background, and that start can still come, so it is waited for. {Detail}")]
    public static partial void NoAnswerYet(ILogger logger, string detail);

    [LoggerMessage(EventId = 6106, Level = LogLevel.Error, Message = "The task '{Task}' was started, and no background opened its pipe within {Seconds} seconds. The background's own lines in this log, and the task's last run result in Task Scheduler, say why.")]
    public static partial void NoPipeInTime(ILogger logger, string task, double seconds);

    [LoggerMessage(EventId = 6107, Level = LogLevel.Warning, Message = "The background's record says pid {ProcessId} crashed (exit code {ExitCode}); this start clears the record and starts a new background.")]
    public static partial void CrashCleared(ILogger logger, int processId, string exitCode);

    [LoggerMessage(EventId = 6108, Level = LogLevel.Warning, Message = "The background (pid {ProcessId}) is judged hung: {Why}.")]
    public static partial void Hung(ILogger logger, int processId, string why);

    [LoggerMessage(EventId = 6109, Level = LogLevel.Error, Message = "The hung background (pid {ProcessId}) was not ended: {Why}.")]
    public static partial void HungNotEnded(ILogger logger, int processId, string why);

    [LoggerMessage(EventId = 6110, Level = LogLevel.Warning, Message = "The hung background (pid {ProcessId}) was ended, and a new one is started through the task.")]
    public static partial void HungEnded(ILogger logger, int processId);

    [LoggerMessage(EventId = 6111, Level = LogLevel.Error, Message = "The background the task started is judged hung too: {Why}")]
    public static partial void NewBackgroundHung(ILogger logger, string why);

    [LoggerMessage(EventId = 6112, Level = LogLevel.Error, Message = "No background runs for this build, which is installed in '{InstallRoot}'. The pack id is unknown, so the task that starts BrowserAI has no name and was not run. Reinstalling BrowserAI registers the task.")]
    public static partial void NoTaskName(ILogger logger, string installRoot);

    [LoggerMessage(EventId = 6113, Level = LogLevel.Error, Message = "The task '{Task}' was missing and was not registered again, so no background was started. {Detail}")]
    public static partial void NotRegisteredAgain(ILogger logger, string task, string detail);

    [LoggerMessage(EventId = 6114, Level = LogLevel.Warning, Message = "The background has not answered within {Seconds} s. This start goes on waiting, up to {HungSeconds} s, and opens the page when it answers.")]
    public static partial void StillWaiting(ILogger logger, double seconds, double hungSeconds);

    [LoggerMessage(EventId = 6115, Level = LogLevel.Information, Message = "BrowserAI's updater is running, so this start waits up to {Seconds} s for it to end before it starts a background.")]
    public static partial void WaitsForTheUpdater(ILogger logger, double seconds);

    [LoggerMessage(EventId = 6117, Level = LogLevel.Warning, Message = "BrowserAI's updater still runs after {Seconds} s, so this start opens no page and starts no background. An update that was installed starts one, unless its task is disabled or deleted.")]
    public static partial void UpdaterStillRuns(ILogger logger, double seconds);

    [LoggerMessage(EventId = 6122, Level = LogLevel.Information, Message = "The background changed while this start waited: its record named pid {Before} and names pid {Now} now (0 is none). Nothing is ended, and the one that runs now is asked.")]
    public static partial void AnotherCame(ILogger logger, int before, int now);

    [LoggerMessage(EventId = 6118, Level = LogLevel.Error, Message = "This start opens no page and starts no background. {Why}")]
    public static partial void PipeNotOurs(ILogger logger, string why);

    [LoggerMessage(EventId = 6116, Level = LogLevel.Warning, Message = "This start could not check whether BrowserAI's updater is running, so it goes on as if it is not.")]
    public static partial void UpdaterNotChecked(ILogger logger, Exception failure);

    [LoggerMessage(EventId = 6124, Level = LogLevel.Information, Message = "The background answers, and has not handed out its page yet. So it works, and this start does not end it.")]
    public static partial void AnswersBeforeItsPage(ILogger logger);

    [LoggerMessage(EventId = 6125, Level = LogLevel.Error, Message = "The background answers, and handed out no page within {Seconds} s, so this start opens none. Nothing is ended, and the browsers go on. The background's own lines in this log say what its page waits for.")]
    public static partial void AnswersWithoutAPage(ILogger logger, double seconds);

    [LoggerMessage(EventId = 6121, Level = LogLevel.Warning, Message = "The background answered and gave no address for its page, so no tab was opened.")]
    public static partial void NoAddress(ILogger logger);

    [LoggerMessage(EventId = 6120, Level = LogLevel.Error, Message = "This start met something that BrowserAI does not expect, so it opens no page.")]
    public static partial void Failed(ILogger logger, Exception failure);

    [LoggerMessage(EventId = 6119, Level = LogLevel.Warning, Message = "The record of a background that is gone could not be cleared, so it stays until the next background writes its own.")]
    public static partial void RecordNotCleared(ILogger logger, Exception failure);
}
