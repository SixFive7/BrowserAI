// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using BrowserAI.Logging;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The <see cref="SessionEnvironment"/> the in-process rig gives <c>BrowserProxy</c>. Each
/// session gets a real <c>ChildConnection</c> over an in-memory hop to a double of its own,
/// so calls to many sessions at once can be driven in milliseconds. Everything above
/// <see cref="SessionEnvironment.ConnectChild"/> is the product's: the lock, the record, the
/// index, the config and the routing. It proves nothing about <c>ChildProcessSession</c>.
/// </summary>
/// <remarks>
/// All paths are in the suite's scratch root: the session index belongs to the whole
/// machine, and a rig that used the real one would fill the developer's own
/// <c>browserai_list</c> with test folders.
/// </remarks>
internal sealed class RigSessionEnvironment : IAsyncDisposable
{
    private readonly List<PipeDuplex> _hops = [];
    private readonly List<FakePlaywrightChild> _children = [];
    private readonly List<ChildConnection> _realChildren = [];
    private readonly List<SessionLogging> _logs = [];
    private readonly List<ChildProcessOptions> _launches = [];

    /// <summary>The double behind each connection.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ChildConnection, FakePlaywrightChild> _doubles = [];
    private readonly Lock _gate = new();
    private readonly ILoggerFactory _provisioningLog;

    private CapturingLoggerProvider? _sessionRecords;
    private string? _refuseTheNextChild;
    private int _disposed;

    /// <summary>The browser folder <see cref="SeedAsync"/> marks complete, or <see langword="null"/> for none.</summary>
    private readonly string? _seededChromium;

    private RigSessionEnvironment(
        string root,
        Action<FakePlaywrightChild>? configure,
        Func<string, string, IInstallerRun>? installer,
        ProvisioningTimers? timers,
        TimeSpan? browserIdlePeriod,
        ManualClock? clock,
        bool realSessionChildren,
        ToolVerdicts? verdicts,
        string? holdBrowserCloseUntil = null,
        string? toolsList = null,
        BrowserAI.Updates.IInstallHealth? installHealth = null,
        Func<string, ProvisioningStatus>? provisioningProbe = null,
        TimeSpan? heldRecordPatience = null,
        Func<HostRegion>? hostRegion = null,
        string? programFolder = null,
        PayloadLayout? payload = null)
    {
        Root = root;
        Clock = clock;

        // Real children answer the list compiled into the binary, so a rig of them uses that one.
        // Doubles answer whatever the test gives. Both have to be the same list, because BrowserAI
        // checks each child's list against its own when a session opens.
        var upstream = realSessionChildren
            ? UpstreamToolList.Compiled
            : UpstreamToolList.Parse(System.Text.Encoding.UTF8.GetBytes(toolsList ?? FakePlaywrightChild.DefaultToolsList), "the rig's tool list");

        ToolsList = System.Text.Encoding.UTF8.GetString(upstream.ResultBytes);

        // Without a window, for every rig: a real Chromium with a window takes the focus from
        // whoever works at this machine. FakeChildHarnessTests asserts it.
        DefaultSessionHeaded = false;

        // The product makes this run's directory in Program.cs, before the proxy exists. A
        // session's config is written into it, and without it every init fails.
        var instances = Path.Combine(root, "app-root", "instances");
        _ = Directory.CreateDirectory(instances);

        // Only a rig with real children uses the developer's real browsers root. The rest of its
        // app root is scratch, and nothing here writes to the browsers root.
        IAppPaths paths = realSessionChildren
            ? new RigPaths(Path.Combine(root, "app-root"), BrowserAiPaths.BrowsersDirectory)
            : new LocalAppDataPaths(Path.Combine(root, "app-root"));

        // The browsers root is in the scratch tree, so that no test depends on a browser on this
        // machine, and the installer is a double, so that an empty root starts no download.
        _provisioningLog = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));

        Provisioner = new BrowserProvisioner(payload ?? RepositoryPayload.Layout, paths.BrowsersDirectory, _provisioningLog, timers)
        {
            // A test that names no installer gets one that throws, and a tree that is already
            // complete, so a rig that is not about provisioning cannot start it unseen.
            StartInstaller = installer is { } fake
                ? (browser, browsersRoot) => Task.FromResult(fake(browser, browsersRoot))
                : (browser, browsersRoot) =>
                    throw new InvalidOperationException(
                        $"A rig with no installer of its own tried to provision '{browser}' into '{browsersRoot}'. Its browsers root is pre-seeded as complete, so reaching this line means something asked for a download that no assertion in this test is about."),
        };

        // The browser is there, as on a developer's machine. SeedAsync writes the marker. Not for
        // real children: their browsers root is the developer's own.
        _seededChromium = installer is null && !realSessionChildren
            ? Path.Combine(paths.BrowsersDirectory, ChromiumDirectoryName)
            : null;

        Environment = new SessionEnvironment
        {
            Paths = paths,
            Payload = RepositoryPayload.Layout,

            // What the build compiles in.
            Verdicts = verdicts ?? RepositoryVerdicts.Committed,
            UpstreamTools = upstream,
            Provisioner = Provisioner,
            InstanceDirectory = instances,
            OpenSessionLog = OpenSessionLog,

            // The rig's own desktop and not the developer's.
            InputWatch = Desktop.Watch,

            // What each open tells about the install.
            InstallHealth = installHealth,

            // What a live session's browser call is told about its browser's install.
            ProvisioningProbe = provisioningProbe,
        };

        if (browserIdlePeriod is { } period)
        {
            Environment = Environment with { BrowserIdlePeriod = period };
        }

        if (clock is not null)
        {
            Environment = Environment with { Clock = clock, RelaysClock = new AwakeClock(clock, clock.AwakeTimestamp) };
        }

        if (heldRecordPatience is { } patience)
        {
            Environment = Environment with { HeldRecordPatience = patience };
        }

        if (hostRegion is not null)
        {
            Environment = Environment with { HostRegion = hostRegion };
        }

        if (programFolder is not null)
        {
            Environment = Environment with { InstallRoots = [Path.Combine(root, programFolder)] };
        }

        if (realSessionChildren)
        {
            // The product's own default, repeated here to record the connection: its pid and its
            // job's members are the only way to know which browser belongs to which session, and
            // the suite runs browsers in parallel.
            Environment = Environment with
            {
                ConnectChild = async (options, loggerFactory, idPrefix, relay, cancellationToken) =>
                {
                    // For a slow close the probe runs in node's place and starts node itself, in the
                    // same job, directory and environment.
                    var launched = holdBrowserCloseUntil is { } release
                        ? new ChildProcessOptions
                        {
                            Command = CloseRelayProbePath,
                            Arguments = ["close-relay", release, options.Command, .. options.Arguments],
                            WorkingDirectory = options.WorkingDirectory,
                            Environment = options.Environment,
                            ShutdownTimeout = options.ShutdownTimeout,
                            TreeEndTimeout = options.TreeEndTimeout,
                            StandardErrorLines = options.StandardErrorLines,
                        }
                        : options;

                    var child = await ChildConnection.ConnectAsync(
                        new DirectStdioClientTransport(launched, loggerFactory),
                        loggerFactory,
                        idPrefix,
                        relay,
                        cancellationToken).ConfigureAwait(false);

                    lock (_gate)
                    {
                        _realChildren.Add(child);
                        _launches.Add(options);
                    }

                    return child;
                },
            };

            return;
        }

        Environment = Environment with
        {
            ConnectChild = async (options, loggerFactory, idPrefix, relay, cancellationToken) =>
            {
                if (Interlocked.Exchange(ref _refuseTheNextChild, null) is { } refusal)
                {
                    throw new IOException(refusal);
                }

                if (HoldEveryChildUntil is { } held)
                {
                    await held.WaitAsync(cancellationToken).ConfigureAwait(false);
                }

                var hop = new PipeDuplex("session hop (BrowserAI ↔ fake session child)");

                var child = new FakePlaywrightChild(hop)
                {
                    // Where the real child is started, so a relative filename means the same to this
                    // double.
                    WorkingDirectory = options.WorkingDirectory,

                    // What a correctly installed child answers. A test can set another list below.
                    ToolsListResult = ToolsList,
                };

                configure?.Invoke(child);
                child.Start();

                lock (_gate)
                {
                    _hops.Add(hop);
                    _children.Add(child);
                    _launches.Add(options);
                }

                var connection = await ChildConnection.ConnectAsync(
                    new PipeClientTransport(hop, loggerFactory, LongestAnswer),
                    loggerFactory,
                    idPrefix,
                    relay,
                    cancellationToken).ConfigureAwait(false);

                _doubles.Add(connection, child);

                return connection;
            },

            // A double has no job to count browser processes in, so it says itself whether its
            // browser is up.
            BrowserIsOpen = connection => _doubles.TryGetValue(connection, out var child) && child.JobHoldsABrowser(),

            // A double has no browser process to wait for, so it keeps the watch itself, and
            // CloseTheWindow ends it.
            WatchTheBrowser = (connection, _, ended) => _doubles.TryGetValue(connection, out var child) ? child.WatchTheBrowser(ended) : null,
        };
    }


    /// <summary>What the proxy is given.</summary>
    public SessionEnvironment Environment { get; private init; }

    /// <summary>
    /// The person's switch for code of an agent's own, in this rig's own data root. Off, as after an install; a
    /// test that needs such code switches it on.
    /// </summary>
    public OwnCodeSwitch OwnCode => OwnCodeSwitch.In(Environment.Paths.RootAppDir);

    /// <summary>The desktop this rig's sessions read a person's input from.</summary>
    public RigDesktop Desktop { get; } = new();

    /// <summary>What this rig's BrowserAI answers <c>tools/list</c> with, before the rewrite.</summary>
    public string ToolsList { get; }

    /// <summary>The scratch tree that holds every session of this rig.</summary>
    public string Root { get; }

    /// <summary>The clock this rig's sessions read, when the test brought one.</summary>
    public ManualClock? Clock { get; }

    /// <summary>Whether <see cref="McpTestHarness"/> opens this rig's own session with a window. It does not, for any rig.</summary>
    public bool DefaultSessionHeaded { get; }

    /// <summary>The provisioner this rig's sessions ask about their browser.</summary>
    public BrowserProvisioner Provisioner { get; }

    /// <summary>The folder a Chromium install lands in, named with the committed snapshot's revision.</summary>
    public static string ChromiumDirectoryName { get; } = $"chromium-{BrowserAiPaths.ChromiumRevision}";

    /// <summary>Where this rig's Chromium is, or would be.</summary>
    public string ChromiumDirectory => Path.Combine(Environment.Paths.BrowsersDirectory, ChromiumDirectoryName);

    /// <summary>Whether a session can be opened here at all. Not in <see cref="FailingAsync(string)"/>'s.</summary>
    public bool CanOpenSessions { get; private init; } = true;

    /// <summary>
    /// Whether the rig opens its own session up front. Off for a test of a browser that no
    /// session claims, which cannot happen while any session is open.
    /// </summary>
    public bool OpensDefaultSession { get; private init; } = true;

    /// <summary>
    /// Every real session child, in the order they were opened. The product's
    /// <c>SessionManager</c> owns them, so a test only reads a pid or a job's members.
    /// </summary>
    public IReadOnlyList<ChildConnection> RealSessionChildren
    {
        get
        {
            lock (_gate)
            {
                return [.. _realChildren];
            }
        }
    }

    /// <summary>What every double waits for before it starts, so that an <c>init</c> takes as long as a test wants.</summary>
    public Task? HoldEveryChildUntil { get; set; }

    /// <summary>The longest line taken from a double, in bytes. A test sets a small one, so that it need not send what the product takes.</summary>
    public long LongestAnswer { get; set; } = BrowserAI.Protocol.JsonLinesTransport.LongestAnswer;

    /// <summary>Every double this rig made, one for each session.</summary>
    public IReadOnlyList<FakePlaywrightChild> SessionChildren
    {
        get
        {
            lock (_gate)
            {
                return [.. _children];
            }
        }
    }

    /// <summary>
    /// What each session's child was, or would have been, started with. The product built these,
    /// so an assertion on them is one on the product although no process starts.
    /// </summary>
    public IReadOnlyList<ChildProcessOptions> Launches
    {
        get
        {
            lock (_gate)
            {
                return [.. _launches];
            }
        }
    }

    /// <summary>Builds an environment for one rig, which owns and disposes it.</summary>
    /// <param name="configure">Programs each session's double before it starts.</param>
    /// <param name="installer">How the provisioner starts an install. Left out, the browser is already there.</param>
    /// <param name="timers">The provisioner's limits, for a test about one of them.</param>
    /// <param name="opensDefaultSession">Whether the rig opens a session of its own.</param>
    /// <param name="browserIdlePeriod">How long a browser may sit unused, or <see langword="null"/> for the product's own.</param>
    /// <param name="clock">A clock the test moves, or <see langword="null"/> for the real one.</param>
    /// <param name="realSessionChildren">Whether each session gets a real <c>node.exe</c> and the developer's real browser.</param>
    /// <param name="verdicts">The tool verdicts, or <see langword="null"/> for the committed ones.</param>
    /// <param name="holdBrowserCloseUntil">With real children: the file that has to exist before a child's <c>browser_close</c> reaches it.</param>
    /// <param name="toolsList">With doubles: the tool list, or <see langword="null"/> for the double's own two tools.</param>
    /// <param name="installHealth">What hears about the install at each open, or <see langword="null"/>.</param>
    /// <param name="provisioningProbe">What a live session's browser call is told about the install, or <see langword="null"/> for the rig's provisioner.</param>
    /// <param name="heldRecordPatience">How long a destroy keeps trying to delete a record that is open, or <see langword="null"/> for the product's own.</param>
    /// <param name="hostRegion">The machine's locale and time zone, or <see langword="null"/> for this machine's.</param>
    /// <param name="programFolder">The folder under the rig's root that stands for BrowserAI's own program folder, or <see langword="null"/> for this machine's.</param>
    /// <param name="payload">The payload that the rig's installs start from, or <see langword="null"/> for the repository's.</param>
    /// <returns>The environment.</returns>
    public static async Task<RigSessionEnvironment> CreateAsync(
        Action<FakePlaywrightChild>? configure = null,
        Func<string, string, IInstallerRun>? installer = null,
        ProvisioningTimers? timers = null,
        bool opensDefaultSession = true,
        TimeSpan? browserIdlePeriod = null,
        ManualClock? clock = null,
        bool realSessionChildren = false,
        ToolVerdicts? verdicts = null,
        string? holdBrowserCloseUntil = null,
        string? toolsList = null,
        BrowserAI.Updates.IInstallHealth? installHealth = null,
        Func<string, ProvisioningStatus>? provisioningProbe = null,
        TimeSpan? heldRecordPatience = null,
        Func<HostRegion>? hostRegion = null,
        string? programFolder = null,
        PayloadLayout? payload = null) =>
        await SeededAsync(new(Path.Combine(await ScratchRoot.PathAsync(), $"rig-{Guid.NewGuid():N}"), configure, installer, timers, browserIdlePeriod, clock, realSessionChildren, verdicts, holdBrowserCloseUntil, toolsList, installHealth, provisioningProbe, heldRecordPatience, hostRegion, programFolder, payload)
        {
            OpensDefaultSession = opensDefaultSession,
        });

    /// <summary>Seeds a new rig, and disposes it when that fails.</summary>
    private static async Task<RigSessionEnvironment> SeededAsync(RigSessionEnvironment rig)
    {
        try
        {
            await rig.SeedAsync();
            return rig;
        }
        catch
        {
            await rig.DisposeAsync();
            throw;
        }
    }

    /// <summary>Marks the rig's browser and its helpers complete the way Playwright does, the marker last.</summary>
    private async Task SeedAsync()
    {
        // Every session that opens reads the payload's list of browsers, a stand-in's too.
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        if (_seededChromium is { } chromium)
        {
            await InstallationMarker.WriteAsync(chromium);
            await InstallationMarker.WriteHelpersAsync(Path.GetDirectoryName(chromium)!);
        }
    }

    /// <summary>The suite's probe, which stands before a real child to hold back its <c>browser_close</c>.</summary>
    public static string CloseRelayProbePath { get; } = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    /// <summary>
    /// An environment whose session children refuse to start with this reason, as with a missing
    /// payload or a broken <c>node</c>. The refusal and the released lock are the product's.
    /// </summary>
    public static Task<RigSessionEnvironment> FailingAsync(string reason) => FailingAsync(new IOException(reason));

    /// <summary>As <see cref="FailingAsync(string)"/>, with the exception that the start of a session's child ends in.</summary>
    public static async Task<RigSessionEnvironment> FailingAsync(Exception failure) =>
        await SeededAsync(new(Path.Combine(await ScratchRoot.PathAsync(), $"rig-{Guid.NewGuid():N}"), failure));

    private RigSessionEnvironment(string root, Exception failure)
        : this(root, configure: null, installer: null, timers: null, browserIdlePeriod: null, clock: null, realSessionChildren: false, verdicts: null)
    {
        CanOpenSessions = false;

        Environment = Environment with
        {
            ConnectChild = (_, _, _, _, _) => throw failure,
        };
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        _ = await RigEnd.RunAsync(
            "The rig's sessions",
            Clock,
            ("the end of the pipes to the sessions' children", thePipesEndAsync),
            ("the disposal of the sessions' children", theChildrenEndAsync));

        foreach (var log in _logs)
        {
            log.Dispose();
        }

        // Last: this ends a watcher that still polls, and with it an installer double that hangs.
        Provisioner.Dispose();
        _provisioningLog.Dispose();

        async Task thePipesEndAsync()
        {
            foreach (var hop in _hops)
            {
                await hop.CompleteWritersAsync();
            }
        }

        async Task theChildrenEndAsync()
        {
            foreach (var child in _children)
            {
                await child.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// Whether a reinstall could take this rig's browsers now. It holds them itself while it
    /// asks, so ask it while no call is running.
    /// </summary>
    public async Task<bool> BrowsersAreFreeAsync()
    {
        using var taken = (await MaintenanceLock.TryTakeExclusiveAsync(Environment.Paths.BrowsersDirectory, ProvisionedBrowsers.Chromium)).Lock;

        return taken is not null;
    }

    /// <summary>What this rig's session hops left open, one line each. It has to be empty.</summary>
    public IReadOnlyList<string> WhatIsStillLive() =>
    [
        .. _hops.Select(hop => hop.WhatIsStillLive()).OfType<string>(),
        .. _children.Where(child => !child.HasStopped).Select(_ => "a session's fake child is still running"),
    ];

    /// <summary>
    /// Sends every session's records to the rig's own provider too. They do not go through the
    /// process's logger, so a rig that captures that one does not see them.
    /// </summary>
    public void CaptureSessionRecordsInto(CapturingLoggerProvider records) => _sessionRecords = records;

    /// <summary>
    /// Makes only the next child refuse to start, for a relaunch in a session that is already
    /// open. <see cref="FailingAsync(string)"/> refuses them all.
    /// </summary>
    public void RefuseTheNextChild(string reason) => Interlocked.Exchange(ref _refuseTheNextChild, reason);

    private SessionLogging OpenSessionLog(string sessionDirectory, LogLevel minimumLevel)
    {
        // Information at least, because the product writes nothing below a warning for a session
        // whose debug is off, and tests here assert that it said something at all. What goes
        // where is ProcessLogTests' and SessionToolTests' subject.
#pragma warning disable CA2000 // Ownership moves into the SessionLogging below, which this rig disposes; the rule's dataflow does not follow the transfer.
        var logging = new SessionLogging(LoggerFactory.Create(builder =>
        {
            _ = builder.SetMinimumLevel(minimumLevel < LogLevel.Information ? minimumLevel : LogLevel.Information);
            _ = builder.AddProvider(new TUnitLoggerProvider());

            if (_sessionRecords is { } records)
            {
                _ = builder.AddProvider(records);
            }
        }));
#pragma warning restore CA2000

        lock (_gate)
        {
            _logs.Add(logging);
        }

        return logging;
    }
}
