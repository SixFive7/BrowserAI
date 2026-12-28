// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Coordination;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Logging;
using BrowserAI.Protocol;
using BrowserAI.Registration;
using BrowserAI.Relay;
using BrowserAI.Sessions;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;

namespace BrowserAI;

/// <summary>The relay: what a client starts, <c>BrowserAI.exe --mcp</c>.</summary>
internal static partial class Program
{
    /// <summary>
    /// The relay: answers the handshake and the tool list from the binary, and passes
    /// every call to the background, holding it while there is none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>One relay per client process, and it starts nothing</b> (S a and R, decided
    /// 2026-10-08): no background, no task, no child, no sweep. What it does when there
    /// is no background is <see cref="RelayEngine"/>'s, and what it learns about why is
    /// <see cref="BackgroundFinder"/>'s.
    /// </para>
    /// <para>
    /// <b>The tool list is compiled into the binary</b> (step 1), rewritten the way every
    /// session's list is, so a client lists BrowserAI's tools with no background at all.
    /// </para>
    /// </remarks>
    /// <param name="args">The command line.</param>
    /// <param name="paths">The data root the relay was registered for.</param>
    /// <param name="log">The process log.</param>
    /// <param name="logger">Startup's logger.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunTheRelayAsync(string[] args, LocalAppDataPaths paths, ProcessLog log, ILogger logger)
    {
        var relayLogger = log.Factory.CreateLogger("BrowserAI.Relay");
        var installRoot = InstallLocation.RootAppDir;
        var pipeName = ValueOf(args, BackgroundPipe.PipeArgument) is { Length: > 0 } named
            ? named
            : BackgroundPipe.NameFor(installRoot, paths.RootAppDir);

        using var finder = new BackgroundFinder(
            new BackgroundFinderSettings
            {
                PipeName = pipeName,
                RecordPath = BackgroundRecord.PathFor(paths.RootAppDir, pipeName),
                InstallRoot = installRoot,
                DataRoot = paths.RootAppDir,
                TaskName = installRoot is { } root && InstallLocation.AppId is { Length: > 0 } appId ? SignInTask.NameFor(appId, root) : null,
                Executable = Environment.ProcessPath ?? string.Empty,
                Build = BuildVersion.Current,
                LogPath = log.CurrentFile ?? paths.LogDirectory,

                // 21, 2026-10-10: a shipping copy outside the standard folder answers every
                // call with why it was not set up and what puts it right.
                NotSetUp = StandardLocation.Judge(InstallLocation.AppId, installRoot)?.AsRootRefusal(),
            },
            relayLogger);

        var handshake = SdkHandshake.Start();

        await using var handshakeScope = handshake.ConfigureAwait(false);

        using var stopping = new CancellationTokenSource();
        using var client = ClientLivenessWatcher.ForParentProcess(stopping.Cancel, logger);
        using var channel = StdioChannel.OpenStandardStreams();

        var engine = new RelayEngine(
            channel.Input,
            channel.Output,
            finder,
            handshake,
            static () => SessionToolSurface.Rewrite(UpstreamToolList.Compiled.Result(), ToolVerdicts.Compiled),

            // The parent is read whole here, off the loop: its command line decides the
            // kind under option d, and its creation time and its own parent tell the
            // background which conversation and which VS Code window (2026-10-10).
            static clientName => ClientRecognition.Read(clientName, ProcessLiveness.ReadParent(), Environment.GetEnvironmentVariable),
            new RelayFacts(
                BuildVersion.Current,
                Environment.ProcessId,
                ProcessLiveness.ParentProcessId() is var parent and > 0 ? parent : null,
                Environment.CurrentDirectory,
                paths.RootAppDir,
                log.CurrentFile ?? paths.LogDirectory,

                // A build that is not installed names the command that starts its own
                // background wherever an installed one names the Start Menu (round 2 of
                // the texts review, 2026-10-10, #136 to #139).
                installRoot is null ? RelayErrors.DeveloperStart(Environment.ProcessPath ?? string.Empty, paths.RootAppDir) : null),

            // 127 c, 2026-10-12: the tool list this relay's client was last answered, kept
            // under the data root for the client process and this relay's command line.
            new ToolListRecordFile(paths.RootAppDir, ToolListRecordFile.Parent, Environment.CommandLine),

            // 246 b, 2026-12-28: Main lowered this process's class and left its disk priority,
            // which the relay lowers behind its first tool list.
            ProcessPriority.LowerTheDisk,
            TimeProvider.System,
            relayLogger);

        var end = await engine.RunAsync(stopping.Token).ConfigureAwait(false);

        var why = end.InWords();

        RelayModeLog.Ended(relayLogger, why);

        return 0;
    }
}

/// <summary>Source-generated log messages for the relay mode.</summary>
/// <remarks>
/// <b>25 since 2026-10-10</b>, round 2 of the texts review, #194 (previously 1): this
/// writes under the relay's logger, so it shares <c>RelayLog</c>'s category, whose 1 is
/// <c>Connected</c>. And the reason is in words since the same day (previously the
/// <c>RelayEnding</c> member's name, such as <c>ClientWentAway</c>).
/// </remarks>
internal static partial class RelayModeLog
{
    [LoggerMessage(EventId = 25, Level = LogLevel.Information, Message = "The relay ended: {Why}.")]
    public static partial void Ended(ILogger logger, string why);
}
