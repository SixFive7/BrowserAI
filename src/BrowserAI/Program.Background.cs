// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.App;
using BrowserAI.App.Page;
using BrowserAI.Background;
using BrowserAI.Clients;
using BrowserAI.Coordination;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Logging;
using BrowserAI.Proxy;
using BrowserAI.Registration;
using BrowserAI.Relay;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;

namespace BrowserAI;

/// <summary>The background: every session, the tab and the update, in one resident process.</summary>
internal static partial class Program
{
    /// <summary>The argument the scheduled task starts the background with.</summary>
    /// <remarks>
    /// <b>S a, the maintainer's words of 2026-10-08, verbatim: <i>"s a"</i></b>: one
    /// resident background per user, install root and data root, from sign-in to
    /// sign-out. It is started by the Task Scheduler alone, asked by its sign-in
    /// trigger, by Velopack's restart after an install and by a person's start (D13 a),
    /// and never by a relay (RESOLUTIONS 9).
    /// </remarks>
    public const string BackgroundArgument = "--background";

    /// <summary>The argument that names the data root, on the background and on a relay alike.</summary>
    /// <remarks>
    /// <b>Settings travel as arguments</b> (the design's rule, kept by every decision
    /// of 2026-10-07 and 2026-10-08): the install hook reads the installer's
    /// <c>BROWSERAI_ROOT</c> once and writes this into the task's action and into the
    /// registration's arguments, so no running process reads the variable.
    /// </remarks>
    public const string DataRootArgument = "--data-root";

    /// <summary>The argument the task fills with <c>$(Arg0)</c>: who asked for this start.</summary>
    /// <remarks>
    /// <b>Literal at sign-in</b>, measured 2026-09-24 and again in step 0: the logon
    /// trigger passes no value, so the token reaches the process unexpanded, and that
    /// is how the background knows the trigger started it.
    /// </remarks>
    public const string StartedByArgument = "--started-by";

    /// <summary>
    /// The background: takes its pipe, writes its record, keeps a hidden window for the
    /// end of the session, sweeps once, and serves until a stop, an update or the end
    /// of the session.
    /// </summary>
    /// <param name="args">The command line.</param>
    /// <param name="paths">The data root.</param>
    /// <param name="log">The process log.</param>
    /// <param name="logger">Startup's logger.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunTheBackgroundAsync(string[] args, LocalAppDataPaths paths, ProcessLog log, ILogger logger)
    {
        const int Refused = 1;

        var installRoot = InstallLocation.RootAppDir;
        var pipeName = ValueOf(args, BackgroundPipe.PipeArgument) is { Length: > 0 } named
            ? named
            : BackgroundPipe.NameFor(installRoot, paths.RootAppDir);
        var recordPath = BackgroundRecord.PathFor(paths.RootAppDir, pipeName);
        var clock = TimeProvider.System;
        var backgroundLogger = log.Factory.CreateLogger("BrowserAI.Background");

        // 21, 2026-10-10: the pack id too, so a shipping copy outside the standard folder
        // records why it was not set up, and every relay answers with it.
        var scope = InstallRootScope.Judge(paths.RootAppDir, installRoot, InstallLocation.AppId);

        if (scope.Unestablished is { } unestablished)
        {
            StartupLog.AppRootScopeUnestablished(logger, unestablished);
        }

        if (!scope.MayServe)
        {
            // 9 a, 2026-10-10: a background that will not serve out of its root
            // records the refusal, what it refused and the remedy, before it exits, and
            // every relay answers each call with that at once. ⚠️ Corrected 2026-10-10
            // (previously "R: a background that cannot serve is a crash every relay
            // names"): the crash sentence sent the person to a bug report for a setting,
            // and to the Start Menu for a start that is refused the same way. Corrected
            // 2026-10-09 before that (previously the branch returned without writing
            // anything): a relay then found no record, held every call for the whole
            // hold bound and answered that no background was running. Held through the
            // real Task Scheduler by
            // RealInstallerTests.ABackgroundWhoseDataRootIsRefusedIsARecordedRefusalThatEveryCallIsToldAtOnce,
            // and over the published background by
            // InstallRootScopeTests.ThePublishedBinaryRefusesToServeOutOfASharedRootAndSaysWhyInTheLog.
            StartupLog.AppRootIsShared(logger, scope.Refusal!);
            await RecordTheRefusalAsync(recordPath, scope.Detail!, clock, backgroundLogger).ConfigureAwait(false);
            return Refused;
        }

        var startedBy = ValueOf(args, StartedByArgument);

        // The roster reads each relay's conversation from its client's own records when
        // the dashboard or a toast is drawn (2026-10-10), and logs where it found it.
        var roster = new RelayRoster(clock, ConversationReader.Files, backgroundLogger);
        var verbs = new BackgroundVerbs(backgroundLogger);

        var run = await InstanceDirectory.CreateFreshAsync(paths, logger).ConfigureAwait(false);
        var instance = run.Directory;

        try
        {
            var payload = new PayloadLayout();
            using var provisioner = new BrowserProvisioner(payload, paths.BrowsersDirectory, log.Factory);

            // 10 b, 2026-10-10: a session refused as a broken install tells the person
            // too, by one toast per background run and a notice on the dashboard. A
            // process under no application id raises no toast, and the notice stays.
            var installSurface = WindowsToastSurface.ForThisProcess();
            using var install = new BrokenInstallNotice(installSurface, backgroundLogger, owned: installSurface);

            var environment = new SessionEnvironment
            {
                Paths = paths,
                Payload = payload,
                Verdicts = ToolVerdicts.Compiled,
                UpstreamTools = UpstreamToolList.Compiled,
                Provisioner = provisioner,
                InstanceDirectory = instance,
                OpenSessionLog = log.OpenSessionLog,
                InstallHealth = install,
            };

            var host = SessionHost.Create(log.Factory, environment);

            BackgroundServer? server = null;

            try
            {
                try
                {
#pragma warning disable CA2000 // The finally below awaits its disposal, which the rule's dataflow does not follow into an await.
                    server = new BackgroundServer(
                        host,
                        new BackgroundIdentity(pipeName, BuildVersion.Current, paths.RootAppDir),
                        roster,
                        verbs,
                        log.Factory);
#pragma warning restore CA2000
                }
                catch (IOException taken) when (taken.HResult == NamedPipes.HResultFromWin32(NamedPipes.ErrorAccessDenied))
                {
                    // FILE_FLAG_FIRST_PIPE_INSTANCE: another background serves this
                    // user, install root and data root, and this one was never needed.
                    var how = HowStarted(startedBy);

                    BackgroundLog.AlreadyServed(backgroundLogger, pipeName, how);
                    return 0;
                }

                return await ServeTheBackgroundAsync(args, paths, log, logger, backgroundLogger, host, server, roster, verbs, install, recordPath, startedBy, installRoot, clock).ConfigureAwait(false);
            }
            finally
            {
                // Why the background ends, said before its pipe closes, so a relay
                // whose connection ends with it leaves what it drove recording the same
                // reason: the texts review's #24, 2026-10-10.
                host.Sessions.ShuttingDownBecause(WhySessionsClose(verbs.State));

                if (server is not null)
                {
                    await server.DisposeAsync().ConfigureAwait(false);
                }

                // Every session is closed cleanly, each within the minute's cap.
                await host.DisposeAsync().ConfigureAwait(false);

                if (server is not null && verbs.State is BackgroundState.Stopping)
                {
                    _ = await BackgroundRecord.EndedCleanlyAsync(recordPath, BackgroundEnd.Stopped, clock.GetUtcNow()).ConfigureAwait(false);
                }
            }
        }
#pragma warning disable CA1031 // The process boundary reports every failure the same way: a log record and a non-zero exit code.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            StartupLog.Failed(logger, failure);
            return 1;
        }
        finally
        {
            run.Dispose();
            await InstanceDirectory.DeleteAsync(instance, logger).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Why the background's own end closes every session, by the state it ends in.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-10-10</b> for the texts review's #24: until then the background
    /// gave no reason, and every session an update or a stop closed was recorded as
    /// shut down when its client went away, which the background never does.
    /// </para>
    /// <para>
    /// <b>Updating</b> is set by the update's hand-over, <b>Stopping</b> by a stop through
    /// the pipe; the serve loop ends on nothing else, so a background still
    /// <b>Serving</b> here is one whose serve threw.
    /// </para>
    /// </remarks>
    /// <param name="state">The state the background ends in.</param>
    /// <returns>The cause each session records.</returns>
    internal static SessionCloseCause WhySessionsClose(BackgroundState state) => state switch
    {
        BackgroundState.Updating => SessionCloseCause.Updating,
        BackgroundState.Stopping => SessionCloseCause.Stopped,
        _ => SessionCloseCause.Failed,
    };

    /// <summary>
    /// Writes the record of a start whose root was refused: what was refused, why, and
    /// the remedy, so that every relay answers with that and never with the crash.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Written by the process itself</b>, because no relay holds a handle on a
    /// background that never opened its pipe. <i>Corrected 2026-10-10 (previously the
    /// record was a start with this process's exit code and no clean end, which reads
    /// as a crash under R), the maintainer's 9 a.</i>
    /// </para>
    /// <para>
    /// <b>Never over a background that runs</b>: a record naming another live process
    /// is that process's, and it is left as it is.
    /// </para>
    /// </remarks>
    /// <param name="recordPath">The record of the pipe this start was meant to serve.</param>
    /// <param name="refusal">What was refused, in its parts.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="logger">The background's logger.</param>
    /// <returns>The write, which never faults on a record that cannot be written.</returns>
    private static async Task RecordTheRefusalAsync(string recordPath, RootRefusal refusal, TimeProvider clock, ILogger logger)
    {
        if (await BackgroundRecord.ReadAsync(recordPath).ConfigureAwait(false) is { } other
            && other.ProcessId != Environment.ProcessId
            && ProcessLiveness.IsAlive(other.ProcessId, other.CreatedFileTime))
        {
            return;
        }

        try
        {
            _ = await BackgroundRecord.RefusedAsync(recordPath, BuildVersion.Current, Environment.ProcessPath ?? string.Empty, refusal, clock.GetUtcNow()).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            BackgroundLog.RefusalNotRecorded(logger, recordPath, failure);
        }
    }

    /// <summary>The background once its pipe is taken: until a stop, an update or the end of the session.</summary>
    /// <param name="args">The command line.</param>
    /// <param name="paths">The data root.</param>
    /// <param name="log">The process log.</param>
    /// <param name="logger">Startup's logger.</param>
    /// <param name="backgroundLogger">The background's logger.</param>
    /// <param name="host">The sessions.</param>
    /// <param name="server">The pipe, taken and not yet accepting.</param>
    /// <param name="roster">The relays.</param>
    /// <param name="verbs">What a person's start and a stop are answered with.</param>
    /// <param name="install">Whether the install is broken, which the page shows while it stands.</param>
    /// <param name="recordPath">The background's record.</param>
    /// <param name="startedBy">Who asked the task for this start, as <c>$(Arg0)</c> carried it.</param>
    /// <param name="installRoot">The install root, or <see langword="null"/>.</param>
    /// <param name="clock">The clock.</param>
    /// <returns>The exit code.</returns>
    /// <remarks>
    /// ⚠️ <b>Awaited from end to end since 2026-10-11</b>, the maintainer's decision 54, in
    /// his words verbatim: <i>"Never block a worker anywhere."</i> <i>Corrected that day
    /// (previously "This thread is the background's single-threaded apartment: the shell
    /// calls the tab asks for run here, and it waits for nothing else", a loop of
    /// <c>WaitHandle.WaitAny</c> over the stop and the page's wake on <c>Main</c>'s thread)</i>:
    /// the loop awaits the page's wake and is cancelled by the stop, and every shell call
    /// the tab asks for makes a thread of its own that asks for the apartment
    /// (<c>DesktopPageHost</c>).
    /// </remarks>
    private static async Task<int> ServeTheBackgroundAsync(
        string[] args,
        LocalAppDataPaths paths,
        ProcessLog log,
        ILogger logger,
        ILogger backgroundLogger,
        SessionHost host,
        BackgroundServer server,
        RelayRoster roster,
        BackgroundVerbs verbs,
        BrokenInstallNotice install,
        string recordPath,
        string? startedBy,
        string? installRoot,
        TimeProvider clock)
    {
        using var stopping = new CancellationTokenSource();
        verbs.StopRequested = stopping.Cancel;

        // R: written once the pipe is ours and before anything can fail, so that
        // an end without the mark the clean ends write reads as the crash it is. The
        // moment is the one the page says the background started at (43 b).
        var startedAt = clock.GetUtcNow();

        try
        {
            _ = await BackgroundRecord.StartedAsync(recordPath, BuildVersion.Current, Environment.ProcessPath ?? string.Empty, startedAt).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // Serving without a record costs a crash its name, and a relay then reports
            // the task's state instead; not serving at all would cost every call.
            BackgroundLog.RecordNotWritten(backgroundLogger, recordPath, failure.Message);
        }

        var how = HowStarted(startedBy);

        BackgroundLog.Started(backgroundLogger, server.Name, how, recordPath);

        var window = await SessionEndWindow.CreateAsync(async notice =>
        {
            // Windows waits on this: mark the record first. The process ends either
            // way, by Windows at a sign-out and by the Task Scheduler about a second
            // after its End.
            var how = notice is SessionEndNotice.SessionEnding ? BackgroundEnd.SessionEnding : BackgroundEnd.EndCommand;
            _ = await BackgroundRecord.EndedCleanlyAsync(recordPath, how, clock.GetUtcNow()).ConfigureAwait(false);

            // In words, since 2026-10-10, round 2 of the texts review, #180 (previously
            // the BackgroundEnd member's name, SessionEnding or EndCommand).
            BackgroundLog.EndingBecause(
                backgroundLogger,
                how is BackgroundEnd.SessionEnding
                    ? "the session is ending, for a sign-out or a shutdown"
                    : "the Task Scheduler's End command, or schtasks /end, closed its window");

            // ⚠️ AND AT A SIGN-OUT EVERY BROWSER CLOSES ITSELF BEFORE THIS RETURNS, since
            // 2026-12-28. Until then this returned, the process ended and its kill-on-close
            // jobs killed every browser with it, which can take a cookie up to 30 s old.
            // Windows allows this process 5 s, which is the bound: a browser that has not
            // closed by then ends as all of them did before. The Task Scheduler's End leaves
            // one second and nobody signs out with it, so that one closes nothing.
            if (how is BackgroundEnd.SessionEnding)
            {
                await host.Sessions.CloseEverySessionAsync(SessionCloseCause.SignOut).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);

        await using var windowScope = window.ConfigureAwait(false);

        // The only stray sweep in the product, once, before this process holds a
        // session (the design, risk 5). And after it, since 2026-12-21, the prune of
        // the browser revisions older than this build's that neither the installed
        // BrowserAI nor a running browser uses: the maintainer's 218 a, in his words
        // verbatim, "218 *". Over this background's own browsers root, at every start,
        // in every BrowserAI, the suite's included.
        StraySweep.StartInBackground(
            () => CreateSweepAsync(paths, installRoot ?? paths.RootAppDir, log.Factory),
            logger,
            afterwards: () => RevisionPrune.AtStartAsync(paths.BrowsersDirectory, new PayloadLayout(), StandardLocation.InstallRoot, log.Factory.CreateLogger("BrowserAI.Prune")));

        // The toasts read the holds once a second, and the update core raises the
        // toasts: each needs the other, so the toasts are handed the holds through
        // one indirection that is filled in as soon as the core exists.
        var holds = new DeferredUpdateHolds();

        using var updates = new BackgroundUpdates(
            UpdateInstall.OfThisProcess(),
            UpdateSource.Read(args),
            static feed => new VelopackUpdateClient(feed),
            UpdateTriesFile.In(paths.RootAppDir),
            roster,
            new BackgroundSessions(host),
            new InstallFolderLook(installRoot, paths.RootAppDir),
            UpdateToasts.ForThisProcess(holds, paths, backgroundLogger),
            UpdateCheckStampFile.In(paths.RootAppDir),
            verbs.Installing,
            async () =>
            {
                verbs.State = BackgroundState.Updating;
                _ = await BackgroundRecord.EndedCleanlyAsync(recordPath, BackgroundEnd.Update, clock.GetUtcNow()).ConfigureAwait(false);
                await stopping.CancelAsync().ConfigureAwait(false);
            },
            clock,
            log.Factory.CreateLogger("BrowserAI.Updates"));

        holds.Target = updates;

        using var inbox = new CoordinatorInbox();

        // The folders of the AI apps' settings this start honours (HarnessHomes, 2026-12-21):
        // none of its own for the shipping pack; for the test pack, the ones its task's action
        // names, without which it starts no RegisterAI at all, its page's reads included.
        var homes = await HarnessHomes.ForStartAsync(HarnessHomes.In(args), installRoot, InstallLocation.AppId).ConfigureAwait(false);
        var tool = HarnessHomes.ToolFor(Environment.ProcessPath, InstallLocation.AppId, homes);

        // Under the registrar's own category, the hooks' too, since 2026-10-10, round 2 of the
        // texts review, #177 (previously the background's logger): its records are numbered
        // from 1, as BackgroundLog's are, so under the background's category Background[1]
        // named two lines and more.
        var registrationLogger = log.Factory.CreateLogger("BrowserAI.Registration");

        // ⚠️ EVERY START FOLLOWS BROWSERAI'S SETTINGS -- 229, 2026-12-15, the maintainer's words
        // verbatim: "229 I want registration (if enabled in the browserai settings and by
        // default it is) to make sure the registration is re-done if need be on every install,
        // update and launch so that it follows the settings as set in browserai." Declared
        // before the page, so that the page is gone before the stop waits for a run under way.
        var following = new SettingsFollower(Environment.ProcessPath, tool, paths.RootAppDir, InstallLocation.AppId, BuildVersion.Current, registrationLogger);

        await using var followingScope = following.ConfigureAwait(false);

        // 59 b, 62 a and 65 a, 2026-10-11: what this process, each relay and each session's
        // job use, read on a thread of its own while a tab shows the figures.
        using var usage = new BackgroundPageUsage(host.Sessions.Jobs, roster.Processes, paths.BrowsersDirectory);

        var page = new PageService(
            // 43 b, 2026-10-11: when the background started and how, which the page says.
            await PageOpener.FactsForAsync(paths, RelayConstants.IdleCountdown).ConfigureAwait(false) with { StartedAt = startedAt, StartedHow = BackgroundStartOf(startedBy) },

            // The occasion the first tab is handed out on: a person's start after an
            // install, or Velopack's restart after an update, says so through the
            // task's $(Arg0).
            startedBy switch
            {
                PersonStart.StartedByTheInstaller => Occasion.FirstRun,
                PersonStart.StartedAfterAnUpdate => Occasion.AfterUpdate,
                _ => Occasion.Ordinary,
            },
            new BackgroundPageSessions(host, roster, clock),
            new RegisterAiPageRegistration(tool, Environment.ProcessPath, () => AppState.ReadAsync(tool, paths.RootAppDir), registrationLogger, following),
            new DesktopPageHost(backgroundLogger),
            inbox.Wake,
            clock,
            PageTabs.ProductLinger,
            backgroundLogger)
        {
            Holds = updates,
            // 80 c, 2026-10-12: the session manager's measurement, which browserai_list reads too.
            Folders = host.Sessions.Folders,
            Usage = usage,
            Changelog = ShippedChangelog.ForThisBuild(),
            // 56 a, 2026-10-11: the changelog page's sidebar of every release.
            Releases = ShippedChangelog.Releases(),
            Install = install,

            // Q317 c: a trace's link opens it in the payload's own trace viewer.
            Traces = new TraceViewers(new PayloadLayout().TraceViewer, clock, backgroundLogger),

            // 69 d with fallback b, 2026-10-11: the port and the tab numbers outlive the
            // background, in the data root.
            Memory = PageListenerMemoryFile.In(paths.RootAppDir),
        };

        await using var pageScope = page.ConfigureAwait(false);

        // 57 a, 2026-10-11: the start after an update records its version as one whose notice
        // waits to be seen, whether or not a tab is opened before the next start.
        await page.PrepareAsync().ConfigureAwait(false);

        install.Changed = page.InstallHealthChanged;

        verbs.Page = page;
        roster.TellUpdatesThrough(updates.Changed, updates.RelayWithdrew);

        server.Start();
        await updates.StartAsync(afterAnUpdate: startedBy is PersonStart.StartedAfterAnUpdate).ConfigureAwait(false);

        // ⚠️ THE START'S PASS RUNS ONCE THE BACKGROUND SERVES, and nothing waits for it: a
        // client that hangs costs a line in the log and a sentence on the setup page, never a
        // start. It is the pass the first start after an update ran since the maintainer's 174
        // of 2026-11-18, the update hook having none because Velopack kills it at 15 s, and since
        // 2026-12-21 every start runs it, after an install, an update or a sign-in alike.
        _ = following.FollowAfterStartingAsync();

        // The background's loop: it awaits the page's wake, and the stop cancels it.
        try
        {
            while (true)
            {
                await inbox.ArrivedAsync(stopping.Token).ConfigureAwait(false);

                // Q336 a: the tab's listener ends a minute after its last tab has gone, so
                // a reload keeps working, and the next person's start opens a new one. The
                // page decides whether the minute has run out; this only asks, on every
                // wake the page's own timers make. ⚠️ 69 d, 2026-10-11, the maintainer's words
                // verbatim: "69 d with fallback to b". The page answers no while the
                // background runs, so the listener and its address last as long as it does.
                _ = await page.TryStopAsync(final: false).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // The stop, an update's hand-over or the end of the session.
        }

        if (verbs.State is BackgroundState.Serving or BackgroundState.Installing)
        {
            verbs.State = BackgroundState.Stopping;
        }

        // Every open tab is told why it stops, and an update says how to come back.
        page.Tell(StopSentence(verbs.State, installRoot));

        BackgroundLog.Ending(backgroundLogger, host.Sessions.HeldCount, roster.Count);

        return 0;
    }

    /// <summary>What the task's <c>$(Arg0)</c> is at sign-in, where the Task Scheduler leaves it unexpanded.</summary>
    private const string SignInPlaceholder = "$(Arg0)";

    /// <summary>What every open tab is told when the background stops.</summary>
    /// <remarks>
    /// <i>Corrected 2026-10-10, the texts polish, pages #131 and #132 (previously "... so
    /// this tab has stopped. Open BrowserAI from the Start Menu again once the installed
    /// notification has appeared." and the same Start Menu advice for every build)</i>: a
    /// person cannot tell which notification "the installed notification" is, and for a
    /// build that is not installed the Start Menu starts the installed BrowserAI, never
    /// this one.
    /// </remarks>
    /// <param name="state">How the background is ending.</param>
    /// <param name="installRoot">The install root, or <see langword="null"/> for a build that is not installed.</param>
    /// <returns>The sentence.</returns>
    internal static string StopSentence(BackgroundState state, string? installRoot) => state is BackgroundState.Updating
        ? "BrowserAI is installing an update, so this page has stopped. When a notification says the update is installed, open BrowserAI from the Start Menu again."
        : installRoot is not null
            ? "BrowserAI's background has stopped, so this page has stopped. Open BrowserAI from the Start Menu to start it again."
            : "BrowserAI's background has stopped, so this page has stopped.";

    /// <summary>How the background was started, as the page says it (43 b, 2026-10-11).</summary>
    /// <remarks>
    /// <b>The same reading as <see cref="HowStarted"/></b>, which says it in the log, so the
    /// page and the first log line cannot disagree about one start. A start nothing named is
    /// <see cref="BackgroundStart.Unknown"/>, which the page leaves unsaid.
    /// </remarks>
    /// <param name="startedBy">What <c>--started-by</c> carried, or <see langword="null"/>.</param>
    /// <returns>The start.</returns>
    internal static BackgroundStart BackgroundStartOf(string? startedBy) => startedBy switch
    {
        SignInPlaceholder => BackgroundStart.SignIn,
        PersonStart.StartedByPerson => BackgroundStart.Person,
        PersonStart.StartedByTheInstaller => BackgroundStart.Installer,
        PersonStart.StartedAfterAnUpdate => BackgroundStart.AfterUpdate,
        _ => BackgroundStart.Unknown,
    };

    /// <summary>How the background was started, in words, for its first log line.</summary>
    /// <remarks>
    /// <i>Corrected 2026-10-10, the texts polish, pages #187 and #188 (previously the
    /// argument's value as it arrived, so every sign-in read "started by $(Arg0)" and the
    /// installer's start "started by first-run")</i>.
    /// </remarks>
    /// <param name="startedBy">What <c>--started-by</c> carried, or <see langword="null"/>.</param>
    /// <returns>The words, after "it was started".</returns>
    internal static string HowStarted(string? startedBy) => startedBy switch
    {
        null => $"with no {StartedByArgument}",
        SignInPlaceholder => "at sign-in",
        PersonStart.StartedByPerson => "by a person's start",
        PersonStart.StartedByTheInstaller => "by the installer after an install",
        PersonStart.StartedAfterAnUpdate => "by Velopack after an update",
        _ => $"with {StartedByArgument} '{startedBy}'",
    };
}

/// <summary>Source-generated log messages for the background mode.</summary>
internal static partial class BackgroundLog
{
    // The texts polish, 2026-10-10, pages #187 and #188: {How} is Program.HowStarted's.
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "BrowserAI's background serves {Pipe}; it was started {How}, and its record is {Record}.")]
    public static partial void Started(ILogger logger, string pipe, string how, string record);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Another background already serves {Pipe}, so this one, started {How}, exits.")]
    public static partial void AlreadyServed(ILogger logger, string pipe, string how);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "The background is ending with {Sessions} session(s), each asked to close its browser first, and {Relays} relay(s).")]
    public static partial void Ending(ILogger logger, int sessions, int relays);

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "Windows is ending the background: {How}. It is recorded as a clean end.")]
    public static partial void EndingBecause(ILogger logger, string how);

    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "The background's record at {Record} could not be written ({Why}), so it serves without one: if it crashes, relays will name the task's state and not the crash.")]
    public static partial void RecordNotWritten(ILogger logger, string record, string why);

    [LoggerMessage(EventId = 6, Level = LogLevel.Error, Message = "The background's record at {Path} could not be written, so a relay does not know that this start was refused and holds its calls as though no background had started.")]
    public static partial void RefusalNotRecorded(ILogger logger, string path, Exception failure);
}
