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

/// <summary>The background: every session, the page and the update, in one resident process.</summary>
internal static partial class Program
{
    /// <summary>The argument the scheduled task starts the background with.</summary>
    /// <remarks>
    /// There is one background per user, install root and data root, from sign-in to sign-out. Only the Task
    /// Scheduler starts it: at sign-in, or asked by Velopack after an install or by a person's start. A relay
    /// never does.
    /// </remarks>
    public const string BackgroundArgument = "--background";

    /// <summary>The argument that names the data root, on the background and on a relay alike.</summary>
    /// <remarks>
    /// A process the Task Scheduler starts does not see its starter's environment, so settings travel as
    /// arguments: the install hook reads <c>BROWSERAI_ROOT</c> once and writes this argument into the task and
    /// into each app's registration.
    /// </remarks>
    public const string DataRootArgument = "--data-root";

    /// <summary>The argument the task fills with <c>$(Arg0)</c>: who asked for this start.</summary>
    public const string StartedByArgument = "--started-by";

    /// <summary>
    /// The background: takes its pipe, writes its record, sweeps once, and serves until a stop, an update or the
    /// end of the Windows session.
    /// </summary>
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

        // The pack id too, so that a shipping copy outside the standard folder records why it was not set up.
        var scope = InstallRootScope.Judge(paths.RootAppDir, installRoot, InstallLocation.AppId);

        if (scope.Unestablished is { } unestablished)
        {
            StartupLog.AppRootScopeUnestablished(logger, unestablished);
        }

        if (!scope.MayServe)
        {
            // Record the refusal before the exit, so that every relay answers its calls with the reason and the
            // remedy at once. Without a record a relay holds each call and then says that no background runs.
            StartupLog.AppRootIsShared(logger, scope.Refusal!);
            await RecordTheRefusalAsync(recordPath, scope.Detail!, clock, backgroundLogger).ConfigureAwait(false);
            return Refused;
        }

        var startedBy = ValueOf(args, StartedByArgument);

        // Logs where it found each conversation.
        var roster = new RelayRoster(clock, ConversationReader.Files, backgroundLogger);
        var verbs = new BackgroundVerbs(backgroundLogger);

        var run = await InstanceDirectory.CreateFreshAsync(paths, logger).ConfigureAwait(false);
        var instance = run.Directory;

        try
        {
            var payload = new PayloadLayout();
            using var provisioner = new BrowserProvisioner(payload, paths.BrowsersDirectory, log.Factory);

            // A session refused because the install is broken is one toast per run and a notice on the page.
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
                    var how = HowStarted(startedBy);

                    // Opened to see whose it is, and closed at once.
                    using var there = NamedPipes.OpenClient(pipeName, out _, out var other);

                    if (other is not null)
                    {
                        BackgroundLog.PipeNotOurs(backgroundLogger, how, BackgroundPipe.TakenBy(other));
                        return Refused;
                    }

                    // The pipe already exists: another background serves this user, install root and data root.
                    BackgroundLog.AlreadyServed(backgroundLogger, pipeName, how);
                    return 0;
                }

                return await ServeTheBackgroundAsync(args, paths, log, logger, backgroundLogger, host, server, roster, verbs, install, recordPath, startedBy, installRoot, clock).ConfigureAwait(false);
            }
            finally
            {
                // Said before the pipe closes, so that a session whose relay goes with the pipe records the same reason.
                host.Sessions.ShuttingDownBecause(WhySessionsClose(verbs.State));

                if (server is not null)
                {
                    await server.DisposeAsync().ConfigureAwait(false);
                }

                // Closes every session cleanly, each within a minute.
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

    /// <summary>The reason each session records when the background ends in this state.</summary>
    /// <remarks>The serve loop only ends on a stop or an update, so a background that is still <c>Serving</c> here has failed.</remarks>
    internal static SessionCloseCause WhySessionsClose(BackgroundState state) => state switch
    {
        BackgroundState.Updating => SessionCloseCause.Updating,
        BackgroundState.Stopping => SessionCloseCause.Stopped,
        _ => SessionCloseCause.Failed,
    };

    /// <summary>What a background does when Windows says that it ends it: closes its sessions at a sign-out, and records its end as a clean one.</summary>
    /// <remarks>
    /// Windows ends the process five seconds after a sign-out's notice, and about one second after the Task
    /// Scheduler's End, too short to close anything. A browser that is not closed by then is killed with this
    /// process and can lose up to 30 s of cookies. So the sessions are asked at once and not after the record:
    /// a write of a file waits for the file system's one thread, which can be in the middle of a long delete.
    /// </remarks>
    /// <param name="notice">What Windows said.</param>
    /// <param name="closeEverySession">Asks every session to close, and ends when they have.</param>
    /// <param name="record">Writes how this background ends into its record.</param>
    /// <param name="logger">The background's own log.</param>
    internal static async Task WhenWindowsEndsItAsync(SessionEndNotice notice, Func<Task> closeEverySession, Func<BackgroundEnd, Task> record, ILogger logger)
    {
        var how = notice is SessionEndNotice.SessionEnding ? BackgroundEnd.SessionEnding : BackgroundEnd.EndCommand;
        var closing = how is BackgroundEnd.SessionEnding ? closeEverySession() : Task.CompletedTask;
        var recording = record(how);

        BackgroundLog.EndingBecause(
            logger,
            how is BackgroundEnd.SessionEnding
                ? "the session is ending, for a sign-out or a shutdown"
                : "the Task Scheduler's End command, or schtasks /end, closed its window");

        await Task.WhenAll(closing, recording).ConfigureAwait(false);
    }

    /// <summary>Records that this start was refused, why, and the remedy. Never faults when the record cannot be written.</summary>
    /// <remarks>A record that names another live process belongs to that background and stays as it is.</remarks>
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

    /// <summary>The background once its pipe is taken: until a stop, an update or the end of the Windows session.</summary>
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

        // Written once the pipe is ours and before anything can fail: an end that no clean end has marked
        // in it then reads as the crash it is.
        var startedAt = clock.GetUtcNow();

        try
        {
            _ = await BackgroundRecord.StartedAsync(recordPath, BuildVersion.Current, Environment.ProcessPath ?? string.Empty, startedAt).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // Serve without it. A crash then goes unnamed, and a relay reports the task's state instead.
            BackgroundLog.RecordNotWritten(backgroundLogger, recordPath, failure.Message);
        }

        var how = HowStarted(startedBy);

        BackgroundLog.Started(backgroundLogger, server.Name, how, recordPath);

        var window = await SessionEndWindow.CreateAsync(notice => WhenWindowsEndsItAsync(
            notice,
            () => host.Sessions.CloseEverySessionAsync(SessionCloseCause.SignOut),
            how => BackgroundRecord.EndedCleanlyAsync(recordPath, how, clock.GetUtcNow()),
            backgroundLogger)).ConfigureAwait(false);

        await using var windowScope = window.ConfigureAwait(false);

        // The product's only stray sweep, once, before this process holds a session. After it goes every
        // browser revision that this build, the installed BrowserAI and any running browser do not use.
        StraySweep.StartInBackground(
            () => CreateSweepAsync(paths, installRoot ?? paths.RootAppDir, log.Factory),
            logger,
            afterwards: () => RevisionPrune.AtStartAsync(paths.BrowsersDirectory, new PayloadLayout(), StandardLocation.InstallRoot, log.Factory.CreateLogger("BrowserAI.Prune")));

        // The update core and the toasts need each other, so the toasts get the holds through this.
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

        // Where the AI apps' settings are. The test pack only touches the folders its task's action names,
        // and without them it starts no RegisterAI at all.
        var homes = await HarnessHomes.ForStartAsync(HarnessHomes.In(args), installRoot, InstallLocation.AppId).ConfigureAwait(false);
        var tool = HarnessHomes.ToolFor(Environment.ProcessPath, InstallLocation.AppId, homes);

        // A category of its own, because its event numbers start at 1, as the background's do.
        var registrationLogger = log.Factory.CreateLogger("BrowserAI.Registration");

        // Registers BrowserAI with the AI apps again where that is needed, as its settings say. Declared
        // before the page, so that the page is gone before the stop waits for a run under way.
        var following = new SettingsFollower(Environment.ProcessPath, tool, paths.RootAppDir, InstallLocation.AppId, BuildVersion.Current, registrationLogger);

        await using var followingScope = following.ConfigureAwait(false);

        // What this process, each relay and each session's job use, read while a tab shows the figures.
        using var usage = new BackgroundPageUsage(host.Sessions.Jobs, roster.Processes, paths.BrowsersDirectory);

        var page = new PageService(
            await PageOpener.FactsForAsync(paths, RelayConstants.IdleCountdown).ConfigureAwait(false) with { StartedAt = startedAt, StartedHow = BackgroundStartOf(startedBy) },

            // What the first tab greets the person with.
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
            Folders = host.Sessions.Folders,
            Usage = usage,
            Changelog = ShippedChangelog.ForThisBuild(),
            Releases = ShippedChangelog.Releases(),
            Install = install,

            Traces = new TraceViewers(new PayloadLayout().TraceViewer, clock, backgroundLogger),

            // In the data root, so that the port and the tab numbers outlive this background.
            Memory = PageListenerMemoryFile.In(paths.RootAppDir),
        };

        await using var pageScope = page.ConfigureAwait(false);

        // Remembers a version whose notice still has to be seen, whether or not a tab is opened.
        await page.PrepareAsync().ConfigureAwait(false);

        install.Changed = page.InstallHealthChanged;

        verbs.Page = page;
        roster.TellUpdatesThrough(updates.Changed, updates.RelayWithdrew);

        server.Start();
        await updates.StartAsync(afterAnUpdate: startedBy is PersonStart.StartedAfterAnUpdate).ConfigureAwait(false);

        // Every start runs it, and nothing waits for it: an app that hangs must not hold up the background.
        _ = following.FollowAfterStartingAsync();

        // The background's loop: it awaits the page's wake, and the stop cancels it.
        try
        {
            while (true)
            {
                await inbox.ArrivedAsync(stopping.Token).ConfigureAwait(false);

                // Only asks. The page keeps its listener while the background runs.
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

    /// <summary>What <c>$(Arg0)</c> is at sign-in: the sign-in trigger passes no value, and the Task Scheduler leaves the token unexpanded.</summary>
    private const string SignInPlaceholder = "$(Arg0)";

    /// <summary>What every open tab is told when the background stops.</summary>
    /// <remarks>A build that is not installed says nothing of the Start Menu, which would start the installed BrowserAI.</remarks>
    internal static string StopSentence(BackgroundState state, string? installRoot) => state is BackgroundState.Updating
        ? "BrowserAI is installing an update, so this page has stopped. When a notification says the update is installed, open BrowserAI from the Start Menu again."
        : installRoot is not null
            ? "BrowserAI's background has stopped, so this page has stopped. Open BrowserAI from the Start Menu to start it again."
            : "BrowserAI's background has stopped, so this page has stopped.";

    /// <summary>How the background was started, as the page says it. Reads the same as <see cref="HowStarted"/>, which the log uses.</summary>
    internal static BackgroundStart BackgroundStartOf(string? startedBy) => startedBy switch
    {
        SignInPlaceholder => BackgroundStart.SignIn,
        PersonStart.StartedByPerson => BackgroundStart.Person,
        PersonStart.StartedByTheInstaller => BackgroundStart.Installer,
        PersonStart.StartedAfterAnUpdate => BackgroundStart.AfterUpdate,
        _ => BackgroundStart.Unknown,
    };

    /// <summary>How the background was started, as words that follow "it was started" in the log.</summary>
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

/// <summary>Log messages for the background mode.</summary>
internal static partial class BackgroundLog
{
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

    [LoggerMessage(EventId = 7, Level = LogLevel.Error, Message = "This background, started {How}, exits. {Why}")]
    public static partial void PipeNotOurs(ILogger logger, string how, string why);
}
