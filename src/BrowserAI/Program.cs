// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Logging;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;
using Velopack.Logging;

namespace BrowserAI;

/// <summary>The entry point: the installer's hooks first, then the job the arguments name.</summary>
internal static partial class Program
{
    /// <summary>The environment variable that moves the data root, and never the install root. An alias of <see cref="LocalAppDataPaths.RootVariable"/>.</summary>
    /// <remarks>Only the installer's hooks read it; every start gets the root as <see cref="DataRootArgument"/>.</remarks>
    public const string AppRootVariable = LocalAppDataPaths.RootVariable;

    /// <summary>Runs one stray sweep and exits. For measuring the sweep from a terminal; nothing in the product passes it.</summary>
    public const string SweepArgument = "--sweep";

    /// <summary>The file name of Velopack's updater, directly under the install root.</summary>
    public const string UpdaterFileName = BrowserProcesses.UpdaterFileName;

    /// <summary>The argument an app's registration starts the program with: serve this client over stdio.</summary>
    /// <remarks>
    /// A pipe on standard input is needed as well. The pipe alone would not do: a person who pipes into the program,
    /// or a hook whose input Velopack pipes, would become a server. A start with no argument is a person's.
    /// </remarks>
    public const string McpArgument = "--mcp";

    /// <summary>The one entry point: the installer's hooks first, then the job the arguments name.</summary>
    /// <remarks>
    /// <para>
    /// Velopack's own <c>Run()</c> serves the hooks, and a hook's process ends there. The two variables that the
    /// installer and Velopack's restart set are read before it, because <c>Run()</c> clears them.
    /// </para>
    /// <para>
    /// An asynchronous <c>Main</c> gets no single-threaded apartment, not even with <c>[STAThread]</c>, so a shell
    /// call that needs one makes a thread of its own for it.
    /// </para>
    /// <para>
    /// Every mode lowers its own priority here, except a client's relay, which does so after its first tool list. A
    /// hook keeps the priority it was given: a person waits for it, and Velopack ends one that takes too long.
    /// </para>
    /// </remarks>
    private static async Task<int> Main(string[] args)
    {
        // Before anything else reads the arguments, Velopack's hooks included: a link is a
        // stranger's text, and a quote in it can put arguments of its own behind the link.
        args = App.LinkStart.WithNothingAddedToALink(args ?? []);

        var firstRun = VelopackStartup.StartedByTheInstaller();
        var restarted = Environment.GetEnvironmentVariable(App.Program.RestartVariable) is { Length: > 0 };

        // Velopack's records are kept until the log exists: where the log goes depends on the install root,
        // which this call establishes.
        var velopack = new List<(VelopackLogLevel Level, string Message, Exception? Failure)>();
        await VelopackStartup.RunAndServeLifecycleHooksAsync(args, (level, message, failure) => velopack.Add((level, message, failure))).ConfigureAwait(false);

        if (!IsAClientsServer(args))
        {
            _ = ProcessPriority.Lower();
        }

        App.Program.ClearTheInstallersOwnVariables();

        return ServesStdio(args) || IsTheTasksStart(args)
            ? await ServeAsync(args, velopack).ConfigureAwait(false)
            : await App.Program.RunAsync(args, firstRun, restarted, velopack).ConfigureAwait(false);
    }

    /// <summary>Whether the arguments name a client's relay or a sweep.</summary>
    internal static bool ServesStdio(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        return args.Contains(McpArgument, StringComparer.Ordinal)
            || args.Contains(SweepArgument, StringComparer.Ordinal);
    }

    /// <summary>Whether this start becomes a client's relay, which lowers its own priority later.</summary>
    /// <remarks>It has to agree with the order in <see cref="ServeAsync"/>, or another start keeps the priority it was given.</remarks>
    internal static bool IsAClientsServer(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        return args.Contains(McpArgument, StringComparer.Ordinal)
            && !args.Contains(SweepArgument, StringComparer.Ordinal)
            && !IsTheTasksStart(args);
    }

    /// <summary>Whether the Task Scheduler started this process, which makes it the background.</summary>
    /// <remarks>
    /// A task registered by version 1.1.0 or older passes one of the three legacy arguments until the update hook
    /// registers it again. Read as a person's start, its sign-in would open a tab.
    /// </remarks>
    internal static bool IsTheTasksStart(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        return args.Contains(BackgroundArgument, StringComparer.Ordinal)
            || args.Contains(LegacySignInArgument, StringComparer.Ordinal)
            || args.Contains(LegacyCoordinateArgument, StringComparer.Ordinal)
            || args.Contains(LegacyStartHostArgument, StringComparer.Ordinal);
    }

    /// <summary>What the task of an older version passes at sign-in.</summary>
    public const string LegacySignInArgument = "--sign-in";

    /// <summary>What a server of an older version ran that task with.</summary>
    public const string LegacyCoordinateArgument = "--coordinate";

    /// <summary>What a server of an older version ran that task with to have its session host started.</summary>
    public const string LegacyStartHostArgument = "--start-host";

    /// <summary>The value after an argument, or <see langword="null"/>.</summary>
    internal static string? ValueOf(IReadOnlyList<string>? args, string argument)
    {
        if (args is null)
        {
            return null;
        }

        for (var index = 0; index < args.Count - 1; index++)
        {
            if (string.Equals(args[index], argument, StringComparison.Ordinal))
            {
                return args[index + 1];
            }
        }

        return null;
    }

    /// <summary>The server half: the background, a client's relay, or one sweep.</summary>
    /// <param name="args">The command line.</param>
    /// <param name="velopack">What Velopack said before the log existed, to replay into it.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> ServeAsync(string[] args, List<(VelopackLogLevel Level, string Message, Exception? Failure)> velopack)
    {
        // The data root is %LocalAppData%\BrowserAI unless --data-root moves it, which the shipping install
        // ignores. Never take it from the install root or from the program's own path: setup and uninstall empty
        // the first, an update replaces the second, and the data has to survive both.
        var handed = ValueOf(args, DataRootArgument) is { Length: > 0 } named ? named : null;
        var overridden = StandardLocation.DataRootFor(InstallLocation.AppId, handed);
        var paths = new LocalAppDataPaths(overridden);

        using var log = ProcessLog.Create(paths, LogLevel.Information);
        var logger = log.Factory.CreateLogger("BrowserAI.Startup");
        var updateLogger = log.Factory.CreateLogger("BrowserAI.Updates");

        StartupLog.Started(
            logger,
            BuildVersion.Current,
            Environment.ProcessId,
            Environment.ProcessPath ?? "<unknown>",
            Environment.CurrentDirectory,

            // The first call into the statically linked SQLite. If it did not link, it shows here, in the first
            // record, and not when a session first writes.
            Sqlite.Version,

            // Only the published binary can say with which flags its SQLite was compiled: a test host loads
            // another build of it. A test reads this field from the published binary's log.
            Sqlite.BuildReport,

            // Read back from Windows: a process that could not lower itself says so only here.
            ProcessPriority.Report);

        foreach (var (level, message, failure) in velopack)
        {
            // "Not installed" is a warning of Velopack's and an ordinary state for a development build, so it
            // is not logged as a problem. InstallLocation can only tell after Velopack's Run().
            if (level >= VelopackLogLevel.Warning
                && !VelopackStartup.IsRoutineNotInstalledNotice(level, message, InstallLocation.IsInstalled))
            {
                UpdateLog.VelopackProblem(updateLogger, message, failure);
            }
            else
            {
                UpdateLog.Velopack(updateLogger, message);
            }
        }

        if (InstallLocation.IsInstalled)
        {
            UpdateLog.Installed(
                updateLogger,
                InstallLocation.RootAppDir ?? "<unknown>",
                InstallLocation.InstalledChannel ?? "<none>",
                InstallLocation.InstalledVersion ?? "<unknown>",
                BuildVersion.Current);
        }

        if (overridden is not null)
        {
            StartupLog.AppRootOverridden(logger, DataRootArgument, overridden);
        }
        else if (handed is not null)
        {
            StartupLog.DataRootNotUsed(logger, DataRootArgument, handed, paths.RootAppDir);
        }

        if (IsTheTasksStart(args))
        {
            return await RunTheBackgroundAsync(args, paths, log, logger).ConfigureAwait(false);
        }

        // One sweep, for a person who measures it from a terminal.
        if (args.Contains(SweepArgument, StringComparer.Ordinal))
        {
            var scope = InstallRootScope.Judge(paths.RootAppDir, InstallLocation.RootAppDir, InstallLocation.AppId);

            if (scope.Unestablished is { } unestablished)
            {
                StartupLog.AppRootScopeUnestablished(logger, unestablished);
            }

            if (!scope.MayServe)
            {
                StartupLog.AppRootIsShared(logger, scope.Refusal!);
                return 1;
            }

            return await SweepOnceAsync(paths, InstallLocation.RootAppDir ?? paths.RootAppDir, log.Factory, logger).ConfigureAwait(false);
        }

        // Every client gives the process it starts a pipe. A start without one is a person or a script, and
        // without handles it would read the end of its input at once.
        if (!StandardInput.IsAPipe())
        {
            StartupLog.NoPipeToServe(logger, ProcessLiveness.ParentProcessId());
            return 0;
        }

        return await RunTheRelayAsync(args, paths, log, logger).ConfigureAwait(false);
    }

    /// <summary>Composes a sweep over the browsers in the browsers folder and the session index beside it.</summary>
    /// <remarks>
    /// Call it inside the sweep's own catch: it reads the payload's <c>browsers.json</c>, and a broken payload must
    /// not stop BrowserAI from serving.
    /// </remarks>
    private static async Task<StraySweep> CreateSweepAsync(IAppPaths paths, string installRoot, ILoggerFactory factory)
    {
        var payload = new PayloadLayout();
        var manifest = await BrowsersManifest.ReadAsync(payload).ConfigureAwait(false);
        var logger = factory.CreateLogger("BrowserAI.Sweep");

        return new StraySweep(
            await ProvisionedBrowsers.ExecutablesAsync(paths.BrowsersDirectory, manifest).ConfigureAwait(false),
            new SessionIndex(paths, logger),
            logger,

            // Firefox publishes no message window, so its processes are tied to a session through the profile's
            // own lock.
            await ProvisionedBrowsers.ExecutablesForAsync(ProvisionedBrowsers.Firefox, paths.BrowsersDirectory, manifest).ConfigureAwait(false),

            // The install root, where everything above comes from the data root.
            installRoot,

            // Removes the files that older versions left in Playwright's server registry.
            new ServerRegistryResidue(ServerRegistryResidue.DefaultDirectory, factory.CreateLogger<ServerRegistryResidue>()));
    }

    /// <summary>Runs one sweep and returns the exit code, for <see cref="SweepArgument"/>.</summary>
    private static async Task<int> SweepOnceAsync(IAppPaths paths, string installRoot, ILoggerFactory factory, ILogger logger)
    {
        try
        {
            _ = await (await CreateSweepAsync(paths, installRoot, factory).ConfigureAwait(false)).RunAsync().ConfigureAwait(false);
            return 0;
        }
#pragma warning disable CA1031 // A sweep failure is a log line and an exit code, never a crash dialog.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            SweepLog.Failed(logger, failure);
            return 1;
        }
    }
}

/// <summary>Log messages for process startup.</summary>
internal static partial class StartupLog
{
    /// <summary>The first line of every run, with everything that says which build ran.</summary>
    /// <remarks>
    /// The log outlives an update, so this line is what tells which version a past run was. The SQLite fields come
    /// from the library linked into this binary: a version, and whether its compile-time options are the ones this
    /// build asks for.
    /// </remarks>
    /// <param name="logger">Where to write.</param>
    /// <param name="version">The version derived from the git tag at build time.</param>
    /// <param name="processId">This process.</param>
    /// <param name="imagePath">The binary it is running.</param>
    /// <param name="workingDirectory">Where it was started.</param>
    /// <param name="sqlite">The version of the SQLite compiled into this binary.</param>
    /// <param name="sqliteBuild">Whether that SQLite has the compile-time options this build asks for, and what is missing.</param>
    /// <param name="priority">The processor and disk priority this process has, as Windows gives them.</param>
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "BrowserAI {Version} started. pid={ProcessId} image={ImagePath} cwd={WorkingDirectory} sqlite={Sqlite} sqliteBuild={SqliteBuild} priority={Priority}")]
    public static partial void Started(ILogger logger, string version, int processId, string imagePath, string workingDirectory, string sqlite, string sqliteBuild, string priority);

    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Information,
        Message = "BrowserAI is serving stdio. callerProtocol={CallerProtocol} childProtocol={ChildProtocol}")]
    public static partial void Serving(ILogger logger, string callerProtocol, string childProtocol);

    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Critical,
        Message = "BrowserAI could not start and is exiting.")]
    public static partial void Failed(ILogger logger, Exception exception);

    /// <summary>An argument moved the data root.</summary>
    /// <remarks>A warning, because a BrowserAI with its data somewhere unexpected looks like one that lost it.</remarks>
    [LoggerMessage(
        EventId = 4,
        Level = LogLevel.Warning,
        Message = "This BrowserAI was started with {Argument}, so its data root is {Root}, not the one under %LocalAppData%. Its browsers, session index and log are there.")]
    public static partial void AppRootOverridden(ILogger logger, string argument, string root);

    /// <summary>The shipping install was handed a data root, and keeps its own.</summary>
    [LoggerMessage(
        EventId = 15,
        Level = LogLevel.Warning,
        Message = "This BrowserAI is the shipping install, which keeps its data in {Root}, so the {Argument} it was started with, {Handed}, is not used.")]
    public static partial void DataRootNotUsed(ILogger logger, string argument, string handed, string root);

    /// <summary>Other users can reach the root, so this process does not serve. The whole sentence comes from <see cref="Hosting.InstallRootScope"/>.</summary>
    [LoggerMessage(
        EventId = 6,
        Level = LogLevel.Critical,
        Message = "{Refusal}")]
    public static partial void AppRootIsShared(ILogger logger, string refusal);

    /// <summary>Whether other users can reach the root could not be settled, and BrowserAI serves anyway.</summary>
    /// <remarks>An ancestor folder that cannot be read means a locked-down PC and not a shared root, so this is only a warning.</remarks>
    [LoggerMessage(
        EventId = 7,
        Level = LogLevel.Warning,
        Message = "{Why}")]
    public static partial void AppRootScopeUnestablished(ILogger logger, string why);

    [LoggerMessage(
        EventId = 5,
        Level = LogLevel.Error,
        Message = "The MCP client exited and BrowserAI's protocol channel could not be closed. Shutdown continues; the job objects still take every child and browser down.")]
    public static partial void ChannelNotClosed(ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = 14,
        Level = LogLevel.Warning,
        Message = "BrowserAI was started with --mcp by pid {Launcher}, and its standard input is not a pipe, so there is no client to serve and it exits. A client starts BrowserAI with --mcp and a pipe on standard input; a person starts it with no argument.")]
    public static partial void NoPipeToServe(ILogger logger, int launcher);

    /// <summary>This install's updater is running, so tool calls are refused until it has gone.</summary>
    [LoggerMessage(
        EventId = 10,
        Level = LogLevel.Warning,
        Message = "This install's updater is running (pid={Updater}, {Image}), so this server answers its client's handshake and tool list and refuses every tool call until the updater has gone; then it serves them.")]
    public static partial void UpdateInProgress(ILogger logger, int updater, string image);

    /// <summary>The updater this process found at its start has gone.</summary>
    [LoggerMessage(
        EventId = 11,
        Level = LogLevel.Information,
        Message = "The updater (pid={Updater}) has gone, so this server now serves its client's tool calls, and starts the stray sweep and the update check it held back.")]
    public static partial void UpdaterExited(ILogger logger, int updater);

    /// <summary>The refusals a stop sends to the calls in flight failed; the stop went ahead.</summary>
    [LoggerMessage(
        EventId = 12,
        Level = LogLevel.Warning,
        Message = "The refusals for the calls in flight could not all be sent; the stop goes ahead.")]
    public static partial void StopRefusalsFailed(ILogger logger, Exception failure);

    /// <summary>The process list could not be read, so whether an update is running is not known.</summary>
    [LoggerMessage(
        EventId = 13,
        Level = LogLevel.Warning,
        Message = "Whether this install's updater is running could not be checked, so this server serves normally.")]
    public static partial void UpdaterNotChecked(ILogger logger, Exception failure);

    // Versions up to 1.1.0 wrote 8 and 9 for other events, so nothing may take them. ProxyLogTests reads
    // the next line.
    // RETIRED-EVENT-IDS: 8, 9
}
