// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Coordination;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Logging;
using BrowserAI.Runtime;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Registration;

/// <summary>One client's pass, carrying enough to name it without it.</summary>
/// <remarks>
/// <b>The key and the display name are copied and not a reference to the
/// <see cref="RegistrationClient"/>.</b> This travels into the record on disk,
/// where a reader has neither the type nor the process that produced it, and a
/// record that named a client only by object identity would name it nowhere.
/// </remarks>
/// <param name="Key">The client's stable key, as the record on disk spells it.</param>
/// <param name="DisplayName">What to call it in a sentence a person reads.</param>
/// <param name="Report">What that client's pass concluded.</param>
internal sealed record ClientRegistration(string Key, string DisplayName, RegistrationReport Report);

/// <summary>Everything one Velopack lifecycle hook did.</summary>
/// <remarks>
/// <para>
/// <b>Two answers instead of one, since 2026-09-15.</b> A hook used to do
/// exactly one thing -- point a client at this build, or unpoint it -- and the
/// uninstall hook now also decides what becomes of the data root. The second
/// answer is returned and not only logged because the log it would be
/// written into is inside the directory it is about: on a removal that file is
/// gone, so the outcome goes to <c>VelopackStartup</c>, which mirrors it into
/// the installer's own log.
/// </para>
/// <para>
/// ⚠️ <b>A LIST SINCE 2026-09-24, AND THE PLURAL IS THE POINT (Q258 step 2).</b>
/// One hook registers every client in
/// <see cref="RegistrationClient.All"/> -- each with its own ownership check and
/// its own entry -- so a failure against one is legible without guessing which.
/// There is deliberately no single <c>Registration</c> property any more: a
/// caller that wants one client must name it, because the one that read
/// <i>the</i> registration silently meant Claude Code's and would have gone on
/// meaning it after a second client existed.
/// </para>
/// </remarks>
/// <param name="Registrations">What each client's pass concluded, in <see cref="RegistrationClient.All"/> order.</param>
/// <param name="Disposal">
/// What was decided about the data root, or <see langword="null"/> when the hook
/// was not an uninstall or could not get far enough to ask.
/// </param>
/// <param name="PathEntry">
/// What became of the install's folder on the user's PATH (Q294 b), or
/// <see langword="null"/> when the hook could not get far enough to know which
/// folder that is.
/// </param>
/// <param name="SignInTask">
/// What became of the per-user logon task (Q282 a), or <see langword="null"/> when
/// the hook could not get far enough to know which install it runs in.
/// </param>
/// <param name="NotSetUp">
/// Why nothing was set up, when the hook ran in a shipping copy outside the standard
/// folder (21, 2026-10-10), or <see langword="null"/>.
/// </param>
internal sealed record HookOutcome(
    IReadOnlyList<ClientRegistration> Registrations,
    DataRootDisposalReport? Disposal,
    UserPathReport? PathEntry = null,
    SignInTaskReport? SignInTask = null,
    StandardLocationRefusal? NotSetUp = null)
{
    /// <summary>
    /// Whether every client's pass did what was asked of it.
    /// </summary>
    /// <remarks>
    /// <b>The one reduction across clients, and it is a boolean for a reason.</b>
    /// An absent client is <see cref="RegistrationStatus.ClientNotFound"/> and
    /// therefore still <i>what was asked for</i> -- a machine with no Codex on it
    /// is a machine BrowserAI installs correctly on. What makes this false is a
    /// refusal or a failure, which are the two outcomes a person has to act on.
    /// </remarks>
    public bool IsWhatWasAskedFor => Registrations.All(pass => pass.Report.IsWhatWasAskedFor);

    /// <summary>One client's pass, by key.</summary>
    /// <param name="key">The client's <see cref="RegistrationClient.Key"/>.</param>
    /// <returns>What that client's pass concluded.</returns>
    /// <exception cref="InvalidOperationException">No client with that key ran.</exception>
    public RegistrationReport For(string key) =>
        Registrations.Single(pass => string.Equals(pass.Key, key, StringComparison.Ordinal)).Report;
}

/// <summary>
/// The whole body of a Velopack lifecycle hook: open a log, register or
/// unregister, write down what happened, and get out.
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ <b>A hook opens its own log instead of using the process's.</b>
/// <c>Program.Main</c> buffers Velopack's own records and replays them once the
/// install root is known -- which works for an ordinary start and cannot work for
/// a hook, because <c>VelopackApp.Run()</c> <b>exits the process</b> when it has
/// served one. Anything a hook merely buffers is discarded at that exit. So the
/// destination is established here, inside the hook, and every record is on disk
/// before the hook's process exits. <i>Corrected 2026-10-11 (previously "before the
/// callback returns"): the work runs once <c>Run()</c> has returned and is awaited
/// before the exit Velopack asked for (<c>VelopackStartup.RunAndServeLifecycleHooksAsync</c>).</i>
/// </para>
/// <para>
/// ⚠️ <b>The log and the record go to the DATA root, and the image path decides
/// only what gets registered -- corrected 2026-09-15 (previously "the install
/// root is derived from the running image ... so the path that is registered and
/// the directory the record lands in cannot disagree").</b> They cannot
/// disagree, and they were both wrong: the install root is the directory
/// <c>Setup.exe</c> renames aside and deletes and uninstall empties, so a
/// registration record written there is destroyed by exactly the events somebody
/// would read it after. The data root is
/// <see cref="Hosting.LocalAppDataPaths.Default"/> -- reachable from a hook
/// without a locator, which is the property that made it possible to stop
/// deriving one. The image path is still what
/// <see cref="RegistrationTarget"/> judges, because what a client is pointed at
/// is a fact about the binary.
/// </para>
/// <para>
/// <b>Consulting <c>VelopackLocator</c> inside a fast-exit callback would add an
/// unproven dependency to the one code path that must not have any</b>, and it
/// is not needed for either question: the registered path comes from
/// <see cref="Environment.ProcessPath"/> and the data root is a constant.
/// </para>
/// <para>
/// <b>Nothing here throws.</b> A hook that throws breaks the installer; a hook
/// that swallows leaves a product nobody can reach and nothing to say so. The
/// third option is what this is: catch, log, record, return.
/// </para>
/// </remarks>
internal static class HookRegistration
{
    /// <summary>
    /// Runs one pass on behalf of a hook, against the real client and the real
    /// filesystem.
    /// </summary>
    /// <param name="intent">Which hook is asking.</param>
    /// <param name="version">The version Velopack handed the callback.</param>
    /// <returns>What happened.</returns>
    public static async Task<HookOutcome> RunAsync(RegistrationIntent intent, string version)
    {
        var running = await RegistrationTarget.ResolveAsync(Environment.ProcessPath).ConfigureAwait(false);
        var overridden = await InstallerSettings.ReadAsync(running.Target?.InstallRoot, InstallLocation.AppId).ConfigureAwait(false);

        return await RunAsync(intent, version, overridden).ConfigureAwait(false);
    }

    /// <summary>Runs one pass with what the installer's environment named, read once.</summary>
    /// <param name="intent">Which hook is asking.</param>
    /// <param name="version">The version Velopack handed the callback.</param>
    /// <param name="overridden">The hooks' one read of the installer's environment, the override every start is then handed.</param>
    /// <returns>What happened.</returns>
    private static Task<HookOutcome> RunAsync(RegistrationIntent intent, string version, InstallerSettings overridden) =>
        RunAsync(
            intent,
            version,
            Environment.ProcessPath,

            // The folders of the AI apps' settings the installer named, since 2026-12-21: the test
            // pack's hooks run RegisterAI on those and on no others (HarnessHomes.ToolFor).
            HarnessHomes.ToolFor(Environment.ProcessPath, InstallLocation.AppId, overridden.HomesNamed),
            new LocalAppDataPaths(overridden.DataRoot),
            RegistryUserPathStore.User,
            ScheduledTasks.Instance,
            InstallLocation.AppId,
            DataRootDisposal.IsSilent(ProcessLiveness.ParentCommandLine()),
            message => UserPrompt.AskYesNoAsync(DataRootDisposal.PromptTitle, message),
            settings: overridden,
            toastActivator: ToastActivatorStep.Apply,
            linkScheme: (intent, installRoot) => LinkSchemeStep.Apply(intent, installRoot, InstallLocation.AppId, overridden));

    /// <summary>
    /// Runs one pass against a supplied image path and client seam.
    /// </summary>
    /// <param name="intent">Which hook is asking.</param>
    /// <param name="version">The version Velopack handed the callback.</param>
    /// <param name="imagePath">The running image, or what stands in for it.</param>
    /// <param name="tool">
    /// RegisterAI, which registers with every client in one run. The hook passes the
    /// one beside the running image; the suite passes a fake. <i>Until 2026-10-03 this
    /// was the seam over starting each client's own command line.</i>
    /// </param>
    /// <param name="paths">
    /// Where the log and the record go, and -- on an uninstall -- what is offered
    /// for deletion. <b>Required, not defaulted</b>: a test that forgot
    /// it would write into the developer's own data root and offer to delete it.
    /// </param>
    /// <param name="userPath">
    /// Where the user's PATH is, which the install and update hooks put this
    /// install's folder on and the uninstall hook takes it off (Q294 b).
    /// <b>Required, not defaulted</b>, for the reason <paramref name="paths"/> is:
    /// a test that forgot it would write the developer's own PATH.
    /// </param>
    /// <param name="tasks">
    /// The task scheduler, where the install and update hooks register the per-user
    /// logon task and the uninstall hook removes it (Q282 a). <b>Required, not
    /// defaulted</b>, for the same reason: a test that forgot it would register a
    /// task in the developer's own scheduler.
    /// </param>
    /// <param name="appId">
    /// The pack id the task is named for; the hook passes the locator's, and the
    /// suite the test pack's.
    /// </param>
    /// <param name="silent">
    /// Whether the uninstall that started this hook was unattended. Ignored by
    /// every other intent.
    /// </param>
    /// <param name="ask">The question seam. See <see cref="DataRootDisposal.ChooseAsync"/>.</param>
    /// <param name="clients">
    /// Which clients to register with, or <see langword="null"/> for
    /// <see cref="RegistrationClient.All"/>.
    /// </param>
    /// <param name="settings">
    /// What the installer's environment named, read once by the caller
    /// (<see cref="InstallerSettings.ReadAsync"/>), or <see langword="null"/> for nothing.
    /// </param>
    /// <param name="toastActivator">
    /// Registers or removes the toasts' activator for an install root and says what it
    /// did, or <see langword="null"/> to leave it alone: the suite's in-process hooks
    /// write no class into the user's registry.
    /// </param>
    /// <param name="standardRoot">
    /// The folder a shipping install has to be in, or <see langword="null"/> for this user's
    /// <see cref="StandardLocation.InstallRoot"/>: the suite's seam, so that an arm can stand
    /// a scratch folder in for the one under the real LocalAppData.
    /// </param>
    /// <param name="linkScheme">
    /// Registers or removes the scheme of the dashboard's folder links for an install root and
    /// says what it did, or <see langword="null"/> to leave it alone: the suite's in-process
    /// hooks write no scheme into the user's registry (55 a and 72 a, 2026-10-11).
    /// </param>
    /// <param name="passWait">
    /// How long another pass is waited for, or <see langword="null"/> for what the hook's own
    /// limit leaves (<see cref="RegistrationBudget.InstallPassWait"/>,
    /// <see cref="RegistrationBudget.UpdatePassWaitAfter"/>,
    /// <see cref="RegistrationBudget.UninstallPassWaitAfter"/>): the suite's seam, for the arms
    /// in which it does not end in time.
    /// </param>
    /// <returns>What happened.</returns>
    /// <remarks>
    /// <para>
    /// The overload the suite drives. It is the same body: the only things a
    /// test replaces are the ones that need an installed Velopack layout,
    /// somebody else's executable, and a human at the screen.
    /// </para>
    /// <para>
    /// ⚠️ <b>The client set is one of those things, added 2026-09-24.</b> It
    /// defaults to every client, and the hook itself never passes one. <i>Since
    /// 2026-10-03 a missing client is RegisterAI's answer and the fake gives it, so
    /// the set only narrows which clients a pass is about.</i>
    /// </para>
    /// </remarks>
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
        IReadOnlyList<RegistrationClient>? clients = null,
        InstallerSettings? settings = null,
        Func<RegistrationIntent, string, string>? toastActivator = null,
        string? standardRoot = null,
        Func<RegistrationIntent, string, string>? linkScheme = null,
        TimeSpan? passWait = null)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(userPath);
        ArgumentNullException.ThrowIfNull(tasks);

        // What the hook has spent of Velopack's limit, which the uninstall's registration
        // is given the rest of (174). The process's start before this is in the margin.
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var who = clients ?? RegistrationClient.All;

        // ⚠️ A SHIPPING COPY OUTSIDE THE STANDARD FOLDER SETS NOTHING UP -- 21, 2026-10-10,
        // the maintainer's words verbatim: "21 refusing installing into a non-standard folder
        // so the project specific setups always resolve on every dev's pc.", and of the way to
        // do it the same day, "that proposal sounds go". Velopack's Setup takes --installto and
        // a failing hook undoes nothing, so this is where the refusal is: no client entry, no
        // task, no PATH entry, no toast activator, and on an uninstall nothing of the standard
        // install's, its data root and the clients above all.
        // The image is judged once, and every step of the hook reads that one judgement.
        var located = (await RegistrationTarget.ResolveAsync(imagePath).ConfigureAwait(false)).Target;

        if (located is not null
            && StandardLocation.Judge(appId, located.InstallRoot, standardRoot ?? StandardLocation.InstallRoot) is { } notSetUp)
        {
            return await NotSetUpAsync(intent, notSetUp, located, paths, userPath, tasks, appId).ConfigureAwait(false);
        }

        RegistrationPassLock? held = null;

        try
        {
            IReadOnlyList<ClientRegistration> passes = [];
            DataRootDisposalReport? disposal = null;
            UserPathReport? pathEntry = null;
            SignInTaskReport? signIn = null;

            // The log's own scope, closed before anything is deleted: the file is
            // inside the data root, and a handle this process still holds would
            // be the one node a removal could not remove.
            using (var log = ProcessLog.Create(paths, LogLevel.Information))
            {
                var logger = log.Factory.CreateLogger("BrowserAI.Registration");

                RegistrationHookLog.HookRunning(logger, intent, version, imagePath ?? "<unknown>");

                // THE MARKER OF AN UNINSTALL UNDER WAY, since 2026-12-21. Written before the
                // background is asked to stop, so that neither it nor a background started
                // while this hook runs sets up again what the lines below take out; an install
                // takes it away first, so that an install over an uninstall that stopped part
                // of the way follows the settings again.
                if (located is not null)
                {
                    await MarkAsync(intent, located.InstallRoot, logger).ConfigureAwait(false);
                }

                // ⚠️ THE BACKGROUND STOPS FIRST, AND THROUGH ITS PIPE -- 2026-10-08, S a.
                // An uninstall asks a running background to close every session and
                // end, never through the task's End, which would end every browser
                // with no clean close, and waits for it within its bound before the
                // task, the registrations and the PATH entry go.
                if (intent is RegistrationIntent.Uninstall && located is not null)
                {
                    var pipe = BackgroundPipe.NameFor(located.InstallRoot, paths.RootAppDir);
                    var (_, detail) = await BackgroundStop.AskAndWaitAsync(pipe, BackgroundRecord.PathFor(paths.RootAppDir, pipe), BackgroundStop.Bound).ConfigureAwait(false);

                    RegistrationHookLog.BackgroundStopped(logger, detail);
                }

                // ⚠️ ONE PASS AT A TIME ACROSS PROCESSES -- 2026-12-25. A background of this
                // install can be running its own pass now: Setup over an install that is there
                // leaves that install's logon task in the scheduler, and an uninstall goes on
                // when the background did not end within its bound or could not be asked. After
                // the stop, which a background's pass must be free to end inside, and until the
                // last step but the data root's question. The update hook takes it since
                // 2026-12-26, although it registers nothing: a client that starts its server
                // while the update is applied starts the background, and a pass beside this hook
                // would be ended with it once the hook has returned.
                if (located is not null)
                {
                    var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);
                    var wait = passWait ?? intent switch
                    {
                        RegistrationIntent.Install => RegistrationBudget.InstallPassWait,
                        RegistrationIntent.Update => RegistrationBudget.UpdatePassWaitAfter(elapsed),
                        _ => RegistrationBudget.UninstallPassWaitAfter(elapsed),
                    };

#pragma warning disable CA2000 // The finally below awaits its disposal, which the rule's dataflow does not follow into an await.
                    held = await RegistrationPassLock.TakeAsync(intent, located.InstallRoot, paths.RootAppDir, wait, logger).ConfigureAwait(false);
#pragma warning restore CA2000

                    // Each hook does its work all the same. Velopack ends every process of the
                    // install once this one has returned, the pass that was waited for and its
                    // RegisterAI among them, so what this hook leaves to it nobody does: a
                    // silent install starts no BrowserAI after its hook. Corrected 2026-12-26
                    // (previously an install that did not get the lock registered nothing).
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
                }

                // ⚠️ EVERY CLIENT, AND ONE ANSWER EACH -- 2026-09-24, Q258 step 2.
                // Each carries its own ownership read, so a foreign entry in one
                // client's configuration refuses that client and says nothing
                // about the other. Since 2026-10-03 the pass is one run of
                // RegisterAI for all of them, bounded as a whole, and
                // McpRegistrar.Apply still never throws.
                // ⚠️ THE INSTALLER'S SETTINGS, AS ARGUMENTS -- 2026-10-08. A running
                // BrowserAI reads no BROWSERAI_ variable, so the data root the
                // installer named travels in the registration's own arguments, and
                // the relay a client starts finds the background for that root.
                var installed = settings ?? InstallerSettings.None;

                // ⚠️ THE UPDATE HOOK REGISTERS NOTHING -- 174, 2026-11-18, the maintainer's words
                // verbatim: "174 rec - also explain to me why velopack even has this limit and
                // cehck if we cannot disable or increase that limit". Velopack kills this hook at
                // 15 s and offers no way to change that, and a slow client could take the whole
                // run past it, cutting off every step below. Every start of the background makes
                // the clients' entries follow BrowserAI's settings with RegisterAI's own budget,
                // the first start after an update included (SettingsFollower); corrected
                // 2026-12-21 (previously "The background's first start after the update runs the
                // pass with RegisterAI's own budget and writes the record
                // (AfterUpdateRegistration)"). The install and the uninstall keep theirs here,
                // each with a budget sized against Velopack's limit for that hook, the
                // uninstall's by what the background's stop above has left of it.
                // THE INSTALL FOLLOWS THE SETTINGS, since 2026-12-21 (229): it registers the
                // clients they switch on, with the approval they ask for, and leaves a client
                // switched off to the background's first start, which removes an entry of ours
                // there. A start reads every client first and writes only on a difference; this
                // hook has Velopack's 30 s, so it registers in one run and reads nothing first,
                // and the start after it repairs what this run could not finish. The uninstall
                // takes every entry of ours out whatever the settings say, and keeps the settings.
                if (intent is RegistrationIntent.Install)
                {
                    // The settings are read after the wait for another pass, whether it ended or
                    // not, so what a person switched meanwhile is what is followed.
                    var budget = RegistrationBudget.ForInstallAfter(held?.Waited ?? TimeSpan.Zero);

                    passes = await RegisterFollowingTheSettingsAsync(who, imagePath, tool, paths.RootAppDir, installed, budget, logger).ConfigureAwait(false);

                    await WriteRecordAsync(paths.RootAppDir, passes, intent, version, logger).ConfigureAwait(false);
                }
                else if (intent is RegistrationIntent.Uninstall)
                {
                    var budget = RegistrationBudget.ForUninstallAfter(System.Diagnostics.Stopwatch.GetElapsedTime(started));

                    passes = await McpRegistrar.ApplyAsync(who, intent, imagePath, tool, logger, commandArguments: installed.RelayArguments, budget: budget).ConfigureAwait(false);

                    await WriteRecordAsync(paths.RootAppDir, passes, intent, version, logger).ConfigureAwait(false);
                }

                // ⚠️ THE INSTALL'S FOLDER ON THE USER'S PATH -- Q294 b, 2026-09-24. A
                // Codex project entry names `BrowserAI.exe --mcp` alone (since
                // 2026-10-08, previously `BrowserAI.Server.exe`), because
                // Codex expands no variable in a command, and Codex finds it through
                // the PATH it hands the server. The install and update hooks put this
                // install's own `current\` there and the uninstall hook takes exactly
                // that entry off; another install root's entry is never touched. After
                // the record, so a failure here cannot cost the registration its
                // account; before the data root's question, which is the one step that
                // may wait for a human. Added 2026-12-25 by addition: BrowserAI writes no
                // project file any more (235), and this stays for the ones people have.
                pathEntry = ChangeThePath(intent, located, userPath, logger);

                // ⚠️ THE PER-USER LOGON TASK -- Q282 a, 2026-09-25. The install and
                // update hooks register one task per install root, named for the
                // pack id and the root, and the uninstall hook removes it. After the
                // PATH for the same reason the PATH is after the record: a failure
                // here costs this step its own sentence and nothing before it, and
                // SignInTask.Apply never throws.
                signIn = located is not null
                    ? await SignInTask.ApplyAsync(intent, located, appId, tasks, logger, SignInTask.ArgumentsFor(installed.DataRoot, installed.UpdateSource, installed.Homes)).ConfigureAwait(false)
                    : null;

                // ⚠️ THE TOASTS' ACTIVATOR -- T, decided 2026-10-08. A click on one of
                // BrowserAI's toasts reaches a COM class registered under the user's own
                // classes for this install's application id, which the install and
                // update hooks register and the uninstall hook removes. It never fails
                // a hook: a toast with no activator shows and opens nothing.
                if (located is not null && toastActivator is not null)
                {
                    var activator = toastActivator(intent, located.InstallRoot);
                    RegistrationHookLog.ToastActivator(logger, activator);
                }

                // ⚠️ THE FOLDER LINKS' SCHEME -- 55 a and 72 a, decided 2026-10-11. A folder
                // link on the dashboard reaches the command registered under the user's own
                // classes for this pack's scheme, which the install and update hooks register
                // and the uninstall hook removes. It never fails a hook: a link with no
                // command opens nothing, and the page still shows each folder's path.
                if (located is not null && linkScheme is not null)
                {
                    var scheme = linkScheme(intent, located.InstallRoot);
                    RegistrationHookLog.LinkScheme(logger, scheme);
                }

                // ⚠️ LAST, AND ONLY ON AN UNINSTALL. It is the only part of a
                // hook that may wait for a human, so everything an uninstall must
                // not skip is already on disk above it: a hook killed at its
                // 60-second budget for want of an answer has still unregistered
                // the client and still written its record, and the data root is
                // kept by the same default every other unanswered case takes.
                if (intent is RegistrationIntent.Uninstall)
                {
                    // Let go before the question, which may wait for a person: the marker keeps
                    // every pass after this one from adding an entry.
                    if (held is not null)
                    {
                        await held.DisposeAsync().ConfigureAwait(false);
                    }

                    disposal = await DataRootDisposal.ChooseAsync(paths, silent, ask ?? (_ => Task.FromResult(false)), logger).ConfigureAwait(false);
                }
                else if (located is not null)
                {
                    // THE LAST THING INSIDE THE LOCK: a background that takes the lock after this
                    // reads it, and starts no RegisterAI while Velopack ends every process of the
                    // install (HookEnd). Every step above answers and none throws.
                    await HookEnd.SayAsync(located.InstallRoot, logger).ConfigureAwait(false);
                }
            }

            return new HookOutcome(passes, disposal is null ? null : await DataRootDisposal.RemoveAsync(disposal).ConfigureAwait(false), pathEntry, signIn);
        }
#pragma warning disable CA1031 // The outermost boundary of a fast-exit callback. Nothing may escape into the installer, including a failure to open a log.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            // The log itself could not be opened, so there is nowhere to say
            // this. The record is the only remaining channel and it is tried
            // anyway -- a silent install is the one outcome this whole mechanism
            // exists to prevent.
            //
            // ⚠️ THE SAME SENTENCE FOR EVERY CLIENT, and that is honest rather
            // than lazy: this path is reached before any client was asked, so
            // nothing is known about any of them individually.
            var failed = who
                .Select(client => new ClientRegistration(
                    client.Key,
                    client.DisplayName,
                    new RegistrationReport(
                        RegistrationStatus.Failed,
                        $"The registration hook could not even open its log: {failure.Message}. BrowserAI may be installed and unregistered with {client.DisplayName}.",
                        null,
                        imagePath)))
                .ToList();

            await TryWriteWithoutALoggerAsync(paths.RootAppDir, failed, intent, version).ConfigureAwait(false);

            if (located is not null && intent is not RegistrationIntent.Uninstall)
            {
                await HookEnd.SayAsync(located.InstallRoot, logger: null).ConfigureAwait(false);
            }

            // The data root is KEPT on this path and nothing is asked. A hook
            // that could not open a log is a hook that cannot report what it
            // deleted, and an unreportable deletion of somebody's browsers is the
            // one outcome that must not be reachable.
            return new HookOutcome(failed, null);
        }
        finally
        {
            if (held is not null)
            {
                await held.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// A hook in a shipping copy outside the standard folder: nothing is set up, and what an
    /// older build of the same copy set up of its own is taken off.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Nothing is written into the data root</b>, neither this hook's log nor the
    /// registration record: the shipping install's data root is the standard install's
    /// (<see cref="StandardLocation.DataRootFor"/>), and an uninstall of a copy that never
    /// held it must not touch it. The installer's own log carries what happened, through
    /// <c>VelopackStartup.Mirror</c>.
    /// </para>
    /// <para>
    /// <b>No client is asked, and the toasts' activator is left alone</b>: an entry named
    /// <c>browserai</c> is the standard install's as much as this copy's, and the activator is
    /// registered for the pack id, which the two share. What is this copy's alone is taken
    /// off on every hook: its own folder on the user's PATH and its own task, which only a
    /// build of before 2026-10-10 installed into the same folder can have put there, so that
    /// the bare <c>BrowserAI.exe</c> a project's entry names never finds this copy. An
    /// uninstall asks this copy's own background to stop first, for the same reason.
    /// </para>
    /// </remarks>
    /// <param name="intent">Which hook is running.</param>
    /// <param name="notSetUp">Why nothing is set up.</param>
    /// <param name="target">The copy.</param>
    /// <param name="paths">The data root, read and never written: the background's record is under it.</param>
    /// <param name="userPath">Where the user's PATH is.</param>
    /// <param name="tasks">The task scheduler.</param>
    /// <param name="appId">The pack id the task is named for.</param>
    /// <returns>What happened.</returns>
    private static async Task<HookOutcome> NotSetUpAsync(
        RegistrationIntent intent,
        StandardLocationRefusal notSetUp,
        RegistrationTarget target,
        IAppPaths paths,
        IUserPathStore userPath,
        ILogonTasks tasks,
        string? appId)
    {
        var logger = NullLogger.Instance;

        try
        {
            if (intent is RegistrationIntent.Uninstall)
            {
                var pipe = BackgroundPipe.NameFor(target.InstallRoot, paths.RootAppDir);
                _ = await BackgroundStop.AskAndWaitAsync(pipe, BackgroundRecord.PathFor(paths.RootAppDir, pipe), BackgroundStop.Bound).ConfigureAwait(false);
            }

            var pathEntry = ChangeThePath(RegistrationIntent.Uninstall, target, userPath, logger);
            var signIn = await SignInTask.ApplyAsync(RegistrationIntent.Uninstall, target, appId, tasks, logger).ConfigureAwait(false);

            return new HookOutcome([], null, pathEntry, signIn, notSetUp);
        }
#pragma warning disable CA1031 // The same boundary as the hook's own: nothing escapes into the installer.
        catch (Exception)
#pragma warning restore CA1031
        {
            return new HookOutcome([], null, NotSetUp: notSetUp);
        }
    }

    /// <summary>Puts this install's folder on the user's PATH, or takes it off.</summary>
    /// <param name="intent">Which hook is asking.</param>
    /// <param name="target">The install the running image is, which decides the folder, or <see langword="null"/> when it is none.</param>
    /// <param name="userPath">Where the PATH is.</param>
    /// <param name="logger">Where the change is reported.</param>
    /// <returns>What happened, or <see langword="null"/> when the image is not an install.</returns>
    private static UserPathReport? ChangeThePath(RegistrationIntent intent, RegistrationTarget? target, IUserPathStore userPath, ILogger logger)
    {
        // The same refusal the registration took: an image that is not an install
        // has no folder of its own to put anywhere, and it said why already.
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
    /// The install's registration: the clients the settings switch on, with the approval they
    /// ask for, in one run with the install's budget.
    /// </summary>
    /// <param name="who">The clients.</param>
    /// <param name="imagePath">The running image.</param>
    /// <param name="tool">RegisterAI.</param>
    /// <param name="dataRoot">The data root, where the settings are.</param>
    /// <param name="installed">What the installer named.</param>
    /// <param name="budget">What the run may take: the install's, less what the hook waited for another pass.</param>
    /// <param name="logger">Where the pass reports.</param>
    /// <returns>One pass per client, in the order given.</returns>
    private static async Task<IReadOnlyList<ClientRegistration>> RegisterFollowingTheSettingsAsync(
        IReadOnlyList<RegistrationClient> who,
        string? imagePath,
        IRegisterAi tool,
        string dataRoot,
        InstallerSettings installed,
        RegistrationBudget budget,
        ILogger logger)
    {
        var reading = await RegistrationSettingsFile.In(dataRoot).ReadAsync().ConfigureAwait(false);

        if (reading.Settings is not { } settings)
        {
            var why = reading.Unreadable ?? "BrowserAI's settings could not be read.";

            RegistrationLog.SettingsUnreadable(logger, RegistrationIntent.Install, why);
            return [.. who.Select(client => new ClientRegistration(client.Key, client.DisplayName, new RegistrationReport(RegistrationStatus.Refused, why, null, imagePath)))];
        }

        var on = who.Where(settings.IsSetUpIn).ToList();
        var passes = await McpRegistrar.ApplyAsync(on, RegistrationIntent.Install, imagePath, tool, logger, commandArguments: installed.RelayArguments, budget: budget, toolApproval: settings.ApprovalWord).ConfigureAwait(false);

        return
        [
            .. who.Select(client => passes.FirstOrDefault(pass => string.Equals(pass.Key, client.Key, StringComparison.Ordinal))
                ?? new ClientRegistration(
                    client.Key,
                    client.DisplayName,
                    new RegistrationReport(
                        RegistrationStatus.NothingToUnregister,
                        $"BrowserAI is switched off for {client.DisplayName}, so the install did not set it up there; BrowserAI's first start removes an entry of its own there.",
                        null,
                        null))),
        ];
    }

    /// <summary>Writes or takes away the marker of an uninstall under way, and never throws.</summary>
    /// <param name="intent">Which hook is running: an uninstall writes it, an install takes it away.</param>
    /// <param name="installRoot">The install root.</param>
    /// <param name="logger">Where a failure is said.</param>
    /// <returns>The write or the removal.</returns>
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

    /// <summary>Writes the record of a pass into the data root, and says so in the log.</summary>
    /// <param name="root">The data root.</param>
    /// <param name="passes">One pass per client.</param>
    /// <param name="intent">Which hook, or which start or setting, ran the pass.</param>
    /// <param name="version">The version that ran it.</param>
    /// <param name="logger">Where the outcome is said.</param>
    /// <param name="notKept">The approvals a client did not keep, which a start reads back, or <see langword="null"/> for none.</param>
    /// <returns>The write. Never throws: a record that cannot be written is a line in the log.</returns>
    /// <remarks>
    /// <b>Internal since 2026-11-18</b>, the maintainer's 174: the background's first start
    /// after an update writes the record the update hook wrote until that day. <i>Corrected
    /// 2026-12-21 (previously "(<c>AfterUpdateRegistration</c>)")</i>: since that day every
    /// start of the background and every change of a setting on the page writes it, through
    /// <see cref="SettingsRegistration"/>, when it ran RegisterAI to change something.
    /// </remarks>
    internal static async Task WriteRecordAsync(string root, IReadOnlyList<ClientRegistration> passes, RegistrationIntent intent, string version, ILogger logger, IReadOnlyList<ApprovalNotKept>? notKept = null)
    {
        var path = RegistrationRecord.PathFor(root);

        try
        {
            _ = await RegistrationRecord.WriteAsync(root, passes, intent, version, DateTimeOffset.Now, notKept).ConfigureAwait(false);

            foreach (var pass in passes)
            {
                RegistrationLog.RecordWritten(logger, path, pass.Key, pass.Report.Status);
            }
        }
#pragma warning disable CA1031 // A record that cannot be written must not turn an otherwise successful registration into a failed install.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            RegistrationLog.RecordNotWritten(logger, path, failure);
        }
    }

    private static async Task TryWriteWithoutALoggerAsync(string root, IReadOnlyList<ClientRegistration> passes, RegistrationIntent intent, string version)
    {
        try
        {
            _ = await RegistrationRecord.WriteAsync(root, passes, intent, version, DateTimeOffset.Now).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Last resort. If this fails too there is nothing left that could report it, and an installer must still succeed.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}

/// <summary>Source-generated log messages for the hook itself.</summary>
internal static partial class RegistrationHookLog
{
    /// <summary>
    /// The first line a hook writes, and often the only evidence that a hook ran
    /// at all.
    /// </summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="intent">Which hook.</param>
    /// <param name="version">The version Velopack passed.</param>
    /// <param name="imagePath">The image the hook is running as, which is what gets registered.</param>
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "Velopack's {Intent} hook is running for BrowserAI {Version}, as {ImagePath}.")]
    public static partial void HookRunning(ILogger logger, RegistrationIntent intent, string version, string imagePath);

    /// <summary>What became of the install's folder on the user's PATH.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="detail">The sentence.</param>
    /// <remarks>
    /// <i>Corrected 2026-10-10, the texts polish, page #176 (previously "User PATH: {Change}.
    /// {Detail}", with the member's name, <c>Added</c> or <c>AlreadyThere</c>, before a
    /// sentence that already says it)</i>.
    /// </remarks>
    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Information,
        Message = "User PATH: {Detail}")]
    public static partial void PathChanged(ILogger logger, string detail);

    /// <summary>What asking the background to stop came to, at an uninstall.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="detail">What happened, as a sentence a person reads.</param>
    /// <remarks>
    /// <b>The sentence alone since 2026-10-10</b>, round 2 of the texts review, #168
    /// (previously "Background stop: {Outcome}. {Detail}", which put the outcome's .NET
    /// name, <c>NoneRunning</c> or <c>NotWaitedFor</c>, in front of a sentence that
    /// already says it in words). Written to the process log only.
    /// </remarks>
    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Background stop: {Detail}")]
    public static partial void BackgroundStopped(ILogger logger, string detail);

    /// <summary>What the hook did to the toasts' activator.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="detail">
    /// A sentence for the process log, the one place it is written. <i>Corrected
    /// 2026-10-10, round 2 of the texts review, first page 142 (previously "A sentence for
    /// the installer's log.")</i>: the installer's log carries no activator line.
    /// </param>
    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "Toast activator: {Detail}")]
    public static partial void ToastActivator(ILogger logger, string detail);

    /// <summary>What the hook did with the scheme of the dashboard's folder links.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="detail">The step's sentence, <see cref="LinkSchemeStep.Apply"/>'s.</param>
    [LoggerMessage(EventId = 5, Level = LogLevel.Information, Message = "Folder links: {Detail}")]
    public static partial void LinkScheme(ILogger logger, string detail);

    /// <summary>The marker of an uninstall under way could not be written or taken away.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="marker">The marker's path.</param>
    /// <param name="failure">Why.</param>
    [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "The marker of an uninstall at {Marker} could not be written or taken away.")]
    public static partial void MarkerNotChanged(ILogger logger, string marker, Exception failure);

    /// <summary>The file that says when a hook ended could not be written.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="path">The file's path.</param>
    /// <param name="failure">Why.</param>
    [LoggerMessage(EventId = 7, Level = LogLevel.Warning, Message = "The file at {Path} that says when this hook ended could not be written, so a BrowserAI that starts in the next seconds does not wait for the installer to be done with it.")]
    public static partial void EndNotSaid(ILogger logger, string path, Exception failure);
}
