// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using BrowserAI.Registration;
using Velopack;
using Velopack.Locators;
using Velopack.Logging;

namespace BrowserAI.Updates;

/// <summary>
/// The first thing this process does, and the one place <see cref="VelopackApp"/> is built. It also
/// serves the installer's hooks.
/// </summary>
/// <remarks>
/// <para>
/// It runs before everything else, logging included, whatever the arguments: a hook call is a normal
/// start with a hook argument, so whatever ran earlier would run inside every hook, whose time
/// Velopack limits to 15, 30 or 60 seconds.
/// </para>
/// <para>
/// The install hook registers BrowserAI with the AI apps and the uninstall hook takes that back
/// (<see cref="HookRegistration"/>), each within a budget made for its limit
/// (<see cref="RegistrationBudget"/>). The update hook registers nothing, because 15 seconds are too
/// few for it: the background's next start does (<see cref="SettingsRegistration"/>). A hook may
/// leave no program running in the install folder, because the updater ends those after it.
/// </para>
/// </remarks>
internal static class VelopackStartup
{
    /// <summary>
    /// Runs Velopack's startup handling and serves the lifecycle hooks. Call this before anything else.
    /// </summary>
    /// <param name="args">The process arguments.</param>
    /// <param name="log">Where Velopack's own output goes.</param>
    /// <returns>The startup. For a hook it never completes: the process exits once the hook's work is done.</returns>
    /// <remarks>
    /// Velopack calls a hook's callback synchronously and then exits the process, so asynchronous work
    /// would have to be waited for inside the callback. Instead the exit is held (<see cref="HeldExit"/>):
    /// the callback records which hook was called, <c>Run()</c> returns, the work is awaited, and the
    /// process exits then. So a hook's own lines follow Velopack's <i>Completed hook, exiting...</i> in
    /// the installer's log.
    /// </remarks>
    public static async Task RunAndServeLifecycleHooksAsync(string[] args, Action<VelopackLogLevel, string, Exception?> log)
    {
        ArgumentNullException.ThrowIfNull(log);

        Served? served = null;

        var velopack = Common(args, log)

            // These three only record which hook it is. The work runs once Run() has returned.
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
#pragma warning disable CA1031 // What Velopack does with a callback that throws: a line in its log and the exit code -1.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                ThroughVelopacksLog(log)(VelopackLogLevel.Error, $"Error occurred executing user defined Velopack hook. ({args[0]})", failure);
                code = -1;
            }
        }

        // Velopack's own handler ends a hook this way too. Setup reads the code.
        Environment.Exit(code);
    }

    /// <summary>
    /// Whether a start is one of Velopack's hook calls, read exactly as <c>VelopackApp.Run</c> of
    /// Velopack 1.2.161 reads it: a first argument of these eight, in any case, and a version after it.
    /// </summary>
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
    /// Where a hook's lines go: Velopack's own logger, which writes the installer's log file and hands
    /// each line to the caller's delegate too. The delegate alone reaches no log in a hook, because the
    /// process ends before anything replays its lines. It is what is left in a process that Velopack did
    /// not start.
    /// </summary>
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

    /// <summary>Everything configured before the lifecycle callbacks.</summary>
    private static VelopackApp Common(string[] args, Action<VelopackLogLevel, string, Exception?> log) =>
        VelopackApp.Build()

            // Never leave this out. Velopack's default is true: on finding a downloaded package, Run() applies
            // it, exits and starts the program again, detached from its client's pipes. To an AI app that is a
            // server that crashed during the handshake.
            .SetAutoApplyOnStartup(false)
            .SetArgs(args ?? [])
            .SetLogger(new DelegateVelopackLogger(log))
            .OnFirstRun(version => log(VelopackLogLevel.Information, $"First run of BrowserAI {version}.", null))
            .OnRestarted(version => log(VelopackLogLevel.Information, $"BrowserAI {version} restarted after an update.", null));

    /// <summary>
    /// The variable Velopack sets on the one start it makes itself, the program's at the end of an
    /// install. <c>OnFirstRun</c> is no substitute: it is called inside <c>Run()</c>, which goes on
    /// after it.
    /// </summary>
    public const string FirstRunVariable = "VELOPACK_FIRSTRUN";

    /// <summary>
    /// Whether the installer started this process. Ask it before <c>Run()</c>, which clears the
    /// variable in an installed process. Any value but <c>true</c>, the only one Velopack writes, counts
    /// as an ordinary start.
    /// </summary>
    public static bool StartedByTheInstaller() =>
        string.Equals(Environment.GetEnvironmentVariable(FirstRunVariable), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// How the sentence begins that Velopack logs as a warning when it finds no install. Only its
    /// beginning is matched. When Velopack rewords that, the record is a warning again.
    /// </summary>
    public const string NotInstalledNotice = "Failed to initialize WindowsVelopackLocator";

    /// <summary>
    /// Whether a Velopack record only says that this program is not installed. That is a normal way to
    /// run, for a developer and for the tests, so it is no warning.
    /// </summary>
    /// <remarks>
    /// A broken install still warns. Velopack logs its other warnings and all its errors with other
    /// texts, <i>unable to locate a valid manifest file</i> among them.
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

    /// <summary>The version a hook was handed, in full, with any pre-release suffix.</summary>
    private static string Describe(SemanticVersion? version) => version?.ToFullString() ?? "<unknown>";

    /// <summary>
    /// One hook's whole work. What it did goes to BrowserAI's own log and to the installer's, which is
    /// the first one somebody opens after a failed install.
    /// </summary>
    /// <param name="intent">Which hook is running.</param>
    /// <param name="version">The version Velopack passed the callback.</param>
    /// <param name="log">Where the installer's log lines go.</param>
    /// <returns>What the hook did.</returns>
    public static async Task<HookOutcome> RegisterAsync(RegistrationIntent intent, string version, Action<VelopackLogLevel, string, Exception?> log)
    {
        var outcome = await HookRegistration.RunAsync(intent, version).ConfigureAwait(false);
        Mirror(outcome, intent, version, log);
        return outcome;
    }

    /// <summary>
    /// The exit code a hook ends with when it is not Velopack's own: only an install that set nothing up
    /// has one. Setup logs it as the hook's failure. An update and an uninstall of such a copy end as
    /// Velopack expects, so that they go on as for any copy.
    /// </summary>
    internal static int? ExitCodeFor(RegistrationIntent intent, HookOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        return intent is RegistrationIntent.Install && outcome.NotSetUp is not null ? StandardLocation.RefusedExitCode : null;
    }

    /// <summary>Writes what one hook did into the installer's log. Nothing it says can fail the hook.</summary>
    internal static void Mirror(HookOutcome outcome, RegistrationIntent intent, string version, Action<VelopackLogLevel, string, Exception?> log)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(log);

        // First, because it is the reason why everything else is missing, in the one log such a copy writes.
        if (outcome.NotSetUp is { } notSetUp)
        {
            log(VelopackLogLevel.Warning, $"BrowserAI {version} -- not set up ({intent}): {notSetUp.Sentence}", null);
        }

        // With no answer from RegisterAI there is no app to write a line for. Without this one the log would
        // read as an install with nothing to report.
        if (outcome.Problem is { } problem)
        {
            log(VelopackLogLevel.Warning, $"BrowserAI {version} -- MCP registration ({intent}): {problem}", null);
        }

        // One line per app, with its name: one line for all would not say which app failed.
        foreach (var pass in outcome.Registrations)
        {
            log(
                pass.Report.IsWhatWasAskedFor ? VelopackLogLevel.Information : VelopackLogLevel.Warning,
                $"BrowserAI {version} -- MCP registration with {pass.DisplayName} ({intent}): {pass.Report.Detail}",
                null);
        }

        // An update registers after the hook. The line says so, because a log without any app's line would
        // read as one that skipped the apps.
        if (intent is RegistrationIntent.Update && outcome.NotSetUp is null)
        {
            log(VelopackLogLevel.Information, $"BrowserAI {version} -- MCP registration ({intent}): left to the background's start after this update, which makes each app's entry follow BrowserAI's settings with RegisterAI's own budget.", null);
        }

        // The install's folder on the user's PATH: a Codex project entry that cannot be started is looked
        // into from here.
        if (outcome.PathEntry is { } pathEntry)
        {
            log(
                pathEntry.Change is UserPathChange.Failed ? VelopackLogLevel.Warning : VelopackLogLevel.Information,
                $"BrowserAI {version} -- user PATH ({intent}): {pathEntry.Detail}",
                null);
        }

        // A task that could not be registered never fails the hook, so this line is where somebody finds
        // out.
        if (outcome.SignInTask is { } task)
        {
            log(
                task.Change is Registration.TaskChange.Failed ? VelopackLogLevel.Warning : VelopackLogLevel.Information,
                $"BrowserAI {version} -- sign-in task ({intent}): {task.Detail}",
                null);
        }

        // The only place where the data root's end is recorded in a file that survives it: BrowserAI's own
        // log is inside the folder that goes.
        if (outcome.Disposal is { } disposal)
        {
            log(
                disposal.Failures.Count is 0 ? VelopackLogLevel.Information : VelopackLogLevel.Warning,
                $"BrowserAI {version} -- data root ({disposal.DataRoot}): {disposal.Choice}. asked={disposal.Asked} bytes={disposal.Bytes} nodesLeftBehind={disposal.Failures.Count}{(disposal.LeftIn.Count is 0 ? string.Empty : $" in {string.Join(" and ", disposal.LeftIn)}")}",
                null);
        }
    }

    /// <summary>Hands Velopack's records to a delegate: no <see cref="Microsoft.Extensions.Logging.ILogger"/> exists yet when they come.</summary>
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
    /// The platform's own process calls, with the exit that <c>Run()</c> asks for held, so that the
    /// hook's work can be awaited before the process exits.
    /// </summary>
    /// <param name="log">Where the platform's own calls write.</param>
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
