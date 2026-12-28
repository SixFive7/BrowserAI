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
/// The configuration app's half of the one executable: a person's start, the
/// logon task's start and the status report.
/// </summary>
/// <remarks>
/// <para>
/// <b>Three modes, decided by the arguments and the environment, and none of them
/// opens a window by itself.</b> A hook runs headless and exits; <c>--report</c>
/// writes a file and exits; anything else settles who the coordinator is, and a
/// person's start then opens a tab in the person's own browser.
/// <i>Corrected 2026-10-03 (previously "and only one of them has a window ...
/// anything else opens the dialog"), Q315 a: the browser tab replaces the window as
/// what a start opens, and the window is deleted (Q319 b).</i>
/// </para>
/// <para>
/// ⚠️ <b>And every start that is neither a hook nor a report settles who the
/// coordinator is first, since 2026-09-25</b> -- Q280 b and Q284 a, the
/// maintainer's words verbatim: <i>"Q284 a"</i>. The app is the coordinator when
/// it holds its pipe, <c>\\.\pipe\BrowserAI-Coordinator-</c> and the install
/// root's key. A start that finds the pipe held hands over instead: a person's
/// start grants the coordinator the foreground and asks it for a tab
/// (<c>show</c>, or <c>sessions</c> for the sessions page), a hidden start
/// (<c>--coordinate</c>, <c>--sign-in</c>) asks it to <c>recheck</c>, and either
/// way this process exits. <i>Corrected 2026-10-03 (previously "asks it to
/// <c>show</c> its window ... The dialog is still the only window, and only a
/// person's start or a <c>show</c> opens it"): the coordinator answers a tab's
/// address through the pipe, and the app has no window at all.</i>
/// </para>
/// <para>
/// ⚠️ <b>The hooks are dispatched by Velopack itself and not by reading
/// <c>args</c> here.</b> <c>VelopackApp.Run()</c> recognises its own four
/// arguments, invokes the callback and <b>exits the process</b> -- so serving a
/// hook never reaches the line below it. Re-implementing that dispatch would be
/// a second parser for somebody else's argument syntax, running beside theirs,
/// and the first divergence would be an installer that hangs on its own timeout.
/// </para>
/// <para>
/// ⚠️ <b>Not an entry point since 2026-10-08, D7 a, the maintainer's words
/// verbatim: <i>"d7 a"</i></b> (previously this class carried the configuration
/// app's <c>Main</c>, on a single-threaded apartment). There is one executable,
/// and its <c>Main</c> in <c>src/BrowserAI/Program.cs</c> serves the hooks,
/// reads the installer's two variables, clears them, and hands every start that
/// is not a server's to <see cref="RunAsync"/>, which it awaits. <i>Corrected 2026-10-11
/// (previously "to Run on the same single-threaded thread"): <c>Main</c> is asynchronous
/// since that day, by the maintainer's decision 54.</i>
/// </para>
/// </remarks>
internal static class Program
{
    /// <summary>
    /// Writes a JSON status report and exits.
    /// </summary>
    /// <remarks>
    /// <b>This application's testable non-interactive path.</b> A window
    /// application whose only entry point opens a window is one nothing can
    /// assert about, and a support artifact that describes a different state
    /// from the window would be worse than none -- so the dialog and this file
    /// render the same <see cref="AppState"/>. <i>Corrected 2026-10-03 (previously
    /// as written, of the configuration window): the browser tab's registration
    /// section and this file render the same <see cref="AppState"/>, read through
    /// RegisterAI.</i>
    /// </remarks>
    public const string ReportArgument = "--report";

    /// <summary>
    /// The variable Velopack sets on the restart it performs after an update.
    /// </summary>
    /// <remarks>
    /// Read out of 1.2.0's own source (<c>constants.rs</c>:
    /// <c>HOOK_ENV_RESTART</c>), beside the first-run one. It is what turns the
    /// heading into <i>Updated to ...</i> instead of a guess from a timestamp.
    /// </remarks>
    public const string RestartVariable = "VELOPACK_RESTART";

    /// <summary>
    /// ⚠️ <b>Cleared from this process's environment before anything is started
    /// from it.</b>
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This is a defect the two-binary design creates and it had to be closed
    /// here.</b> The installer starts THIS process with
    /// <c>VELOPACK_FIRSTRUN=true</c>, and a child inherits its parent's
    /// environment block: click <i>Register</i>, and <c>claude.exe</c> is
    /// started carrying it -- and anything <i>that</i> process starts carries it
    /// too, including <c>BrowserAI.Server.exe</c>. The server exits 0 on that
    /// variable, deliberately, because a server the installer started has no
    /// client. It would then have exited 0 for a client that really was there,
    /// on first run, presenting as <i>failed to connect</i> with nothing in any
    /// log to say why.
    /// </para>
    /// <para>
    /// <b>Cleared, not filtered per launch</b>: there is more than one
    /// place this process starts something, and a filter that had to be
    /// remembered at each of them is the shape of the defect and not its
    /// fix. The value is read first, so the page still knows it was a first
    /// run.
    /// </para>
    /// <para>
    /// ⚠️ <b>The server no longer exits on the variable, since 2026-09-24 --
    /// Q276 a</b>, so the first paragraph's consequence no longer follows from
    /// it. The clearing stays: a child should not inherit an installer's marker
    /// it has no use for, and the Velopack callbacks still decide from it before
    /// this runs.
    /// </para>
    /// </remarks>
    public static void ClearTheInstallersOwnVariables()
    {
        Environment.SetEnvironmentVariable(VelopackStartup.FirstRunVariable, null);
        Environment.SetEnvironmentVariable(RestartVariable, null);
    }

    /// <summary>
    /// A start that is not a server's: a person's, the logon task's, a blocked
    /// server's through the task, or a report.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Awaited from the one executable's asynchronous <c>Main</c>, since 2026-10-11</b>,
    /// the maintainer's decision 54, in his words verbatim: <i>"Never block a worker
    /// anywhere."</i> Every call that wants a single-threaded apartment makes a thread that
    /// asks for one: Explorer, the tab's address and the person's box
    /// (<see cref="Interop.ShellInterop.OnAShellThreadAsync"/>).
    /// </para>
    /// <para>
    /// <i>Corrected 2026-10-11 (previously "Called on the one executable's main thread,
    /// which is a single-threaded apartment, and that is load-bearing ... and Explorer,
    /// which the page opens on the coordinator's thread, is this one")</i>: an asynchronous
    /// <c>Main</c> is not given the apartment <c>[STAThread]</c> asks for, measured that day,
    /// and nothing here waits on a thread of its own. <i>Corrected 2026-10-08 before that
    /// (previously this was <c>Main</c>, carrying the attribute itself, and read the
    /// installer's variables and served the hooks before anything else): the one
    /// executable's <c>Main</c> does both, first, and passes what it read.</i>
    /// </para>
    /// </remarks>
    /// <param name="args">The command line.</param>
    /// <param name="firstRun">Whether the installer started this process, read before Velopack's <c>Run()</c> cleared it.</param>
    /// <param name="restarted">Whether Velopack's restart after an update started it, read the same way: such a start raises a toast and opens no tab.</param>
    /// <param name="buffered">What Velopack said before the log existed.</param>
    /// <returns>Zero when what was asked for happened.</returns>
    public static async Task<int> RunAsync(
        string[] args,
        bool firstRun,
        bool restarted,
        IReadOnlyList<(VelopackLogLevel Level, string Message, Exception? Failure)> buffered)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(buffered);

        // The override, as the one-binary build carries it (step 5, 2026-10-08): the
        // --data-root a start was handed, and for a start that was handed none, a
        // person's or Velopack's, the one the hooks wrote into this install's task.
        // Never a variable, and never anything derived from the install root. ⚠️ And none
        // for the shipping install since 2026-10-10, the maintainer's 21 and the way to do
        // it he took that day, relayed in his words verbatim, "that proposal sounds go": it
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

        // ⚠️ A SHIPPING COPY OUTSIDE THE STANDARD FOLDER DOES NOT START -- 21, 2026-10-10. Its
        // install hook set nothing up, and a person's start says why in a box, the one after
        // a non-silent install included; a start nobody is watching only writes the line.
        if (StandardLocation.Judge(InstallLocation.AppId, InstallLocation.RootAppDir) is { } notSetUp)
        {
            AppLog.NotSetUp(logger, notSetUp.Sentence);

            if (TellsThePersonItWasNotSetUp(args, restarted))
            {
                await UserPrompt.TellAsync(StandardLocation.NoticeTitle, notSetUp.Sentence).ConfigureAwait(false);
            }

            return 1;
        }

        // ⚠️ A FOLDER LINK -- 55 a and 71 a, decided 2026-10-11. Windows starts this
        // program for one of the page's links: it asks the background, and opens what the
        // background answers itself, since a start the browser asked for may bring a window to
        // the front. With no background it writes one line and opens nothing, a tab least of
        // all, because any web page can show such a link.
        if (LinkStart.LinkFrom(args) is { } link)
        {
            return await LinkStart.RunAsync(
                link,
                InstallLocation.RootAppDir is { Length: > 0 } ? LinkScheme.NameFor(InstallLocation.AppId) : null,
                PipeFrom(args) ?? BackgroundPipe.NameFor(InstallLocation.RootAppDir, paths.RootAppDir),
                LinkDesktop.Windows,
                log.Factory.CreateLogger("BrowserAI.Link")).ConfigureAwait(false);
        }

        // ⚠️ A CLICK ON ONE OF BROWSERAI'S TOASTS -- T, decided 2026-10-08. COM starts this
        // program with -ToastActivated -Embedding for a click; the click is taken from
        // COM and acted on here, and a click that opens a dashboard page goes on below as
        // a person's start for that page, which is what it is.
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

        // ⚠️ THE STATE IS READ ONLY WHERE IT IS SHOWN -- 2026-09-25. Reading it asks
        // every client for its registration, which starts each client's CLI; a
        // start that hands over to the coordinator, or a hidden one, shows nothing
        // and must not pay for that or start anybody's CLI. The report reads it
        // here, and the page reads it each time a tab loads its status page. Since
        // 2026-12-21 with the client homes this start honours, which for an installed
        // test pack are the ones its task names (HarnessHomes).
        if (ReportPathFrom(args) is { Length: > 0 } report)
        {
            var homes = await HarnessHomes.ForStartAsync(HarnessHomes.In(args), InstallLocation.RootAppDir, InstallLocation.AppId).ConfigureAwait(false);
            var tool = HarnessHomes.ToolFor(Environment.ProcessPath, InstallLocation.AppId, homes);
            var written = await StatusReport.WriteAsync(await AppState.ReadAsync(tool, paths.RootAppDir).ConfigureAwait(false), report).ConfigureAwait(false);
            AppLog.ReportWritten(logger, written);
            return 0;
        }

        // ⚠️ AFTER AN UPDATE -- T and the step-0 research, settled in the plan of the
        // one-binary build on 2026-10-08. Velopack's restart starts this program with the version the
        // apply was meant to install, in the new version after a success and in the
        // old one after a failure, with the same arguments either way. The two are told
        // apart by comparing that version with this build's, and the background is
        // asked for through the task in both cases: every BrowserAI process has gone.
        // ⚠️ And a restart with no version of ours, from an apply another build made, is
        // this build's install, since the maintainer's 20 of 2026-10-10, verbatim: "20
        // nothing except for the toast". No tab opens after an update; until that day
        // such a restart went on below as a person's start, which opens one.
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

        // ⚠️ A PERSON'S START -- D13 a, the maintainer's words of 2026-10-08,
        // verbatim: "d13 a", amended by R the same day. Corrected 2026-10-08
        // (previously this settled who the coordinator was: a start that held the
        // coordinator's pipe became the coordinator, with the tab, the sign-in step
        // and the apply loop, and one that found it held handed its verb over). The
        // background holds the tab now, and a person's start only asks it for one,
        // starting it through the task when none runs. It is also the only thing that
        // restarts BrowserAI after a crash or a hang (R).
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

                // A start that writes the address to a file is the suite's, and nobody watches it.
                TellThePerson = writeAddress is null ? UserPrompt.TellAsync : null,
                LogPath = log.CurrentFile ?? paths.LogDirectory,
            },
            page,
            logger).ConfigureAwait(false);

        if (outcome is not PersonStartOutcome.Shown)
        {
            return 1;
        }

        _ = await PageOpener.DeliverAsync(address, writeAddress, ShellInterop.OpenUrlAsync, logger).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Whether a refused copy's start is a person's, who is told in a box why nothing was set up.</summary>
    /// <param name="args">The command line.</param>
    /// <param name="restarted">Whether Velopack's restart after an update started it.</param>
    /// <returns>
    /// Whether a person is there: a Start Menu start, a page's start or the installer's own
    /// start after a non-silent install; never a report, a toast's activation, a restart
    /// after an update or a folder link's start (55 a, 2026-10-11), which nobody is watching.
    /// </returns>
    /// <remarks>
    /// <b>Added 2026-10-10</b> with the maintainer's 21 and the way to do it he took that day,
    /// relayed in his words verbatim, <i>"that proposal sounds go"</i>: the box after a
    /// non-silent install, and every later start of that copy refusing with the same reason.
    /// </remarks>
    internal static bool TellsThePersonItWasNotSetUp(IReadOnlyList<string> args, bool restarted)
    {
        ArgumentNullException.ThrowIfNull(args);

        return !restarted
            && ReportPathFrom([.. args]) is null
            && !ToastActivation.IsActivation(args)
            && AfterUpdate.TargetIn(args) is null
            && LinkStart.LinkFrom(args) is null;
    }

    /// <summary>The page a person's start asks for, by the names the background's <c>show</c> takes.</summary>
    /// <param name="args">The command line.</param>
    /// <returns>The page's name, or <see langword="null"/> for the status page.</returns>
    internal static string? PageNameOf(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        return args.Contains(CoordinatorProtocol.SessionsArgument, StringComparer.Ordinal) ? "sessions"
            : args.Contains(CoordinatorProtocol.UpdateArgument, StringComparer.Ordinal) ? "update"
            : args.Contains(CoordinatorProtocol.ChangelogArgument, StringComparer.Ordinal) ? "changelog"
            : null;
    }

    /// <summary>The data root a start names, or <see langword="null"/>.</summary>
    /// <param name="args">The command line.</param>
    /// <returns>The data root.</returns>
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

    /// <summary>The argument that names the data root: the one executable's, read here for a person's start.</summary>
    public const string DataRootArgument = "--data-root";

    /// <summary>The suite's pipe, when a start names one.</summary>
    /// <param name="args">The command line.</param>
    /// <returns>The pipe, or <see langword="null"/>.</returns>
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

    /// <summary>The task this install's background runs as, or <see langword="null"/> when it is not installed.</summary>
    /// <returns>The name.</returns>
    private static string? TaskNameForThisInstall() =>
        InstallLocation.RootAppDir is { } root && InstallLocation.AppId is { Length: > 0 } appId
            ? SignInTask.NameFor(appId, root)
            : null;

    /// <summary>Asks the Task Scheduler to run this install's task, for a start that is not a person's.</summary>
    /// <param name="startedBy">What <c>$(Arg0)</c> carries.</param>
    /// <param name="logger">Where the outcome is recorded.</param>
    /// <returns>The ask.</returns>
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
            startedBy,
            ProcessBounds.AfterUpdateAskPause,
            TimeProvider.System,
            logger).ConfigureAwait(false);
    }

    /// <summary>
    /// Asks a Task Scheduler for the background until it has started it, for
    /// <see cref="ProcessBounds.AfterUpdateAskBound"/> at most, and registers a missing task
    /// again from its saved copy.
    /// </summary>
    /// <remarks>
    /// <b>Again since 2026-12-28</b> (previously once, and a missing task was a log line). The
    /// update has ended every BrowserAI, the person has just been told how it went, and nothing
    /// else starts the background before the next sign-in or a start of their own. A second ask
    /// after one that answered too late starts no second background: the task ignores a start
    /// while it runs, and a disabled task stays disabled (D12 b).
    /// </remarks>
    /// <param name="tasks">The Task Scheduler.</param>
    /// <param name="name">The task's name.</param>
    /// <param name="definition">Reads the saved copy of its definition.</param>
    /// <param name="startedBy">What <c>$(Arg0)</c> carries.</param>
    /// <param name="pause">How long it waits between two asks.</param>
    /// <param name="clock">What the bound and the pause are counted on.</param>
    /// <param name="logger">Where the outcome is recorded.</param>
    /// <returns>Whether the task was started.</returns>
    internal static async Task<bool> AskTheTaskForTheBackgroundAsync(
        ILogonTasks tasks,
        string name,
        Func<Task<string?>> definition,
        string startedBy,
        TimeSpan pause,
        TimeProvider clock,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(clock);

        var began = clock.GetTimestamp();

        while (true)
        {
            var run = await tasks.RunAsync(name, startedBy).ConfigureAwait(false);
            AppLog.TaskAsked(logger, run.Detail);

            if (run.Change is TaskChange.NotRegistered)
            {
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
    /// The path <c>--report</c> was given, or <see langword="null"/>.
    /// </summary>
    /// <param name="args">The command line.</param>
    /// <returns>The path, or <see langword="null"/>.</returns>
    /// <remarks>
    /// <b>The argument is required to carry a path.</b> A bare <c>--report</c>
    /// writing to a directory of this application's choosing would be a file
    /// nobody knows the name of, which is the opposite of a support artifact.
    /// </remarks>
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

/// <summary>The configuration app's own records.</summary>
internal static partial class AppLog
{
    /// <summary>A status report was written.</summary>
    /// <param name="logger">Where the record goes.</param>
    /// <param name="path">Where it went.</param>
    [LoggerMessage(
        EventId = 6002,
        Level = LogLevel.Information,
        Message = "Wrote a BrowserAI status report to {Path}.")]
    public static partial void ReportWritten(ILogger logger, string path);

    /// <summary>Something Velopack said, replayed.</summary>
    /// <param name="logger">Where the record goes.</param>
    /// <param name="message">What it said.</param>
    [LoggerMessage(
        EventId = 6003,
        Level = LogLevel.Debug,
        Message = "Velopack: {Message}")]
    public static partial void Velopack(ILogger logger, string message);

    /// <summary>Something Velopack complained about, replayed.</summary>
    /// <param name="logger">Where the record goes.</param>
    /// <param name="message">What it said.</param>
    /// <param name="failure">What it carried.</param>
    [LoggerMessage(
        EventId = 6004,
        Level = LogLevel.Warning,
        Message = "Velopack reported a problem: {Message}")]
    public static partial void VelopackProblem(ILogger logger, string message, Exception? failure);

    // The texts polish, 2026-10-10 (previously "... BrowserAI's background: {Change}.
    // {Detail}", a TaskChange member's name in mid-sentence): the detail says it.
    [LoggerMessage(
        EventId = 6006,
        Level = LogLevel.Information,
        Message = "Asked the Task Scheduler for BrowserAI's background. {Detail}")]
    public static partial void TaskAsked(ILogger logger, string detail);

    /// <summary>A shipping copy outside the standard folder was started, and does not start.</summary>
    /// <param name="logger">Where the record goes.</param>
    /// <param name="sentence">Why nothing was set up, and what puts it right.</param>
    /// <remarks><b>Added 2026-10-10</b>, the maintainer's 21.</remarks>
    [LoggerMessage(
        EventId = 6007,
        Level = LogLevel.Warning,
        Message = "{Sentence}")]
    public static partial void NotSetUp(ILogger logger, string sentence);

    /// <summary>The start after an update asked for the background as long as it does, and got none.</summary>
    /// <param name="logger">Where the record goes.</param>
    /// <param name="seconds">How long it asked.</param>
    /// <param name="detail">What the Task Scheduler last said.</param>
    /// <remarks><b>Added 2026-12-28</b>, when that start began to ask again.</remarks>
    [LoggerMessage(
        EventId = 6008,
        Level = LogLevel.Error,
        Message = "The Task Scheduler did not start BrowserAI's background after the update, in {Seconds} seconds of asking. {Detail} BrowserAI starts at the next sign-in, or when it is opened from the Start Menu.")]
    public static partial void BackgroundNotStarted(ILogger logger, double seconds, string detail);

    // Ids 6001 (the window opening) and 6005 (a click in the window threw) went with
    // the configuration window on 2026-10-03, which the browser tab replaced. A log
    // query written against them reads the window's events, so neither comes back.
}
