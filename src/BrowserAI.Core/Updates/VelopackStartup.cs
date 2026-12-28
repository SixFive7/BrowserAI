// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using BrowserAI.Registration;
using Microsoft.Extensions.Logging;
using Velopack;
using Velopack.Locators;
using Velopack.Logging;

namespace BrowserAI.Updates;

/// <summary>
/// The first thing this process does, and the one place
/// <see cref="VelopackApp"/> is built.
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ <b><see cref="VelopackApp.SetAutoApplyOnStartup"/> is called with
/// <see langword="false"/>, and it is mandatory.</b> The default is
/// <see langword="true"/>: on finding a staged package, <c>Run()</c> applies it,
/// <c>exit(0)</c>s and relaunches -- <b>detached, with no inherited stdio</b>. An
/// MCP client would see its server exit at handshake time and its pipes die,
/// which is indistinguishable from a crash. A shipped product examined for this
/// project never calls it and runs the default; that is survivable for the
/// foreground tray app it is, and fatal for a stdio child.
/// </para>
/// <para>
/// <b>It runs before anything else, including logging, and that ordering is
/// forced.</b> This call is also what handles the installer's own hook
/// invocations -- <c>--veloapp-install</c> and friends, which are fast-exit
/// callbacks with 15-60 s timeouts -- so anything that runs first runs inside
/// every hook as well. A logger is attached and not constructed here for the
/// same reason: the bridge is a delegate over an <see cref="ILogger"/> the
/// caller already owns.
/// </para>
/// <para>
/// <b>One <see cref="VelopackApp.SetLogger"/> call is enough at 1.2.0.</b> The
/// landmine list this product was built against required two registrations, one
/// for the runtime <c>UpdateManager</c> and one for the startup hooks; that was
/// fixed upstream and a single registration now reaches the installer, the
/// hooks, <c>UpdateManager</c> and the bridged Rust output
/// ([kb](../../../internals/kb/packaging/velopack.md#8-ivelopacklogger-needs-two-registrations)).
/// </para>
/// <para>
/// <b>Three hooks do one job, and it is the charter's founding promise.</b>
/// <c>--veloapp-install</c> and <c>--veloapp-updated</c> register BrowserAI with
/// the MCP client and <c>--veloapp-uninstall</c> removes it, through
/// <see cref="Registration.HookRegistration"/> -- the charter's
/// <i>"registered once at system or user scope, available in every repository,
/// with no per-repo files"</i>
/// ([DECISIONS](../../../internals/DECISIONS.md#locking-logging-versioning-and-registration)). Before
/// 2026-08-16 every hook here existed only to log, and what shipped was an
/// installed, self-updating, self-sweeping binary that no client was configured
/// to talk to.
/// </para>
/// <para>
/// ⚠️ <b>THE HOOKS RUN IN THE CONFIGURATION APP AND NOT IN THE SERVER, since
/// 2026-09-15.</b> Velopack invokes all four on <c>--mainExe</c> and on nothing
/// else, and the main exe is <c>BrowserAI.exe</c>, which is now the
/// configuration app. So the server called <c>RunWithoutLifecycleHooks</c>
/// and the app called <c>RunAndServeLifecycleHooks</c>. They were two
/// methods and not a flag because the difference was a <i>capability</i>: a
/// binary that registers no callbacks cannot serve a hook even if somebody
/// passes it one by hand.
/// </para>
/// <para>
/// ⚠️ <b>ONE CALL AGAIN SINCE 2026-10-08, D7 a, the maintainer's words verbatim:
/// <i>"d7 a"</i></b> (previously the two calls above). There is one executable,
/// it is the main exe, and its one <c>Main</c> calls
/// <see cref="RunAndServeLifecycleHooksAsync"/> first, whatever its arguments; a hook
/// argument is Velopack's and is served before any mode is chosen.
/// <c>RunWithoutLifecycleHooks</c> is deleted, because nothing calls it.
/// </para>
/// <para>
/// <b><c>VelopackApp.Run()</c> is called in both cases</b>, and that is not
/// symmetry for its own sake: it is the call that carries
/// <c>SetAutoApplyOnStartup(false)</c>, and the server is the binary that would
/// be destroyed by the default.
/// </para>
/// <para>
/// <b>Corrected 2026-08-16 (previously "No hook does any work. They exist to
/// log").</b> That was true and is not any more. The reason it was true survives
/// unchanged and still binds: the logon scheduled task
/// [is dropped](../../../internals/kb/windows/detection.md#the-logon-sweep-task), and a hook that
/// left a <i>helper running</i> under the install root would be killed by
/// <c>force_stop_package</c> immediately afterwards anyway -- it runs after every
/// hook returns. Registration is not that shape: it starts one short-lived
/// process that lives outside the install root, waits for it, and returns.
/// </para>
/// <para>
/// <b>What a hook may cost.</b> These are fast-exit callbacks with real
/// timeouts -- <c>--veloapp-install</c> 30 s, <c>--veloapp-updated</c> 15 s,
/// <c>--veloapp-uninstall</c> 60 s
/// ([kb](../../../internals/kb/packaging/velopack.md#nativeaot-hooks-and-vpk-output)) -- and
/// anything slow or interactive in one is a broken install. The registration
/// is one run of RegisterAI for every app it knows, bounded for the whole run, and it can
/// neither prompt nor block: see <see cref="Registration.McpRegistrar"/>.
/// <i>Corrected 2026-10-03 (previously "The registration call is measured at 613-645
/// ms with a 10 s budget of its own"), which described one client's own command,
/// run by BrowserAI.</i> ⚠️ <i>Corrected 2026-11-18 (previously "bounded at
/// <c>McpRegistrar.ToolTimeout</c> for the whole run" in every hook)</i>, the maintainer's
/// 174: each hook's budget is sized against Velopack's limit for it
/// (<see cref="Registration.RegistrationBudget"/>), and <c>--veloapp-updated</c> runs no
/// registration at all, because Velopack kills it at 15 s and offers no way to change that;
/// every start of the background makes each client's entry follow BrowserAI's settings, the
/// start after the update included (<see cref="Registration.SettingsRegistration"/>).
/// <i>Corrected 2026-12-21 (previously "the background's first start after the update runs the
/// pass (<c>AfterUpdateRegistration</c>)"), the maintainer's 229 of 2026-12-15.</i>
/// </para>
/// <para>
/// <b><c>OnBeforeUpdate</c> deliberately registers nothing.</b> It runs as the
/// <i>outgoing</i> version, whose <c>current\</c> is about to be replaced; the
/// incoming one's <c>--veloapp-updated</c> is the hook that owns the question,
/// and having both act would be two passes racing over one entry.
/// </para>
/// </remarks>
internal static class VelopackStartup
{
    /// <summary>
    /// Runs Velopack's startup handling and serves the four lifecycle hooks.
    /// Call this before anything else in the configuration app's <c>Main</c>.
    /// </summary>
    /// <param name="args">The process arguments.</param>
    /// <param name="log">Where Velopack's own output goes.</param>
    /// <returns>The startup, which for a hook never completes: the process exits once the hook's work is done.</returns>
    /// <remarks>
    /// <para>
    /// The lifecycle hooks below take no injected seam. They are served only
    /// inside a real installed process -- every test host reaches
    /// <see cref="Registration.HookRegistration"/> directly, which is why that
    /// type carries the overload that takes an image path and a command seam.
    /// </para>
    /// <para>
    /// ⚠️ <b>A HOOK'S WORK RUNS AFTER <c>Run()</c> RETURNS, since 2026-10-11</b>, the
    /// maintainer's decision 54, in his words verbatim: <i>"Never block a worker
    /// anywhere."</i> Velopack calls a fast callback synchronously and then exits the
    /// process through its locator's <see cref="IProcessImpl.Exit"/>
    /// (<c>VelopackApp.Run</c> at 1.2.161, read in its source), so a hook whose work is
    /// asynchronous could only have been waited for inside the callback. For a hook's
    /// arguments the locator is now the platform's own, built with a process seam whose
    /// exit is held: the callback records which hook was called, <c>Run()</c> returns, the
    /// work is awaited, and the process then exits with the code Velopack asked for, or the
    /// hook's own (<see cref="ExitCodeFor"/>). <i>Previously the callback did the work and
    /// exited with <see cref="Environment.Exit"/> itself when the hook had a code of its own.</i>
    /// </para>
    /// <para>
    /// <b>What a reader of Velopack's log sees changed with it</b>: Velopack writes
    /// <i>Completed hook, exiting...</i> when the callback returns, so the hook's own lines
    /// now follow that one. Setup reads the exit code and the hook's time, and both are
    /// what they were: the work runs in the same process, inside the same timeout.
    /// </para>
    /// </remarks>
    public static async Task RunAndServeLifecycleHooksAsync(string[] args, Action<VelopackLogLevel, string, Exception?> log)
    {
        ArgumentNullException.ThrowIfNull(log);

        Served? served = null;

        var velopack = Common(args, log)

            // ⚠️ THE THREE THAT DO WORK. A callback records which hook it is, and the work
            // runs once Run() has returned, for the reason the remarks give. Its records
            // are on disk before the process exits, and what it says to the installer's
            // log goes through Velopack's own logger, which writes the file (2026-10-10).
            //
            // ⚠️ And an install that set nothing up exits with a code of its own, since
            // 2026-10-10 (the maintainer's 21): Setup records it as the hook's failure, which
            // is the one thing of a hook's that reaches Setup's own log.
            .OnAfterInstallFastCallback(version => served = new(RegistrationIntent.Install, Describe(version)))
            .OnAfterUpdateFastCallback(version => served = new(RegistrationIntent.Update, Describe(version)))
            .OnBeforeUninstallFastCallback(version => served = new(RegistrationIntent.Uninstall, Describe(version)))

            .OnBeforeUpdateFastCallback(version => log(VelopackLogLevel.Information, $"BrowserAI {version} is being replaced.", null));

        if (!IsHookCall(args))
        {
            velopack.Run();
            return;
        }

        var logger = new DelegateVelopackLogger(log);
        var exit = new HeldExit(logger);

        velopack.SetLocator(VelopackLocator.CreateDefaultForPlatform(exit, logger)).Run();

        var code = exit.Asked ?? 0;

        if (served is { } hook)
        {
            try
            {
                var outcome = await RegisterAsync(hook.Intent, hook.Version, ThroughVelopacksLog(log)).ConfigureAwait(false);
                code = ExitCodeFor(hook.Intent, outcome) ?? code;
            }
#pragma warning disable CA1031 // What Velopack does with a callback that throws, which this work did inside its callback until 2026-10-11: a line in its log and the exit code -1.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                ThroughVelopacksLog(log)(VelopackLogLevel.Error, $"Error occurred executing user defined Velopack hook. ({args[0]})", failure);
                code = -1;
            }
        }

        // Environment.Exit is what Velopack's own handler does, with 0, once the callback
        // returns; measured on 2026-10-10 with 5, which Setup read.
        Environment.Exit(code);
    }

    /// <summary>Whether a start is one of Velopack's hook calls, read exactly as <c>VelopackApp.Run</c> reads it.</summary>
    /// <param name="args">The process arguments.</param>
    /// <returns>Whether <c>Run()</c> will serve a hook and then exit.</returns>
    /// <remarks>
    /// <b>The arguments and the test are Velopack's</b>, at 1.2.161 (<c>VelopackApp.Run</c>,
    /// read in its source): a first argument of these eight, in any case, and a version
    /// after it. A start that is not one keeps the default locator and Velopack's own exit.
    /// </remarks>
    internal static bool IsHookCall(string[]? args) =>
        args is { Length: >= 2 } && HookArguments.Contains(args[0], StringComparer.OrdinalIgnoreCase);

    private static readonly string[] HookArguments =
    [
        "--veloapp-install",
        "--veloapp-updated",
        "--veloapp-obsolete",
        "--veloapp-uninstall",
        "--squirrel-install",
        "--squirrel-updated",
        "--squirrel-obsolete",
        "--squirrel-uninstall",
    ];

    /// <summary>
    /// Where a hook's lines for the installer's log go: Velopack's own logger, which
    /// writes the installer's log file and hands each line to the caller's delegate too.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Added 2026-10-10, the texts review's "installer's-log Mirror".</b> Until that
    /// day <see cref="Mirror"/> wrote through the delegate it was given, and the product's
    /// is an in-memory list that only a serving process replays, into its own log; a hook
    /// process exits inside <c>Run()</c>, so not one line reached any log. Read that day
    /// on this machine: Velopack's logs held 60 hooks served for the shipping pack id and
    /// 272 for the suite's, and none of the lines <see cref="Mirror"/> writes.
    /// </para>
    /// <para>
    /// <b>Velopack's logger writes <c>%LOCALAPPDATA%\velopack\velopack_&lt;pack id&gt;.log</c></b>
    /// (<c>WindowsVelopackLocator</c> at 1.2.161, read in its source), the file
    /// <c>Update.exe</c> writes its own lines into, and it hands every line to the logger
    /// <see cref="VelopackApp.SetLogger"/> registered as well. With no locator set, which
    /// is a process Velopack did not start, the line goes to the delegate alone.
    /// </para>
    /// </remarks>
    /// <param name="fallback">The caller's delegate.</param>
    /// <returns>The writer the hook's lines go through.</returns>
    private static Action<VelopackLogLevel, string, Exception?> ThroughVelopacksLog(Action<VelopackLogLevel, string, Exception?> fallback) =>
        (level, message, failure) =>
        {
            if (VelopackLocator.IsCurrentSet)
            {
                VelopackLocator.Current.Log.Log(level, message, failure);
            }
            else
            {
                fallback(level, message, failure);
            }
        };

    /// <summary>
    /// Everything the one entry point configures before its callbacks, which is everything except the
    /// lifecycle callbacks.
    /// </summary>
    private static VelopackApp Common(string[] args, Action<VelopackLogLevel, string, Exception?> log) =>
        VelopackApp.Build()

            // ⚠️ The single most important line in this file. See the remarks.
            .SetAutoApplyOnStartup(false)
            .SetArgs(args ?? [])
            .SetLogger(new DelegateVelopackLogger(log))
            .OnFirstRun(version => log(VelopackLogLevel.Information, $"First run of BrowserAI {version}.", null))
            .OnRestarted(version => log(VelopackLogLevel.Information, $"BrowserAI {version} restarted after an update.", null));

    /// <summary>
    /// The variable Velopack sets on the one start it performs itself: the app
    /// launch at the end of an install.
    /// </summary>
    /// <remarks>
    /// <b>Read out of 1.2.0's own source, not guessed</b>
    /// (<c>constants.rs</c>: <c>HOOK_ENV_FIRSTRUN</c>, and
    /// <c>shared::start_package</c>, which inserts it with the literal value
    /// <c>"true"</c> into a copy of its own environment block). Velopack also
    /// offers <c>OnFirstRun</c>, and that callback is <b>not</b> a substitute:
    /// it runs inside the startup call above, before this process has a log,
    /// and it
    /// does not exit -- so a server started by the installer went on to serve
    /// nobody exactly as if the callback had not been registered.
    /// </remarks>
    public const string FirstRunVariable = "VELOPACK_FIRSTRUN";

    /// <summary>
    /// Whether this process is the post-install start Velopack performs itself.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The value is compared, not merely present.</b> Velopack writes
    /// <c>true</c> and nothing else, and an environment block that carried the
    /// name with some other value would be somebody else's variable -- the safe
    /// reading of which is <i>this is an ordinary start</i>, because the
    /// consequence of <see langword="true"/> is refusing to serve.
    /// </para>
    /// <para>
    /// ⚠️ <b>It is inherited by children.</b> A BrowserAI started by the
    /// installer passes this variable to everything it spawns; nothing it spawns
    /// is a BrowserAI, so that costs nothing today, and a future path that
    /// re-launched this binary from inside itself would have to clear it.
    /// </para>
    /// <para>
    /// ⚠️ <b>One caller since 2026-09-24, the configuration app -- Q276 a.</b>
    /// <i>Previously the server read it too, to exit 0 as <c>Startup[8]</c>.</i>
    /// That branch was deleted: <c>VelopackApp.Run()</c> clears the variable in an
    /// installed process before the server's read, so it never fired on a real
    /// install. The app reads it BEFORE <c>Run()</c>, which is why its read still
    /// answers.
    /// </para>
    /// </remarks>
    /// <returns>Whether the installer started this process.</returns>
    public static bool StartedByTheInstaller() =>
        string.Equals(Environment.GetEnvironmentVariable(FirstRunVariable), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The one sentence Velopack writes at <c>Warn</c> when the locator found no
    /// install, matched by its leading clause.
    /// </summary>
    /// <remarks>
    /// Read out of <c>WindowsVelopackLocator</c>'s own source at 1.2.0: the full
    /// text is <i>"Failed to initialize WindowsVelopackLocator. This could be
    /// because the program is not installed or packaged properly."</i> Only the
    /// leading clause is matched, so an upstream reword of the second sentence
    /// does not silently unhook <see cref="IsRoutineNotInstalledNotice"/> -- and if
    /// upstream rewords the first, the record goes back to <c>Warning</c>, which
    /// is the safe direction.
    /// </remarks>
    public const string NotInstalledNotice = "Failed to initialize WindowsVelopackLocator";

    /// <summary>
    /// Whether a Velopack record is the ordinary <i>this binary was not installed
    /// by Velopack</i> notice and not a genuine locator failure.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Running uninstalled is a supported configuration</b> -- it is what
    /// <c>dotnet run</c>, every test host and CI do -- and a supported
    /// configuration must not warn. Before 2026-08-18 it did, once per process:
    /// a hundred <c>warn:</c> records per saturation run on the stream this
    /// project relies on for diagnosis, all of them saying that nothing was
    /// wrong.
    /// </para>
    /// <para>
    /// <b>The two cases ARE distinguishable from outside Velopack, and this is
    /// how far that goes.</b> 1.2.0 emits this sentence at <c>Warn</c> from
    /// exactly one place -- the <c>AppId is null</c> branch at the end of
    /// <c>WindowsVelopackLocator</c>'s constructor. Its other <c>Warn</c>s
    /// (a legacy <c>app-*</c> directory, a deeply nested <c>current\</c>) and all
    /// of its <c>Error</c>s (no valid manifest beside <c>Update.exe</c>, an
    /// unwritable root with no <c>LocalAppData</c>, a failed <c>Update.exe</c>
    /// copy, a log file that could not be opened) carry different text and are
    /// untouched by this predicate. So a genuinely broken package still warns:
    /// upstream's own message admits it cannot tell <i>not installed</i> from
    /// <i>packaged improperly</i>, but the specific record that distinguishes the
    /// two -- <i>"unable to locate a valid manifest file"</i> -- is a separate
    /// <c>Error</c> that is still reported.
    /// </para>
    /// <para>
    /// <b>Three conditions, each independently safe.</b> The record must be at
    /// <c>Warning</c> exactly, never <c>Error</c>; it must carry this sentence;
    /// and the process must not be an installed one. The last is corroboration
    /// from our own side and not from upstream's text, and it is available
    /// because <c>Program</c> replays these buffered records <i>after</i>
    /// <see cref="InstallLocation"/> can answer.
    /// </para>
    /// </remarks>
    /// <param name="level">The level Velopack logged at.</param>
    /// <param name="message">What Velopack said.</param>
    /// <param name="installed">Whether this process is an installed BrowserAI.</param>
    /// <returns>Whether the record is routine and belongs at <c>Debug</c>.</returns>
    public static bool IsRoutineNotInstalledNotice(VelopackLogLevel level, string? message, bool installed) =>
        level is VelopackLogLevel.Warning
        && !installed
        && message is not null
        && message.Contains(NotInstalledNotice, StringComparison.Ordinal);

    /// <summary>
    /// The version a hook was handed, as the string everything downstream
    /// records.
    /// </summary>
    /// <param name="version">What Velopack passed the callback.</param>
    /// <returns>The full semantic version, or a placeholder.</returns>
    /// <remarks>
    /// <c>ToFullString()</c>, not <c>ToString()</c>, for the same reason
    /// <see cref="InstallLocation.InstalledVersion"/> uses it: the pre-release
    /// suffix is what makes <i>never self-update from a build that is not a
    /// release</i> readable off a version string, and the shorter rendering drops
    /// it.
    /// </remarks>
    private static string Describe(SemanticVersion? version) => version?.ToFullString() ?? "<unknown>";

    /// <summary>
    /// One hook's whole body: register, repair or unregister, and mirror the
    /// answer into Velopack's own log as well as BrowserAI's.
    /// </summary>
    /// <param name="intent">Which hook is running.</param>
    /// <param name="version">The version Velopack passed the callback.</param>
    /// <param name="log">Where the installer's log lines go: in a served hook, Velopack's own logger, which writes the installer's log file.</param>
    /// <remarks>
    /// <b>The answer goes to two places on purpose.</b>
    /// <see cref="Registration.HookRegistration"/> writes BrowserAI's process log
    /// and the registration record; this line puts the same conclusion into the
    /// installer's own log, which is the file somebody debugging a failed install
    /// opens first and the only one that exists before BrowserAI has ever run.
    /// </remarks>
    /// <returns>What the hook did.</returns>
    public static async Task<HookOutcome> RegisterAsync(RegistrationIntent intent, string version, Action<VelopackLogLevel, string, Exception?> log)
    {
        var outcome = await HookRegistration.RunAsync(intent, version).ConfigureAwait(false);
        Mirror(outcome, intent, version, log);
        return outcome;
    }

    /// <summary>The exit code a hook ends with, when it is not Velopack's own zero.</summary>
    /// <param name="intent">Which hook it was.</param>
    /// <param name="outcome">What it did.</param>
    /// <returns>
    /// <see cref="StandardLocation.RefusedExitCode"/> for an install that set nothing up, and
    /// <see langword="null"/> for everything else.
    /// </returns>
    /// <remarks>
    /// <b>Added 2026-10-10, the maintainer's 21, and the install hook alone.</b> Setup logs a
    /// non-zero code, shows its own box after a non-silent install and exits 0 either way,
    /// measured at 1.2.161. An update or an uninstall of such a copy ends as Velopack expects,
    /// so its apply and its removal go on as they do for any copy.
    /// </remarks>
    internal static int? ExitCodeFor(RegistrationIntent intent, HookOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        return intent is RegistrationIntent.Install && outcome.NotSetUp is not null ? StandardLocation.RefusedExitCode : null;
    }

    /// <summary>
    /// Writes what one hook did into the installer's own log, one line per thing it
    /// changed.
    /// </summary>
    /// <remarks>
    /// <b>Split out of <see cref="RegisterAsync"/> on 2026-09-25</b>, so the suite can hand
    /// it an outcome the real hook produced nowhere near a test: a sign-in task that
    /// could not be registered, which must reach this log as a warning and must not
    /// fail the hook.
    /// </remarks>
    /// <param name="outcome">What the hook did.</param>
    /// <param name="intent">Which hook it was.</param>
    /// <param name="version">The version Velopack passed the callback.</param>
    /// <param name="log">Velopack's logger, which reaches the installer's log file.</param>
    internal static void Mirror(HookOutcome outcome, RegistrationIntent intent, string version, Action<VelopackLogLevel, string, Exception?> log)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(log);

        // ⚠️ A COPY THAT SET NOTHING UP SAYS SO FIRST -- 21, 2026-10-10. The line is the
        // record of why, in the one log a refused copy writes.
        if (outcome.NotSetUp is { } notSetUp)
        {
            log(VelopackLogLevel.Warning, $"BrowserAI {version} -- not set up ({intent}): {notSetUp.Sentence}", null);
        }

        // ⚠️ A HOOK THAT CAN SAY NOTHING ABOUT ANY APP SAYS THAT, since 2026-12-26: with no
        // answer from RegisterAI there is no app to write a line for, and a log without one
        // would read as an install with nothing to report.
        if (outcome.Problem is { } problem)
        {
            log(VelopackLogLevel.Warning, $"BrowserAI {version} -- MCP registration ({intent}): {problem}", null);
        }

        // ⚠️ ONE LINE PER APP SINCE 2026-09-24, and the app is NAMED in
        // each. A hook registers with every app now, and a single line
        // summarising them would put somebody debugging an install in the
        // position of guessing which one the sentence was about.
        foreach (var pass in outcome.Registrations)
        {
            log(
                pass.Report.IsWhatWasAskedFor ? VelopackLogLevel.Information : VelopackLogLevel.Warning,
                // The texts polish, 2026-10-10, page #176 (previously a member's name,
                // "{Status}. " and "{Change}. ", before a detail that already says it).
                $"BrowserAI {version} -- MCP registration with {pass.DisplayName} ({intent}): {pass.Report.Detail}",
                null);
        }

        // ⚠️ AN UPDATE'S REGISTRATION RUNS AFTER THE HOOK -- 174, 2026-11-18. The line says
        // where, so a log with no app's line for an update is not read as one that
        // skipped the apps.
        if (intent is RegistrationIntent.Update && outcome.NotSetUp is null)
        {
            // Corrected 2026-12-21 (previously "left to the background's first start after this
            // update, which runs it with RegisterAI's own budget and writes the record."): every
            // start follows the settings, and writes the record only when it changed an entry.
            log(VelopackLogLevel.Information, $"BrowserAI {version} -- MCP registration ({intent}): left to the background's start after this update, which makes each app's entry follow BrowserAI's settings with RegisterAI's own budget.", null);
        }

        // The install's folder on the user's PATH (Q294 b), in the installer's own
        // log as well, because a Codex project entry that cannot be started is
        // debugged from there first.
        if (outcome.PathEntry is { } pathEntry)
        {
            log(
                pathEntry.Change is UserPathChange.Failed ? VelopackLogLevel.Warning : VelopackLogLevel.Information,
                $"BrowserAI {version} -- user PATH ({intent}): {pathEntry.Detail}",
                null);
        }

        // The per-user logon task (Q282 a), in the installer's own log as well:
        // a registration that failed never fails the hook, so this line is where
        // somebody finds out that the sign-in step will not run.
        if (outcome.SignInTask is { } task)
        {
            log(
                task.Change is Registration.TaskChange.Failed ? VelopackLogLevel.Warning : VelopackLogLevel.Information,
                $"BrowserAI {version} -- sign-in task ({intent}): {task.Detail}",
                null);
        }

        // ⚠️ THE ONE PLACE THE DATA ROOT'S FATE IS RECORDED IN A FILE THAT
        // SURVIVES IT. BrowserAI's own log is inside the directory being decided
        // about, so on a removal it goes with it; the installer's log is outside
        // and is the file somebody opens when they want to know what an uninstall
        // did. Never higher than Information: keeping data is the default and
        // removing it was asked for, so neither is a problem.
        if (outcome.Disposal is { } disposal)
        {
            log(
                disposal.Failures.Count is 0 ? VelopackLogLevel.Information : VelopackLogLevel.Warning,
                $"BrowserAI {version} -- data root ({disposal.DataRoot}): {disposal.Choice}. asked={disposal.Asked} bytes={disposal.Bytes} nodesLeftBehind={disposal.Failures.Count}",
                null);
        }
    }

    /// <summary>
    /// Bridges <see cref="IVelopackLogger"/> onto whatever the host is already
    /// writing to.
    /// </summary>
    /// <param name="write">Where a record goes.</param>
    private sealed class DelegateVelopackLogger(Action<VelopackLogLevel, string, Exception?> write) : IVelopackLogger
    {
        public void Log(VelopackLogLevel logLevel, string? message, Exception? exception) =>
            write(logLevel, message ?? string.Empty, exception);
    }

    /// <summary>Which hook Velopack called, and with which version.</summary>
    /// <param name="Intent">The hook.</param>
    /// <param name="Version">The version, as everything downstream records it.</param>
    private sealed record Served(RegistrationIntent Intent, string Version);

    /// <summary>
    /// The platform's own process seam, with the one exit a hook's <c>Run()</c> asks for
    /// held, so the hook's work is awaited before the process exits.
    /// </summary>
    /// <param name="log">Where the platform's seam writes, as it does for the default locator.</param>
    private sealed class HeldExit(IVelopackLogger log) : IProcessImpl
    {
        private readonly DefaultProcessImpl _process = new(log);

        /// <summary>The exit code Velopack asked for, or <see langword="null"/> while it has asked for none.</summary>
        public int? Asked { get; private set; }

        /// <inheritdoc />
        public string GetCurrentProcessPath() => _process.GetCurrentProcessPath();

        /// <inheritdoc />
        public uint GetCurrentProcessId() => _process.GetCurrentProcessId();

        /// <inheritdoc />
        public void StartProcess(string exePath, IEnumerable<string> args, string? workDir, bool showWindow) =>
            _process.StartProcess(exePath, args, workDir, showWindow);

        /// <inheritdoc />
        public void Exit(int exitCode) => Asked ??= exitCode;
    }
}
