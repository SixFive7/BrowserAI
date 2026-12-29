// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.App.Interop;
using BrowserAI.App.Page;
using BrowserAI.Coordination;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Logging;
using BrowserAI.Registration;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;
using Velopack.Logging;

namespace BrowserAI.App;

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
            DataRootFrom(args) ?? (InstallLocation.RootAppDir is { } installed ? SignInTask.DataRootIn(await SignInTask.SavedDefinitionAsync(installed).ConfigureAwait(false)) : null));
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
        if (LinkStart.LinkFrom(args) is { } link)
        {
            return await LinkStart.RunAsync(
                link,
                InstallLocation.RootAppDir is { Length: > 0 } ? LinkScheme.NameFor(InstallLocation.AppId) : null,
                PipeFrom(args) ?? BackgroundPipe.NameFor(InstallLocation.RootAppDir, paths.RootAppDir),
                LinkDesktop.Windows,
                log.Factory.CreateLogger("BrowserAI.Link")).ConfigureAwait(false);
        }

        // COM starts this program for a click on a toast. A click that opens a page goes on below as a
        // person's start for that page.
        if (ToastActivation.IsActivation(args))
        {
            string[]? opening = null;
            var click = ToastInterop.CurrentAppUserModelId() is { } id ? await ToastActivation.ReceiveAsync(id, logger).ConfigureAwait(false) : null;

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
        if (ReportPathFrom(args) is { Length: > 0 } report)
        {
            var homes = await HarnessHomes.ForStartAsync(HarnessHomes.In(args), InstallLocation.RootAppDir, InstallLocation.AppId).ConfigureAwait(false);
            var tool = HarnessHomes.ToolFor(Environment.ProcessPath, InstallLocation.AppId, homes);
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
                () => AskTheTaskForTheBackgroundAsync(PersonStart.StartedAfterAnUpdate, logger),
                logger).ConfigureAwait(false);

            return 0;
        }

        // A person's start only asks the background for a tab, and has the task start one when none runs.
        var page = PageNameOf(args);
        var writeAddress = PageOpener.WriteAddressFrom(args);
        var installRoot = InstallLocation.RootAppDir;
        var pipe = PipeFrom(args) ?? BackgroundPipe.NameFor(installRoot, paths.RootAppDir);

        var (outcome, address) = await PersonStart.ShowAsync(
            new PersonStartSettings
            {
                PipeName = pipe,
                RecordPath = BackgroundRecord.PathFor(paths.RootAppDir, pipe),
                InstallRoot = installRoot,
                DataRoot = paths.RootAppDir,
                Executable = Environment.ProcessPath ?? RegistrationTarget.AppFileName,
                TaskName = TaskNameForThisInstall(),
                Definition = () => installRoot is null ? Task.FromResult<string?>(null) : SignInTask.SavedDefinitionAsync(installRoot),
                Tasks = ScheduledTasks.Instance,
                StartedBy = firstRun ? PersonStart.StartedByTheInstaller : PersonStart.StartedByPerson,

                // Only the suite writes the address to a file, and nobody watches that start.
                TellThePerson = writeAddress is null ? UserPrompt.TellAsync : null,
                LogPath = log.CurrentFile ?? paths.LogDirectory,
            },
            page,
            logger).ConfigureAwait(false);

        if (outcome is not PersonStartOutcome.Shown)
        {
            return 1;
        }

        return await OpenAsync(address, writeAddress, ShellInterop.OpenUrlAsync, writeAddress is null ? UserPrompt.TellAsync : null, log.CurrentFile ?? paths.LogDirectory, logger).ConfigureAwait(false);
    }

    /// <summary>The last step of a person's start: it opens the page, and says so when Windows would not. Gives the exit code.</summary>
    /// <param name="address">The address the background handed out.</param>
    /// <param name="writeTo">The file to write it to instead of opening it, or <see langword="null"/>.</param>
    /// <param name="open">Opens an address and says whether that worked.</param>
    /// <param name="tell">Shows the person a title and a sentence, or <see langword="null"/> where nobody watches.</param>
    /// <param name="logPath">The log, which that sentence names.</param>
    /// <param name="logger">Where the outcome goes.</param>
    internal static async Task<int> OpenAsync(string? address, string? writeTo, Func<string, Task<bool>> open, Func<string, string, Task>? tell, string logPath, ILogger logger)
    {
        if (await PageOpener.DeliverAsync(address, writeTo, open, logger).ConfigureAwait(false))
        {
            return 0;
        }

        if (tell is not null)
        {
            await tell(PersonStart.NoPageTitle, PersonStart.NoPageSentence(logPath)).ConfigureAwait(false);
        }

        return 1;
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
            && ReportPathFrom([.. args]) is null
            && !ToastActivation.IsActivation(args)
            && AfterUpdate.TargetIn(args) is null
            && LinkStart.LinkFrom(args) is null;
    }

    /// <summary>The page a person's start asks for, by the name that <c>show</c> takes, or <see langword="null"/> for the status page.</summary>
    internal static string? PageNameOf(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        return args.Contains(CoordinatorProtocol.SessionsArgument, StringComparer.Ordinal) ? "sessions"
            : args.Contains(CoordinatorProtocol.UpdateArgument, StringComparer.Ordinal) ? "update"
            : args.Contains(CoordinatorProtocol.ChangelogArgument, StringComparer.Ordinal) ? "changelog"
            : null;
    }

    private static string? DataRootFrom(string[] args)
    {
        for (var index = 0; index < args.Length - 1; index++)
        {
            if (string.Equals(args[index], DataRootArgument, StringComparison.Ordinal))
            {
                return args[index + 1];
            }
        }

        return null;
    }

    public const string DataRootArgument = "--data-root";

    /// <summary>The pipe that a start of the suite's names, or <see langword="null"/>.</summary>
    private static string? PipeFrom(string[] args)
    {
        for (var index = 0; index < args.Length - 1; index++)
        {
            if (string.Equals(args[index], BackgroundPipe.PipeArgument, StringComparison.Ordinal))
            {
                return args[index + 1];
            }
        }

        return null;
    }

    private static string? TaskNameForThisInstall() =>
        InstallLocation.RootAppDir is { } root && InstallLocation.AppId is { Length: > 0 } appId
            ? SignInTask.NameFor(appId, root)
            : null;

    private static async Task AskTheTaskForTheBackgroundAsync(string startedBy, ILogger logger)
    {
        if (TaskNameForThisInstall() is not { } name || InstallLocation.RootAppDir is not { } installRoot)
        {
            return;
        }

        _ = await AskTheTaskForTheBackgroundAsync(
            ScheduledTasks.Instance,
            name,
            () => SignInTask.SavedDefinitionAsync(installRoot),
            () => SignInTask.WasDeletedBeforeTheUpdate(installRoot),
            startedBy,
            ProcessBounds.AfterUpdateAskPause,
            TimeProvider.System,
            logger).ConfigureAwait(false);
    }

    /// <summary>
    /// Asks for the background until the task has started, for
    /// <see cref="ProcessBounds.AfterUpdateAskBound"/> at most, and registers a missing task again from its
    /// saved copy. Answers whether the task was started.
    /// </summary>
    /// <remarks>
    /// It asks more than once, because the update ended every BrowserAI and nothing else starts the
    /// background before the next sign-in or a person's own start. A second ask after one that answered too
    /// late starts no second background: the task ignores a start while it runs. A disabled task stays
    /// disabled, and one that a person had deleted before the update stays deleted.
    /// </remarks>
    internal static async Task<bool> AskTheTaskForTheBackgroundAsync(
        ILogonTasks tasks,
        string name,
        Func<Task<string?>> definition,
        Func<bool> deletedBeforeTheUpdate,
        string startedBy,
        TimeSpan pause,
        TimeProvider clock,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(deletedBeforeTheUpdate);
        ArgumentNullException.ThrowIfNull(clock);

        var began = clock.GetTimestamp();

        while (true)
        {
            var run = await tasks.RunAsync(name, startedBy).ConfigureAwait(false);
            AppLog.TaskAsked(logger, run.Detail);

            if (run.Change is TaskChange.NotRegistered)
            {
                if (deletedBeforeTheUpdate())
                {
                    AppLog.TaskStaysDeleted(logger, name);
                    return false;
                }

                if (await definition().ConfigureAwait(false) is not { } saved)
                {
                    PersonStartLog.NoDefinition(logger, name);
                    return false;
                }

                run = await tasks.RegisterAsync(name, saved).ConfigureAwait(false);

                if (run.Change is TaskChange.Registered)
                {
                    PersonStartLog.Registered(logger, name);
                    run = await tasks.RunAsync(name, startedBy).ConfigureAwait(false);
                    AppLog.TaskAsked(logger, run.Detail);
                }
            }

            if (run.Change is TaskChange.Started)
            {
                return true;
            }

            if (clock.GetElapsedTime(began) + pause >= ProcessBounds.AfterUpdateAskBound)
            {
                AppLog.BackgroundNotStarted(logger, ProcessBounds.AfterUpdateAskBound.TotalSeconds, run.Detail);
                return false;
            }

            await Task.Delay(pause, clock).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The path that <c>--report</c> was given, or <see langword="null"/>. The path is required: a report
    /// written to a place of BrowserAI's choosing is a file that nobody can find.
    /// </summary>
    public static string? ReportPathFrom(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        for (var index = 0; index < args.Length - 1; index++)
        {
            if (string.Equals(args[index], ReportArgument, StringComparison.Ordinal))
            {
                return args[index + 1];
            }
        }

        return null;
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
        Message = "The Task Scheduler did not start BrowserAI's background after the update, in {Seconds} seconds of asking. {Detail} BrowserAI starts at the next sign-in, or when it is opened from the Start Menu.")]
    public static partial void BackgroundNotStarted(ILogger logger, double seconds, string detail);

    [LoggerMessage(
        EventId = 6009,
        Level = LogLevel.Warning,
        Message = "The task '{TaskName}' was deleted before this update, so the update does not put it back and BrowserAI does not start by itself. It starts when it is opened from the Start Menu, which registers the task again.")]
    public static partial void TaskStaysDeleted(ILogger logger, string taskName);

    // Ids 6001 and 6005 belonged to other events in released versions. Do not use them again, or a query
    // over older logs mixes the two.
}
