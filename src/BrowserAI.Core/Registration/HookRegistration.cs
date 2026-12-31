// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Background;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Logging;
using BrowserAI.Runtime;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Registration;

/// <summary>What a pass concluded for one app.</summary>
/// <param name="Key">The app's <see cref="AiApp.Key"/>, as the record on disk spells it.</param>
/// <param name="DisplayName">What to call it in a sentence a person reads.</param>
/// <param name="Report">What the pass concluded for it.</param>
internal sealed record ClientRegistration(string Key, string DisplayName, RegistrationReport Report);

/// <summary>Everything one Velopack hook did.</summary>
/// <param name="Registrations">What was concluded for each app, in RegisterAI's order.</param>
/// <param name="Disposal">
/// What was decided about the data root, or <see langword="null"/> when the hook was not an
/// uninstall or did not get that far.
/// </param>
/// <param name="PathEntry">
/// What became of the install's folder on the user's PATH, or <see langword="null"/> when the hook
/// could not tell which folder that is.
/// </param>
/// <param name="SignInTask">
/// What became of the logon task, or <see langword="null"/> when the hook could not tell which
/// install it runs in.
/// </param>
/// <param name="NotSetUp">
/// Why nothing was set up, when the hook ran in a shipping copy outside the standard folder, or
/// <see langword="null"/>.
/// </param>
/// <param name="Problem">
/// Why the hook can say nothing about any app, or about part of its work
/// (<see cref="RegistrationPass.Problem"/>), or <see langword="null"/>.
/// </param>
/// <remarks>
/// <para>
/// It is returned and not only logged, because the log lies in the data root, which an uninstall
/// may delete. <c>VelopackStartup</c> writes it into the installer's own log.
/// </para>
/// <para>
/// An empty list of apps is no success: RegisterAI says which apps there are, and
/// <see cref="Problem"/> says why it said nothing.
/// </para>
/// </remarks>
internal sealed record HookOutcome(
    IReadOnlyList<ClientRegistration> Registrations,
    DataRootDisposalReport? Disposal,
    UserPathReport? PathEntry = null,
    SignInTaskReport? SignInTask = null,
    StandardLocationRefusal? NotSetUp = null,
    string? Problem = null)
{
    /// <summary>
    /// Whether every app is as asked. An app that is not on this computer counts as such; a refusal, a
    /// failure and a <see cref="Problem"/> do not.
    /// </summary>
    public bool IsWhatWasAskedFor => RegistrationPass.IsAsAsked(Registrations, Problem);

    /// <summary>
    /// What was concluded for one app, by its <see cref="AiApp.Key"/>. It throws when RegisterAI said
    /// nothing about that app.
    /// </summary>
    public RegistrationReport For(string key) =>
        Registrations.Single(pass => string.Equals(pass.Key, key, StringComparison.Ordinal)).Report;
}

/// <summary>
/// The whole work of a Velopack hook: it opens a log, registers or unregisters, writes down what
/// happened, and returns.
/// </summary>
/// <remarks>
/// <para>
/// A hook opens a log of its own, because Velopack ends the process once the hook is served, and
/// what an ordinary start keeps back for its log would be lost.
/// </para>
/// <para>
/// The log and the record go to the data root, because the installer empties the install root. The
/// running image decides only what gets registered. <c>VelopackLocator</c> is not asked, because a
/// hook must depend on as little as possible.
/// </para>
/// <para>
/// Nothing here throws, because that would break the installer. Every failure is logged and
/// recorded.
/// </para>
/// </remarks>
internal static class HookRegistration
{
    /// <summary>Runs one hook against the real apps and the real file system.</summary>
    /// <param name="intent">Which hook is running.</param>
    /// <param name="version">The version Velopack handed the hook.</param>
    /// <returns>What happened.</returns>
    public static async Task<HookOutcome> RunAsync(RegistrationIntent intent, string version)
    {
        var overridden = await InstallerSettings.ReadAsync(RegistrationTarget.NamedBy(Environment.ProcessPath)?.InstallRoot, InstallLocation.AppId).ConfigureAwait(false);

        return await RunAsync(intent, version, overridden).ConfigureAwait(false);
    }

    /// <summary>Runs one hook with what the installer's environment named.</summary>
    private static Task<HookOutcome> RunAsync(RegistrationIntent intent, string version, InstallerSettings overridden)
    {
        var elapsed = HookSteps.SinceTheProcessWasMade(ProcessLiveness.CreationTimeOfThisProcess(), TimeProvider.System);

        return RunAsync(
            intent,
            version,
            Environment.ProcessPath,

            // The test pack's hooks run RegisterAI on the folders the installer named, and on no others.
            AppHomes.ToolFor(Environment.ProcessPath, InstallLocation.AppId, overridden.HomesNamed, () => RegistrationBudget.RunLeftAfter(intent, elapsed())),
            new LocalAppDataPaths(overridden.DataRoot),
            RegistryUserPathStore.User,
            ScheduledTasks.Instance,
            InstallLocation.AppId,
            DataRootDisposal.IsSilent(ProcessLiveness.ParentCommandLine()),
            message => UserPrompt.AskYesNoAsync(DataRootDisposal.PromptTitle, message),
            settings: overridden,
            tell: message => UserPrompt.TellAsync(DataRootDisposal.PromptTitle, message),
            toastActivator: ToastActivatorStep.Apply,
            linkScheme: (intent, installRoot) => LinkSchemeStep.Apply(intent, installRoot, InstallLocation.AppId, overridden),
            elapsed: elapsed);
    }

    /// <summary>
    /// Runs one hook against a given image path and given stand-ins, which is how the test suite runs
    /// it.
    /// </summary>
    /// <param name="intent">Which hook is running.</param>
    /// <param name="version">The version Velopack handed the hook.</param>
    /// <param name="imagePath">The running image, or what stands in for it.</param>
    /// <param name="tool">RegisterAI, which registers with every app it knows in one run.</param>
    /// <param name="paths">
    /// Where the log and the record go, and what an uninstall offers to delete. Required, or a test
    /// that forgot it would use the developer's own data.
    /// </param>
    /// <param name="userPath">Where the user's PATH is. Required for the same reason.</param>
    /// <param name="tasks">The task scheduler. Required for the same reason.</param>
    /// <param name="appId">The pack id the logon task is named for.</param>
    /// <param name="silent">
    /// Whether the uninstall that started this hook was silent. Only an uninstall reads it.
    /// </param>
    /// <param name="ask">
    /// Asks the person about the data root. See <see cref="DataRootDisposal.ChooseAsync"/>.
    /// </param>
    /// <param name="settings">
    /// What the installer's environment named (<see cref="InstallerSettings.ReadAsync"/>), or
    /// <see langword="null"/> for nothing.
    /// </param>
    /// <param name="toastActivator">
    /// Registers or removes the toasts' activator and says what it did, or <see langword="null"/> to
    /// leave the registry alone.
    /// </param>
    /// <param name="standardRoot">
    /// The folder a shipping install has to be in, or <see langword="null"/> for this user's
    /// <see cref="StandardLocation.InstallRoot"/>.
    /// </param>
    /// <param name="linkScheme">
    /// Registers or removes the scheme of the page's folder links and says what it did, or
    /// <see langword="null"/> to leave the registry alone.
    /// </param>
    /// <param name="passWait">
    /// How long another pass is waited for, or <see langword="null"/> for what the hook's own limit
    /// leaves (<see cref="RegistrationBudget"/>).
    /// </param>
    /// <param name="tell">
    /// Tells the person that something is left of the data they asked to delete, or <see langword="null"/>
    /// to tell nobody.
    /// </param>
    /// <param name="elapsed">
    /// How much of Velopack's limit the hook has used, or <see langword="null"/> to count from this call.
    /// </param>
    /// <param name="clock">
    /// What the runs of RegisterAI, a wait for a program that has the settings open and the hook's last waits are counted
    /// on, and this call when <paramref name="elapsed"/> is not given. <see langword="null"/> for the PC's clock.
    /// </param>
    /// <returns>What happened.</returns>
    public static async Task<HookOutcome> RunAsync(
        RegistrationIntent intent,
        string version,
        string? imagePath,
        IRegisterAi tool,
        IAppPaths paths,
        IUserPathStore userPath,
        ILogonTasks tasks,
        string? appId,
        bool silent = true,
        Func<string, Task<bool>>? ask = null,
        InstallerSettings? settings = null,
        Func<RegistrationIntent, string, string>? toastActivator = null,
        string? standardRoot = null,
        Func<RegistrationIntent, string, string>? linkScheme = null,
        TimeSpan? passWait = null,
        Func<string, Task>? tell = null,
        Func<TimeSpan>? elapsed = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(userPath);
        ArgumentNullException.ThrowIfNull(tasks);

        // Counts what the hook has spent of Velopack's limit; the run of RegisterAI and an uninstall's question get
        // the rest.
        var time = clock ?? TimeProvider.System;
        var started = time.GetTimestamp();
        elapsed ??= () => time.GetElapsedTime(started);

        var steps = new HookSteps(elapsed);

        // By the path alone, because the program at it is the one that runs. Without its install a hook leaves out the
        // sign-in task, which nothing else ever makes, and an uninstall leaves all of it behind. So no file that
        // something holds at this moment may decide it. What an app is pointed at is read where that is registered.
        var located = RegistrationTarget.NamedBy(imagePath);

        // A shipping copy outside the standard folder sets nothing up. The refusal is here because Setup
        // accepts --installto and a hook that fails undoes nothing. On an uninstall such a copy must not
        // touch the standard install's data root or its apps.
        if (located is not null
            && StandardLocation.Judge(appId, located.InstallRoot, standardRoot ?? StandardLocation.InstallRoot) is { } notSetUp)
        {
            return await NotSetUpAsync(intent, notSetUp, located, paths, userPath, tasks, appId, elapsed, time).ConfigureAwait(false);
        }

        RegistrationPassLock? held = null;

        try
        {
            var pass = new RegistrationPass([], null, ChangedNothing: true);
            DataRootDisposalReport? disposal = null;
            UserPathReport? pathEntry = null;
            SignInTaskReport? signIn = null;
            Task<bool>? announcing = null;
            IReadOnlyList<ReplacedProgramFolder.Left> notBack = [];

            // The log is closed before anything is deleted, because its file lies in the data root and an open
            // file could not go.
            using (var log = ProcessLog.Create(paths, LogLevel.Information))
            {
                var logger = log.Factory.CreateLogger("BrowserAI.Registration");

                RegistrationHookLog.HookRunning(logger, intent, version, imagePath ?? "<unknown>");
                steps.Ended("start");

                // First of all, because Velopack ends a hook that takes too long, and deletes the old folder after it.
                // What the tries take comes out of the wait for another pass. What is left is tried again behind the
                // steps for Windows.
                if (intent is not RegistrationIntent.Uninstall && located is not null)
                {
                    var most = intent is RegistrationIntent.Install ? RegistrationBudget.InstallPassWaitAfter(elapsed()) : RegistrationBudget.UpdatePassWaitAfter(elapsed());

                    notBack = await ReplacedProgramFolder.PutSessionsBackAsync(intent, located.InstallRoot, most, logger, paths.IndexDirectory).ConfigureAwait(false);
                    steps.Ended("sessions");
                }

                // The marker of an uninstall is written before the background is asked to stop, so that no
                // background sets up again what this hook removes. An install takes it away first.
                if (located is not null)
                {
                    await MarkAsync(intent, located.InstallRoot, logger).ConfigureAwait(false);
                    steps.Ended("marker");
                }

                // The background stops first, and through its pipe, so that its browsers close and are not killed.
                // Velopack has ended every process of the install before it runs this hook, so this only finds a
                // background that was started since.
                if (intent is RegistrationIntent.Uninstall && located is not null)
                {
                    var pipe = BackgroundPipe.NameFor(located.InstallRoot, paths.RootAppDir);
                    var (_, detail) = await BackgroundStop.AskAndWaitAsync(pipe, BackgroundRecord.PathFor(paths.RootAppDir, pipe), RegistrationBudget.UninstallStopAfter(elapsed())).ConfigureAwait(false);

                    RegistrationHookLog.BackgroundStopped(logger, detail);
                    steps.Ended("background");
                }

                // One pass at a time across processes, because a background of this install can be running one now:
                // Setup leaves the old logon task in place, and an uninstall goes on when the background did not
                // end in time. Taken after the stop, which the background's own pass must be free to end inside.
                // The update hook registers nothing and takes it all the same: Velopack would end a pass that runs
                // beside it.
                if (located is not null)
                {
                    var spent = elapsed();
                    var wait = passWait ?? intent switch
                    {
                        RegistrationIntent.Install => RegistrationBudget.InstallPassWaitAfter(spent),
                        RegistrationIntent.Update => RegistrationBudget.UpdatePassWaitAfter(spent),
                        _ => RegistrationBudget.UninstallPassWaitAfter(spent),
                    };

#pragma warning disable CA2000 // The finally below disposes it, which the rule does not see through an await.
                    held = await RegistrationPassLock.TakeAsync(intent, located.InstallRoot, paths.RootAppDir, wait, logger).ConfigureAwait(false);
#pragma warning restore CA2000

                    // Without the lock the hook does its work all the same. Velopack ends the other pass with its
                    // RegisterAI once this hook has returned, and after a silent install nothing would start BrowserAI
                    // to finish it.
                    if (held.NotHeld is { } why)
                    {
                        if (intent is RegistrationIntent.Uninstall)
                        {
                            RegistrationLog.UninstallNotWaiting(logger, why);
                        }
                        else
                        {
                            RegistrationLog.HookNotWaiting(logger, intent, why);
                        }
                    }

                    steps.Ended("lock");
                }

                // The installer's settings go into the task and into the registration as arguments, because a running
                // BrowserAI does not read the installer's environment.
                var installed = settings ?? InstallerSettings.None;

                // Before the AI apps, because RegisterAI can take all the time there is, Velopack ends a hook that takes
                // too long, and nothing but a hook makes these. An AI app that was missed gets its entry at the next
                // start. The task is the first of them, because nothing starts BrowserAI without it.
                if (intent is not RegistrationIntent.Uninstall)
                {
                    await changeTheTaskAsync().ConfigureAwait(false);
                    changeTheRegistry();
                    changeThePath();

                    // Once more before RegisterAI, which can take the rest of the time.
                    await tryTheSessionsAgainAsync(TimeSpan.Zero).ConfigureAwait(false);
                }

                // Every app RegisterAI knows, each with its own answer: an entry that is not BrowserAI's refuses
                // that app and says nothing about the others.
                //
                // The update hook registers nothing: Velopack kills it after 15 s, which is too short for one slow app.
                // The next start of the background makes the entries follow the settings, with more time. The install
                // follows the settings a person left behind. The uninstall removes every entry of BrowserAI's whatever the
                // settings say, and keeps the settings.
                if (intent is RegistrationIntent.Install)
                {
                    // The settings are read after the wait for the other pass, so that what a person switched meanwhile
                    // counts.
                    pass = await RegisterFollowingTheSettingsAsync(imagePath, tool, paths.RootAppDir, installed, elapsed, time, locked: held?.NotHeld is null, logger).ConfigureAwait(false);

                    if (pass.FoundNoApp)
                    {
                        RegistrationLog.NoAppFound(logger, intent);
                    }

                    await WriteRecordAsync(paths.RootAppDir, pass.Clients, pass.Problem, intent, version, logger).ConfigureAwait(false);
                }
                else if (intent is RegistrationIntent.Uninstall)
                {
                    var budget = RegistrationBudget.ForUninstallAfter(elapsed());

                    pass = await McpRegistrar.ApplyAsync(apps: null, intent, imagePath, tool, logger, commandArguments: installed.RelayArguments, budget: budget).ConfigureAwait(false);
                }

                steps.Ended("AI apps");

                // After the AI apps, because an entry that is left in one is worse than what is left in Windows. Before the
                // record, for which a slow disk can take the rest of the time, and before the question about the data, which
                // may wait for a person. The task last, because it is the one step here that waits for another program.
                if (intent is RegistrationIntent.Uninstall)
                {
                    changeThePath();
                    changeTheRegistry();
                    await changeTheTaskAsync().ConfigureAwait(false);

                    await WriteRecordAsync(paths.RootAppDir, pass.Clients, pass.Problem, intent, version, logger).ConfigureAwait(false);
                    steps.Ended("record");
                }

                // With all the time there still is: no later start can do it.
                await tryTheSessionsAgainAsync(RegistrationBudget.HookLeftAfter(intent, elapsed())).ConfigureAwait(false);
                ReplacedProgramFolder.SayWhatIsLost(notBack, logger);

                // Behind every step that nothing but a hook makes, because it can wait for a program that has the
                // settings open, and Velopack ends a hook that takes too long.
                //
                // Only under the lock: the pass that has it writes the settings as well, and writing them here could undo
                // a switch that a person flips at this moment. What stays noted costs the next pass one more removal of an
                // entry that is gone.
                if (intent is RegistrationIntent.Install && held?.NotHeld is null)
                {
                    await SettingsRegistration.SettleAsync(paths.RootAppDir, pass, logger, RegistrationBudget.HookLeftAfter(intent, elapsed()), time).ConfigureAwait(false);
                    steps.Ended("settings");
                }

                // Nobody knows how many windows there are, and each may take a second. So all that has to be done is done by
                // now, and the hook waits for them at its very end.
                announcing = UserPath.BeginToAnnounce(userPath, pathEntry);

                // Last, because it may wait for a person. Velopack ends the hook after 60 seconds, and everything
                // an uninstall must do is done by now.
                if (intent is RegistrationIntent.Uninstall)
                {
                    // Let go before the question. The marker keeps every later pass from adding an entry.
                    if (held is not null)
                    {
                        await held.DisposeAsync().ConfigureAwait(false);
                    }

                    disposal = await DataRootDisposal.ChooseAsync(paths, silent, ask ?? (_ => Task.FromResult(false)), logger, patience).ConfigureAwait(false);
                }
                else if (located is not null)
                {
                    await finishAsync(logger).ConfigureAwait(false);

                    // The last thing inside the lock: a background that takes the lock after this reads it, and starts
                    // no RegisterAI while Velopack ends every process of the install (HookEnd).
                    await HookEnd.SayAsync(located.InstallRoot, logger).ConfigureAwait(false);
                }

                steps.SayWhenSlow(logger, intent);

                // Of the program that was replaced, what could not be put back until now.
                async Task tryTheSessionsAgainAsync(TimeSpan most)
                {
                    if (notBack.Count > 0 && located is not null)
                    {
                        notBack = await ReplacedProgramFolder.PutSessionsBackAsync(intent, located.InstallRoot, most, logger, paths.IndexDirectory).ConfigureAwait(false);
                        steps.Ended("sessions again");
                    }
                }

                // One logon task per install root. A failure costs this step alone.
                async Task changeTheTaskAsync()
                {
                    signIn = located is not null
                        ? await SignInTask.ApplyAsync(intent, located, paths.RootAppDir, appId, tasks, logger, SignInTask.ArgumentsFor(installed.DataRoot, installed.UpdateSource, installed.Homes), RegistrationBudget.HookLeftAfter(intent, elapsed()), time).ConfigureAwait(false)
                        : null;
                    steps.Ended("sign-in task");
                }

                // A Codex project entry names the program without its folder, because Codex expands no variable in
                // a command, so it is found through the PATH.
                void changeThePath()
                {
                    pathEntry = ChangeThePath(intent, located, userPath, logger);
                    steps.Ended("PATH");
                }

                void changeTheRegistry()
                {
                    // A click on a toast reaches a COM class registered for this install. Without it a toast still
                    // shows, and a click opens nothing.
                    if (located is not null && toastActivator is not null)
                    {
                        var activator = toastActivator(intent, located.InstallRoot);
                        RegistrationHookLog.ToastActivator(logger, activator);
                        steps.Ended("toasts");
                    }

                    // A folder link on the page reaches the command registered for this pack's scheme. Without it a
                    // link opens nothing, and the page still shows the path.
                    if (located is not null && linkScheme is not null)
                    {
                        var scheme = linkScheme(intent, located.InstallRoot);
                        RegistrationHookLog.LinkScheme(logger, scheme);
                        steps.Ended("folder links");
                    }
                }
            }

            if (disposal is not null)
            {
                disposal = await DataRootDisposal.RemoveAsync(
                    disposal,
                    folder => tell is null ? Task.CompletedTask : TellWhatIsLeftAsync(tell, folder, elapsed())).ConfigureAwait(false);
            }

            // An uninstall waits here, so that a person's answer and a slow call share the time.
            if (intent is RegistrationIntent.Uninstall)
            {
                await finishAsync(logger: null).ConfigureAwait(false);
            }

            return new HookOutcome(pass.Clients, disposal, pathEntry, signIn, Problem: pass.Problem);

            // What still runs on a thread of this process, and ends with it: a call to the Task Scheduler that was not
            // answered in time, and the message to the open windows. The task first, because it is worth more.
            async Task finishAsync(ILogger? logger)
            {
                if (signIn?.UnderWay is not null)
                {
                    signIn = await SignInTask.AnsweredAsync(signIn, RegistrationBudget.HookLeftAfter(intent, elapsed()), time).ConfigureAwait(false);
                    steps.Ended("the Task Scheduler's answer");

                    if (logger is not null && signIn is { Detail: var said })
                    {
                        SignInTaskLog.Changed(logger, said);
                    }
                }

                pathEntry = await UserPath.AnnouncedAsync(pathEntry, announcing, RegistrationBudget.HookLeftAfter(intent, elapsed()), time).ConfigureAwait(false);
                steps.Ended("open windows");
            }
        }
#pragma warning disable CA1031 // The outermost boundary of a hook: nothing may escape into the installer, not even a log that could not be opened.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            // Without a log the record is the only place left to say it. It names no app, because RegisterAI
            // may not have been asked yet.
            var problem = $"The {intent} hook failed: {failure.Message.TrimEnd('.')}. What an AI app has registered for BrowserAI is not known{(intent is RegistrationIntent.Uninstall ? string.Empty : ", and BrowserAI's next start registers it")}.";

            await TryWriteWithoutALoggerAsync(paths.RootAppDir, problem, intent, version).ConfigureAwait(false);

            if (located is not null && intent is not RegistrationIntent.Uninstall)
            {
                await HookEnd.SayAsync(located.InstallRoot, logger: null).ConfigureAwait(false);
            }

            // The data root is kept and nothing is asked: a hook without a log could not report what it
            // deleted.
            return new HookOutcome([], null, Problem: problem);
        }
        finally
        {
            if (held is not null)
            {
                await held.DisposeAsync().ConfigureAwait(false);
            }
        }

        // Read once the data has been measured, right before the question. The time the person takes is no step.
        TimeSpan patience()
        {
            steps.Ended("size of the data");
            return DataRootDisposal.PatienceAfter(elapsed());
        }
    }

    /// <summary>Tells the person what is left of the data, for as long as Velopack lets the hook run.</summary>
    private static async Task TellWhatIsLeftAsync(Func<string, Task> tell, string folder, TimeSpan elapsed)
    {
        var left = ProcessBounds.VelopackUninstallHookLimit - elapsed - ProcessBounds.HookMargin;

        if (left <= TimeSpan.Zero)
        {
            return;
        }

        try
        {
            await tell(DataRootDisposal.LeftBehind(folder)).WaitAsync(left).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // The window goes with this process. The installer's log names the folders too.
        }
    }

    /// <summary>
    /// A hook in a shipping copy outside the standard folder: it sets nothing up, removes only what
    /// belongs to this copy alone, its folder on the PATH and its logon task, and puts back the sessions
    /// that lay in its program folder.
    /// </summary>
    /// <remarks>
    /// Nothing is written into the data root, and no app and no toast activator is touched: the
    /// standard install has the same data root, the same entry name and the same pack id. The
    /// installer's own log says what happened.
    /// </remarks>
    private static async Task<HookOutcome> NotSetUpAsync(
        RegistrationIntent intent,
        StandardLocationRefusal notSetUp,
        RegistrationTarget target,
        IAppPaths paths,
        IUserPathStore userPath,
        ILogonTasks tasks,
        string? appId,
        Func<TimeSpan> elapsed,
        TimeProvider clock)
    {
        var logger = NullLogger.Instance;
        IReadOnlyList<ReplacedProgramFolder.Left> notBack = [];

        try
        {
            if (intent is RegistrationIntent.Uninstall)
            {
                var pipe = BackgroundPipe.NameFor(target.InstallRoot, paths.RootAppDir);
                _ = await BackgroundStop.AskAndWaitAsync(pipe, BackgroundRecord.PathFor(paths.RootAppDir, pipe), BackgroundStop.Bound).ConfigureAwait(false);
            }
            else
            {
                // The update hook has the shorter limit of the two, and the task below is all that comes after this.
                notBack = await ReplacedProgramFolder.PutSessionsBackAsync(intent, target.InstallRoot, RegistrationBudget.UpdatePassWaitAfter(elapsed()), logger).ConfigureAwait(false);
            }

            var pathEntry = ChangeThePath(RegistrationIntent.Uninstall, target, userPath, logger);
            var signIn = await SignInTask.ApplyAsync(RegistrationIntent.Uninstall, target, paths.RootAppDir, appId, tasks, logger, patience: RegistrationBudget.HookLeftAfter(intent, elapsed()), clock: clock).ConfigureAwait(false);

            if (notBack.Count > 0)
            {
                _ = await ReplacedProgramFolder.PutSessionsBackAsync(intent, target.InstallRoot, RegistrationBudget.HookLeftAfter(intent, elapsed()), logger).ConfigureAwait(false);
            }

            var announcing = UserPath.BeginToAnnounce(userPath, pathEntry);

            signIn = await SignInTask.AnsweredAsync(signIn, RegistrationBudget.HookLeftAfter(intent, elapsed()), clock).ConfigureAwait(false);
            pathEntry = await UserPath.AnnouncedAsync(pathEntry, announcing, RegistrationBudget.HookLeftAfter(intent, elapsed()), clock).ConfigureAwait(false);

            return new HookOutcome([], null, pathEntry, signIn, notSetUp);
        }
#pragma warning disable CA1031 // The same boundary as the hook's own: nothing escapes into the installer.
        catch (Exception)
#pragma warning restore CA1031
        {
            return new HookOutcome([], null, NotSetUp: notSetUp);
        }
    }

    /// <summary>
    /// Puts this install's folder on the user's PATH, or takes it off. <see langword="null"/> when the
    /// image is not an install.
    /// </summary>
    private static UserPathReport? ChangeThePath(RegistrationIntent intent, RegistrationTarget? target, IUserPathStore userPath, ILogger logger)
    {
        // An image that is not an install has no folder of its own to put on the PATH. The registration has
        // said why already.
        if (target is null)
        {
            return null;
        }

        var entry = UserPath.EntryFor(target);
        var report = intent is RegistrationIntent.Uninstall
            ? UserPath.Remove(userPath, entry)
            : UserPath.Add(userPath, entry);

        RegistrationHookLog.PathChanged(logger, report.Detail);

        return report;
    }

    /// <summary>
    /// The install's registration, by the settings a person left behind and within the install's budget
    /// (<see cref="RegistrationRuns"/>).
    /// </summary>
    private static async Task<RegistrationPass> RegisterFollowingTheSettingsAsync(
        string? imagePath,
        IRegisterAi tool,
        string dataRoot,
        InstallerSettings installed,
        Func<TimeSpan> elapsed,
        TimeProvider clock,
        bool locked,
        ILogger logger)
    {
        var reading = await RegistrationSettingsFile.In(dataRoot).ReadAsync().ConfigureAwait(false);

        if (reading.Settings is not { } settings)
        {
            var why = reading.Unreadable ?? "BrowserAI's settings could not be read.";

            RegistrationLog.SettingsUnreadable(logger, RegistrationIntent.Install, why);
            return RegistrationPass.NotDone(why);
        }

        // Asked after the read, which waits for a program that has the file open.
        if (RegistrationBudget.ForInstallAfter(elapsed()) is not { } budget)
        {
            RegistrationLog.NoAnswer(logger, RegistrationIntent.Install, RegistrationRuns.OutOfTime);
            return RegistrationPass.NotDone(RegistrationRuns.OutOfTime);
        }

        return await RegistrationRuns.RegisterAsync(settings, RegistrationIntent.Install, imagePath, tool, installed.RelayArguments, logger, budget, clock: clock, note: noteAsync).ConfigureAwait(false);

        // One try, because the time is RegisterAI's, and the next start makes a removal that was not noted.
        // Without the lock none: the pass that has it can be a switch that a person flips.
        Task<bool> noteAsync(IReadOnlyList<string> apps) =>
            locked ? SettingsRegistration.NoteAsync(dataRoot, apps, logger, TimeSpan.Zero) : Task.FromResult(false);
    }

    /// <summary>
    /// Writes the marker of an uninstall under way, or takes it away at an install. A failure is logged
    /// and never thrown.
    /// </summary>
    private static async Task MarkAsync(RegistrationIntent intent, string installRoot, ILogger logger)
    {
        var marker = SettingsRegistration.UninstallMarkerIn(installRoot);

        try
        {
            if (intent is RegistrationIntent.Uninstall)
            {
                await File.WriteAllTextAsync(marker, "BrowserAI is being uninstalled from this folder. A start that finds this file sets up and removes nothing.\n").ConfigureAwait(false);
            }
            else if (intent is RegistrationIntent.Install)
            {
                await FileSystemThread.DeleteFileAsync(marker).ConfigureAwait(false);
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            RegistrationHookLog.MarkerNotChanged(logger, marker, failure);
        }
    }

    /// <summary>
    /// Writes the record of a pass into the data root, and says so in the log. Never throws: a record
    /// that cannot be written is a line in the log.
    /// </summary>
    /// <param name="root">The data root.</param>
    /// <param name="passes">What the pass concluded for each app.</param>
    /// <param name="problem">
    /// Why it says nothing about any app, or about part of its work, or <see langword="null"/>.
    /// </param>
    /// <param name="intent">Which hook, start or setting ran the pass.</param>
    /// <param name="version">The version that ran it.</param>
    /// <param name="logger">Where the outcome is said.</param>
    /// <returns>The write.</returns>
    internal static async Task WriteRecordAsync(string root, IReadOnlyList<ClientRegistration> passes, string? problem, RegistrationIntent intent, string version, ILogger logger)
    {
        var path = RegistrationRecord.PathFor(root);

        try
        {
            _ = await RegistrationRecord.WriteAsync(root, passes, problem, intent, version, DateTimeOffset.Now).ConfigureAwait(false);

            RegistrationLog.RecordWritten(logger, path, passes.Count is 0 ? "no app was answered about" : string.Join(", ", passes.Select(static pass => $"{pass.Key}={pass.Report.Status}")));
        }
#pragma warning disable CA1031 // A record that cannot be written must not turn a good registration into a failed install.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            RegistrationLog.RecordNotWritten(logger, path, failure);
        }
    }

    private static async Task TryWriteWithoutALoggerAsync(string root, string problem, RegistrationIntent intent, string version)
    {
        try
        {
            _ = await RegistrationRecord.WriteAsync(root, [], problem, intent, version, DateTimeOffset.Now).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The last resort: nothing is left that could report a failure here, and the installer must still succeed.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}

/// <summary>The log messages of the hook itself.</summary>
internal static partial class RegistrationHookLog
{
    /// <summary>The first line a hook writes, and often the only evidence that it ran.</summary>
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "Velopack's {Intent} hook is running for BrowserAI {Version}, as {ImagePath}.")]
    public static partial void HookRunning(ILogger logger, RegistrationIntent intent, string version, string imagePath);

    /// <summary>What became of the install's folder on the user's PATH.</summary>
    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Information,
        Message = "User PATH: {Detail}")]
    public static partial void PathChanged(ILogger logger, string detail);

    /// <summary>What asking the background to stop came to, at an uninstall.</summary>
    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Background stop: {Detail}")]
    public static partial void BackgroundStopped(ILogger logger, string detail);

    /// <summary>What the hook did to the toasts' activator.</summary>
    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "Toast activator: {Detail}")]
    public static partial void ToastActivator(ILogger logger, string detail);

    /// <summary>What the hook did with the scheme of the page's folder links.</summary>
    [LoggerMessage(EventId = 5, Level = LogLevel.Information, Message = "Folder links: {Detail}")]
    public static partial void LinkScheme(ILogger logger, string detail);

    [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "The marker of an uninstall at {Marker} could not be written or taken away.")]
    public static partial void MarkerNotChanged(ILogger logger, string marker, Exception failure);

    [LoggerMessage(EventId = 7, Level = LogLevel.Warning, Message = "The file at {Path} that says when this hook ended could not be written, so a BrowserAI that starts in the next seconds does not wait for the installer to be done with it.")]
    public static partial void EndNotSaid(ILogger logger, string path, Exception failure);

    /// <summary>Where the time of a slow hook went.</summary>
    [LoggerMessage(EventId = 8, Level = LogLevel.Information, Message = "The {Intent} hook took {Seconds:0.0} s for these steps: {Steps}.")]
    public static partial void Slow(ILogger logger, RegistrationIntent intent, double seconds, string steps);

    [LoggerMessage(EventId = 9, Level = LogLevel.Information, Message = "The session in {Session} was moved away with the program that was replaced, and it is back in its place.")]
    public static partial void SessionPutBack(ILogger logger, string session);

    [LoggerMessage(EventId = 10, Level = LogLevel.Error, Message = "What was in {Folder} was moved away with the program that was replaced, and could not be put back. It is a session, or a folder that could not be read and can hold one. It is deleted now.")]
    public static partial void NotPutBack(ILogger logger, string folder, Exception failure);

    [LoggerMessage(EventId = 11, Level = LogLevel.Warning, Message = "The session in {Session} was moved away with the program that was replaced. Something else has that place now, or the place of a folder above it, so the session is in {Beside}. Nothing of either is lost.")]
    public static partial void SessionPutBeside(ILogger logger, string session, string beside);

    [LoggerMessage(EventId = 12, Level = LogLevel.Warning, Message = "The session in {Session} could not be put on the list of sessions. It is there, and it is listed once an agent resumes it.")]
    public static partial void NotListed(ILogger logger, string session, Exception failure);

    [LoggerMessage(EventId = 13, Level = LogLevel.Warning, Message = "No agent can open the session in {Session} there. Nothing of it is lost: move its folder to a shorter path. {Why}")]
    public static partial void CannotBeOpenedThere(ILogger logger, string session, string why);
}
