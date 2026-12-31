// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Background;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Logging;
using BrowserAI.Page.Interop;
using BrowserAI.Registration;
using BrowserAI.Runtime;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;
using Velopack.Logging;

namespace BrowserAI.Page.Start;

/// <summary>
/// Every start that is not a relay's, the background's or an installer hook's: a person's start, a
/// toast's click, a folder link's, the restart after an update, and the status report.
/// </summary>
/// <remarks>
/// The entry point is <c>Main</c> in <c>src/BrowserAI/Program.cs</c>. It lets Velopack serve the
/// installer's hooks, reads the installer's two variables, clears them, and awaits
/// <see cref="RunAsync"/> for the starts above.
/// </remarks>
internal static class Program
{
    /// <summary>
    /// Writes the state to the path behind it. The path is required: a report written to a place of BrowserAI's
    /// choosing is a file that nobody can find.
    /// </summary>
    public const string ReportArgument = "--report";

    /// <summary>
    /// The variable Velopack sets on the restart it performs after an update (<c>HOOK_ENV_RESTART</c> in
    /// <c>constants.rs</c>, Velopack 1.2.0).
    /// </summary>
    public const string RestartVariable = "VELOPACK_RESTART";

    /// <summary>
    /// Removes Velopack's two variables from this process's environment. A child inherits the environment,
    /// and no process BrowserAI starts should see an installer's marker. Whoever needs their values reads them
    /// before this call.
    /// </summary>
    public static void ClearTheInstallersOwnVariables()
    {
        Environment.SetEnvironmentVariable(VelopackStartup.FirstRunVariable, null);
        Environment.SetEnvironmentVariable(RestartVariable, null);
    }

    /// <summary>
    /// A start that is not a server's; zero when what was asked for happened. After an update, which
    /// <paramref name="restarted"/> says, it raises a toast and opens no tab. <paramref name="buffered"/> is
    /// what Velopack said before there was a log.
    /// </summary>
    public static async Task<int> RunAsync(
        string[] args,
        bool firstRun,
        bool restarted,
        IReadOnlyList<(VelopackLogLevel Level, string Message, Exception? Failure)> buffered)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(buffered);

        // The data root comes from --data-root. A start that was handed none, a person's or Velopack's, takes
        // the one that the hooks wrote into this install's task. A shipping install takes none of them and
        // keeps its data in %LOCALAPPDATA%\BrowserAI.
        var overridden = StandardLocation.DataRootFor(
            InstallLocation.AppId,
            StartArguments.ValueOf(args, DataRootArgument) ?? (InstallLocation.RootAppDir is { } installed ? SignInTask.DataRootIn(await SignInTask.SavedDefinitionAsync(installed).ConfigureAwait(false)) : null));
        var paths = new LocalAppDataPaths(overridden);

        using var log = ProcessLog.Create(paths, LogLevel.Information);
        var logger = log.Factory.CreateLogger("BrowserAI.App");

        foreach (var (level, message, failure) in buffered)
        {
            if (level >= VelopackLogLevel.Warning
                && !VelopackStartup.IsRoutineNotInstalledNotice(level, message, InstallLocation.IsInstalled))
            {
                AppLog.VelopackProblem(logger, message, failure);
            }
            else
            {
                AppLog.Velopack(logger, message);
            }
        }

        // A shipping copy outside the standard folder does not start: its install hook set nothing up. A
        // person reads why in a box, and a start that nobody watches only writes the line.
        if (StandardLocation.Judge(InstallLocation.AppId, InstallLocation.RootAppDir) is { } notSetUp)
        {
            AppLog.NotSetUp(logger, notSetUp.Sentence);

            if (TellsThePersonItWasNotSetUp(args, restarted))
            {
                await UserPrompt.TellAsync(StandardLocation.NoticeTitle, notSetUp.Sentence).ConfigureAwait(false);
            }

            return 1;
        }

        // Windows starts this program for a folder link on the page. It asks the background, and opens the
        // folder itself, because a process that the browser started may bring a window to the front. Any web
        // page can show such a link, so with no background it writes one line and opens nothing.
        if (StartArguments.ValueOf(args, LinkScheme.LinkArgument) is { } link)
        {
            return await LinkStart.RunAsync(
                link,
                InstallLocation.RootAppDir is { Length: > 0 } ? LinkScheme.NameFor(InstallLocation.AppId) : null,
                StartArguments.ValueOf(args, BackgroundPipe.PipeArgument) ?? BackgroundPipe.NameFor(InstallLocation.RootAppDir, paths.RootAppDir),
                LinkDesktop.Windows,
                log.Factory.CreateLogger("BrowserAI.Link")).ConfigureAwait(false);
        }

        // COM starts this program for a click on a toast. A click that opens a page goes on below as a
        // person's start for that page.
        if (ToastActivation.IsActivation(args))
        {
            string[]? opening = null;
            var click = ToastInterop.CurrentAppUserModelId() is { } id ? await ToastActivation.ReceiveAsync(id, logger).ConfigureAwait(false) : null;

            if (WhyNoPage.OfAClick(click) is { } lost)
            {
                await PersonStart.TellAsync(lost, UserPrompt.TellAsync).ConfigureAwait(false);
                return 1;
            }

            _ = await ToastActivation.ActAsync(click, UpdateToastMemoryFile.In(paths.RootAppDir), page =>
            {
                opening = StartModes.ArgumentsFor(page);
                return Task.FromResult(0);
            }).ConfigureAwait(false);

            if (opening is null)
            {
                return 0;
            }

            args = opening;
        }

        // Reading the state asks every client for its registration, which starts each client's command line
        // program. So it is read only for the report, and by the page when a tab loads it.
        if (StartArguments.ValueOf(args, ReportArgument) is { Length: > 0 } report)
        {
            var homes = await AppHomes.ForStartAsync(AppHomes.In(args), InstallLocation.RootAppDir, InstallLocation.AppId).ConfigureAwait(false);
            var tool = AppHomes.ToolFor(Environment.ProcessPath, InstallLocation.AppId, homes);
            var written = await StatusReport.WriteAsync(await AppState.ReadAsync(tool, paths.RootAppDir).ConfigureAwait(false), report).ConfigureAwait(false);
            AppLog.ReportWritten(logger, written);
            return 0;
        }

        // Velopack's restart starts this program with the same arguments after an update that worked and
        // after one that failed. The version the update was meant to install tells the two apart, when it is
        // compared with this build's. The background is asked for either way, because the update ended every
        // BrowserAI process. No tab opens.
        if (AfterUpdate.TargetOf(args, restarted, BuildVersion.Current) is { } target)
        {
            _ = await AfterUpdate.ReportAsync(
                target,
                BuildVersion.Current,
                InstallLocation.AppId is { Length: > 0 } packId
                    ? AfterUpdate.VelopackLogPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), packId)
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "velopack"),
                UpdateToasts.ForThisProcess(null, paths, logger),
                () => AskTheTaskForTheBackgroundAsync(StartedByAfterAnApply(target, BuildVersion.Current), paths.RootAppDir, logger),
                logger).ConfigureAwait(false);

            return 0;
        }

        // A person's start only asks the background for a tab, and has the task start one when none runs.
        var page = PageNameOf(args);
        var writeAddress = StartArguments.ValueOf(args, PageOpener.WriteAddressArgument);
        var installRoot = InstallLocation.RootAppDir;
        var pipe = StartArguments.ValueOf(args, BackgroundPipe.PipeArgument) ?? BackgroundPipe.NameFor(installRoot, paths.RootAppDir);

        var opened = await PersonStart.OpenAsync(
            new PersonStartSettings
            {
                PipeName = pipe,
                RecordPath = BackgroundRecord.PathFor(paths.RootAppDir, pipe),
                InstallRoot = installRoot,
                DataRoot = paths.RootAppDir,
                Executable = Environment.ProcessPath ?? RegistrationTarget.AppFileName,
                TaskName = TaskNameForThisInstall(),
                Definition = () => installRoot is null ? Task.FromResult<string?>(null) : SignInTask.DefinitionToRegisterAsync(installRoot, InstallLocation.AppId),
                Tasks = ScheduledTasks.Instance,
                StartedBy = firstRun ? PersonStart.StartedByTheInstaller : PersonStart.StartedByPerson,

                // Only the suite writes the address to a file, and nobody watches that start.
                TellThePerson = writeAddress is null ? UserPrompt.TellAsync : null,
                OpenAddress = address => PageOpener.DeliverAsync(address, writeAddress, ShellInterop.OpenUrlAsync, logger),
                LogPath = log.CurrentFile ?? paths.LogDirectory,
            },
            page,
            logger).ConfigureAwait(false);

        return opened ? 0 : 1;
    }

    /// <summary>
    /// Whether a person is there to be told why a refused copy set nothing up: for a start from the Start
    /// Menu, for a page, or by the installer after a non-silent install. Nobody watches a report, a toast's
    /// activation, a restart after an update or a folder link's start.
    /// </summary>
    internal static bool TellsThePersonItWasNotSetUp(IReadOnlyList<string> args, bool restarted)
    {
        ArgumentNullException.ThrowIfNull(args);

        return !restarted
            && StartArguments.ValueOf(args, ReportArgument) is null
            && !ToastActivation.IsActivation(args)
            && StartArguments.ValueOf(args, AfterUpdate.Argument) is null
            && StartArguments.ValueOf(args, LinkScheme.LinkArgument) is null;
    }

    /// <summary>The page a person's start asks for, by the name that <c>show</c> takes, or <see langword="null"/> for the status page.</summary>
    internal static string? PageNameOf(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        return args.Contains(PageStart.SessionsArgument, StringComparer.Ordinal) ? "sessions"
            : args.Contains(PageStart.UpdateArgument, StringComparer.Ordinal) ? "update"
            : args.Contains(PageStart.ChangelogArgument, StringComparer.Ordinal) ? "changelog"
            : null;
    }

    public const string DataRootArgument = "--data-root";

    private static string? TaskNameForThisInstall() =>
        InstallLocation.RootAppDir is { } root && InstallLocation.AppId is { Length: > 0 } appId
            ? SignInTask.NameFor(appId, root)
            : null;

    /// <summary>What the background is told that starts after an apply. It says nothing of an update that failed.</summary>
    internal static string StartedByAfterAnApply(string target, string running) =>
        AfterUpdate.Judge(target, running) is AfterUpdateOutcome.Failed ? PersonStart.StartedAfterAFailedUpdate : PersonStart.StartedAfterAnUpdate;

    private static async Task AskTheTaskForTheBackgroundAsync(string startedBy, string dataRoot, ILogger logger)
    {
        if (TaskNameForThisInstall() is not { } name || InstallLocation.RootAppDir is not { } installRoot)
        {
            return;
        }

        _ = await AskTheTaskForTheBackgroundAsync(
            ScheduledTasks.Instance,
            name,
            () => SignInTask.DefinitionToRegisterAsync(installRoot),
            () => SignInTask.NeverHadOne(dataRoot),
            ScheduledTasks.StateOfAsync,
            startedBy,
            ProcessBounds.AfterUpdateAskPause,
            AwakeClock.OfThisPc,
            logger).ConfigureAwait(false);
    }

    /// <summary>
    /// Asks for the background until the task has started, for
    /// <see cref="ProcessBounds.AfterUpdateAskBound"/> at most, and registers from its saved copy a first task that
    /// the hook could not register. Answers whether the task was started.
    /// </summary>
    /// <remarks>
    /// It asks more than once, because the update ended every BrowserAI and nothing else starts the
    /// background before the next sign-in or a person's own start. A second ask after one that answered too
    /// late starts no second background: the task ignores a start while it runs. A disabled task stays
    /// disabled, and a missing one that is not the first was deleted by a person and stays deleted. Neither
    /// is asked for again.
    /// </remarks>
    internal static async Task<bool> AskTheTaskForTheBackgroundAsync(
        ILogonTasks tasks,
        string name,
        Func<Task<string?>> definition,
        Func<bool> neverHadOne,
        Func<string, Task<ScheduledTaskReading>> readTask,
        string startedBy,
        TimeSpan pause,
        TimeProvider clock,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(neverHadOne);
        ArgumentNullException.ThrowIfNull(readTask);
        ArgumentNullException.ThrowIfNull(clock);

        var began = clock.GetTimestamp();

        while (true)
        {
            var run = await tasks.RunAsync(name, startedBy).ConfigureAwait(false);
            AppLog.TaskAsked(logger, run.Detail);

            if (run.Change is TaskChange.NotRegistered)
            {
                if (!neverHadOne())
                {
                    AppLog.TaskStaysDeleted(logger, name);
                    return false;
                }

                try
                {
                    if (await definition().ConfigureAwait(false) is not { } saved)
                    {
                        PersonStartLog.NoDefinition(logger, name);
                        return false;
                    }

                    run = await tasks.RegisterMissingAsync(name, saved).ConfigureAwait(false);
                }
                catch (IOException held)
                {
                    // The copy is there, and a program has it open. It is read again at the next ask.
                    AppLog.TaskAsked(logger, held.Message);
                    run = new TaskReport(TaskChange.Failed, held.Message, CanStillCome: true);
                }

                if (run.Change is TaskChange.Registered)
                {
                    PersonStartLog.Registered(logger, name, run.Detail);
                    run = await tasks.RunAsync(name, startedBy).ConfigureAwait(false);
                    AppLog.TaskAsked(logger, run.Detail);
                }
            }

            if (run.Change is TaskChange.Started)
            {
                return true;
            }

            // The scheduler refuses a disabled task as it refuses for any other reason, so the task is looked at. A
            // scheduler that did not answer in time says nothing of the task, and would keep this look waiting too.
            if (!run.CanStillCome && (await readTask(name).ConfigureAwait(false)).State is ScheduledTaskState.Disabled)
            {
                AppLog.TaskStaysDisabled(logger, name);
                return false;
            }

            var asked = clock.GetElapsedTime(began);

            if (asked + pause >= ProcessBounds.AfterUpdateAskBound)
            {
                AppLog.BackgroundNotStarted(logger, Math.Round(asked.TotalMinutes), run.Detail);
                return false;
            }

            await Task.Delay(pause, clock).ConfigureAwait(false);
        }
    }
}

internal static partial class AppLog
{
    [LoggerMessage(
        EventId = 6002,
        Level = LogLevel.Information,
        Message = "Wrote a BrowserAI status report to {Path}.")]
    public static partial void ReportWritten(ILogger logger, string path);

    [LoggerMessage(
        EventId = 6003,
        Level = LogLevel.Debug,
        Message = "Velopack: {Message}")]
    public static partial void Velopack(ILogger logger, string message);

    [LoggerMessage(
        EventId = 6004,
        Level = LogLevel.Warning,
        Message = "Velopack reported a problem: {Message}")]
    public static partial void VelopackProblem(ILogger logger, string message, Exception? failure);

    [LoggerMessage(
        EventId = 6006,
        Level = LogLevel.Information,
        Message = "Asked the Task Scheduler for BrowserAI's background. {Detail}")]
    public static partial void TaskAsked(ILogger logger, string detail);

    [LoggerMessage(
        EventId = 6007,
        Level = LogLevel.Warning,
        Message = "{Sentence}")]
    public static partial void NotSetUp(ILogger logger, string sentence);

    [LoggerMessage(
        EventId = 6008,
        Level = LogLevel.Error,
        Message = "The Task Scheduler did not start BrowserAI's background after the update, in {Minutes} minutes of asking. {Detail} Open BrowserAI from the Start Menu, which starts it or says what to do.")]
    public static partial void BackgroundNotStarted(ILogger logger, double minutes, string detail);

    [LoggerMessage(
        EventId = 6009,
        Level = LogLevel.Warning,
        Message = "The task '{TaskName}' was deleted before this update, so the update does not put it back and BrowserAI does not start by itself. It starts when it is opened from the Start Menu, which registers the task again.")]
    public static partial void TaskStaysDeleted(ILogger logger, string taskName);

    [LoggerMessage(
        EventId = 6010,
        Level = LogLevel.Warning,
        Message = "The task '{TaskName}' that starts BrowserAI is disabled, and BrowserAI leaves it so. BrowserAI does not start after this update, and not at the next sign-in either. Enable the task in Task Scheduler, under Task Scheduler Library, and then start BrowserAI from the Start Menu.")]
    public static partial void TaskStaysDisabled(ILogger logger, string taskName);

    // Ids 6001 and 6005 belonged to other events in released versions. Do not use them again, or a query
    // over older logs mixes the two.
}
