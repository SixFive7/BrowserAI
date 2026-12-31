// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using BrowserAI.Logging;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Sessions;

/// <summary>Everything <see cref="SessionManager"/> needs from the process around it.</summary>
/// <remarks>
/// One record, so that tests can point a manager at a scratch app root. The session index is
/// machine-wide, and test sessions would otherwise show up in a real <c>browserai_list</c>.
/// </remarks>
internal sealed record SessionEnvironment
{
    /// <summary>Where the index, the browsers and this run's own directory live.</summary>
    public required IAppPaths Paths { get; init; }

    /// <summary>
    /// The folders that hold the program: where the shipping install belongs, and where the running
    /// one is. No session is made in them, because an update and an uninstall empty them.
    /// </summary>
    public IReadOnlyList<string> InstallRoots { get; init; } =
        InstallLocation.RootAppDir is { } own ? [StandardLocation.InstallRoot, own] : [StandardLocation.InstallRoot];

    /// <summary>Where <c>node.exe</c> and <c>cli.js</c> live.</summary>
    public required PayloadLayout Payload { get; init; }

    /// <summary>
    /// Every tool this build knows, and whether a call to it is forwarded, refused or answered
    /// here.
    /// </summary>
    /// <remarks>
    /// Handed in and not loaded on demand, so that a process that cannot read its verdicts never
    /// starts to serve.
    /// </remarks>
    public required ToolVerdicts Verdicts { get; init; }

    /// <summary>
    /// Upstream's tools as compiled into this build: what <c>tools/list</c> answers, and what each
    /// session's child is checked against.
    /// </summary>
    public required UpstreamToolList UpstreamTools { get; init; }

    /// <summary>
    /// The browser download: started by an init that does not wait for it, and run by
    /// <c>browserai_reinstall_browser</c>.
    /// </summary>
    /// <remarks>
    /// Required and without a default, because a provisioner made on the spot could download a browser
    /// into whatever root is at hand, in a test too.
    /// </remarks>
    public required BrowserProvisioner Provisioner { get; init; }

    /// <summary>
    /// This run's own directory, where each session's generated config is written. It never goes
    /// into the session's folder, because it belongs to one run and not to the session.
    /// </summary>
    public required string InstanceDirectory { get; init; }

    /// <summary>
    /// The folders BrowserAI empties by itself, so no session is made in them: each run's own files, and the
    /// downloaded browsers.
    /// </summary>
    public IReadOnlyList<string> FoldersWithoutSessions => [Paths.InstanceRoot, Paths.BrowsersDirectory];

    /// <summary>Opens one session's log, over the process log's own file.</summary>
    public required Func<string, LogLevel, SessionLogging> OpenSessionLog { get; init; }

    /// <summary>How long a session's browser may sit unused.</summary>
    /// <remarks>
    /// A seam for tests, which cannot wait ten minutes. Nothing in <c>src/</c> may set it, and a
    /// test holds that, because a browser that closes too early shows nowhere else.
    /// </remarks>
    public TimeSpan BrowserIdlePeriod { get; init; } = BrowserIdleTimer.DefaultIdlePeriod;

    /// <summary>
    /// How long a destroy goes on trying to delete a record that something has open. Only tests set
    /// another value.
    /// </summary>
    public TimeSpan HeldRecordPatience { get; init; } = SessionTimes.RenameBudget;

    /// <summary>How long one idle setting lasts here, or <c>null</c> for never.</summary>
    /// <remarks>
    /// Scaled by <see cref="BrowserIdlePeriod"/>, which is what the hidden default lasts. So a test
    /// that shortens that period shortens every setting with it.
    /// </remarks>
    public TimeSpan? IdlePeriodFor(IdleSetting idle)
    {
        ArgumentNullException.ThrowIfNull(idle);

        return idle.Minutes is { } minutes
            ? BrowserIdlePeriod / SessionTimes.HiddenIdleMinutes * minutes
            : null;
    }

    /// <summary>The clock <see cref="BrowserIdleTimer"/> reads and schedules against.</summary>
    /// <remarks>
    /// A seam for tests, because a test on real time measures the machine's scheduler. Nothing in
    /// <c>src/</c> may set it, and a test holds that: with a manual clock no browser would ever be
    /// closed, and nobody would see why.
    /// </remarks>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>The clock on which a relay says when a call reached it: the PC's time awake, the same in every process. A seam for tests.</summary>
    public AwakeClock RelaysClock { get; init; } = AwakeClock.OfThisPc;

    /// <summary>
    /// The one check of the person's input in visible windows, or <c>null</c> for the product's
    /// own. Tests hand in a desktop of their own, because the real one belongs to the developer.
    /// </summary>
    public VisibleInputWatch? InputWatch { get; init; }

    /// <summary>
    /// Where a session's open reports whether its browser server lists the tools this binary was
    /// built with, so that the person hears of a broken install; <c>null</c> where there is nobody
    /// to tell.
    /// </summary>
    public Updates.IInstallHealth? InstallHealth { get; init; }

    /// <summary>
    /// Whether a session's child has a browser up: anything in its job beyond the processes it had
    /// when it connected.
    /// </summary>
    /// <remarks>A seam, because the children of the in-process tests have no job.</remarks>
    public Func<ChildConnection, bool> BrowserIsOpen { get; init; } = static child => child.HoldsMoreThanItsOwnProcesses();

    /// <summary>
    /// The user agent a hidden launch sends in place of its own, or <c>null</c> to ask the browser
    /// itself, as the product does. A seam, because a test's browsers folder holds no browser to
    /// ask.
    /// </summary>
    public Func<string, string?>? HeadedUserAgent { get; init; }

    /// <summary>
    /// The locale and the time zone this machine has now, asked each time a session opens.
    /// </summary>
    public Func<Runtime.HostRegion> HostRegion { get; init; } = Runtime.HostRegion.Read;

    /// <summary>
    /// What a live session's browser call is told about its browser's install, or <c>null</c> for
    /// the provisioner's own answer, as in the product.
    /// </summary>
    public Func<string, Runtime.ProvisioningStatus>? ProvisioningProbe { get; init; }

    /// <summary>
    /// Starts watching a session's browser and calls back with its exit code when it ends;
    /// <c>null</c> when there is no browser to watch. A seam, because the children of the
    /// in-process tests have no browser process.
    /// </summary>
    public Func<ChildConnection, string?, Action<int?>, IDisposable?> WatchTheBrowser { get; init; } =
        static (child, executable, ended) => executable is null ? null : BrowserExitWatch.Start(child, executable, ended);

    /// <summary>
    /// Waited for by an opening that has made its answer and has not yet looked whether the session is still
    /// open, or <c>null</c>. Only tests set it: what ends a session in that moment cannot be timed from outside.
    /// </summary>
    public Func<Task>? BeforeAnOpeningIsAnswered { get; init; }

    /// <summary>
    /// Starts one session's <c>@playwright/mcp</c> child and completes the handshake. A seam, so
    /// that tests can run many sessions at once without node or a browser.
    /// </summary>
    public Func<ChildProcessOptions, ILoggerFactory, string, Func<JsonRpcNotification, CancellationToken, ValueTask>, CancellationToken, Task<ChildConnection>> ConnectChild { get; init; } =
        static (options, loggerFactory, idPrefix, relay, cancellationToken) =>
            ChildConnection.ConnectAsync(
                new DirectStdioClientTransport(options, loggerFactory),
                loggerFactory,
                idPrefix,
                relay,
                cancellationToken);
}
