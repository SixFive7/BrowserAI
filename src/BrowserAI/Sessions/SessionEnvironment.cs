// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using BrowserAI.Logging;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Sessions;

/// <summary>
/// Everything <see cref="SessionManager"/> needs from the process around it,
/// behind one record.
/// </summary>
/// <remarks>
/// The seam exists so the suite can point a manager at a scratch app root: the
/// session index is machine-wide state, and a test that wrote into the real one
/// would put its throwaway directories into a developer's own
/// <c>browserai_list</c> and leave them there.
/// </remarks>
internal sealed record SessionEnvironment
{
    /// <summary>Where the index, the browsers and this run's own directory live.</summary>
    public required IAppPaths Paths { get; init; }

    /// <summary>Where <c>node.exe</c> and <c>cli.js</c> live.</summary>
    public required PayloadLayout Payload { get; init; }

    /// <summary>
    /// Every tool this build knows of, and whether a call naming one is
    /// forwarded, refused or answered here.
    /// </summary>
    /// <remarks>
    /// <b>Required and not read on demand, and for the reason
    /// <see cref="Provisioner"/> is.</b> Loading it lazily at the door would put a
    /// read -- and a possible failure naming the file -- on the path of a call that
    /// has already been accepted; loading it here means a process that cannot read
    /// its verdicts never starts serving. Handing it in also lets the suite vary the
    /// file without writing one, which is the only way an arm can plant a second
    /// denial or an unjudged name without changing what the product ships.
    /// ⚠️ <i>Corrected 2026-10-08 (previously "Required and not read from
    /// <c>Payload</c> on demand")</i>: the product's copy is compiled into the
    /// binary since that day, <see cref="ToolVerdicts.Compiled"/>, and nothing reads
    /// it from the payload.
    /// </remarks>
    public required ToolVerdicts Verdicts { get; init; }

    /// <summary>
    /// Upstream's tools as this build was compiled with them: what <c>tools/list</c>
    /// is answered from, and what each session's child is checked against.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-08, and required for the reason <see cref="Verdicts"/> is.</b>
    /// The product's is <see cref="UpstreamToolList.Compiled"/>; the in-process rig
    /// hands in the list its doubles answer, so an arm can vary what is advertised
    /// without a child to ask.
    /// </remarks>
    public required UpstreamToolList UpstreamTools { get; init; }

    /// <summary>
    /// First-run browser provisioning: what <c>init</c> starts and never waits
    /// for, and what <c>browserai_reinstall_browser</c> drives.
    /// </summary>
    /// <remarks>
    /// <b>Required, not defaulted, and that is on purpose.</b> A
    /// provisioner conjured at the call site would point at whatever browsers
    /// root happened to be in scope -- and the one thing that must never happen in
    /// a test is a 203.8 MB download nobody asked for. Handing it in makes the
    /// browsers root and the installer an explicit decision of whoever builds the
    /// environment.
    /// </remarks>
    public required BrowserProvisioner Provisioner { get; init; }

    /// <summary>
    /// This run's own directory, which is where a session's <b>generated
    /// config</b> is written.
    /// </summary>
    /// <remarks>
    /// Never inside the session directory. <c>browserai.lock</c> and
    /// <c>browserai.data</c> are the only files at a session's root; a third would
    /// make the two that matter missable, and a config file is a per-run artifact
    /// and not part of the session's durable state. *(Corrected 2026-08-26,
    /// previously "<c>browserai.json</c> and the session log".)*
    /// </remarks>
    public required string InstanceDirectory { get; init; }

    /// <summary>Opens one session's logging stack, over the process log's own file.</summary>
    /// <remarks>
    /// <i>Corrected 2026-12-28 with the maintainer's 256 a (previously "its own file, plus the process log and
    /// stderr").</i> See <c>ProcessLog.OpenSessionLog</c>.
    /// </remarks>
    public required Func<string, LogLevel, SessionLogging> OpenSessionLog { get; init; }

    /// <summary>
    /// How long a session's browser may sit unused before
    /// <see cref="BrowserIdleTimer"/> closes it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A seam for one reason: the shipped period is ten minutes, and no test
    /// may wait that long.</b> Everything the timer decides -- reset on every
    /// forwarded call, never fire while a call is outstanding, close once and
    /// stay disarmed -- is the same code at 200 ms as at ten minutes, so the suite
    /// drives it in milliseconds and the product never sees this set.
    /// </para>
    /// <para>
    /// <b>The default is the shipped value, and it is asserted separately.</b> A
    /// test-friendly period leaking into the product would be invisible: a
    /// browser closing every twenty seconds is silently relaunched by the next
    /// call, so nothing would ever go red. <c>BrowserIdleTimerTests</c> therefore
    /// asserts both the constant and that nothing in <c>src/</c> assigns this
    /// property.
    /// </para>
    /// </remarks>
    public TimeSpan BrowserIdlePeriod { get; init; } = BrowserIdleTimer.DefaultIdlePeriod;

    /// <summary>
    /// How long a destroy goes on trying to delete a record that something has open.
    /// </summary>
    /// <remarks>
    /// <b>A seam of the kind <see cref="BrowserIdlePeriod"/> is, added 2026-12-28.</b> The
    /// default is what the product waits, <see cref="SessionTimes.RenameBudget"/>, and nothing
    /// in <c>src/</c> sets another. An arm that keeps a record open to the end hands in a
    /// short one, and an arm that lets it go hands in one no slow machine reaches.
    /// </remarks>
    public TimeSpan HeldRecordPatience { get; init; } = SessionTimes.RenameBudget;

    /// <summary>
    /// How long one idle setting lasts in this environment: its minutes, at the scale
    /// <see cref="BrowserIdlePeriod"/> sets, or <see langword="null"/> for never.
    /// </summary>
    /// <remarks>
    /// <b>The seam scales and does not replace, since 2026-10-08 (E2).</b>
    /// <see cref="BrowserIdlePeriod"/> is what the hidden default lasts, so one minute of
    /// a setting lasts a tenth of it: a minute in the product, and 80 ms in a test that
    /// sets the period to 800 ms, where a visible window's hour lasts six of its periods.
    /// That is what lets the suite drive every setting at the speed it drives the
    /// hidden one, and what keeps the product's derivation, minutes times one minute,
    /// the one under test.
    /// </remarks>
    /// <param name="idle">The setting.</param>
    /// <returns>The period, or <see langword="null"/> when the setting is never.</returns>
    public TimeSpan? IdlePeriodFor(IdleSetting idle)
    {
        ArgumentNullException.ThrowIfNull(idle);

        return idle.Minutes is { } minutes
            ? BrowserIdlePeriod / SessionTimes.HiddenIdleMinutes * minutes
            : null;
    }

    // ⚠️ RETIRED 2026-10-04: `ShutdownCloseBudget` stood here, one second by default
    // and thirty in the session host, which set it. D4.2, the maintainer's words
    // verbatim: "Same 1 min. under option d (lane c)". Every close takes
    // `SessionTimes.BrowserCloseCap` since, so there is nothing left to vary per
    // process, and a test drives the cap through `Clock` as it drives the period.

    /// <summary>
    /// The clock <see cref="BrowserIdleTimer"/> reads and schedules against.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A seam of exactly the same kind as <see cref="BrowserIdlePeriod"/>, and
    /// it is here because shortening the period was not enough.</b> Every claim
    /// the timer makes is a claim about <i>when</i>, and a test that establishes
    /// one by letting real time pass is measuring the machine's scheduler and
    /// not the product. Measured 2026-08-17 with the suite running all 416 tests
    /// at once: one in-process round trip took <b>1.51 s and 2.27 s</b> against
    /// an 800 ms period, so the driving test concluded -- correctly -- that the
    /// session had gone idle, and went red five times in twenty runs while the
    /// product was right every time.
    /// </para>
    /// <para>
    /// <b>The default is the real clock, and that it stays the real clock is
    /// asserted, not assumed.</b> A manual clock leaking into a shipped
    /// build would stop the only timer in the product from ever firing, and
    /// nothing would go red: a browser that is never closed looks exactly like a
    /// browser that is being used. <c>BrowserIdleTimerTests</c> asserts that
    /// nothing under <c>src/</c> assigns this, which is the same guard, written
    /// the same way, that <see cref="BrowserIdlePeriod"/> already carries.
    /// </para>
    /// </remarks>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>
    /// The one process-wide check of the person's input in visible windows, or
    /// <see langword="null"/> for the product's own, which <see cref="SessionManager"/>
    /// makes when it is handed none.
    /// </summary>
    /// <remarks>
    /// <b>F4, 2026-10-08.</b> One check for every visible session in the process, at
    /// one pace whatever their number, and running only while one is registered
    /// (<see cref="VisibleInputWatch"/>). A seam of the kind <see cref="Clock"/> is: the
    /// in-process rig hands in a desktop and a timer it drives itself, because the
    /// real desktop's window in front and last input are the developer's own.
    /// </remarks>
    public VisibleInputWatch? InputWatch { get; init; }

    /// <summary>
    /// What each session's open tells the background about the install: its browser
    /// server listed the tools this binary was built with, or it did not.
    /// </summary>
    /// <remarks>
    /// <b>The maintainer's 10 b, 2026-10-10.</b> A difference refuses that session as a
    /// broken install whatever this is; with it set, the person is told as well, by one
    /// toast per background run and a notice on the dashboard while the condition stands.
    /// <see langword="null"/> tells nobody, which is a process with no dashboard.
    /// </remarks>
    public Updates.IInstallHealth? InstallHealth { get; init; }

    /// <summary>
    /// Whether a session's child has a browser up: anything in its job beyond the
    /// processes the child had of its own when it connected.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The one question the idle close, a resume, a caller's
    /// <c>browser_close</c> and a shutdown all turn on since 2026-10-03.</b> An
    /// idle close with no browser up does nothing (Q327 a); a resume applies its
    /// per-run settings only when none is up (Q324 a then c); a caller's close
    /// with none up is not forwarded, because forwarding it would start one; and
    /// a shutdown asks only a browser that is up to close itself.
    /// </para>
    /// <para>
    /// <b>A seam of the same kind as <see cref="ConnectChild"/>, and for the same
    /// reason.</b> The in-process rig's children are doubles with no job, so the
    /// kernel's answer there is always <i>no</i>, and every arm above would be
    /// unreachable at the speed the rig exists for. The default is the kernel's
    /// own membership list, and the real-browser arms prove it separately.
    /// </para>
    /// <para>
    /// ⚠️ <i>Corrected 2026-10-03 (previously the default was "anything in its job
    /// besides the node child itself", a count against one)</i>: the job holds a
    /// console host beside node, so that read yes for every real child. See
    /// <see cref="ChildConnection.HoldsMoreThanItsOwnProcesses"/>.
    /// </para>
    /// </remarks>
    public Func<ChildConnection, bool> BrowserIsOpen { get; init; } = static child => child.HoldsMoreThanItsOwnProcesses();

    /// <summary>
    /// The user agent a hidden launch of a family sends in place of its own, or
    /// <see langword="null"/> for the product's own derivation.
    /// </summary>
    /// <remarks>
    /// <b>Null in the product</b>, where <see cref="Runtime.HeadedUserAgent"/> asks the
    /// provisioned browser itself (6 b, 2026-10-04). A seam of the kind
    /// <see cref="BrowserIsOpen"/> is: the in-process rig's browsers root holds no
    /// executable to ask, and an arm about what a config carries hands in a value.
    /// </remarks>
    public Func<string, string?>? HeadedUserAgent { get; init; }

    /// <summary>
    /// The locale and the time zone this machine has now, asked each time a session opens.
    /// </summary>
    /// <remarks>
    /// <b>The product reads Windows.</b> A seam of the kind <see cref="HeadedUserAgent"/> is:
    /// an arm about a machine that travels cannot move its owner's clock.
    /// </remarks>
    public Func<Runtime.HostRegion> HostRegion { get; init; } = Runtime.HostRegion.Read;

    /// <summary>
    /// What a live session's browser call is told about its family's install, or
    /// <see langword="null"/> for the provisioner's own answer.
    /// </summary>
    /// <remarks>
    /// <b>Null in the product</b>, where <c>BrowserProvisioner.EnsureAsync</c> answers. Added
    /// 2026-10-10 with the texts polish, page #56: a failed install is told to a live
    /// session's call only when the fresh attempt that call starts fails before
    /// <c>Ensure</c> returns, which no run can arrange, so the arm that holds the answer
    /// hands in the failed status. A seam of the kind <see cref="HeadedUserAgent"/> is.
    /// </remarks>
    public Func<string, Runtime.ProvisioningStatus>? ProvisioningProbe { get; init; }

    /// <summary>
    /// Starts watching a session's browser end, calling back with its exit code, or
    /// answers <see langword="null"/> when there is no browser to watch.
    /// </summary>
    /// <remarks>
    /// <b>8 b, 2026-10-04.</b> The product's own is <see cref="BrowserExitWatch"/>,
    /// a wait on the browser's main process in the child's job, found by its full
    /// image path. A seam of the kind <see cref="BrowserIsOpen"/> is: the in-process
    /// rig's children are doubles with no browser process, and the rig ends a
    /// double's browser by hand with the exit code an arm is about.
    /// </remarks>
    public Func<ChildConnection, string?, Action<int?>, IDisposable?> WatchTheBrowser { get; init; } =
        static (child, executable, ended) => executable is null ? null : BrowserExitWatch.Start(child, executable, ended);

    /// <summary>
    /// Starts one session's <c>@playwright/mcp</c> child and completes the
    /// handshake with it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A seam of exactly the same kind as <see cref="OpenSessionLog"/>, and it
    /// exists for one test that could not otherwise be written.</b> The
    /// routing has to be driven across sessions of
    /// <i>different</i> modes at once, and doing that against real children costs
    /// three node processes and a browser per assertion -- which is slow enough
    /// that the concurrency would be tested once and not at every level of
    /// contention. Substituted, the same product code runs against in-process
    /// doubles in milliseconds.
    /// </para>
    /// <para>
    /// The default is the real thing, and the suite proves the real thing
    /// separately against the published binary -- so this cannot become the only
    /// path anybody exercises.
    /// </para>
    /// </remarks>
    public Func<ChildProcessOptions, ILoggerFactory, string, Func<JsonRpcNotification, CancellationToken, ValueTask>, CancellationToken, Task<ChildConnection>> ConnectChild { get; init; } =
        static (options, loggerFactory, idPrefix, relay, cancellationToken) =>
            ChildConnection.ConnectAsync(
                new DirectStdioClientTransport(options, loggerFactory),
                loggerFactory,
                idPrefix,
                relay,
                cancellationToken);
}
